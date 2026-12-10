using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.FixedOverheadPassKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md, "Amendment: the first fixed overhead settlement in the period-end pass" (#601, decisions 95
/// and 96): the production costing worker's period-end pass (<see cref="ProductionCostingWorker.SettleEndedPeriodsAsync"/>,
/// here through <see cref="ManufacturingHarness.SettleEndedPeriods"/>) also sends <c>production.settle-fixed-overhead</c>
/// for every (rule, month) that <c>production.overhead-unsettled</c> would list, before the company's variance
/// settlements, with the id <c>SettlementCommandId(tenant, company, rule, month, hours, actual, count)</c>. MF305–MF310,
/// MF313, MF314 and the worker half of MF311 as scenarios, MF312 as a property. MF315 and the host half of MF311 are in
/// <c>FixedOverheadPassPostgresTests</c>. The numbers are MF243's, MF244's and MF248's.
/// </summary>
public sealed class FixedOverheadPassTests
{
    private const string OverheadUnsettled = "production.overhead-unsettled";

    private static readonly string[] VarianceAccounts = [MaterialUsage, MaterialCost, LabourRate, LabourEfficiency, MachineRate, MachineEfficiency, OverheadVariance, SubcontractingVariance, CostDifference];

    private static TenantId Tenant => TestContexts.Default.Tenant;

    // --- readers ------------------------------------------------------------------------------------------------------------

    private static PostedEntry[] EntriesOf(ManufacturingHarness h, Guid commandId) =>
        [.. h.Kernel.Journal.Where(e => e.CommandId == commandId).OrderBy(e => e.Sequence)];

    private static (string Account, decimal Amount, string? Stock, string? Party)[] NetOfCommand(ManufacturingHarness h, Guid commandId) =>
        Sorted(EntriesOf(h, commandId)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null))
            .GroupBy(l => (l.Account, Stock: l.Stock is { } s ? s.Item + "/" + s.Location : null, Party: l.Party?.ToString()))
            .Select(g => (g.Key.Account, g.Sum(l => l.Amount.Amount), g.Key.Stock, g.Key.Party))
            .Where(x => x.Item2 != 0m));

    private static decimal WipOfCommand(ManufacturingHarness h, Guid commandId, string order) =>
        EntriesOf(h, commandId).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == Wip && l.CostObject == ProductionRef(order)).Sum(l => l.Amount.Amount);

    private static FixedOverheadSettled[] FixedSettlements(ManufacturingHarness h, DateOnly period) =>
        [.. h.Kernel.Log.Select(e => e.Event).OfType<FixedOverheadSettled>().Where(s => s.RuleCode == OhCnc && s.Period == period)];

    private static AuditRecord[] FixedAudits(ManufacturingHarness h) =>
        [.. h.Kernel.Audit.Where(a => a.CommandName == "production.settle-fixed-overhead")];

    private static FixedOverheadSettlementState? SettlementState(ManufacturingHarness h, DateOnly period) =>
        h.Kernel.State<FixedOverheadSettlementState>(ProductionStreamsM2.FixedOverhead(Company, OhCnc, period));

    private static ProductionVariancePendingRow? PendingOf(ManufacturingHarness h, string order) =>
        h.Kernel.State<ProductionVariancePendingRow>(ProductionStreams.VariancePending(Company, order));

    /// <summary>The <c>production.overhead-unsettled</c> blockers a close of <paramref name="period"/> would report (simulated).</summary>
    private static TypedError[] OverheadBlockers(ManufacturingHarness h, DateOnly period) =>
        [.. h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), period))).Errors.Where(e => e.Code == OverheadUnsettled)];

    private static void AssertBlocked(ManufacturingHarness h, DateOnly period)
    {
        var blocker = Assert.Single(OverheadBlockers(h, period));
        Assert.Equal((OhCnc, PeriodText(period)), (Arg(blocker, "rule"), Arg(blocker, "period")));
    }

    private static string PeriodText(DateOnly period) => $"{period.Year:D4}-{period.Month:D2}";

    /// <summary>The variance id the pass and the close path derive for <paramref name="period"/> from the order's current cost state.</summary>
    private static Guid VarianceId(ManufacturingHarness h, string order, DateOnly period)
    {
        var cost = CostOf(h.Kernel, order);
        Assert.True(cost is not null, $"{order} has no production cost stream.");
        return ProductionCostingWorker.VarianceCommandId(Tenant, Company, order, period, ProductionVariances.Fingerprint(cost, period));
    }

    /// <summary>
    /// A committed fixed overhead attempt of the pass: the derived id, sent by <c>manufacturing.costing</c> as
    /// <c>production.settle-fixed-overhead</c> (OH-CNC, period, F_actual); returns its one settled event.
    /// </summary>
    private static FixedOverheadSettled AssertFixedSettlement(ManufacturingHarness h, ProductionCostBatchAttempt attempt, Guid expectedId, DateOnly period, decimal actual)
    {
        Assert.Equal((Company, expectedId, CostBatchOutcome.Committed), (attempt.Company, attempt.CommandId, attempt.Outcome));
        Assert.Null(attempt.Error);
        var audit = Assert.Single(h.Kernel.Audit, a => a.CommandId == expectedId);
        Assert.Equal("production.settle-fixed-overhead", audit.CommandName);
        Assert.Equal(ProductionCostingWorker.Actor, audit.Actor);
        var command = Assert.IsType<SettleFixedOverhead>(audit.Command);
        Assert.Equal((OhCnc, period, actual), (command.RuleCode, command.Period, command.ActualFixedOverhead));
        return Assert.Single(h.Kernel.Log.Where(e => e.CommandId == expectedId).Select(e => e.Event).OfType<FixedOverheadSettled>());
    }

    /// <summary>One CA entry of the command, dated 31 Dec: WIP of each order against 4430, nothing else.</summary>
    private static void AssertDecemberEntry(ManufacturingHarness h, Guid commandId, string mo90, decimal wip90, string mo91, decimal wip91, decimal absorption)
    {
        Assert.Equal((wip90, wip91), (WipOfCommand(h, commandId, mo90), WipOfCommand(h, commandId, mo91)));
        Assert.Equal(Sorted([L(Wip, wip90 + wip91), L(OverheadAbsorption, absorption)]), NetOfCommand(h, commandId));
        var entries = EntriesOf(h, commandId);
        Assert.NotEmpty(entries);
        Assert.All(entries, e => Assert.Equal(Dec(31), e.Entry.PostingDate));
        Assert.All(entries, e => Assert.StartsWith("CA-", e.Entry.DocumentNo, StringComparison.Ordinal));
    }

    // --- givens -------------------------------------------------------------------------------------------------------------

    /// <summary>MF305's givens: MF243's December with OH-CNC `fixed`, the workers caught up, no settlement of OH-CNC.</summary>
    private static (ManufacturingHarness H, string Mo90, string Mo91) Mf305Givens(decimal actual = 2000.00m)
    {
        var h = NewHarness([FixedOhCnc(), .. KWithCnc()]);
        var (mo90, mo91) = December(h, actual);
        Assert.Empty(FixedAudits(h));
        return (h, mo90, mo91);
    }

    /// <summary>MF305 after its second pass: December settled by the pass as MF243.</summary>
    private static (ManufacturingHarness H, string Mo90, string Mo91) Mf305AfterPass()
    {
        var (h, mo90, mo91) = Mf305Givens();
        var attempts = h.SettleEndedPeriods(Jan(1));
        Assert.NotEmpty(attempts);
        AssertFixedSettlement(h, attempts[0], FixedId(Dec1, 125m, 2000m, 0), Dec1, 2000.00m);
        return (h, mo90, mo91);
    }

    // --- decision 96: the id ------------------------------------------------------------------------------------------------

    [Fact]
    public void Decision96_the_settlement_id_normalises_hours_and_actual_and_changes_with_every_input_and_the_count()
    {
        // [SCENARIO] MF305, MF313, MF314 (decision 96: the id's inputs)
        var other = new CompanyId(Guid.NewGuid());
        var id = ProductionCostingWorker.SettlementCommandId(Tenant, Company, OhCnc, Dec1, 125m, 2000m, 0);

        // 125 and 125.0, 2000 and 2000.00 give the same id (G29: no trailing zeros), wherever it is computed.
        Assert.Equal(id, ProductionCostingWorker.SettlementCommandId(Tenant, Company, OhCnc, Dec1, 125.0m, 2000.00m, 0));
        Assert.Equal(id, ProductionCostingWorker.SettlementCommandId(Tenant, Company, OhCnc, Dec1, 125.000m, 2000.0m, 0));
        Assert.NotEqual(Guid.Empty, id);

        // Every input changes it; MF314: (125, 2000, 2) is not MF305's (125, 2000, 0).
        Guid[] others =
        [
            ProductionCostingWorker.SettlementCommandId(Tenant, Company, OhCnc, Dec1, 125m, 2000m, 1),
            ProductionCostingWorker.SettlementCommandId(Tenant, Company, OhCnc, Dec1, 125m, 2000m, 2),
            ProductionCostingWorker.SettlementCommandId(Tenant, Company, OhCnc, Dec1, 130m, 2000m, 0),
            ProductionCostingWorker.SettlementCommandId(Tenant, Company, OhCnc, Dec1, 125m, 1800m, 0),
            ProductionCostingWorker.SettlementCommandId(Tenant, Company, OhCnc, Nov1, 125m, 2000m, 0),
            ProductionCostingWorker.SettlementCommandId(Tenant, Company, "OH-ASSY", Dec1, 125m, 2000m, 0),
            ProductionCostingWorker.SettlementCommandId(Tenant, other, OhCnc, Dec1, 125m, 2000m, 0),
            ProductionCostingWorker.SettlementCommandId(new TenantId(Guid.NewGuid()), Company, OhCnc, Dec1, 125m, 2000m, 0),
            // The fields cannot run into each other: 12 h and 52000 is not 125 h and 2000.
            ProductionCostingWorker.SettlementCommandId(Tenant, Company, OhCnc, Dec1, 12m, 52000m, 0),
        ];
        Assert.DoesNotContain(id, others);
        Assert.Equal(others.Length, others.Distinct().Count());
        // Derived, not random.
        Assert.Equal(others[0], ProductionCostingWorker.SettlementCommandId(Tenant, Company, OhCnc, Dec1, 125m, 2000m, 1));
    }

    // --- MF305 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF305_the_first_pass_after_the_month_end_sends_the_first_fixed_overhead_settlement_and_runs_the_orders_batches()
    {
        // [SCENARIO] MF305
        var (h, mo90, mo91) = Mf305Givens();
        AssertBlocked(h, Dec1);

        // 31 Dec: December has not ended.
        Assert.Empty(h.SettleEndedPeriods(Dec(31)));
        Assert.Empty(FixedAudits(h));
        Assert.Empty(FixedSettlements(h, Dec1));

        var expected = FixedId(Dec1, 125m, 2000m, 0);
        var attempts = h.SettleEndedPeriods(Jan(1));

        Assert.NotEmpty(attempts);
        var settled = AssertFixedSettlement(h, attempts[0], expected, Dec1, 2000.00m);
        Assert.Single(FixedAudits(h));
        Assert.Equal((125m, 100m, 2000.00m, 2000.00m, 500.00m), (settled.Hours, settled.NormalCapacityHours, settled.ActualFixedOverhead, settled.Absorbed, settled.Excess));
        Assert.Equal(new[] { (mo90, 240.00m), (mo91, 260.00m) }, settled.Reductions.Select(r => (r.OrderNo, r.Amount)).ToArray());
        AssertDecemberEntry(h, expected, mo90, -240.00m, mo91, -260.00m, 500.00m);

        // The returned attempts then hold MO-90's and MO-91's batches with the reductions, committed (the pass's own, not the
        // harness's later delivery of the settled event).
        var batches = attempts.Skip(1).ToArray();
        Assert.All(batches, b =>
        {
            Assert.Contains(b.OrderNo, new[] { mo90, mo91 });
            Assert.Equal(CostBatchOutcome.Committed, b.Outcome);
            Assert.Null(b.Error);
        });
        Assert.Contains(batches, b => b.OrderNo == mo90);
        Assert.Contains(batches, b => b.OrderNo == mo91);
        Assert.All(batches, b => Assert.Contains(h.Kernel.Log, e => e.CommandId == b.CommandId && e.Event is ProductionCostApplied a && a.OrderNo == b.OrderNo));

        // The reductions reached the orders: MO-90 output everything, so its WIP is 0 and its output carries 240.00 less.
        Assert.Equal(0m, WipOf(h.Kernel, mo90));
        Assert.Equal(-2000.00m, Balance(h.Kernel, OverheadAbsorption));
        Assert.Equal(1, SettlementState(h, Dec1)!.Count);

        Assert.Empty(OverheadBlockers(h, Dec1));
    }

    // --- MF306 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF306_under_normal_capacity_the_pass_settles_November_with_nothing_to_post_then_the_variances()
    {
        // [SCENARIO] MF306
        var h = NewHarness(FixedOhCnc());
        var docs = GMo1(h);
        h.Run(Expense(Nov(15), 2000.00m));
        AssertBlocked(h, Nov1);
        var variance = VarianceId(h, docs.Order, Nov1);
        var journal = h.Kernel.Journal.Count;

        var attempts = h.SettleEndedPeriods(Dec(1));

        Assert.True(attempts.Count >= 2, $"Expected the fixed overhead settlement, then the variance settlement; got {attempts.Count} attempts.");
        var expected = FixedId(Nov1, 3.5m, 2000m, 0);
        var settled = AssertFixedSettlement(h, attempts[0], expected, Nov1, 2000.00m);
        // A = min(20.00 × 3.5, 2,000.00 × 3.5 / 100) = 70.00 = what was absorbed: nothing posts.
        Assert.Equal((3.5m, 70.00m, 0m), (settled.Hours, settled.Absorbed, settled.Excess));
        Assert.Empty(EntriesOf(h, expected));

        // Then MO-1's November variances, as MF280 (MF87's entry).
        var last = attempts[^1];
        Assert.Equal((docs.Order, variance, CostBatchOutcome.Committed), (last.OrderNo, last.CommandId, last.Outcome));
        Assert.Equal(
            Sorted([L(MaterialUsage, 8.00m), L(MaterialCost, 2.00m), L(LabourRate, 11.00m), L(LabourEfficiency, 30.00m), L(MachineEfficiency, 25.00m), L(OverheadVariance, 10.63m), L(Wip, -86.63m)]),
            NetOfCommand(h, variance));
        Assert.All(EntriesOf(h, variance), e => Assert.Equal(Nov(30), e.Entry.PostingDate));
        Assert.All(attempts, a => Assert.Null(a.Error));
        // The only new entry is MF87's.
        Assert.Equal(journal + EntriesOf(h, variance).Length, h.Kernel.Journal.Count);

        var close = h.Run(new ClosePeriod(Id(), Nov1));
        Assert.Single(Emitted<PeriodClosed>(close));
    }

    // --- MF307 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF307_settled_on_a_low_F_actual_the_later_accrual_makes_the_worker_settle_again_and_the_end_state_is_MF305s()
    {
        // [SCENARIO] MF307
        var (h, mo90, mo91) = Mf305Givens(1800.00m);

        var attempts = h.SettleEndedPeriods(Jan(1));

        Assert.NotEmpty(attempts);
        var first = FixedId(Dec1, 125m, 1800m, 0);
        var settled = AssertFixedSettlement(h, attempts[0], first, Dec1, 1800.00m);
        Assert.Equal((1800.00m, 1800.00m, 700.00m), (settled.ActualFixedOverhead, settled.Absorbed, settled.Excess));
        AssertDecemberEntry(h, first, mo90, -336.00m, mo91, -364.00m, 700.00m);

        // 3 Jan: a 4300 accrual of 200.00 dated 31 Dec; the workers (decision 83) settle again at 2,000.00.
        h.Run(Expense(Dec(31), 200.00m));

        var again = FixedId(Dec1, 125m, 2000m, 1);
        var resettled = Assert.Single(h.Kernel.Log.Where(e => e.CommandId == again).Select(e => e.Event).OfType<FixedOverheadSettled>());
        Assert.Equal((2000.00m, 2000.00m, 500.00m), (resettled.ActualFixedOverhead, resettled.Absorbed, resettled.Excess));
        var audit = Assert.Single(h.Kernel.Audit, a => a.CommandId == again);
        Assert.Equal(ProductionCostingWorker.Actor, audit.Actor);
        AssertDecemberEntry(h, again, mo90, 96.00m, mo91, 104.00m, -200.00m);
        Assert.Equal(2, FixedSettlements(h, Dec1).Length);
        var state = SettlementState(h, Dec1)!;
        Assert.Equal((2000.00m, 2, 125m), (state.ActualFixedOverhead, state.Count, state.Hours));

        // The balances per account and per order, the outputs' costs and the recorded F_actual equal MF305's.
        var (reference, r90, r91) = Mf305AfterPass();
        Assert.Equal((r90, r91), (mo90, mo91));
        Assert.Equal(reference.Values(), h.Values());
        foreach (var order in new[] { mo90, mo91 })
        {
            Assert.Equal(WipOf(reference.Kernel, order), WipOf(h.Kernel, order));
            Assert.Equal(CostOf(reference.Kernel, order)!.Charged, CostOf(h.Kernel, order)!.Charged);
        }

        Assert.Equal(SettlementState(reference, Dec1)!.ActualFixedOverhead, state.ActualFixedOverhead);
        Assert.Equal(StockBalance(reference.Kernel, FinishedGoods, K, Plant), StockBalance(h.Kernel, FinishedGoods, K, Plant));
        // Two CA entries on 4430 for December instead of one.
        Assert.Equal(2, CaEntries(h.Kernel).Count(e => e.Entry.PostingDate == Dec(31) && e.Entry.Lines.Any(l => l.Ledger is null && l.Account == OverheadAbsorption)));
        Assert.Equal(1, CaEntries(reference.Kernel).Count(e => e.Entry.PostingDate == Dec(31) && e.Entry.Lines.Any(l => l.Ledger is null && l.Account == OverheadAbsorption)));
    }

    // --- MF308 --------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Runs <see cref="_before"/> once, as the first <c>production.settle-fixed-overhead</c> is executed through it, before
    /// handing the command on: the worker behind it has read its state and derived its id, and another worker then sends
    /// the same id first (MF308's concurrent send, made deterministic).
    /// </summary>
    private sealed class SendsSecond(IKernel inner) : IKernel
    {
        private Func<Task>? _before;

        public void Arm(Func<Task> before) => _before = before;

        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            inner.SimulateAsync(context, plan, cancellationToken);

        public async Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
        {
            if (plan.Commands.Any(c => c is SettleFixedOverhead) && Interlocked.Exchange(ref _before, null) is { } before)
            {
                await before();
            }

            return await inner.ExecuteAsync(context, plan, cancellationToken);
        }
    }

    private static async Task<List<ProductionCostBatchAttempt>> DeliverAllAsync(ManufacturingHarness h, ProductionCostingWorker worker)
    {
        var attempts = new List<ProductionCostBatchAttempt>();
        foreach (var recorded in h.Kernel.Log.ToArray())
        {
            attempts.AddRange(await worker.HandleAsync(recorded, Ct));
        }

        return attempts;
    }

    [Fact]
    public async Task MF308_repeated_passes_second_workers_and_a_persons_settlement_never_settle_twice()
    {
        // [SCENARIO] MF308
        // MF305 after its second pass: the first worker's pass again, then a second worker's that has handled the givens' events.
        var (h, _, _) = Mf305AfterPass();
        var journal = h.Kernel.Journal.Count;
        var values = h.Values();
        var passes = new List<ProductionCostBatchAttempt>();

        passes.AddRange(h.SettleEndedPeriods(Jan(1)));
        var second = new ProductionCostingWorker(h.Kernel, h.Kernel, Tenant) { Explain = h.Kernel.Explainer() };
        var delivered = await DeliverAllAsync(h, second);
        passes.AddRange(await second.SettleEndedPeriodsAsync(Jan(1), Ct));
        h.Quiesce();

        Assert.DoesNotContain(delivered, a => a.Outcome == CostBatchOutcome.Committed);
        Assert.All(passes, a =>
        {
            Assert.True(a.Outcome is CostBatchOutcome.Duplicate or CostBatchOutcome.UpToDate, $"{a.CommandId} ended {a.Outcome}");
            Assert.Null(a.Error);
        });
        Assert.Equal(journal, h.Kernel.Journal.Count);
        Assert.Equal(values, h.Values());
        Assert.Single(FixedSettlements(h, Dec1));
        Assert.Single(CaEntries(h.Kernel), e => e.Entry.Lines.Any(l => l.Ledger is null && l.Account == OverheadAbsorption));

        // Another copy of MF305's givens: two workers send the same id at once; one commits, the other is a duplicate.
        var (copy, _, _) = Mf305Givens();
        var gate = new SendsSecond(copy.Kernel);
        var first = new ProductionCostingWorker(gate, copy.Kernel, Tenant) { Explain = copy.Kernel.Explainer() };
        var other = new ProductionCostingWorker(copy.Kernel, copy.Kernel, Tenant) { Explain = copy.Kernel.Explainer() };
        Assert.DoesNotContain(await DeliverAllAsync(copy, first), a => a.Outcome == CostBatchOutcome.Committed);
        Assert.DoesNotContain(await DeliverAllAsync(copy, other), a => a.Outcome == CostBatchOutcome.Committed);
        IReadOnlyList<ProductionCostBatchAttempt> otherAttempts = [];
        gate.Arm(async () => otherAttempts = await other.SettleEndedPeriodsAsync(Jan(1), Ct));

        var firstAttempts = await first.SettleEndedPeriodsAsync(Jan(1), Ct);
        copy.Quiesce();

        var id = FixedId(Dec1, 125m, 2000m, 0);
        var sent = firstAttempts.Concat(otherAttempts).Where(a => a.CommandId == id).ToArray();
        Assert.Equal(
            new[] { CostBatchOutcome.Committed, CostBatchOutcome.Duplicate },
            sent.Select(a => a.Outcome).OrderBy(o => o).ToArray());
        Assert.All(sent, a => Assert.Null(a.Error));
        Assert.Single(FixedSettlements(copy, Dec1));
        Assert.Equal(-2000.00m, Balance(copy.Kernel, OverheadAbsorption));

        // A third copy: a person settles December first; the pass then sends no fixed overhead settlement.
        var (manual, _, _) = Mf305Givens();
        manual.Run(Settle(Dec1, 2000.00m));
        Assert.Single(FixedAudits(manual));

        var after = manual.SettleEndedPeriods(Jan(1));

        Assert.Empty(after);
        Assert.Single(FixedAudits(manual));
        Assert.Single(FixedSettlements(manual, Dec1));
    }

    // --- MF309 --------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// MF309's givens: MO-90 an order of T (standard, STD-2026) with G-MO1's components, 60 CNC hours and its whole output in
    /// December; MO-91 K 12 with 65 h; F_actual 2,000.00. OH-CNC is `fixed` or, in the twin, the givens' `variable` rule at
    /// the same rate.
    /// </summary>
    private static (ManufacturingHarness H, string Mo90, string Mo91) Mf309(bool fixedRule)
    {
        var h = fixedRule ? NewHarness([FixedOhCnc(), .. KWithCnc()]) : NewHarness(KWithCnc());
        var mo90 = OrderNo(h.Run(CreateOrder(T, 10m, Dec(5))));
        h.Run(Release(mo90, Dec(5)));
        h.Run(Consume(mo90, Dec(5), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1")));
        h.Run(Time(mo90, Dec(5), Op(10, 60m)));
        var mo91 = KOrder(h, 12m, Dec(6), 65m);
        h.Run(Output(mo90, Dec(20), 10m, lot: "T-1"));
        h.Run(Expense(Dec(15), 2000.00m));
        Assert.True(PendingOf(h, mo90)?.Pending, "MO-90's December variances must be unsettled before the pass.");
        return (h, mo90, mo91);
    }

    [Fact]
    public void MF309_a_standard_orders_variance_settlement_in_the_same_pass_includes_the_fixed_overhead_reduction()
    {
        // [SCENARIO] MF309
        var (h, mo90, mo91) = Mf309(fixedRule: true);
        var (twin, t90, _) = Mf309(fixedRule: false);
        Assert.Equal(mo90, t90);

        var attempts = h.SettleEndedPeriods(Jan(1));
        var twinAttempts = twin.SettleEndedPeriods(Jan(1));

        // In one pass, in this order: the fixed settlement, MO-90's and MO-91's batches, then MO-90's December variances.
        var fixedId = FixedId(Dec1, 125m, 2000m, 0);
        var varianceId = VarianceId(h, mo90, Dec1);
        Assert.NotEmpty(attempts);
        var settled = AssertFixedSettlement(h, attempts[0], fixedId, Dec1, 2000.00m);
        Assert.Equal(new[] { (mo90, 240.00m), (mo91, 260.00m) }, settled.Reductions.Select(r => (r.OrderNo, r.Amount)).ToArray());
        var last = attempts[^1];
        Assert.Equal((mo90, varianceId, CostBatchOutcome.Committed), (last.OrderNo, last.CommandId, last.Outcome));
        var audit = Assert.Single(h.Kernel.Audit, a => a.CommandId == varianceId);
        Assert.Equal(("production.settle-variances", ProductionCostingWorker.Actor), (audit.CommandName, audit.Actor));
        var batches = attempts.Skip(1).Take(attempts.Count - 2).ToArray();
        Assert.All(batches, b =>
        {
            Assert.Contains(b.OrderNo, new[] { mo90, mo91 });
            Assert.Equal(CostBatchOutcome.Committed, b.Outcome);
        });
        Assert.Contains(batches, b => b.OrderNo == mo90);
        Assert.Contains(batches, b => b.OrderNo == mo91);
        Assert.False(PendingOf(h, mo90)?.Pending ?? false);

        // The twin settles MO-90's variances only.
        var twinVariance = Assert.Single(twinAttempts);
        Assert.Equal((mo90, CostBatchOutcome.Committed), (twinVariance.OrderNo, twinVariance.Outcome));
        Assert.Empty(FixedAudits(twin));

        // MO-90's overhead variance (4057) is 240.00 lower than the twin's; every other variance line is equal; so is WIP.
        Assert.Equal(ByOrder(twin.Kernel, OverheadVariance, mo90) - 240.00m, ByOrder(h.Kernel, OverheadVariance, mo90));
        foreach (var account in VarianceAccounts.Where(a => a != OverheadVariance))
        {
            Assert.Equal(ByOrder(twin.Kernel, account, mo90), ByOrder(h.Kernel, account, mo90));
        }

        Assert.Equal(WipOf(twin.Kernel, mo90), WipOf(h.Kernel, mo90));
    }

    // --- MF310 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF310_in_a_soft_closed_December_the_attempt_is_PeriodNotOpen_and_the_pass_after_the_reopen_settles()
    {
        // [SCENARIO] MF310
        var (h, mo90, mo91) = Mf305Givens();
        h.Run(new ClosePeriod(Id(), Nov1));
        h.Run(new SoftClosePeriod(Id(), Dec1, ["production.adjust-cost"]));
        var journal = h.Kernel.Journal.Count;
        var log = h.Kernel.Log.Count;
        var expected = FixedId(Dec1, 125m, 2000m, 0);

        var refused = Assert.Single(h.SettleEndedPeriods(Jan(1)));

        Assert.Equal((Company, expected, CostBatchOutcome.PeriodNotOpen), (refused.Company, refused.CommandId, refused.Outcome));
        Assert.Equal(PeriodErrorCodes.SoftClosed, refused.Error?.Code);
        Assert.Equal(journal, h.Kernel.Journal.Count);
        Assert.Equal(log, h.Kernel.Log.Count);
        Assert.Empty(FixedSettlements(h, Dec1));
        Assert.Null(SettlementState(h, Dec1));

        h.Run(new ReopenPeriod(Id(), Dec1));
        var attempts = h.SettleEndedPeriods(Jan(1));

        Assert.NotEmpty(attempts);
        var settled = AssertFixedSettlement(h, attempts[0], expected, Dec1, 2000.00m);
        Assert.Equal((125m, 2000.00m, 500.00m), (settled.Hours, settled.Absorbed, settled.Excess));
        AssertDecemberEntry(h, expected, mo90, -240.00m, mo91, -260.00m, 500.00m);
        Assert.Single(FixedSettlements(h, Dec1));
    }

    // --- MF311 (the worker without Explain) -----------------------------------------------------------------------------------

    [Fact]
    public void MF311_a_worker_without_Explain_sends_no_fixed_overhead_settlement_but_still_settles_the_variances()
    {
        // [SCENARIO] MF311 (the worker with no Explain service; the host with the interval at zero is FixedOverheadPassPostgresTests)
        var h = new ManufacturingHarness(ClockedKernel(Givens()), Company, k => new ProductionCostingWorker(k, k, Tenant));
        Assert.Null(h.Production.Explain);
        foreach (var command in GStockM2().Concat([FixedOhCnc(), .. KWithCnc()]))
        {
            h.Run(command);
        }

        var docs = GMo1(h);
        December(h);
        var variance = VarianceId(h, docs.Order, Nov1);

        var attempts = h.SettleEndedPeriods(Jan(1));

        Assert.Empty(FixedAudits(h));
        Assert.Empty(h.Kernel.Log.Select(e => e.Event).OfType<FixedOverheadSettled>());
        var attempt = Assert.Single(attempts);
        Assert.Equal((docs.Order, variance, CostBatchOutcome.Committed), (attempt.OrderNo, attempt.CommandId, attempt.Outcome));
        Assert.Equal(
            Sorted([L(MaterialUsage, 8.00m), L(MaterialCost, 2.00m), L(LabourRate, 11.00m), L(LabourEfficiency, 30.00m), L(MachineEfficiency, 25.00m), L(OverheadVariance, 10.63m), L(Wip, -86.63m)]),
            NetOfCommand(h, variance));

        var close = h.Refuse(new ClosePeriod(Id(), Dec1));
        Assert.Equal(PeriodErrorCodes.CloseBlocked, close.Errors[0].Code);
        var blocker = Assert.Single(close.Errors, e => e.Code == OverheadUnsettled && Arg(e, "period") == "2026-12");
        Assert.Equal(OhCnc, Arg(blocker, "rule"));
    }

    // --- MF313, MF314 -------------------------------------------------------------------------------------------------------

    /// <summary>MF313: MF305 after its pass; 2 Jan a CNC time posting of 5 h on MO-91 dated 30 Dec; the pass of 2 Jan.</summary>
    private static (ManufacturingHarness H, string Mo90, string Mo91, string Posting, Guid Id) Mf313()
    {
        var (h, mo90, mo91) = Mf305AfterPass();
        var posting = PostingNo(h.Run(Time(mo91, Dec(30), Op(10, 5m))));
        // Decision 83 does not settle again on hours alone: the settlement is stale until the pass.
        Assert.Single(FixedSettlements(h, Dec1));
        AssertBlocked(h, Dec1);

        var attempts = h.SettleEndedPeriods(Jan(2));

        Assert.NotEmpty(attempts);
        var id = FixedId(Dec1, 130m, 2000m, 1);
        var settled = AssertFixedSettlement(h, attempts[0], id, Dec1, 2000.00m);
        Assert.Equal((130m, 2000.00m, 600.00m), (settled.Hours, settled.Absorbed, settled.Excess));
        Assert.Equal(new[] { (mo90, 276.92m), (mo91, 323.08m) }, settled.Reductions.Select(r => (r.OrderNo, r.Amount)).ToArray());
        return (h, mo90, mo91, posting, id);
    }

    [Fact]
    public void MF313_new_hours_in_a_settled_month_make_the_next_pass_settle_it_again_with_the_count_in_the_id()
    {
        // [SCENARIO] MF313
        var (h, mo90, mo91, _, id) = Mf313();

        AssertDecemberEntry(h, id, mo90, -36.92m, mo91, -63.08m, 100.00m);
        Assert.Equal(2, FixedSettlements(h, Dec1).Length);
        Assert.Equal((2, 130m), (SettlementState(h, Dec1)!.Count, SettlementState(h, Dec1)!.Hours));
        Assert.Empty(OverheadBlockers(h, Dec1));
    }

    [Fact]
    public void MF314_hours_changed_back_get_a_new_id_with_the_count_and_the_month_is_settled_back_to_MF305s_amounts()
    {
        // [SCENARIO] MF314
        var (h, mo90, mo91, posting, _) = Mf313();
        h.Run(ReversePosting(posting, Dec(30)));
        AssertBlocked(h, Dec1);

        var attempts = h.SettleEndedPeriods(Jan(3));

        Assert.NotEmpty(attempts);
        var id = FixedId(Dec1, 125m, 2000m, 2);
        var original = FixedId(Dec1, 125m, 2000m, 0);
        Assert.NotEqual(original, id);
        var settled = AssertFixedSettlement(h, attempts[0], id, Dec1, 2000.00m);
        Assert.Equal((125m, 2000.00m, 500.00m), (settled.Hours, settled.Absorbed, settled.Excess));
        Assert.Equal(new[] { (mo90, 240.00m), (mo91, 260.00m) }, settled.Reductions.Select(r => (r.OrderNo, r.Amount)).ToArray());
        AssertDecemberEntry(h, id, mo90, 36.92m, mo91, 63.08m, -100.00m);

        // Three settlements in all; MF305's id was used once, by MF305's settlement.
        Assert.Equal(3, FixedSettlements(h, Dec1).Length);
        Assert.Single(h.Kernel.Log, e => e.CommandId == original && e.Event is FixedOverheadSettled);
        Assert.Equal(3, SettlementState(h, Dec1)!.Count);
        Assert.Empty(OverheadBlockers(h, Dec1));
        h.Run(new ClosePeriod(Id(), Nov1));
        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Dec1))));
    }

    // --- MF312 (property) ---------------------------------------------------------------------------------------------------

    private enum FixedStep
    {
        Time,
        BackdatedTime,
        Reverse,
        Expense,
        BackdatedExpense,
        Output,
    }

    private static readonly DateOnly[] Months = [Nov1, Dec1, Jan(1)];

    private static readonly DateOnly LastDay = Jan(31);

    /// <summary>
    /// A history of OH-CNC (`fixed`, N 100 h) over November to January: three K orders released 2 Nov; CNC time postings
    /// (some dated in the month before the step's day), reversals, 4300 postings (some backdated) and outputs, entered on
    /// days apart by the gaps. With <c>withPass</c> the pass runs on the first day of each month before the steps entered
    /// on or after it; without it nothing settles until <see cref="SettleByHand"/>.
    /// </summary>
    private sealed class FixedHistory
    {
        private readonly bool _withPass;
        private readonly List<(string Doc, int Order, DateOnly Date, decimal Hours, bool Reversed)> _postings = [];
        private readonly int[] _outputs = new int[3];

        /// <summary>Each order's latest posting date: <c>production.backdated</c> refuses a posting dated before it.</summary>
        private readonly DateOnly[] _last = [Nov(2), Nov(2), Nov(2)];
        private DateOnly _nextPass = Dec1;

        public FixedHistory(bool withPass)
        {
            _withPass = withPass;
            H = NewHarness([FixedOhCnc(), .. KWithCnc()]);
            Orders = [.. Enumerable.Range(0, 3).Select(_ =>
            {
                var order = OrderNo(H.Run(CreateOrder(K, 10m, Nov(2))));
                H.Run(Release(order, Nov(2)));
                return order;
            })];
        }

        public ManufacturingHarness H { get; }

        public string[] Orders { get; }

        public DateOnly Day { get; private set; } = Nov(2);

        /// <summary>Net CNC hours per month (the model).</summary>
        public Dictionary<DateOnly, decimal> Hours { get; } = Months.ToDictionary(m => m, _ => 0m);

        /// <summary>The 4300 postings per month (the model of F_actual).</summary>
        public Dictionary<DateOnly, decimal> Expenses { get; } = Months.ToDictionary(m => m, _ => 0m);

        public void Advance(int gap)
        {
            var next = Day.AddDays(gap);
            Day = next > LastDay ? LastDay : next;
            if (_withPass)
            {
                PassUntil(Day);
            }
        }

        public void PassUntil(DateOnly day)
        {
            for (; _nextPass <= day; _nextPass = _nextPass.AddMonths(1))
            {
                var attempts = H.SettleEndedPeriods(_nextPass);
                Assert.All(attempts, a => Assert.Null(a.Error));
                AfterPass(_nextPass);
            }
        }

        /// <summary>The day the step's posting is dated: <see cref="Day"/>, or the last day of the month before it.</summary>
        private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

        private DateOnly Backdated() => Day.Month == 11 ? Day : PeriodOf(Day).AddDays(-1);

        public void Apply(FixedStep step, int amount, int orderIndex)
        {
            var order = Orders[orderIndex];
            switch (step)
            {
                case FixedStep.Time or FixedStep.BackdatedTime:
                    // A backdated posting is dated the month before only where the order has nothing later (production.backdated);
                    // otherwise it is dated the step's day.
                    var date = step == FixedStep.Time || Backdated() < _last[orderIndex] ? Day : Backdated();
                    var doc = PostingNo(H.Run(Time(order, date, Op(10, amount))));
                    _postings.Add((doc, orderIndex, date, amount, false));
                    _last[orderIndex] = Max(_last[orderIndex], date);
                    Hours[PeriodOf(date)] += amount;
                    break;
                case FixedStep.Reverse:
                    // A reversal dated on the posting's date or the order's latest posting, whichever is later, and only if that
                    // is in the posting's month; never one that leaves a month with no hours (see the report).
                    var candidates = _postings
                        .Select((p, i) => (p, i))
                        .Where(x => !x.p.Reversed && Hours[PeriodOf(x.p.Date)] - x.p.Hours > 0m && PeriodOf(Max(x.p.Date, _last[x.p.Order])) == PeriodOf(x.p.Date))
                        .ToArray();
                    if (candidates.Length > 0)
                    {
                        var (p, i) = candidates[amount % candidates.Length];
                        var on = Max(p.Date, _last[p.Order]);
                        H.Run(ReversePosting(p.Doc, on));
                        _postings[i] = p with { Reversed = true };
                        _last[p.Order] = on;
                        Hours[PeriodOf(p.Date)] -= p.Hours;
                    }

                    break;
                case FixedStep.Expense or FixedStep.BackdatedExpense:
                    var dated = step == FixedStep.Expense ? Day : Backdated();
                    var value = amount * 50.00m;
                    H.Run(Expense(dated, value));
                    Expenses[PeriodOf(dated)] += value;
                    break;
                case FixedStep.Output when _outputs[orderIndex] < 10:
                    H.Run(Output(order, Day, 1m));
                    _outputs[orderIndex]++;
                    _last[orderIndex] = Day;
                    break;
            }
        }

        /// <summary>MF312's checks after the pass of <paramref name="today"/>, the workers caught up.</summary>
        private void AfterPass(DateOnly today)
        {
            foreach (var month in Months.Where(m => m.AddMonths(1) <= today && Hours[m] > 0m))
            {
                Assert.True(OverheadBlockers(H, month).Length == 0, $"{month:yyyy-MM} reports production.overhead-unsettled after the pass of {today}.");
                var state = SettlementState(H, month);
                Assert.True(state is not null, $"{month:yyyy-MM} has hours and no settlement after the pass of {today}.");
                Assert.Equal(Hours[month], state.Hours);
                Assert.Equal(Expenses[month], state.ActualFixedOverhead);
            }
        }

        /// <summary>The reference: one settlement per month with hours, sent by hand after all postings.</summary>
        public void SettleByHand()
        {
            foreach (var month in Months.Where(m => Hours[m] > 0m))
            {
                H.Run(Settle(month, Expenses[month]));
            }
        }
    }

    private static Gen<(FixedStep Step, int Gap, int Amount, int Order)[]> FixedSteps =>
        Gen.Select(Gen.Int[0, 5].Select(i => (FixedStep)i), Gen.Int[0, 12], Gen.Int[1, 60], Gen.Int[0, 2]).Array[4, 16];

    [Fact]
    public void MF312_property_with_the_pass_on_each_first_day_no_ended_month_is_unsettled_and_the_absorption_equals_one_settlement_by_hand()
    {
        // [SCENARIO] MF312
        FixedSteps.Sample(
            CheckFixedHistory,
            iter: 10,
            threads: 1,
            print: PrintFixedSteps);
    }

    [Fact]
    public void MF312_regression_seed_9ipXadAcH7U1_posting_and_reversal_between_passes_in_a_settled_month()
    {
        // [SCENARIO] MF312
        // Regression for #647: hours backdated into a settled month and reversed before the next pass leave an
        // order with 0 net hours, which the settlement by hand lists with a 0.00 reduction and the pass does not.
        FixedSteps.Sample(
            CheckFixedHistory,
            seed: "9ipXadAcH7U1",
            iter: 1,
            threads: 1,
            print: PrintFixedSteps);
    }

    private static string PrintFixedSteps((FixedStep Step, int Gap, int Amount, int Order)[] steps) =>
        string.Join(" ", steps.Select(s => $"{s.Step}+{s.Gap}:{s.Amount}@{s.Order}"));

    private static void CheckFixedHistory((FixedStep Step, int Gap, int Amount, int Order)[] steps)
    {
        var withPass = new FixedHistory(withPass: true);
        var byHand = new FixedHistory(withPass: false);
        Assert.Equal(withPass.Orders, byHand.Orders);

        foreach (var (step, gap, amount, order) in steps)
        {
            withPass.Advance(gap);
            byHand.Advance(gap);
            withPass.Apply(step, amount, order);
            byHand.Apply(step, amount, order);
        }

        withPass.PassUntil(Feb(1));
        byHand.SettleByHand();

        // The absorbed amounts equal what one settlement per month, sent by hand after all postings, gives.
        foreach (var month in Months.Where(m => withPass.Hours[m] > 0m))
        {
            var passed = SettlementState(withPass.H, month)!;
            var reference = SettlementState(byHand.H, month)!;
            Assert.Equal((reference.Hours, reference.ActualFixedOverhead, reference.Absorbed, reference.Excess), (passed.Hours, passed.ActualFixedOverhead, passed.Absorbed, passed.Excess));
            // Compare each order's reduction by amount, an order missing from a settlement counting as 0.00 (a duplicate row fails):
            // a zero-hour order with a 0.00 reduction may appear on one side only, and the spec compares amounts (#647).
            foreach (var order in withPass.Orders.Union(reference.Reductions.Select(r => r.OrderNo)).Union(passed.Reductions.Select(r => r.OrderNo)))
            {
                Assert.Equal(
                    (order, reference.Reductions.SingleOrDefault(r => r.OrderNo == order)?.Amount ?? 0m),
                    (order, passed.Reductions.SingleOrDefault(r => r.OrderNo == order)?.Amount ?? 0m));
            }
        }

        Assert.Equal(Balance(byHand.H.Kernel, OverheadAbsorption), Balance(withPass.H.Kernel, OverheadAbsorption));
        foreach (var order in withPass.Orders)
        {
            Assert.Equal(ByOrder(byHand.H.Kernel, Wip, order), ByOrder(withPass.H.Kernel, Wip, order));
            Assert.Equal(CostOf(byHand.H.Kernel, order)?.Charged, CostOf(withPass.H.Kernel, order)?.Charged);
        }

        foreach (var entry in withPass.H.Kernel.Journal)
        {
            Assert.Equal(0m, entry.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount));
        }
    }
}
