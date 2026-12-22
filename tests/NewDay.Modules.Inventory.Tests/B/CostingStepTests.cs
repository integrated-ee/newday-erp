using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.B.PendingRetryKit;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 22 Dec 2026 "Every worker's lease" (#906), WL10: the costing worker asks before
/// every command whether its server still has the lease (<see cref="CostingWorker.BeforeStep"/>), also between the batches of one
/// event, between the settlements of one cycle pass, and between the items of a pass over what is pending (#924). Written with the
/// code.
/// </summary>
public sealed class CostingStepTests
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static readonly DateOnly December = new(2026, 12, 1);

    /// <summary>Movements on three dates, none of them costed, and the event of the first: a batch holds one date, so the event makes three.</summary>
    private static (InMemoryKernel Kernel, RecordedEvent First) Backlog(params IModule[] extra)
    {
        var run = CostingRun.Start(extra: extra);
        foreach (var document in new Command[] { Receipt(Nov(2), Shop, RLine(F, 10m, 2.00m)), Receipt(Nov(2), Shop, RLine(F, 10m, 3.00m)), IssueF(Nov(3), 15m), IssueF(Nov(3), 1m), IssueF(Nov(5), 2m) })
        {
            run.Commit(document);
        }

        return (run.Kernel, run.Kernel.Log.First(e => e.Event is StockMovementPosted));
    }

    private static CostingWorker WorkerOf(WorkerSteps steps) => new(steps, steps, Tenant) { BeforeStep = steps.AskAsync };

    /// <summary>Delivers as the subscriber does: the event again and every later one, also those that come meanwhile.</summary>
    private static async Task DeliverFromAsync(CostingWorker worker, InMemoryKernel kernel, RecordedEvent first)
    {
        for (var i = kernel.Log.Count(e => e.Position < first.Position); i < kernel.Log.Count; i++)
        {
            await worker.HandleAsync(kernel.Log[i], Ct);
        }
    }

    [Fact]
    public async Task WL10_it_asks_before_every_batch_after_the_read_for_it()
    {
        // [SCENARIO] WL10: one event, three batches. The last one leaves nothing, so nothing is read after it.
        var (kernel, first) = Backlog();
        using var steps = new WorkerSteps(kernel);

        await WorkerOf(steps).HandleAsync(first, steps.Held);

        Assert.Equal(["read", "ask", "cost.adjust", "read", "ask", "cost.adjust", "read", "ask", "cost.adjust"], steps.Log);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    public async Task WL10_a_lease_lost_between_two_batches_of_one_event_leaves_the_rest_to_whoever_has_it_next(int loseAt, bool sameServer)
    {
        // [SCENARIO] WL10: the question's exception leaves the worker as it is: it is not the item's failure, which would count as an
        // attempt. The event comes again, and the batches go on where they stopped, by the same worker or by another server's.
        var (kernel, first) = Backlog();
        using var steps = new WorkerSteps(kernel, loseAt);
        var worker = WorkerOf(steps);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.HandleAsync(first, steps.Held));
        Assert.Equal(new[] { (1L, 2L), (3L, 4L), (5L, 5L) }.Take(loseAt - 1), Batches(kernel, F, Shop));

        await DeliverFromAsync(sameServer ? worker : new CostingWorker(kernel, kernel, Tenant), kernel, first);
        Assert.Equal(new[] { (1L, 2L), (3L, 4L), (5L, 5L) }, Batches(kernel, F, Shop));
    }

    [Theory]
    [InlineData(0, new[] { "pass", "read", "ask", "cost.settle-cycle", "ask", "cost.settle-cycle" })]
    [InlineData(2, new[] { "pass", "read", "ask", "cost.settle-cycle", "ask" })]
    [InlineData(1, new[] { "pass", "read", "ask" })]
    public async Task WL10_the_cycle_pass_asks_before_each_of_its_settlements(int loseAt, string[] expected)
    {
        // [SCENARIO] WL10: a pass with two cycles to settle. Nobody has such cycles, so each settlement is refused, and the pass goes on.
        var (kernel, first) = Backlog(new TwoCycles());
        using var steps = new WorkerSteps(kernel, loseAt);
        var worker = WorkerOf(steps);
        await new CostingWorker(kernel, kernel, Tenant).HandleAsync(first, Ct);
        await worker.HandleAsync(kernel.Log.Last(e => e.Event is CostApplied), Ct); // so it knows the company
        steps.Note("pass");

        if (loseAt == 0)
        {
            await worker.SettleCyclesAsync(December, steps.Held);
        }
        else
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.SettleCyclesAsync(December, steps.Held));
        }

        Assert.Equal(expected, steps.Log.SkipWhile(s => s != "pass"));
    }

    [Theory]
    [InlineData(0, new[] { "read", "ask", "cost.adjust", "read", "ask", "cost.adjust" })]
    [InlineData(2, new[] { "read", "ask", "cost.adjust", "read", "ask" })]
    [InlineData(1, new[] { "read", "ask" })]
    public async Task WL10_the_pass_over_the_pending_items_asks_before_each_batch(int loseAt, string[] expected)
    {
        // [SCENARIO] WL10: two locations whose events were missed. The pass goes on after an item that fails, but not without its
        // lease: that is no item's failure. The next pass costs what this one left.
        var run = await CompanyAsync(before: [.. Stock(Main), .. Stock(Shop)]);
        run.Missed(Take(Main, Nov(4)), Take(Shop, Nov(4)));
        using var steps = new WorkerSteps(run.Kernel, loseAt);

        var thrown = await Record.ExceptionAsync(() => WorkerOf(steps).CostPendingAsync([Company], [], steps.Held));

        Assert.True(loseAt == 0 ? thrown is null : thrown is OperationCanceledException, thrown?.ToString());
        Assert.Equal(expected, steps.Log);
        await run.PassAsync();
        Assert.Equal([(Main, Nov(4), 2.50m), (Shop, Nov(4), 2.50m)], run.Adjustments());
    }

    private sealed class TwoCycles : IModule, IChainedProvider<CyclePlanRequest, IReadOnlyList<CyclePlan>>
    {
        public string Name => "test-two-cycles";

        public void Register(IModuleBuilder builder) => builder.Provide(InventorySlots.CyclePlans, this);

        public IReadOnlyList<CyclePlan> Provide(CyclePlanRequest request, IReadOnlyList<CyclePlan> previous, IReadContext reads) =>
            [.. previous, new CyclePlan("ONE", Nov(1), null, "one", null), new CyclePlan("TWO", Nov(1), null, "two", null)];
    }
}
