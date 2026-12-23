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

    /// <summary>
    /// FILTER goes SHOP, STORE, SHOP, MAIN, STORE, MAIN (seed dXZz4DaJyxU3). Each arrival waits for the location before it, and a pass takes MAIN, SHOP and
    /// STORE in this order, so it gets through one or two of the waits.
    /// </summary>
    private static readonly Step[] BackAndForth =
    [
        new(Op.Transfer, 0, 1, 2, 12, 0), new(Op.Transfer, 0, 2, 1, 11, 0), new(Op.Transfer, 0, 1, 0, 2, 0), new(Op.Issue, 0, 0, 1, 1, 0),
        new(Op.Transfer, 0, 0, 2, 11, 0), new(Op.Receive, 0, 1, 2, 6, 0), new(Op.Transfer, 0, 2, 0, 12, 0),
    ];

    [Fact]
    public async Task COST117_goods_moved_back_and_forth_need_four_passes()
    {
        // [SCENARIO] COST117: every event is lost. The fifth pass finds nothing to do, and the costs are those of a worker that had every event.
        var run = await BackAndForthAsync();
        var reference = await CompanyAsync(before: [.. Locations.SelectMany(Stock)]);
        foreach (var step in BackAndForth)
        {
            reference.Commit(Document(step, Nov(4)));
            await reference.DrainAsync();
        }

        Assert.Equal(4, await PassesAsync(run, Transfers(BackAndForth), run.PassAsync));
        Assert.Equal(reference.Costs(), run.Costs());
    }

    [Fact]
    public async Task COST117_passes_that_never_reach_one_location_are_noticed()
    {
        // The passes end when one commits nothing. That is no proof by itself: here none of them costs STORE, and what waits for it is still pending.
        var run = await BackAndForthAsync();
        var kernel = new TroubledKernel(run.Kernel, c => c.LocationCode == Store ? new InvalidOperationException("injected") : null);

        async Task<List<CostBatchAttempt>> BrokenAsync()
        {
            var attempts = new List<CostBatchAttempt>();
            await Record.ExceptionAsync(() => new CostingWorker(kernel, run.Reads, TestContexts.Default.Tenant).CostPendingAsync([Company], attempts, Ct));
            return attempts;
        }

        var failed = await Assert.ThrowsAsync<ScenarioFailedException>(() => PassesAsync(run, Transfers(BackAndForth), BrokenAsync));
        Assert.Contains("FILTER/STORE at 2 of 6", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Property_passes_give_the_costs_of_a_worker_that_missed_nothing()
    {
        // [PROPERTY] COST117. Receipts, issues and transfers of a FIFO and an average item between three locations; the worker gets
        // some events and loses others; passes run in between, some with a location that fails. After the last loss, passes alone
        // leave nothing pending. The costs are those of a new worker for every event.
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
                var passes = await PassesAsync(run, Transfers(steps), run.PassAsync);
                Assert.Equal(reference.Costs(), run.Costs());
                Assert.All(run.Kernel.Journal, e => Assert.Equal(0m, e.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
                var log = run.Kernel.Log.Count;
                Assert.Empty(await run.PassAsync());
                Assert.Equal(log, run.Kernel.Log.Count);
                histories++;
                needed += passes > 0 ? 1 : 0;
            },
            iter: 100,
            threads: 1);

        output.WriteLine($"{needed} of {histories} histories had something left for the last passes.");
        Assert.True(needed >= histories * 4 / 10, $"Only {needed} of {histories} histories had something left for the last passes.");
    }

    private static async Task<CostingRun> BackAndForthAsync()
    {
        var run = await CompanyAsync(before: [.. Locations.SelectMany(Stock)]);
        run.Missed([.. BackAndForth.Select(step => Document(step, Nov(4)))]);
        return run;
    }

    private static int Transfers(IEnumerable<Step> steps) => steps.Count(s => s.Op == Op.Transfer);

    /// <summary>
    /// Passes until one commits nothing; then nothing is pending. A movement waits for at most every transfer before it, one after another, and each
    /// pass costs what waits for nothing. So the passes that commit something are at most one more than there are transfers.
    /// </summary>
    private static async Task<int> PassesAsync(CostingRun run, int transfers, Func<Task<List<CostBatchAttempt>>> pass)
    {
        var passes = 0;
        while ((await pass()).Any(a => a.Outcome == CostBatchOutcome.Committed))
        {
            Assert.InRange(++passes, 1, transfers + 1);
        }

        run.SkipBacklog();
        run.AssertNothingPending();
        return passes;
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
