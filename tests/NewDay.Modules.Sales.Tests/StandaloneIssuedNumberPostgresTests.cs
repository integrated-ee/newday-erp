using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md IN-SCM12 (#423): invoices, credit memos of invoices and standalone
/// credit memos share one issued-number namespace on PostgreSQL under concurrency and retries, and SI and SC stay
/// gapless. Needs Docker (Testcontainers, own database).
/// </summary>
public sealed class StandaloneIssuedNumberPostgresTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    private async Task<PostgresKernel> KernelAsync()
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
        Command[] givens =
        [
            NewCompany(), ApplyPack(), NewCustomer(),
            new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 100.00m)]),
            new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 100.00m)]),
        ];
        foreach (var command in givens)
        {
            var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }

        return pg;
    }

    private static PostStandaloneSalesCreditMemo Standalone(string issuedNo) =>
        new(Guid.NewGuid(), CustomerC, Nov20, "2025-0142", [Line(1m, 100.00m)]) { IssuedNo = issuedNo };

    private static string? IssuedOf(Command command) => command switch
    {
        PostSalesInvoice i => i.IssuedNo,
        PostSalesCreditMemo c => c.IssuedNo,
        PostStandaloneSalesCreditMemo s => s.IssuedNo,
        _ => null,
    };

    private static (string No, string? IssuedNo)? Document(Event e) => e switch
    {
        SalesInvoicePosted i => (i.No, i.IssuedNo),
        SalesCreditMemoPosted c => (c.No, c.IssuedNo),
        _ => null,
    };

    private static int Seq(string no) => int.Parse(no[3..], CultureInfo.InvariantCulture);

    [Fact]
    public async Task IN_SCM12_concurrent_writers_of_all_three_kinds_get_exactly_one_holder_and_the_series_stay_gapless()
    {
        // [SCENARIO] IN-SCM12: SI-1 and SI-2 open. Contested MA2600060 by 2 invoices, a credit memo of SI-1 and 3
        // standalone credit memos (case and spaces varied); 2 standalone credit memos with distinct numbers. Every
        // command is sent twice with the same command id, all 16 at once.
        await using var pg = await KernelAsync();
        Command[] contested =
        [
            new PostSalesInvoice(Guid.NewGuid(), CustomerC, Nov5, [Line(1m, 100.00m)], IssuedNo: "MA2600060"),
            new PostSalesInvoice(Guid.NewGuid(), CustomerC, Nov5, [Line(1m, 100.00m)], IssuedNo: "ma2600060 "),
            new PostSalesCreditMemo(Guid.NewGuid(), "SI-1", Nov20, IssuedNo: " MA2600060"),
            Standalone("MA2600060"),
            Standalone("Ma2600060"),
            Standalone("  ma2600060"),
        ];
        Command[] free = [Standalone("MA2600061"), Standalone("MA2600062")];
        var commands = contested.Concat(free).ToArray();

        var results = await Task.WhenAll(commands.Concat(commands)
            .Select(c => Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct), Ct)));
        var byCommand = commands.Select((c, i) => (Command: c, First: results[i], Retry: results[i + commands.Length])).ToArray();

        // One posted document per command id, whatever the interleaving.
        var log = await pg.ReadLogAsync(Ct);
        var posted = log.Where(e => Document(e.Event) is not null).ToArray();
        Assert.All(posted.GroupBy(e => e.CommandId), g => Assert.Single(g));

        // Exactly one document of any kind holds MA2600060, and it is the one contested command that committed.
        var holders = posted.Where(e => string.Equals(Document(e.Event)!.Value.IssuedNo, "MA2600060", StringComparison.OrdinalIgnoreCase)).ToArray();
        var holder = Assert.Single(holders);
        var holderNo = Document(holder.Event)!.Value.No;
        var winner = Assert.Single(byCommand.Take(contested.Length), b => b.First.Committed || b.Retry.Committed);
        Assert.Equal(winner.Command.CommandId, holder.CommandId);
        Assert.Equal(IssuedOf(winner.Command)!.Trim(), Document(holder.Event)!.Value.IssuedNo);
        Assert.True(winner.First.Committed && winner.Retry.Committed, Json(new[] { winner.First.Errors, winner.Retry.Errors }));
        Assert.Equal(1, new[] { winner.First, winner.Retry }.Count(r => r.Duplicate));

        // Every other contested posting, first run and retry, is refused naming the holder, and draws no number.
        foreach (var loser in byCommand.Take(contested.Length).Where(b => b.Command.CommandId != winner.Command.CommandId))
        {
            foreach (var run in new[] { loser.First, loser.Retry })
            {
                Assert.False(run.Committed, $"{ContractNameAttribute.Of(loser.Command.GetType())} with {IssuedOf(loser.Command)} must be refused");
                var error = Assert.Single(run.Errors);
                Assert.Equal((SalesErrors.IssuedNoDuplicate, "issuedNo", "issued-no-unique"), (error.Code, error.Field, error.Rule));
                Assert.Equal((IssuedOf(loser.Command)!.Trim(), holderNo), (error.Args!["issuedNo"], error.Args["no"]));
                Assert.Empty(run.Numbers);
            }
        }

        // The distinct ones post with their own numbers.
        foreach (var ok in byCommand.Skip(contested.Length))
        {
            Assert.True(ok.First.Committed && ok.Retry.Committed, Json(new[] { ok.First.Errors, ok.Retry.Errors }));
            var mine = Assert.Single(posted, e => e.CommandId == ok.Command.CommandId);
            Assert.Equal(IssuedOf(ok.Command), Document(mine.Event)!.Value.IssuedNo);
        }

        // SI and SC are gapless: refusals drew nothing.
        var numbers = posted.Select(e => Document(e.Event)!.Value.No).ToArray();
        var si = numbers.Where(n => n.StartsWith("SI-", StringComparison.Ordinal)).Select(Seq).Order().ToArray();
        var sc = numbers.Where(n => n.StartsWith("SC-", StringComparison.Ordinal)).Select(Seq).Order().ToArray();
        Assert.Equal(Enumerable.Range(1, si.Length), si);
        Assert.Equal(Enumerable.Range(1, sc.Length), sc);
        Assert.Equal(2 + (winner.Command is PostSalesInvoice ? 1 : 0), si.Length);
        Assert.Equal(free.Length + (winner.Command is PostSalesInvoice ? 0 : 1), sc.Length);
    }
}
