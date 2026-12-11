using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing.Tests.Perf515;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md, "Amendment: month-end settlement and the WIP row" A1 (#597, decision 91): the production
/// costing worker's period-end variance pass <see cref="ProductionCostingWorker.SettleEndedPeriodsAsync"/>, called by the
/// host (here by the harness, <see cref="ManufacturingHarness.SettleEndedPeriods"/>) with a "today". MF280–MF285 as
/// scenarios, MF287 as a property, MF293 as a read count. MF286 (the hosted service on PostgreSQL) is in
/// <c>PeriodEndPassPostgresTests</c>.
/// </summary>
public sealed class PeriodEndPassTests
{
    private static readonly string[] VarianceAccounts = [MaterialUsage, MaterialCost, LabourRate, LabourEfficiency, MachineRate, MachineEfficiency, OverheadVariance, SubcontractingVariance, CostDifference];

    private static TenantId Tenant => TestContexts.Default.Tenant;

    private static (string Account, decimal Amount, string? Stock, string? Party)[] Mf87Lines() =>
        Sorted([L(MaterialUsage, 8.00m), L(MaterialCost, 2.00m), L(LabourRate, 11.00m), L(LabourEfficiency, 30.00m), L(MachineEfficiency, 25.00m), L(OverheadVariance, 10.63m), L(Wip, -86.63m)]);

    /// <summary>The id the pass (and the close path) derives for <paramref name="period"/> from the order's current cost state.</summary>
    private static Guid ExpectedId(ManufacturingHarness h, string order, DateOnly period)
    {
        var cost = CostOf(h.Kernel, order);
        Assert.True(cost is not null, $"{order} has no production cost stream.");
        return ProductionCostingWorker.VarianceCommandId(Tenant, Company, order, period, ProductionVariances.Fingerprint(cost, period));
    }

    /// <summary>The journal entries a command posted.</summary>
    private static PostedEntry[] EntriesOf(ManufacturingHarness h, Guid commandId) =>
        [.. h.Kernel.Journal.Where(e => e.CommandId == commandId).OrderBy(e => e.Sequence)];

    /// <summary>The net per (account, stock, party) of a command's entries.</summary>
    private static (string Account, decimal Amount, string? Stock, string? Party)[] NetOfCommand(ManufacturingHarness h, Guid commandId) =>
        Sorted(EntriesOf(h, commandId)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null))
            .GroupBy(l => (l.Account, Stock: l.Stock is { } s ? s.Item + "/" + s.Location : null, Party: l.Party?.ToString()))
            .Select(g => (g.Key.Account, g.Sum(l => l.Amount.Amount), g.Key.Stock, g.Key.Party))
            .Where(x => x.Item2 != 0m));

    private static decimal VarianceNet(ManufacturingHarness h, Guid commandId) =>
        EntriesOf(h, commandId).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && VarianceAccounts.Contains(l.Account)).Sum(l => l.Amount.Amount);

    private static ProductionVariancesSettled[] Settlements(ManufacturingHarness h, string order) =>
        [.. h.Kernel.Log.Select(e => e.Event).OfType<ProductionVariancesSettled>().Where(s => s.OrderNo == order)];

    private static ProductionVariancePendingRow? PendingOf(ManufacturingHarness h, string order) =>
        h.Kernel.State<ProductionVariancePendingRow>(ProductionStreams.VariancePending(Company, order));

    /// <summary>
    /// The pass's one committed settlement of <paramref name="order"/> for <paramref name="period"/>: a single attempt with
    /// the derived id, sent as <c>manufacturing.costing</c>, carrying <c>production.settle-variances</c> (order, period).
    /// </summary>
    private static ProductionCostBatchAttempt AssertOneSettlement(ManufacturingHarness h, IReadOnlyList<ProductionCostBatchAttempt> attempts, string order, DateOnly period, Guid expectedId)
    {
        var attempt = Assert.Single(attempts);
        Assert.Equal(
            (Company, order, 0L, 0L, (long?)null, (long?)null, expectedId, CostBatchOutcome.Committed),
            (attempt.Company, attempt.OrderNo, attempt.FromVersion, attempt.ToVersion, attempt.FromNotice, attempt.ToNotice, attempt.CommandId, attempt.Outcome));
        Assert.Null(attempt.Error);
        var audit = Assert.Single(h.Kernel.Audit, a => a.CommandId == expectedId);
        Assert.Equal("production.settle-variances", audit.CommandName);
        Assert.Equal(ProductionCostingWorker.Actor, audit.Actor);
        var command = Assert.IsType<SettleProductionVariances>(audit.Command);
        Assert.Equal((order, period), (command.OrderNo, command.Period));
        var settled = Assert.Single(h.Kernel.Log.Where(e => e.CommandId == expectedId).Select(e => e.Event).OfType<ProductionVariancesSettled>());
        Assert.Equal((order, period), (settled.OrderNo, settled.Period));
        return attempt;
    }

    private static TypedError Blocker(ExecutionResult result, string code)
    {
        Assert.False(result.Committed);
        Assert.Equal(PeriodErrorCodes.CloseBlocked, result.Errors[0].Code);
        Assert.Contains(code, Arg(result.Errors[0], "blockers").Split(','));
        return Assert.Single(result.Errors.Skip(1), e => e.Code == code);
    }

    /// <summary>MF90: with every ended month settled and nothing dated after the last month end, WIP is the unfinished share.</summary>
    private static void WipIsTheUnfinishedShare(ManufacturingHarness h, string order)
    {
        var cost = CostOf(h.Kernel, order)!;
        Assert.Equal(cost.Charged - cost.Outputs.Sum(o => o.Attributed.Total) - cost.AbnormalLoss, WipOf(h.Kernel, order));
    }

    // --- MF280 ------------------------------------------------------------------------------------------------------------

    /// <summary>MF280 up to and including its second pass (November settled by the pass), optionally with the close.</summary>
    private static (ManufacturingHarness H, GMo1Docs Docs, Guid November) Mf280(bool close = true, params Command[] more)
    {
        var h = NewHarness(more);
        var docs = GMo1(h);
        Assert.Empty(h.SettleEndedPeriods(Nov(30)));
        var november = ExpectedId(h, docs.Order, Nov1);
        AssertOneSettlement(h, h.SettleEndedPeriods(Dec(1)), docs.Order, Nov1, november);
        if (close)
        {
            h.Run(new ClosePeriod(Id(), Nov1));
        }

        return (h, docs, november);
    }

    [Fact]
    public async Task MF280_the_first_pass_after_the_month_end_settles_a_released_order_and_the_close_commits()
    {
        // [SCENARIO] MF280
        var h = NewHarness();
        var docs = GMo1(h);

        // 30 Nov: November has not ended.
        Assert.Empty(h.SettleEndedPeriods(Nov(30)));
        Assert.Empty(Settlements(h, docs.Order));

        var blocker = Blocker(h.Refuse(new ClosePeriod(Id(), Nov1)), "production.variance-unsettled");
        Assert.Equal((docs.Order, "2026-11"), (Arg(blocker, "order"), Arg(blocker, "period")));

        // The id is the one the close path would send for November: (tenant, company, order, period, fingerprint ≤ 30 Nov).
        var expected = ExpectedId(h, docs.Order, Nov1);
        var attempt = AssertOneSettlement(h, h.SettleEndedPeriods(Dec(1)), docs.Order, Nov1, expected);

        Assert.Equal(Mf87Lines(), NetOfCommand(h, attempt.CommandId));
        Assert.All(EntriesOf(h, attempt.CommandId), e => Assert.Equal(Nov(30), e.Entry.PostingDate));
        Assert.All(EntriesOf(h, attempt.CommandId), e => Assert.StartsWith("CA-", e.Entry.DocumentNo, StringComparison.Ordinal));
        Assert.Equal(ProductionOrderStatus.Released, Order(h.Kernel, docs.Order)!.Status);
        var row = Assert.Single(await All<ProductionWipRow>(h.Kernel, ProductionReadNames.Wip), r => r.OrderNo == docs.Order);
        Assert.Equal((ProductionOrderStatus.Released, 0.00m, false), (row.Status, row.Wip, row.CostPending));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));

        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Nov1))));
    }

    // --- MF281 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF281_a_repeated_pass_sends_nothing_and_December_waits_for_its_own_month_end()
    {
        // [SCENARIO] MF281
        var (h, docs, november) = Mf280();

        Assert.Empty(h.SettleEndedPeriods(Dec(1)));
        Assert.Single(Settlements(h, docs.Order));
        Assert.Single(CaEntries(h.Kernel), e => e.Entry.PostingDate == Nov(30) && e.Entry.Lines.Any(l => l.Ledger is null && l.Account == LabourEfficiency));
        Assert.Equal(Mf87Lines(), NetOfCommand(h, november));

        h.Run(Time(docs.Order, Dec(3), Op(20, 1m)));

        Assert.Empty(h.SettleEndedPeriods(Dec(5)));
        Assert.Single(Settlements(h, docs.Order));

        var december = ExpectedId(h, docs.Order, Dec1);
        var attempt = AssertOneSettlement(h, h.SettleEndedPeriods(Jan(1)), docs.Order, Dec1, december);
        Assert.Equal(Sorted([L(LabourEfficiency, 30.00m), L(LabourRate, 2.00m), L(Wip, -32.00m)]), NetOfCommand(h, attempt.CommandId));
        Assert.All(EntriesOf(h, attempt.CommandId), e => Assert.Equal(Dec(31), e.Entry.PostingDate));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));
    }

    // --- MF282 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF282_the_pass_waits_until_the_order_is_caught_up_for_the_month()
    {
        // [SCENARIO] MF282
        var h = NewHarness();
        var docs = GMo1(h);
        h.StopProduction();
        h.Run(Time(docs.Order, Nov(30), Op(20, 1m)));

        // The stream has an unprocessed row dated on or before 30 Nov: nothing is sent for MO-1.
        Assert.Empty(h.SettleEndedPeriods(Dec(1)));
        Assert.Empty(Settlements(h, docs.Order));

        var refused = h.Refuse(new ClosePeriod(Id(), Nov1));
        var pending = Blocker(refused, "production.cost-pending");
        Assert.Equal(docs.Order, Arg(pending, "order"));
        var unsettled = Blocker(refused, "production.variance-unsettled");
        Assert.Equal((docs.Order, "2026-11"), (Arg(unsettled, "order"), Arg(unsettled, "period")));

        h.StartProduction();
        var expected = ExpectedId(h, docs.Order, Nov1);
        var attempt = AssertOneSettlement(h, h.SettleEndedPeriods(Dec(1)), docs.Order, Nov1, expected);

        // MF87's lines with the extra ASSY hour (32.00): efficiency 1 h × 30.00, rate 1 h × 2.00, in one entry dated 30 Nov.
        Assert.Equal(
            Sorted([L(MaterialUsage, 8.00m), L(MaterialCost, 2.00m), L(LabourRate, 13.00m), L(LabourEfficiency, 60.00m), L(MachineEfficiency, 25.00m), L(OverheadVariance, 10.63m), L(Wip, -118.63m)]),
            NetOfCommand(h, attempt.CommandId));
        var entry = Assert.Single(EntriesOf(h, attempt.CommandId));
        Assert.Equal(Nov(30), entry.Entry.PostingDate);
        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Nov1))));
    }

    // --- MF283 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF283_a_late_cost_dated_in_a_settled_open_month_is_settled_again_by_the_next_pass_as_the_difference()
    {
        // [SCENARIO] MF283
        var (h, docs, november) = Mf280(close: false, LateCostRule(2, Nov(1)));
        var gr2 = Movement(h.Kernel, R, Plant, 1)!.DocumentNo;
        Assert.False(PendingOf(h, docs.Order)?.Pending ?? false);
        var before = LastSequence(h.Kernel);

        // Entered on 2 Dec, dated 20 Nov; the workers run.
        var difference = Balance(h.Kernel, PriceDifference);
        var invoice = h.Run(MatchInvoice(V1, "R-2", Nov(20), gr2, 1, 10m, 8.50m));

        Assert.Equal(new[] { L(InventoryAccount, 5.00m, R, Plant) }, NetOf(invoice, InventoryAccount));
        // Rule 2 (as MF138): the whole 5.00 goes to stock on the invoice; 4020's balance is unchanged.
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference) - difference);
        Assert.All(invoice.JournalEntries, e => Assert.Equal(Nov(20), e.PostingDate));
        Assert.Equal(Sorted([L(InventoryAccount, -2.50m, R, Plant), L(Wip, 2.50m)]), CaNetSince(h.Kernel, before, InventoryAccount, Wip));
        Assert.All(CaEntries(h.Kernel).Where(e => e.Sequence > before), e => Assert.Equal(Nov(20), e.Entry.PostingDate));
        Assert.True(PendingOf(h, docs.Order)?.Pending);

        var blocker = Blocker(h.Refuse(new ClosePeriod(Id(), Nov1)), "production.variance-unsettled");
        Assert.Equal((docs.Order, "2026-11"), (Arg(blocker, "order"), Arg(blocker, "period")));

        var again = ExpectedId(h, docs.Order, Nov1);
        Assert.NotEqual(november, again);
        var attempt = AssertOneSettlement(h, h.SettleEndedPeriods(Dec(2)), docs.Order, Nov1, again);

        // Only the difference, dated 30 Nov: a second CA entry for November.
        Assert.Equal(Sorted([L(MaterialCost, 2.50m), L(Wip, -2.50m)]), NetOfCommand(h, attempt.CommandId));
        Assert.All(EntriesOf(h, attempt.CommandId), e => Assert.Equal(Nov(30), e.Entry.PostingDate));
        Assert.Equal(2, Settlements(h, docs.Order).Count(s => s.Period == Nov1));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));
        Assert.False(PendingOf(h, docs.Order)?.Pending ?? false);
        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Nov1))));
    }

    // --- MF284 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF284_Villems_case_with_MS_settled_by_the_pass_on_the_first_of_each_month_ends_as_MF96()
    {
        // [SCENARIO] MF284
        var h = NewHarness(MTolerances());
        var docs = GV(h, throughStep: 5, item: Ms);

        var november = AssertOneSettlement(h, h.SettleEndedPeriods(Dec(1)), docs.Order, Nov1, ExpectedId(h, docs.Order, Nov1));
        Assert.Equal(-300.00m, VarianceNet(h, november.CommandId));
        Assert.All(EntriesOf(h, november.CommandId), e => Assert.Equal(Nov(30), e.Entry.PostingDate));
        WipIsTheUnfinishedShare(h, docs.Order);
        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Nov1))));

        GV(h, throughStep: 9, item: Ms, docs: docs, fromStep: 6);
        var december = AssertOneSettlement(h, h.SettleEndedPeriods(Jan(1)), docs.Order, Dec1, ExpectedId(h, docs.Order, Dec1));
        Assert.Equal(120.00m - 130.00m, VarianceNet(h, december.CommandId));
        Assert.All(EntriesOf(h, december.CommandId), e => Assert.Equal(Dec(31), e.Entry.PostingDate));
        WipIsTheUnfinishedShare(h, docs.Order);
        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Dec1))));

        GV(h, throughStep: 12, item: Ms, docs: docs, fromStep: 10);
        var january = AssertOneSettlement(h, h.SettleEndedPeriods(Feb(1)), docs.Order, Jan(1), ExpectedId(h, docs.Order, Jan(1)));
        Assert.Equal(120.00m + 120.00m - 59.99m + 40.00m, VarianceNet(h, january.CommandId));
        Assert.All(EntriesOf(h, january.CommandId), e => Assert.Equal(Jan(31), e.Entry.PostingDate));
        WipIsTheUnfinishedShare(h, docs.Order);
        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Jan(1)))));

        // Steps 13–17: the order's close (28 Feb) settles February at once, as before.
        GV(h, item: Ms, docs: docs, fromStep: 13);

        Assert.Contains(CaEntries(h.Kernel), e => e.Entry.PostingDate == Feb(28) && e.Entry.Lines.Any(l => VarianceAccounts.Contains(l.Account)));
        Assert.Equal(4, Settlements(h, docs.Order).Select(s => s.Period).Distinct().Count());
        // MF96's end state.
        var units = new[] { "SN-1", "SN-2", "SN-3", "SN-4", "SN-5" }.Select(s => OutputLine(h.Kernel, docs.Order, s)).ToArray();
        Assert.Equal(new[] { 30.00m, 80.00m, 30.01m, 130.00m, 30.00m }, units.Select(u => u.Variances.Sum(v => v.Amount)).ToArray());
        Assert.Equal(300.01m, VarianceAccounts.Sum(a => Balance(h.Kernel, a)));
        Assert.Equal(3 * 820.00m, Cogs1(h.Kernel));
        Assert.Equal(2 * 820.00m, StockBalance(h.Kernel, FinishedGoods, Ms, Plant));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));
        // Nothing was settled twice for the same month with the same fingerprint.
        Assert.Equal(Settlements(h, docs.Order).Length, Settlements(h, docs.Order).Select(s => (s.Period, s.Fingerprint)).Distinct().Count());
    }

    // --- MF285 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF285_after_the_orders_close_the_pass_finds_every_month_settled_and_the_close_path_used_the_same_id()
    {
        // [SCENARIO] MF285
        var (h, docs, _) = Mf280();
        var attemptsBefore = h.ProductionAttempts.Count;

        h.Run(CloseOrder(docs.Order, Dec(2)));

        // The close path's December attempt: the id the pass would send for December and this fingerprint.
        var december = ExpectedId(h, docs.Order, Dec1);
        Assert.True(
            h.ProductionAttempts.Skip(attemptsBefore).Any(a => a.CommandId == december) || h.Kernel.Log.Any(e => e.CommandId == december),
            "The close path sent no December settlement with VarianceCommandId(tenant, company, order, 2026-12-01, Fingerprint(state, 2026-12-01)).");

        var cost = CostOf(h.Kernel, docs.Order)!;
        var settlements = h.Kernel.State<ProductionVarianceState>(ProductionStreamsM2.Variance(Company, docs.Order));
        Assert.False(ProductionVariances.Unsettled(cost, settlements, Nov1));
        Assert.False(ProductionVariances.Unsettled(cost, settlements, Dec1));
        var log = h.Kernel.Log.Count;

        Assert.Empty(h.SettleEndedPeriods(Jan(1)));
        Assert.Equal(log, h.Kernel.Log.Count);
    }

    // --- MF287 (property) -------------------------------------------------------------------------------------------------

    private enum Step
    {
        Steel,
        Controller,
        Fit,
        Output,
    }

    private static readonly string[] Units = ["SN-1", "SN-2", "SN-3", "SN-4"];

    private static readonly DateOnly LastDay = Feb(20);

    /// <summary>A standard history of an MS order of 4: STEEL, a controller per unit, FIT time, outputs; days apart by the gaps.</summary>
    private sealed class StandardHistory(ManufacturingHarness h)
    {
        private int _controllers;
        private int _outputs;

        public ManufacturingHarness H { get; } = h;

        public string Order { get; private set; } = "";

        public DateOnly Date { get; private set; } = Nov(2);

        public DateOnly LastPosting { get; private set; } = Nov(2);

        public void Begin()
        {
            Order = OrderNo(H.Run(CreateOrder(Ms, 4m, Nov(2))));
            H.Run(Release(Order, Nov(2)));
        }

        public DateOnly Advance(int gap)
        {
            var next = Date.AddDays(gap);
            Date = next > LastDay ? LastDay : next;
            return Date;
        }

        public void Apply(Step step)
        {
            var posted = step switch
            {
                Step.Steel => Post(Consume(Order, Date, Comp(1, 1m))),
                Step.Controller when _controllers < Units.Length => Post(Consume(Order, Date, Comp(2, 1m, serial: $"C-{_controllers + 1}", forUnit: Unit(Ms, Units[_controllers++])))),
                Step.Fit => Post(Time(Order, Date, Op(10, 3m))),
                Step.Output when _outputs < _controllers => Post(OutputSerial(Order, Date, Units[_outputs++])),
                _ => false,
            };
            if (posted)
            {
                LastPosting = Date;
            }
        }

        private bool Post(Command command)
        {
            H.Run(command);
            return true;
        }

        public void Close()
        {
            H.Run(CloseOrder(Order, Date.AddDays(1)));
        }
    }

    private static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>MF287's checks after a pass for <paramref name="today"/>, the workers caught up.</summary>
    private static void EndedMonthsAreSettled(StandardHistory history, DateOnly today)
    {
        var h = history.H;
        var cost = CostOf(h.Kernel, history.Order);
        if (cost is null)
        {
            return;
        }

        var settlements = h.Kernel.State<ProductionVarianceState>(ProductionStreamsM2.Variance(Company, history.Order));
        for (var m = Nov1; ProductionVariances.End(m) < today; m = m.AddMonths(1))
        {
            Assert.False(ProductionVariances.Unsettled(cost, settlements, m), $"{history.Order} is unsettled for {m:yyyy-MM} after the pass of {today}.");
            var close = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), m)));
            Assert.DoesNotContain(close.Errors, e => e.Code == "production.variance-unsettled");
        }

        // MF90 at a settled month end: nothing is dated after the last ended month, so the state is the month end's.
        if (history.LastPosting < MonthOf(today))
        {
            WipIsTheUnfinishedShare(h, history.Order);
        }
    }

    private static Gen<(Step Step, int Gap)[]> Steps => Gen.Select(Gen.Int[0, 3].Select(i => (Step)i), Gen.Int[0, 21]).Array[3, 14];

    [Fact]
    public void MF287_property_with_the_pass_after_each_step_no_ended_month_is_unsettled_and_the_totals_equal_the_close_path()
    {
        // [SCENARIO] MF287
        Steps.Sample(
            steps =>
            {
                var withPass = new StandardHistory(NewHarness(MTolerances()));
                var closeOnly = new StandardHistory(NewHarness(MTolerances()));
                withPass.Begin();
                closeOnly.Begin();

                foreach (var (step, gap) in steps)
                {
                    var today = withPass.Advance(gap);
                    closeOnly.Advance(gap);

                    // A pass on the step's day before it (a month may have ended since the last step), then after it.
                    withPass.H.SettleEndedPeriods(today);
                    EndedMonthsAreSettled(withPass, today);
                    withPass.Apply(step);
                    withPass.H.SettleEndedPeriods(today);
                    EndedMonthsAreSettled(withPass, today);

                    closeOnly.Apply(step);
                }

                withPass.Close();
                closeOnly.Close();
                withPass.H.SettleEndedPeriods(withPass.Date.AddDays(1));

                // MF90 at the end and the sum of the variance entries equals what the close path alone posts.
                Assert.Equal(0m, WipOf(withPass.H.Kernel, withPass.Order));
                Assert.Equal(0m, WipOf(closeOnly.H.Kernel, closeOnly.Order));
                foreach (var account in VarianceAccounts)
                {
                    Assert.Equal(ByOrder(closeOnly.H.Kernel, account, closeOnly.Order), ByOrder(withPass.H.Kernel, account, withPass.Order));
                }

                Assert.Equal(closeOnly.H.Values(), withPass.H.Values());
                foreach (var entry in withPass.H.Kernel.Journal)
                {
                    Assert.Equal(0m, entry.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount));
                }
            },
            iter: 10,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => $"{s.Step}+{s.Gap}")));
    }

    // --- MF293 (read count) -----------------------------------------------------------------------------------------------

    /// <summary>Records every stream a worker reads through its committed reads.</summary>
    private sealed class RecordingCommittedReads(ICommittedReads inner) : ICommittedReads
    {
        private readonly List<StreamId> _streams = [];
        private readonly Lock _gate = new();

        public StreamId[] Streams
        {
            get
            {
                lock (_gate)
                {
                    return [.. _streams];
                }
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                _streams.Clear();
            }
        }

        public Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(read);
            return inner.ReadCommittedAsync(context, r => read(new Recorded(r, this)), cancellationToken);
        }

        private void Add(StreamId stream)
        {
            lock (_gate)
            {
                _streams.Add(stream);
            }
        }

        private sealed class Recorded(IReadContext inner, RecordingCommittedReads owner) : IReadContext
        {
            public CommandContext Context => inner.Context;

            string IReadContext.PeriodOpenerCommand => inner.PeriodOpenerCommand;

            bool IReadContext.RecentSignIn => inner.RecentSignIn;

            SlotDescription? IReadContext.DescribeSlot(string name) => inner.DescribeSlot(name);

            LedgerBalanceRows IReadContext.LedgerBalances(DateOnly from, DateOnly to, ClosingEntries closingEntries) => inner.LedgerBalances(from, to, closingEntries);

            public TState? Get<TState>(StreamId stream)
                where TState : class
            {
                owner.Add(stream);
                return inner.Get<TState>(stream);
            }

            public TState? GetVersion<TState>(StreamId record, long version)
                where TState : class
            {
                owner.Add(record);
                return inner.GetVersion<TState>(record, version);
            }

            public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
                where TState : class
            {
                owner.Add(stream);
                return inner.Use(stream, select);
            }

            public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) => inner.Provide(slot, request);
        }
    }

    [Fact]
    public async Task MF293_the_pass_reads_cost_state_and_settlements_of_the_pending_order_only()
    {
        // [SCENARIO] MF293, scaled from 10,000 to 60 settled standard orders (as MF181 and PW57 scale their counts): one
        // command sent; the cost state and the settlements read for the one pending order only.
        RecordingCommittedReads? reads = null;
        CountingKernel? sent = null;
        var h = new ManufacturingHarness(
            ClockedKernel(Givens()),
            Company,
            k => new ProductionCostingWorker(sent = new CountingKernel(k), reads = new RecordingCommittedReads(k), Tenant) { Explain = k.Explainer() });
        foreach (var command in GStockM2().Append(StockIn(Nov(1), Plant, RLine(B, 400m, 4.00m))))
        {
            h.Run(command);
        }

        string Standard(int i)
        {
            var order = OrderNo(h.Run(CreateOrder(T, 1m, Nov(2))));
            h.Run(Release(order, Nov(2)));
            h.Run(Consume(order, Nov(3), Comp(1, 5m)));
            h.Run(Output(order, Nov(3), 1m, lot: $"S-{i}"));
            return order;
        }

        var settled = Enumerable.Range(0, 60).Select(Standard).ToArray();
        foreach (var order in settled)
        {
            h.Run(SettleVariances(order, Nov1));
        }

        var pending = Standard(60);
        Assert.All(settled, o => Assert.False(PendingOf(h, o)?.Pending ?? false));
        Assert.True(PendingOf(h, pending)?.Pending);
        var expected = ExpectedId(h, pending, Nov1);
        reads!.Reset();
        sent!.Reset();

        var attempts = await h.Production.SettleEndedPeriodsAsync(Dec(1), TestContext.Current.CancellationToken);

        var attempt = Assert.Single(attempts);
        Assert.Equal((pending, expected, CostBatchOutcome.Committed), (attempt.OrderNo, attempt.CommandId, attempt.Outcome));
        Assert.Equal(1, sent.Sent);
        string[] costCategories = [ProductionStreams.CostCategory, ProductionStreams.LegacyCostCategory, ProductionStreamsM2.VarianceCategory];
        var costReads = reads.Streams.Where(s => costCategories.Contains(s.Category)).Distinct().ToArray();
        var allowed = new[] { ProductionStreams.Cost(Company, pending), ProductionStreams.LegacyCost(Company, pending), ProductionStreamsM2.Variance(Company, pending) };
        Assert.True(costReads.All(allowed.Contains), $"The pass read the cost state or settlements of other orders: {string.Join(", ", costReads.Where(s => !allowed.Contains(s)).Take(5))}");
        Assert.Contains(ProductionStreams.Cost(Company, pending), costReads);
        // No production order or posting is read either (the pass needs the index, the cost state and the settlements).
        Assert.DoesNotContain(reads.Streams, s => s.Category == ProductionStreams.OrderCategory && settled.Any(o => s == ProductionStreams.Order(Company, o)));
    }
    [Fact]
    public async Task MF293_602_with_a_state_store_the_pass_lists_the_pending_rows_in_pages_and_reads_none_one_by_one()
    {
        // #602 (the demo engine calls the pass in every costing pass; the host every 15 minutes): with a state store the pass
        // lists the company's production-variance-pending rows, a page per query, instead of reading the directory and then
        // each row. The settlement is the same as MF293's; only the pending order's cost state and settlements are read.
        // A second company with a pending order of its own (costed by its own workers, so this worker has not seen it) is
        // neither listed nor settled: the list reads under the company's key prefix only.
        var kernel = ClockedKernel(Givens());
        var other = new ManufacturingHarness(kernel, OtherCompany);
        var givens = Givens().Select(c => c is CreateCompany created ? created with { CompanyId = OtherCompany.Value, Name = "Teine OÜ", RegistrationNo = "87654321" } : c);
        foreach (var command in givens.Concat(GStockM2()).Append(StockIn(Nov(1), Plant, RLine(B, 400m, 4.00m))))
        {
            other.Run(command, InOther);
        }

        var otherOrder = OrderNo(other.Run(CreateOrder(T, 1m, Nov(2)), InOther));
        other.Run(Release(otherOrder, Nov(2)), InOther);
        other.Run(Consume(otherOrder, Nov(3), Comp(1, 5m)), InOther);
        other.Run(Output(otherOrder, Nov(3), 1m, lot: "O-1"), InOther);
        Assert.True(kernel.State<ProductionVariancePendingRow>(ProductionStreams.VariancePending(OtherCompany, otherOrder))?.Pending);

        RecordingCommittedReads? reads = null;
        CountingStateStore? store = null;
        var h = new ManufacturingHarness(
            kernel,
            Company,
            k => new ProductionCostingWorker(k, reads = new RecordingCommittedReads(k), Tenant) { Explain = k.Explainer(), State = store = new CountingStateStore(k) });
        foreach (var command in GStockM2().Append(StockIn(Nov(1), Plant, RLine(B, 400m, 4.00m))))
        {
            h.Run(command);
        }

        string Standard(int i)
        {
            var order = OrderNo(h.Run(CreateOrder(T, 1m, Nov(2))));
            h.Run(Release(order, Nov(2)));
            h.Run(Consume(order, Nov(3), Comp(1, 5m)));
            h.Run(Output(order, Nov(3), 1m, lot: $"S-{i}"));
            return order;
        }

        var settled = Enumerable.Range(0, 30).Select(Standard).ToArray();
        foreach (var order in settled)
        {
            h.Run(SettleVariances(order, Nov1));
        }

        var pending = Standard(30);
        var expected = ExpectedId(h, pending, Nov1);
        reads!.Reset();
        store!.Reset();

        var attempts = await h.Production.SettleEndedPeriodsAsync(Dec(1), TestContext.Current.CancellationToken);

        var attempt = Assert.Single(attempts);
        Assert.Equal((Company, pending, expected, CostBatchOutcome.Committed), (attempt.Company, attempt.OrderNo, attempt.CommandId, attempt.Outcome));

        // The other company's order is still pending and has no settlement.
        Assert.True(kernel.State<ProductionVariancePendingRow>(ProductionStreams.VariancePending(OtherCompany, otherOrder))?.Pending);
        Assert.DoesNotContain(kernel.Audit, a => a.Company == OtherCompany && a.CommandName == "production.settle-variances");

        // Only the 1 pending row of the company is read through the open-pending index (#631); no whole-category scan,
        // no read-context reads and no single-row reads.
        Assert.Equal(1, store.IndexRows);
        Assert.Equal(0, store.CategoryRows);
        Assert.Equal(0, store.GetCalls);
        Assert.DoesNotContain(reads.Streams, s => s.Category is ProductionStreams.VariancePendingCategory or ProductionStreamsM2.VariancePendingDirectoryCategory);

        // A second pass reads 0 pending rows and sends nothing.
        store.Reset();
        Assert.Empty(await h.Production.SettleEndedPeriodsAsync(Dec(1), TestContext.Current.CancellationToken));
        Assert.Equal(0, store.IndexRows);
        Assert.Equal(0, store.CategoryRows);
    }

    private static readonly CompanyId OtherCompany = new(new Guid("00000000-0000-0000-0000-000000000602"));

    private static readonly CommandContext InOther = TestContexts.Default with { Company = OtherCompany };

    [Fact]
    public async Task MF293_602_the_list_pages_until_a_page_is_empty()
    {
        // #602: the list pages by key until a page is empty, so every pending row is found even when the store answers in
        // pages smaller than the worker asks for (here 7 rows, for 12 orders).
        CountingStateStore? store = null;
        var h = new ManufacturingHarness(
            ClockedKernel(Givens()),
            Company,
            k => new ProductionCostingWorker(k, new RecordingCommittedReads(k), Tenant) { Explain = k.Explainer(), State = store = new CountingStateStore(new PagingStore(k, 7)) });
        foreach (var command in GStockM2().Append(StockIn(Nov(1), Plant, RLine(B, 400m, 4.00m))))
        {
            h.Run(command);
        }

        var orders = Enumerable.Range(0, 12).Select(i =>
        {
            var order = OrderNo(h.Run(CreateOrder(T, 1m, Nov(2))));
            h.Run(Release(order, Nov(2)));
            h.Run(Consume(order, Nov(3), Comp(1, 5m)));
            h.Run(Output(order, Nov(3), 1m, lot: $"P-{i}"));
            return order;
        }).ToArray();

        var attempts = await h.Production.SettleEndedPeriodsAsync(Dec(1), TestContext.Current.CancellationToken);

        Assert.Equal(orders.Order(StringComparer.Ordinal), attempts.Select(a => a.OrderNo));
        Assert.All(attempts, a => Assert.Equal(CostBatchOutcome.Committed, a.Outcome));
        Assert.Equal(12, store!.IndexRows);
        Assert.Equal(0, store.CategoryRows);
    }

    /// <summary>A state store whose category and index lists return at most <paramref name="max"/> rows, whatever the limit asked.</summary>
    private sealed class PagingStore(IStateStore inner, int max) : IStateStore
    {
        public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
            inner.GetStateAsync(tenant, stream, cancellationToken);

        public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
            inner.ListStatesAsync(tenant, category, keyPrefix, after, Math.Min(limit, max), cancellationToken);

        public Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default) =>
            inner.ListIndexAsync(tenant, read with { Limit = Math.Min(read.Limit, max) }, cancellationToken);
    }
}
