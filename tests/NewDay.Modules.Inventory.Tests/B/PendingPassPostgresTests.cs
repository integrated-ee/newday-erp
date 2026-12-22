using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>#924 on PostgreSQL: the pass runs beside the events on the same worker, as <c>CostingService</c> runs it. Needs Docker.</summary>
public sealed class PendingPassPostgresTests(InventoryPostgres postgres, ITestOutputHelper output) : IClassFixture<InventoryPostgres>
{
    private static readonly CommandContext Ctx = A2.InventoryA2TestData.AnnaPosts;

    [Fact]
    public async Task Events_and_passes_at_the_same_time_on_one_worker_cost_every_movement_once_while_documents_are_posted()
    {
        // [SCENARIO] One task posts 70 documents, transfers among them; one hands the worker every event; one runs pass after pass on the same
        // worker. Both reach for the same items at the same time. Nothing throws, every movement is costed once, and the costs are
        // those of a new worker for every event.
        Command[] documents =
        [
            Receipt(Nov(2), Shop, RLine(F, 500m, 2.00m)),
            Receipt(Nov(2), Main, RLine(F, 500m, 3.00m, A01)),
            .. Enumerable.Range(0, 68).Select(i => (Index: i, Date: Nov(3 + (i / 12)))).Select(x => (x.Index % 4) switch
            {
                0 => (Command)Receipt(x.Date, Main, RLine(F, 5m, 2.00m + (x.Index / 100m), A01)),
                1 => TransferF(x.Date, 7m),
                2 => Issue(x.Date, Main, ILine(F, 3m, A01)),
                _ => Issue(x.Date, Shop, ILine(F, 2m)),
            }),
        ];
        var database = await postgres.CreateDatabaseAsync();
        await using var posting = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
        await using var costing = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
        await PostAsync(CostingGivens());
        var worker = new CostingWorker(costing, costing, Ctx.Tenant);

        var posts = Task.Run(() => PostAsync(documents), Ct);
        var (sent, passes) = (0, 0);
        var passing = Task.Run(
            async () =>
            {
                while (!posts.IsCompleted)
                {
                    var attempts = new List<CostBatchAttempt>();
                    await worker.CostPendingAsync([Company], attempts, Ct);
                    sent += attempts.Count(a => a.Outcome == CostBatchOutcome.Committed);
                    passes++;
                }
            },
            Ct);
        for (var delivered = 0; ;)
        {
            var last = passing.IsCompleted;
            var log = await costing.ReadLogAsync(Ct);
            if (delivered == log.Count && last)
            {
                break;
            }

            for (; delivered < log.Count; delivered++)
            {
                await worker.HandleAsync(log[delivered], Ct);
            }
        }

        await posts;
        await passing;
        output.WriteLine($"{passes} passes sent {sent} batches.");
        Assert.True(sent > 0, "No pass found anything to cost, so the two never met.");
        var events = (await costing.ReadLogAsync(Ct)).Select(e => e.Event).ToArray();
        var costed = events.OfType<CostApplied>().SelectMany(a => a.Lines.Select(l => (a.ItemNo, a.LocationCode, l.Version, l.Line))).ToArray();
        Assert.Equal(costed.Length, costed.Distinct().Count());
        Assert.Equal(events.OfType<StockMovementPosted>().Sum(m => m.Lines.Count), costed.Length);
        Assert.Equal(
            await CostingRun.ReferenceAsync(documents),
            CostingRun.CostsOf(await costing.StreamsAsync(Ct), (await costing.ReadJournalAsync(Ct)).Select(e => e.Entry)));

        async Task PostAsync(Command[] commands)
        {
            foreach (var command in commands)
            {
                var result = await posting.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
                Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
            }
        }
    }
}
