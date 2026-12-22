using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// #786 on PostgreSQL: the costing worker that remembers what its batches left with nothing (docs/specs/costing.md §8, erratum
/// of 22 Dec 2026) under real concurrency, and stock commands whose streams are named ahead (<see cref="StockPostings.Prefetch"/>,
/// docs/adr/0047-prefetch-hint.md) against the in-memory kernel, whose reads ignore the hint.
/// </summary>
public sealed class CostingMemoryPostgresTests(InventoryPostgres postgres) : IClassFixture<InventoryPostgres>
{
    private static readonly CommandContext Ctx = InventoryA2TestData.AnnaPosts;

    private static async Task<ExecutionResult> OkAsync(IKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private async Task<(PostgresKernel Kernel, string Database)> KernelAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var kernel = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in CostingGivens())
        {
            await OkAsync(kernel, command);
        }

        return (kernel, database);
    }

    /// <summary>Hands on every event of the log until <paramref name="posting"/> ended and nothing new is left.</summary>
    private static async Task FollowAsync(PostgresKernel kernel, Task posting, params CostingWorker[] workers)
    {
        var delivered = 0;
        while (true)
        {
            var last = posting.IsCompleted;
            var log = await kernel.ReadLogAsync(Ct);
            if (delivered == log.Count && last)
            {
                return;
            }

            for (; delivered < log.Count; delivered++)
            {
                foreach (var worker in workers)
                {
                    await worker.HandleAsync(log[delivered], Ct);
                }
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Costing_while_documents_are_posted_ends_with_nothing_pending_and_a_fresh_workers_costs(int workers)
    {
        // [SCENARIO] Erratum points 3 and 4 under concurrency: one server posts 60 documents on two streams and a transfer
        // between them while the workers (one, or two that both get every event) follow the log. Movements land anywhere
        // around the workers' reads and batches.
        Command[] documents =
        [
            Receipt(Nov(2), Shop, RLine(F, 500m, 2.00m)),
            Receipt(Nov(2), Main, RLine(F, 500m, 3.00m, A01)),
            .. Enumerable.Range(0, 60).Select(i => (Index: i, Date: Nov(3 + (i / 12)))).Select(x => (x.Index % 6) switch
            {
                0 when x.Index % 12 == 0 => Receipt(x.Date, Main, RLine(F, 5m, 2.00m + (x.Index / 100m), A01)),
                0 => Receipt(x.Date, Shop, RLine(F, 5m, 2.00m + (x.Index / 100m))),
                1 => TransferF(x.Date),
                2 => (Command)Issue(x.Date, Main, ILine(F, 3m, A01)),
                _ => IssueF(x.Date, 1m + (x.Index % 4)),
            }),
        ];
        var (posting, database) = await KernelAsync();
        await using var first = posting;
        await using var costing = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
        var posts = Task.Run(
            async () =>
            {
                foreach (var document in documents)
                {
                    await OkAsync(posting, document);
                }
            },
            Ct);

        await FollowAsync(costing, posts, [.. Enumerable.Range(0, workers).Select(_ => new CostingWorker(costing, costing, TestContexts.Default.Tenant))]);
        await posts;

        var streams = await costing.StreamsAsync(Ct);
        foreach (var location in new[] { Main, Shop })
        {
            var stock = streams[InventoryStreams.Stock(Company, F, location)].Version;
            Assert.Equal(stock, ((CostState)streams[InventoryStreams.Cost(Company, F, location)].State!).Position);
        }

        Assert.Equal(
            await CostingRun.ReferenceAsync(documents),
            CostingRun.CostsOf(streams, (await costing.ReadJournalAsync(Ct)).Select(e => e.Entry)));
    }

    // --- stock postings that name their streams ahead -----------------------------------------------------------------------

    private static string Outcome(ExecutionResult result) => Json(new
    {
        result.Committed,
        result.Succeeded,
        result.Errors,
        steps = result.Steps.Select(s => new
        {
            s.Errors,
            s.JournalEntries,
            s.Numbers,
            events = s.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }).ToArray(),
            reads = s.Reads.Select(r => r.ToString()).ToArray(),
        }).ToArray(),
    });

    [Fact]
    public async Task Stock_and_costing_commands_give_the_same_results_and_reads_on_postgres_as_in_memory()
    {
        // [SCENARIO] ADR 0047 "no result, event, error, recorded read set": receipts, issues, transfers, reversals, batches of
        // cost.adjust and refused documents (unknown, empty and malformed codes, repeated lines, too much), simulated and
        // executed: errors, events, entries, numbers and the ordered read set are the in-memory kernel's.
        Command[] commands =
        [
            .. G40Main(),
            TransferF(Nov(4)),
            Receipt(Nov(4), Shop, RLine(F, 10m, 4.00m), RLine(F, 1m, 4.00m), RLine(F, 2m, 5.00m)),
            IssueF(Nov(5), 8m),
            Adjust(F, Main),
            Adjust(F, Shop),
            Reverse("ST-3", Nov(6)),
            Adjust(F, Main),
            Adjust(F, Shop),
            Adjust(F, Shop),
            // Refused.
            IssueF(Nov(5), 1_000_000m),
            Issue(Nov(5), Shop, ILine("NO-SUCH-ITEM", 1m), ILine(F, 1m)),
            Issue(Nov(5), "NOWHERE", ILine(F, 1m)),
            Issue(Nov(5), Shop, ILine("", 1m)),
            Issue(Nov(5), "", ILine(F, 1m)),
            Issue(Nov(5), " ", ILine(" ", 1m)),
            Issue(Nov(5), Shop, ILine("a/b:c", 1m), ILine(new string('X', 300), 1m)),
            Receipt(Nov(5), "a/b:c", RLine("õ\n", 1m, 1.00m)),
            Adjust("", Shop),
            Adjust(F, "a/b:c"),
            Reverse("ST-9999", Nov(6)),
        ];
        var memory = new InMemoryKernel(ModuleCatalog.Build(CostingModules()));
        foreach (var command in CostingGivens())
        {
            await OkAsync(memory, command);
        }

        var (pg, _) = await KernelAsync();
        await using var kernel = pg;
        var committed = 0;
        foreach (var command in commands)
        {
            var plan = CommandPlan.Of(command);
            Assert.Equal(Outcome(await memory.SimulateAsync(Ctx, plan, Ct)), Outcome(await pg.SimulateAsync(Ctx, plan, Ct)));
            var expected = await memory.ExecuteAsync(Ctx, plan, Ct);
            Assert.Equal(Outcome(expected), Outcome(await pg.ExecuteAsync(Ctx, plan, Ct)));
            committed += expected.Committed ? 1 : 0;
        }

        Assert.InRange(committed, 8, commands.Length - 11); // Control: both kinds are there.
    }
}
