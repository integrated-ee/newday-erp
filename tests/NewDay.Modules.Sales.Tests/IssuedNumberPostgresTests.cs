using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md IN15 (#409): the issued number is unique per company on PostgreSQL
/// under concurrency and retries, and the series stays gapless. Needs Docker (Testcontainers, own database).
/// </summary>
public sealed class IssuedNumberPostgresTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private async Task<PostgresKernel> KernelAsync()
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), NewCustomer() })
        {
            var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }

        return pg;
    }

    [Fact]
    public async Task IN15_concurrent_writers_with_one_issued_number_get_exactly_one_invoice_and_the_series_stays_gapless()
    {
        // [SCENARIO] IN15: 8 writers, half of them with MA2600040 (case and spaces varied), the others with distinct
        // numbers; every command is sent twice with the same command id, all 16 at once.
        await using var pg = await KernelAsync();
        string[] same = ["MA2600040", "ma2600040", " MA2600040", "Ma2600040 "];
        string[] distinct = ["MA2600041", "MA2600042", "MA2600043", "MA2600044"];
        var contested = same.Select(n => new PostSalesInvoice(Guid.NewGuid(), CustomerC, Nov5, [Line(1m, 100.00m)], IssuedNo: n)).ToArray();
        var free = distinct.Select(n => new PostSalesInvoice(Guid.NewGuid(), CustomerC, Nov5, [Line(1m, 100.00m)], IssuedNo: n)).ToArray();
        var commands = contested.Concat(free).ToArray();

        var tasks = commands.Concat(commands)
            .Select(c => Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct), Ct))
            .ToArray();
        var results = await Task.WhenAll(tasks);
        var byCommand = commands.Select((c, i) => (Command: c, First: results[i], Retry: results[i + commands.Length])).ToArray();

        // One event per command id, whatever the interleaving.
        var log = await pg.ReadLogAsync(Ct);
        var posted = log.Where(e => e.Event is SalesInvoicePosted).ToArray();
        Assert.All(posted.GroupBy(e => e.CommandId), g => Assert.Single(g));

        // Exactly one invoice has MA2600040.
        var holders = posted.Select(e => (SalesInvoicePosted)e.Event)
            .Where(i => string.Equals(i.IssuedNo, "MA2600040", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var holder = Assert.Single(holders);
        var winner = Assert.Single(byCommand.Take(contested.Length), b => b.First.Committed || b.Retry.Committed);
        Assert.Equal(winner.Command.CommandId, posted.Single(e => ((SalesInvoicePosted)e.Event).No == holder.No).CommandId);
        Assert.Equal(winner.Command.IssuedNo!.Trim(), holder.IssuedNo);

        // Of the winner's two runs, one wrote and the other is the kernel's duplicate (the stored result).
        Assert.True(winner.First.Committed && winner.Retry.Committed, Json(new[] { winner.First.Errors, winner.Retry.Errors }));
        Assert.Equal(1, new[] { winner.First, winner.Retry }.Count(r => r.Duplicate));

        // Every other MA2600040 posting, first run and retry, is refused naming the holder.
        foreach (var loser in byCommand.Take(contested.Length).Where(b => b.Command.CommandId != winner.Command.CommandId))
        {
            foreach (var run in new[] { loser.First, loser.Retry })
            {
                Assert.False(run.Committed, $"{loser.Command.IssuedNo} must be refused");
                var error = Assert.Single(run.Errors);
                Assert.Equal((SalesErrors.IssuedNoDuplicate, "issuedNo", "issued-no-unique"), (error.Code, error.Field, error.Rule));
                Assert.Equal((loser.Command.IssuedNo!.Trim(), holder.No), (error.Args!["issuedNo"], error.Args["no"]));
                Assert.Empty(run.Numbers);
            }
        }

        // Every distinct one posts with its own number.
        foreach (var ok in byCommand.Skip(contested.Length))
        {
            Assert.True(ok.First.Committed && ok.Retry.Committed, Json(new[] { ok.First.Errors, ok.Retry.Errors }));
            var mine = Assert.Single(posted, e => e.CommandId == ok.Command.CommandId);
            Assert.Equal(ok.Command.IssuedNo, ((SalesInvoicePosted)mine.Event).IssuedNo);
        }

        // The numbers drawn are SI-1 … SI-5 with no gap: refusals draw none.
        Assert.Equal(
            Enumerable.Range(1, 5).Select(i => $"SI-{i}"),
            posted.Select(e => ((SalesInvoicePosted)e.Event).No).OrderBy(n => int.Parse(n[3..], System.Globalization.CultureInfo.InvariantCulture)));
    }
}
