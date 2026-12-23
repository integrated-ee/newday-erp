using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 22 Dec 2026 "Every worker's lease" (#906), WL10: the production costing worker
/// asks before every command whether its server still has the lease (<see cref="ProductionCostingWorker.BeforeStep"/>), also between
/// the batches of one event and between the settlements of one period-end pass. Written with the code.
/// </summary>
public sealed class ProductionCostingStepTests
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static ProductionCostingWorker WorkerOf(WorkerSteps steps, InMemoryKernel kernel) =>
        new(steps, steps, Tenant) { Explain = kernel.Explainer(), BeforeStep = steps.AskAsync };

    /// <summary>G-MO1 while production costing is stopped: postings on three dates, and the event that releases the order.</summary>
    private static (InMemoryKernel Kernel, string Order, RecordedEvent Released) Backlog()
    {
        var h = NewHarness();
        h.StopProduction();
        var order = GMo1(h).Order;
        return (h.Kernel, order, h.Kernel.Log.First(e => e.Event is ProductionOrderReleased released && released.OrderNo == order));
    }

    /// <summary>What was costed, in order: the rows and the notices of every batch.</summary>
    private static (long From, long To, long? FromNotice, long? ToNotice, DateOnly Date)[] Batches(InMemoryKernel kernel, string order) =>
        [.. kernel.Log.Select(e => e.Event).OfType<ProductionCostApplied>().Where(a => a.OrderNo == order).Select(a => (a.FromVersion, a.ToVersion, a.FromNotice, a.ToNotice, a.BatchDate))];

    [Fact]
    public async Task WL10_it_asks_before_every_batch_after_the_read_for_it()
    {
        // [SCENARIO] WL10: one event, several batches: a batch holds the postings of one date.
        var (kernel, order, released) = Backlog();
        using var steps = new WorkerSteps(kernel);

        var attempts = await WorkerOf(steps, kernel).HandleAsync(released, steps.Held);

        Assert.True(attempts.Count >= 3, $"Test setup: {attempts.Count} batches.");
        Assert.Equal(attempts.Count, Batches(kernel, order).Length);
        Assert.Equal([.. Enumerable.Repeat(new[] { "read", "ask", "production.adjust-cost" }, attempts.Count).SelectMany(s => s), "read"], steps.Log);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    public async Task WL10_a_lease_lost_between_two_batches_of_one_event_leaves_the_rest_to_whoever_has_it_next(int loseAt, bool sameServer)
    {
        // [SCENARIO] WL10: the question's exception leaves the worker as it is: it is not the order's failure, which would count as an
        // attempt. The event that comes again is costed from where the batches stopped, by this worker or by another server's.
        var (whole, order, all) = Backlog();
        await new ProductionCostingWorker(whole, whole, Tenant) { Explain = whole.Explainer() }.HandleAsync(all, Ct);
        var expected = Batches(whole, order);
        var (kernel, _, released) = Backlog();
        using var steps = new WorkerSteps(kernel, loseAt);
        var worker = WorkerOf(steps, kernel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.HandleAsync(released, steps.Held));
        Assert.Equal(expected.Take(loseAt - 1), Batches(kernel, order));

        await (sameServer ? worker : new ProductionCostingWorker(kernel, kernel, Tenant) { Explain = kernel.Explainer() }).HandleAsync(released, Ct);
        Assert.Equal(expected, Batches(kernel, order));
    }

    [Fact]
    public async Task WL10_the_period_end_pass_asks_before_each_of_its_settlements()
    {
        // [SCENARIO] WL10: two orders with a variance in November, seen on 1 December.
        var (kernel, orders) = TwoOrders();
        using var steps = new WorkerSteps(kernel);
        var worker = await SeenAsync(steps, kernel);
        steps.Note("pass");

        var attempts = await worker.SettleEndedPeriodsAsync(Dec1, steps.Held);

        Assert.Equal(orders, attempts.Select(a => a.OrderNo));
        Assert.Equal(["pass", "read", "ask", "production.settle-variances", "read", "ask", "production.settle-variances", "read"], steps.Log.SkipWhile(s => s != "pass"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task WL10_a_lease_lost_within_the_period_end_pass_leaves_the_other_orders_to_the_next_pass(int loseAt)
    {
        // [SCENARIO] WL10: the pass keeps the failure of an order and goes on with the next one (#879). A lost lease is none: it ends
        // the pass at once.
        var (kernel, orders) = TwoOrders();
        using var steps = new WorkerSteps(kernel, loseAt);
        var worker = await SeenAsync(steps, kernel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.SettleEndedPeriodsAsync(Dec1, steps.Held));
        Assert.Equal(orders.Take(loseAt - 1), Settled(kernel));
        Assert.Equal(loseAt, steps.Log.Count(s => s == WorkerSteps.Ask));

        await worker.SettleEndedPeriodsAsync(Dec1, Ct);
        Assert.Equal(orders, Settled(kernel));
    }

    /// <summary>Two orders of the standard item T in November, costed, each with a variance that nobody has settled.</summary>
    private static (InMemoryKernel Kernel, string[] Orders) TwoOrders()
    {
        var h = NewHarness(StockIn(Nov(1), Plant, RLine(B, 400m, 4.00m)));
        var orders = new[] { "T-1", "T-2" }.Select(lot =>
        {
            var order = OrderNo(h.Run(CreateOrder(T, 1m, Nov(2))));
            h.Run(Release(order, Nov(2)));
            h.Run(Consume(order, Nov(3), Comp(1, 5m)));
            h.Run(Output(order, Nov(3), 1m, lot: lot));
            return order;
        }).ToArray();
        return (h.Kernel, orders);
    }

    /// <summary>A worker that has seen an event of the company, so that its pass knows it. There is nothing to cost.</summary>
    private static async Task<ProductionCostingWorker> SeenAsync(WorkerSteps steps, InMemoryKernel kernel)
    {
        var worker = WorkerOf(steps, kernel);
        Assert.Empty(await worker.HandleAsync(kernel.Log.First(e => e.Event is ProductionOrderReleased), steps.Held));
        return worker;
    }

    private static string[] Settled(InMemoryKernel kernel) => [.. kernel.Log.Select(e => e.Event).OfType<ProductionVariancesSettled>().Select(s => s.OrderNo)];
}
