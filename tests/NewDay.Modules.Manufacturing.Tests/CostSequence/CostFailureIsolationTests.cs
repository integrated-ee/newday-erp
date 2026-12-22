using System.Data.Common;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.FixedOverheadPassKit;
using static NewDay.Modules.Manufacturing.Tests.LateNotice.LateNoticeKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.NotCosted.NotCostedKit;

namespace NewDay.Modules.Manufacturing.Tests.CostSequence;

/// <summary>
/// One order that throws does not leave the others uncosted (docs/specs/manufacturing.md, A1 "One order does not hold the
/// others", MF346; #879): neither in the period-end pass nor on an event that reaches several orders. The failing order has a
/// notice in its inbox of a line it never posted, the one thing the costing worker throws on. And what failed is tried again:
/// by the next pass (MF349), or when its event is delivered again (MF350).
/// </summary>
public sealed class CostFailureIsolationTests
{
    private static readonly DateTimeOffset Dec5 = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// T orders with 3.5 CNC hours and one output each in November, OH-CNC fixed and 70.00 of fixed overhead, all of it costed;
    /// then the worker stops and the <paramref name="bad"/> orders each get a notice that names no line of theirs. No command
    /// sends such a notice, so it is seeded, with the row in which the kernel lists the orders that have a notice waiting.
    /// </summary>
    private static ManufacturingHarness Company(int orders, params string[] bad)
    {
        var h = NewHarness(FixedOhCnc(), Expense(Nov(15), 70.00m));
        for (var i = 0; i < orders; i++)
        {
            var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
            Post(h, Release(order, Nov(2)), Time(order, Nov(4), Op(10, 3.5m)), Output(order, Nov(5), 1m, lot: "T-1"));
        }

        h.StopProduction();
        foreach (var target in bad.Select(InventoryM2Streams.ProductionTarget))
        {
            h.Kernel.SeedRecord(InventoryM2Streams.CostNotice(M(), target, 1), new CostNoticeState(target, 1, $"stock:{R}:{Plant}", Nov(5), [new CostNoticeLine(99, 1, new CostElements(Material: 1m))]));
            h.Kernel.SeedRecord(InventoryM2Streams.CostInbox(M(), target), new CostInboxState(target, 1, 0, Nov(5)));
        }

        foreach (var row in bad.GroupBy(ProductionCloseRows.Bucket))
        {
            h.Kernel.SeedRecord(StreamId.For(ProductionCloseRows.NotifiedCategory, $"{M().Value:D}:{row.Key}"), new ProductionOrdersRow([.. row.Order(StringComparer.Ordinal)]));
        }

        return h;

        static CompanyId M() => ManufacturingTestData.Company;
    }

    /// <summary>The order's overhead of November is on it and its variances are settled: nothing of it holds November open.</summary>
    private static void AssertCostedAndSettled(ManufacturingHarness h, string order)
    {
        var facts = FactsOf(h, order);
        Assert.Equal((facts.Order.Movements, null), (CostOf(h.Kernel, order)!.Position, facts.PendingDate));
        Assert.Contains(CostOf(h.Kernel, order)!.Lines, l => l.Stock is null && l.Date == Nov(30));
        Assert.DoesNotContain(Blockers(h.Kernel, Nov1), b => b.Contains(order, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_period_end_pass_costs_and_settles_the_orders_after_one_that_fails()
    {
        // [SCENARIO] MF346: MO-1 is the first in every list of the pass. MO-2 and MO-3 get their share of November's overhead
        // and their variances are settled; the pass then reports MO-1's failure, and the host still has what was sent.
        var h = Company(orders: 3, bad: Mo1);
        var attempts = new List<ProductionCostBatchAttempt>();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => h.Production.SettleEndedPeriodsAsync(Dec5, [], attempts, TestContext.Current.CancellationToken));

        Assert.Contains(Mo1, failure.Message, StringComparison.Ordinal);
        Assert.Contains("v99/1", failure.Message, StringComparison.Ordinal);
        AssertCostedAndSettled(h, "MO-2");
        AssertCostedAndSettled(h, "MO-3");
        Assert.All(attempts, a => Assert.Equal(CostBatchOutcome.Committed, a.Outcome));
        Assert.Equal([OhCnc, "MO-2", "MO-3", "MO-2", "MO-3"], attempts.Select(a => a.OrderNo));
        Assert.Contains(Cost(Mo1, Nov(5)), Blockers(h.Kernel, Nov1));

        // The next pass tries MO-1 again, as it still has its share of the overhead to take, and nothing else; it says so again.
        var entries = h.Kernel.Journal.Count;
        attempts.Clear();
        failure = await Assert.ThrowsAsync<InvalidOperationException>(() => h.Production.SettleEndedPeriodsAsync(Dec5, [], attempts, TestContext.Current.CancellationToken));
        Assert.StartsWith($"Production costing of {Mo1} failed", failure.Message, StringComparison.Ordinal);
        Assert.Empty(attempts);
        Assert.Equal(entries, h.Kernel.Journal.Count);
    }

    [Theory]
    [InlineData("conflict")]
    [InlineData("timeout")]
    public async Task The_next_pass_costs_and_settles_the_order_that_an_earlier_one_left(string kind)
    {
        // [SCENARIO] MF349 (A1 as amended): the pass settles November's overhead, then MO-1's own batch meets a conflict, or a
        // command of it times out. The database's client calls a timeout transient, as it calls a lost connection, but the
        // database still answers: MO-2 has its turn. November has its settlement now, so no pass settles it again; the next one
        // finds MO-1 by the notice it still has.
        var h = Company(orders: 2);
        Exception cause = kind == "conflict" ? new KernelConflictException("The plan kept conflicting.") : new DatabaseError();
        var worker = Worker(h, new FailsOnce(h.Kernel, c => c is AdjustProductionCost { OrderNo: Mo1 }, cause));
        var attempts = new List<ProductionCostBatchAttempt>();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => worker.SettleEndedPeriodsAsync(Dec5, [ManufacturingTestData.Company], attempts, TestContext.Current.CancellationToken));

        Assert.StartsWith($"Production costing of {Mo1} failed", failure.Message, StringComparison.Ordinal);
        Assert.Same(cause, failure.InnerException);
        Assert.Equal([OhCnc, "MO-2", "MO-2"], attempts.Select(a => a.OrderNo));
        Assert.Contains(Cost(Mo1, Nov(30)), Blockers(h.Kernel, Nov1));

        // MO-1's share of the overhead, then its variances of November; then nothing is left.
        foreach (var sent in new string[][] { [Mo1, Mo1], [] })
        {
            attempts.Clear();
            await worker.SettleEndedPeriodsAsync(Dec5, [ManufacturingTestData.Company], attempts, TestContext.Current.CancellationToken);
            Assert.Equal(sent, attempts.Select(a => a.OrderNo));
            Assert.All(attempts, a => Assert.Equal(CostBatchOutcome.Committed, a.Outcome));
        }

        AssertCostedAndSettled(h, Mo1);
        Assert.Empty(Blockers(h.Kernel, Nov1));
    }

    [Fact]
    public async Task An_event_that_reaches_several_orders_costs_the_others_when_some_fail()
    {
        // [SCENARIO] MF346: a person settles November's overhead. Its event reaches MO-1, MO-2 and MO-3; the first and the last
        // fail. MO-2 is costed, and both failures are thrown, each naming its order: the host logs them and skips the event, so
        // nobody else would tell that MO-2 had been left out. The host still has what was sent for MO-2.
        var h = Company(orders: 3, Mo1, "MO-3");
        h.Run(FixedOverheadPassKit.Settle(Nov1, 70.00m));
        var settled = h.Kernel.Log.Single(e => e.Event is FixedOverheadSettled);
        Assert.Equal(1L, FactsOf(h, "MO-2").Notices.Count);
        var attempts = new List<ProductionCostBatchAttempt>();

        var failures = await Assert.ThrowsAsync<AggregateException>(() => h.Production.HandleAsync(settled, attempts, TestContext.Current.CancellationToken));

        Assert.Equal(("MO-2", CostBatchOutcome.Committed), (Assert.Single(attempts).OrderNo, attempts[0].Outcome));
        Assert.Collection(
            failures.InnerExceptions,
            e => Assert.Contains($"{Mo1} failed", e.Message, StringComparison.Ordinal),
            e => Assert.Contains("MO-3 failed", e.Message, StringComparison.Ordinal));
        Assert.Null(FactsOf(h, "MO-2").PendingDate);
        Assert.Contains(CostOf(h.Kernel, "MO-2")!.Lines, l => l.Stock is null && l.Date == Nov(30));
        Assert.NotNull(FactsOf(h, Mo1).PendingDate);
        Assert.NotNull(FactsOf(h, "MO-3").PendingDate);
    }

    [Fact]
    public async Task A_database_that_is_away_ends_the_pass_at_once()
    {
        // [SCENARIO] A1: that is no order's own failure, and every other order would meet it too. The exception is the
        // database's own, so the host knows it for what it is and tries again. After the read that failed the worker only asks
        // once whether the database answers.
        var h = Company(orders: 3);
        var reads = new AwayReads(h.Kernel, answers: 2);
        var worker = new ProductionCostingWorker(h.Kernel, reads, TestContexts.Default.Tenant) { Explain = h.Kernel.Explainer() };

        await Assert.ThrowsAsync<DatabaseError>(() => worker.SettleEndedPeriodsAsync(Dec5, [ManufacturingTestData.Company], [], TestContext.Current.CancellationToken));

        Assert.Equal(2, reads.CallsWhileAway);
    }

    [Fact]
    public async Task An_overhead_posting_whose_settlement_met_a_conflict_is_settled_when_its_event_comes_again()
    {
        // [SCENARIO] MF350 (decision 83): 3.5 CNC hours of 100 at 20.00 absorbed 70.00, and November is settled on 1,000.00, which
        // leaves 35.00 of it on MO-1. Then 500.00 more is posted, dated 20 Nov, and the settlement again meets a conflict. The
        // host delivers the event again: November is settled on 1,500.00, which leaves 52.50. The posting's other events settle
        // nothing more, as before.
        var h = NewHarness(FixedOhCnc(), Expense(Nov(15), 1000.00m));
        Post(h, CreateOrder(T, 10m, Nov(2)), Release(Mo1, Nov(2)), Time(Mo1, Nov(4), Op(10, 3.5m)), FixedOverheadPassKit.Settle(Nov1, 1000.00m));
        h.StopProduction();
        var wip = WipOf(h.Kernel, Mo1);
        var late = Expense(Nov(20), 500.00m);
        h.Run(late);
        var events = h.Kernel.Log.Where(e => e.CommandId == late.CommandId).ToArray();
        var worker = Worker(h, new FailsOnce(h.Kernel, c => c is SettleFixedOverhead, new KernelConflictException("The plan kept conflicting.")));

        await Assert.ThrowsAsync<KernelConflictException>(() => worker.HandleAsync(events[0], TestContext.Current.CancellationToken));
        Assert.Equal(wip, WipOf(h.Kernel, Mo1));

        var again = Assert.Single(await worker.HandleAsync(events[0], TestContext.Current.CancellationToken));
        Assert.Equal((CostBatchOutcome.Committed, FixedId(Nov1, 3.5m, 1500.00m, 1)), (again.Outcome, again.CommandId));
        Assert.Equal(wip + 17.50m, WipOf(h.Kernel, Mo1));
        foreach (var other in events)
        {
            Assert.Empty(await worker.HandleAsync(other, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public void An_event_is_delivered_again_when_any_of_its_failures_may_pass()
    {
        // The host skips an event that failed on a bug and delivers one again that met a conflict. With both, the conflict's
        // order would be left uncosted if the first failure alone decided; the orders already costed have nothing to do then.
        static InvalidOperationException Failed(string order, Exception cause) => new($"Production costing of {order} failed: {cause.Message}", cause);
        var bug = Failed(Mo1, new InvalidOperationException("Notice 1 names no stock line of the order."));
        var conflict = Failed("MO-3", new KernelConflictException("The plan kept conflicting."));

        Assert.True(ProductionCostingService.IsTransient(new AggregateException(bug, conflict)));
        Assert.False(ProductionCostingService.IsTransient(new AggregateException(bug, bug)));
        Assert.Equal((false, true), (ProductionCostingService.IsTransient(bug), ProductionCostingService.IsTransient(conflict)));
    }

    /// <summary>A worker of its own over the company, sending its commands through <paramref name="kernel"/>.</summary>
    private static ProductionCostingWorker Worker(ManufacturingHarness h, IKernel kernel) =>
        new(kernel, h.Kernel, TestContexts.Default.Tenant) { Explain = h.Kernel.Explainer() };

    /// <summary>What the database's client throws when it cannot reach the database, and when a command or a lock times out.</summary>
    private sealed class DatabaseError : DbException
    {
        public override bool IsTransient => true;
    }

    /// <summary>The kernel, but the first command that <paramref name="fails"/> picks throws <paramref name="cause"/>.</summary>
    private sealed class FailsOnce(IKernel inner, Func<Command, bool> fails, Exception cause) : IKernel
    {
        private bool _failed;

        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            inner.SimulateAsync(context, plan, cancellationToken);

        public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
        {
            if (_failed || !plan.Commands.Any(fails))
            {
                return inner.ExecuteAsync(context, plan, cancellationToken);
            }

            _failed = true;
            return Task.FromException<ExecutionResult>(cause);
        }
    }

    /// <summary>Committed reads that answer <paramref name="answers"/> times; then the database is away.</summary>
    private sealed class AwayReads(ICommittedReads inner, int answers) : ICommittedReads
    {
        private int _calls;

        public int CallsWhileAway => Math.Max(0, _calls - answers);

        public Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default) =>
            ++_calls > answers ? throw new DatabaseError() : inner.ReadCommittedAsync(context, read, cancellationToken);
    }
}
