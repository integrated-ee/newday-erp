using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.B.PendingRetryKit;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>#924, COST117 on random histories: whatever events were lost, passes end with the costs of a worker that had them all.</summary>
public sealed class PendingRetryPropertyTests(ITestOutputHelper output)
{
    public enum Op
    {
        Receive,
        Issue,
        Transfer,
        Deliver,
        Lose,
        Pass,
        TroubledPass,
    }

    public sealed record Step(Op Op, int Item, int From, int To, int Quantity, int Days);

    private static readonly Gen<Step[]> Steps = Gen.Select(
        Gen.Frequency((4, Gen.Const(Op.Receive)), (4, Gen.Const(Op.Issue)), (4, Gen.Const(Op.Transfer)), (2, Gen.Const(Op.Deliver)), (3, Gen.Const(Op.Lose)), (1, Gen.Const(Op.Pass)), (2, Gen.Const(Op.TroubledPass))),
        Gen.Int[0, 1],
        Gen.Int[0, 2],
        Gen.Int[1, 2],
        Gen.Int[1, 12],
        Gen.Int[0, 1],
        (op, item, source, hop, quantity, days) => new Step(op, item, source, (source + hop) % 3, quantity, days)).Array[10, 25];

    [Fact]
    public async Task Property_passes_give_the_costs_of_a_worker_that_missed_nothing()
    {
        // [PROPERTY] COST117. Receipts, issues and transfers of a FIFO and an average item between three locations; the worker gets
        // some events and loses others; passes run in between, some with a location that fails. After the last loss, passes alone,
        // at most one for each location, leave nothing pending. The costs are those of a new worker for every event.
        var (histories, needed) = (0, 0);
        await Steps.SampleAsync(
            async steps =>
            {
                var run = await CompanyAsync(before: [.. Locations.SelectMany(Stock)]);
                var reference = await CompanyAsync(before: [.. Locations.SelectMany(Stock)]);
                var day = 3;
                foreach (var step in steps)
                {
                    day = Math.Min(28, day + step.Days);
                    switch (step.Op)
                    {
                        case Op.Deliver:
                            await run.DrainAsync();
                            break;
                        case Op.Lose:
                            run.SkipBacklog();
                            break;
                        case Op.Pass:
                            await run.PassAsync();
                            break;
                        case Op.TroubledPass:
                            var kernel = new TroubledKernel(run.Kernel, c => c.LocationCode == Locations[step.From] ? new InvalidOperationException("injected") : null);
                            var thrown = await Record.ExceptionAsync(() => new CostingWorker(kernel, run.Reads, TestContexts.Default.Tenant).CostPendingAsync([Company], [], Ct));
                            Assert.All(thrown is null ? [] : FailuresOf(thrown), f => Assert.Equal(Locations[step.From], f.LocationCode));
                            break;
                        default:
                            var document = Document(step, Nov(day));
                            Assert.Equal(reference.Execute(document).Committed, run.Execute(document).Committed);
                            await reference.DrainAsync();
                            break;
                    }
                }

                run.SkipBacklog();
                var sent = 0;
                for (var pass = 0; pass < Locations.Length; pass++)
                {
                    sent += (await run.PassAsync()).Count(a => a.Outcome == CostBatchOutcome.Committed);
                }

                run.SkipBacklog();
                run.AssertNothingPending();
                Assert.Equal(reference.Costs(), run.Costs());
                Assert.All(run.Kernel.Journal, e => Assert.Equal(0m, e.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
                var log = run.Kernel.Log.Count;
                Assert.Empty(await run.PassAsync());
                Assert.Equal(log, run.Kernel.Log.Count);
                histories++;
                needed += sent > 0 ? 1 : 0;
            },
            iter: 100,
            threads: 1);

        output.WriteLine($"{needed} of {histories} histories had something left for the last passes.");
        Assert.True(needed >= histories * 4 / 10, $"Only {needed} of {histories} histories had something left for the last passes.");
    }

    private static Command Document(Step step, DateOnly date)
    {
        var item = step.Item == 0 ? F : W;
        var (from, to) = (Locations[step.From], Locations[step.To]);
        return step.Op switch
        {
            Op.Receive => Receipt(date, from, RLine(item, step.Quantity, 1.00m + (step.Quantity * 0.37m), Bin(from))),
            Op.Issue => Issue(date, from, ILine(item, step.Quantity, Bin(from))),
            _ => A2.InventoryA2TestData.Transfer(date, from, to, A2.InventoryA2TestData.TLine(item, step.Quantity, fromBin: Bin(from), toBin: Bin(to))),
        };

        static string? Bin(string location) => location == Main ? A01 : null;
    }
}
