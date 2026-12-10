using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md, "Amendment: late costs on closed orders" (#598): B1 (decision 93), a closed standard order
/// is settled again at once after every <c>production.adjust-cost</c> that reaches it, by the production costing worker,
/// with the close path's derived ids (MF294–MF303; MF300 as a property); and B2 (decision 94), the worker costs everything
/// pending on an order when any event of it wakes it (MF304). Every scenario reads MF117's notice with erratum E95: under
/// late-cost rule 2 the invoice posts 1500 +5.00 against GRNI and the vendor, nothing to 4020.
/// </summary>
public sealed class ClosedOrderSettlementTests
{
    private static readonly string[] VarianceAccounts = [MaterialUsage, MaterialCost, LabourRate, LabourEfficiency, MachineRate, MachineEfficiency, OverheadVariance, SubcontractingVariance];

    private static TenantId Tenant => TestContexts.Default.Tenant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- readers ------------------------------------------------------------------------------------------------------------

    /// <summary>G-STOCK's GR-2 (R lot L-R1, 10 × 8.00): the first movement of R/PLANT.</summary>
    private static string Gr2(ManufacturingHarness h) => Movement(h.Kernel, R, Plant, 1)!.DocumentNo;

    /// <summary>The id the worker, the pass and the close path derive for <paramref name="period"/> from the order's current cost state.</summary>
    private static Guid ExpectedId(ManufacturingHarness h, string order, DateOnly period)
    {
        var cost = CostOf(h.Kernel, order);
        Assert.True(cost is not null, $"{order} has no production cost stream.");
        return ProductionCostingWorker.VarianceCommandId(Tenant, Company, order, period, ProductionVariances.Fingerprint(cost, period));
    }

    private static PostedEntry[] EntriesOf(ManufacturingHarness h, Guid commandId) =>
        [.. h.Kernel.Journal.Where(e => e.CommandId == commandId).OrderBy(e => e.Sequence)];

    private static (string Account, decimal Amount, string? Stock, string? Party)[] Net(IEnumerable<PostedEntry> entries, params string[] accounts) =>
        Sorted(entries
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null))
            .Where(l => accounts.Length == 0 || accounts.Contains(l.Account))
            .GroupBy(l => (l.Account, Stock: l.Stock is { } s ? s.Item + "/" + s.Location : null, Party: l.Party?.ToString()))
            .Select(g => (g.Key.Account, g.Sum(l => l.Amount.Amount), g.Key.Stock, g.Key.Party))
            .Where(x => x.Item2 != 0m));

    private static (string Account, decimal Amount, string? Stock, string? Party)[] NetOfCommand(ManufacturingHarness h, Guid commandId) => Net(EntriesOf(h, commandId));

    /// <summary>Every settlement of the order, in log order.</summary>
    private static (RecordedEvent Recorded, ProductionVariancesSettled Settled)[] Settlements(ManufacturingHarness h, string order) =>
        [.. h.Kernel.Log.Where(e => e.Event is ProductionVariancesSettled s && s.OrderNo == order).Select(e => (e, (ProductionVariancesSettled)e.Event))];

    private static int IndexOf(ManufacturingHarness h, RecordedEvent recorded) => h.Kernel.Log.ToList().IndexOf(recorded);

    private static ProductionVariancePendingRow? PendingOf(ManufacturingHarness h, string order) =>
        h.Kernel.State<ProductionVariancePendingRow>(ProductionStreams.VariancePending(Company, order));

    private static CostInboxState? Inbox(ManufacturingHarness h, string order) =>
        h.Kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.ProductionTarget(order)));

    /// <summary>The inventory worker's <c>cost.applied</c> that sent a notice to the order (the last one).</summary>
    private static RecordedEvent NoticeSender(ManufacturingHarness h, string order) =>
        h.Kernel.Log.Last(e => e.Event is CostApplied c && c.Notified.Contains(InventoryM2Streams.ProductionTarget(order)));

    /// <summary>The order's <c>production.cost-applied</c> events that applied notices, in log order.</summary>
    private static RecordedEvent[] NoticeRuns(ManufacturingHarness h, string order) =>
        [.. h.Kernel.Log.Where(e => e.Event is ProductionCostApplied p && p.OrderNo == order && p.FromNotice is not null)];

    private static AuditRecord[] SettleCommands(ManufacturingHarness h, string order) =>
        [.. h.Kernel.Audit.Where(a => a.CommandName == "production.settle-variances" && a.Command is SettleProductionVariances s && s.OrderNo == order)];

    /// <summary>
    /// The worker's committed settlement of <paramref name="order"/> for <paramref name="period"/>: exactly one, sent by
    /// <c>manufacturing.costing</c> as <c>production.settle-variances</c> (order, period), with the derived id of the
    /// order's current fingerprint (the id the close path and the period-end pass use), which the settled event records.
    /// </summary>
    private static Guid AssertWorkerSettled(ManufacturingHarness h, string order, DateOnly period)
    {
        var expected = ExpectedId(h, order, period);
        var (recorded, settled) = Assert.Single(Settlements(h, order), s => s.Settled.Period == period && s.Recorded.CommandId == expected);
        Assert.Equal(ProductionVariances.Fingerprint(CostOf(h.Kernel, order)!, period), settled.Fingerprint);
        var audit = Assert.Single(h.Kernel.Audit, a => a.CommandId == recorded.CommandId);
        Assert.Equal("production.settle-variances", audit.CommandName);
        Assert.Equal(ProductionCostingWorker.Actor, audit.Actor);
        var command = Assert.IsType<SettleProductionVariances>(audit.Command);
        Assert.Equal((order, period), (command.OrderNo, command.Period));
        return expected;
    }

    private static TypedError? CloseBlocker(ManufacturingHarness h, DateOnly period, string code, string order)
    {
        var close = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), period)));
        return close.Errors.FirstOrDefault(e => e.Code == code && e.Args is { } a && a.TryGetValue("order", out var o) && o == order);
    }

    // --- givens -------------------------------------------------------------------------------------------------------------

    /// <summary>MF117's givens: late-cost rule 2 from 1 Nov, G-MO1, November settled (MF87), MO-1 closed 30 Nov, the workers caught up.</summary>
    private static (ManufacturingHarness H, GMo1Docs Docs) Mf117Givens(params Command[] more)
    {
        var h = NewHarness([LateCostRule(2, Nov(1)), .. more]);
        var docs = GMo1(h);
        h.Run(SettleVariances(docs.Order, Nov1));
        h.Run(CloseOrder(docs.Order, Nov(30)));
        Assert.Equal(ProductionOrderStatus.Closed, Order(h.Kernel, docs.Order)!.Status);
        Assert.False(PendingOf(h, docs.Order)?.Pending ?? false);
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));
        return (h, docs);
    }

    /// <summary>MF117's PI-2: 5 Dec, matching GR-2 line 1 at 8.50 (D 5.00).</summary>
    private static PostPurchaseInvoice Pi2(ManufacturingHarness h, DateOnly date) => MatchInvoice(V1, "R-2", date, Gr2(h), 1, 10m, 8.50m);

    /// <summary>MF294 run to the worker's December settlement (no period closed). Returns the settlement's id.</summary>
    private static (ManufacturingHarness H, GMo1Docs Docs, Guid December) Mf294()
    {
        var (h, docs) = Mf117Givens();
        h.Run(Pi2(h, Dec(5)));
        return (h, docs, AssertWorkerSettled(h, docs.Order, Dec1));
    }

    /// <summary>MF301's state: MF294's givens and PI-2 with the inventory worker run, the production worker stopped before it.</summary>
    private static (ManufacturingHarness H, GMo1Docs Docs, long Notice) Mf301State()
    {
        var (h, docs) = Mf117Givens();
        h.StopProduction();
        h.Run(Pi2(h, Dec(5)));
        var inbox = Inbox(h, docs.Order);
        Assert.True(inbox is not null && inbox.Counter > inbox.Applied, "The inventory worker must have sent MO-1 a notice that is not applied yet.");
        return (h, docs, inbox.Counter);
    }

    // --- MF294 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF294_a_late_difference_into_a_closed_order_is_settled_at_once_by_the_worker_and_both_closes_commit()
    {
        // [SCENARIO] MF294
        var (h, docs) = Mf117Givens();
        var before = LastSequence(h.Kernel);
        var difference = Balance(h.Kernel, PriceDifference);
        var log = h.Kernel.Log.Count;

        var invoice = h.Run(Pi2(h, Dec(5)));

        // MF117 up to the notice, read with E95: 1500 +5.00 on the invoice, nothing to 4020.
        Assert.Equal(new[] { L(InventoryAccount, 5.00m, R, Plant) }, NetOf(invoice, InventoryAccount));
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference) - difference);

        // The worker settles December with the derived id of MO-1's fingerprint up to December, as manufacturing.costing.
        var december = AssertWorkerSettled(h, docs.Order, Dec1);
        Assert.Contains(h.ProductionAttempts, a => a.CommandId == december && a.Outcome == CostBatchOutcome.Committed && a.Error is null && a.OrderNo == docs.Order && a.Company == Company);
        Assert.Single(Settlements(h, docs.Order), s => s.Settled.Period == Dec1);

        // The notice: 1520 +2.50 (MO-1), 1500 −2.50, dated 5 Dec; the notice run's commit marked MO-1 pending.
        var notice = h.Kernel.Journal.Where(e => e.Sequence > before && e.CommandId != december && e.Entry.DocumentNo is { } no && no.StartsWith("CA-", StringComparison.Ordinal)).ToArray();
        Assert.Equal(Sorted([L(InventoryAccount, -2.50m, R, Plant), L(Wip, 2.50m)]), Net(notice, InventoryAccount, Wip));
        Assert.All(notice, e => Assert.Equal(Dec(5), e.Entry.PostingDate));
        var run = Assert.Single(NoticeRuns(h, docs.Order), e => IndexOf(h, e) >= log);
        Assert.True(IndexOf(h, run) < h.Kernel.Log.ToList().FindIndex(e => e.CommandId == december), "The settlement follows the notice run.");

        // The settlement: 4052 +2.50, 1520 −2.50 (MO-1), dated 31 Dec.
        Assert.Equal(Sorted([L(MaterialCost, 2.50m), L(Wip, -2.50m)]), NetOfCommand(h, december));
        Assert.All(EntriesOf(h, december), e => Assert.Equal(Dec(31), e.Entry.PostingDate));
        Assert.All(EntriesOf(h, december).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == Wip), l => Assert.Equal(ProductionRef(docs.Order), l.CostObject));
        Assert.False(PendingOf(h, docs.Order)?.Pending ?? false);
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));

        // Settling December again is production.cost-up-to-date, nothing written (simulated before the closes; see the report).
        var footprint = Footprint(h.Kernel);
        var again = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(SettleVariances(docs.Order, Dec1)));
        Assert.False(again.Committed);
        Assert.Contains(again.Errors, e => e.Code == "production.cost-up-to-date");
        Assert.Equal(footprint, Footprint(h.Kernel));

        var november = h.Run(new ClosePeriod(Id(), Nov1));
        Assert.Single(Emitted<PeriodClosed>(november));
        var decemberClose = h.Run(new ClosePeriod(Id(), Dec1));
        Assert.Single(Emitted<PeriodClosed>(decemberClose));
    }

    // --- MF295 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF295_redelivery_a_second_worker_and_the_pass_never_settle_twice()
    {
        // [SCENARIO] MF295
        var (h, docs, december) = Mf294();
        var journal = h.Kernel.Journal.Count;
        var values = h.Values();
        var sender = NoticeSender(h, docs.Order);
        var run = NoticeRuns(h, docs.Order).Last();
        var attempts = new List<ProductionCostBatchAttempt>();

        // Redelivery to the same worker, then to a second worker.
        attempts.AddRange(await h.Production.HandleAsync(sender, Ct));
        attempts.AddRange(await h.Production.HandleAsync(run, Ct));
        var second = new ProductionCostingWorker(h.Kernel, h.Kernel, Tenant) { Explain = h.Kernel.Explainer() };
        attempts.AddRange(await second.HandleAsync(sender, Ct));
        attempts.AddRange(await second.HandleAsync(run, Ct));
        h.Quiesce();
        attempts.AddRange(h.SettleEndedPeriods(Jan(1)));

        Assert.All(attempts, a =>
        {
            Assert.True(a.Outcome is CostBatchOutcome.Duplicate or CostBatchOutcome.UpToDate, $"{a.CommandId} ended {a.Outcome}");
            Assert.Null(a.Error);
        });
        Assert.Equal(journal, h.Kernel.Journal.Count);
        Assert.Equal(values, h.Values());
        var settled = Assert.Single(Settlements(h, docs.Order), s => s.Settled.Period == Dec1);
        Assert.Equal(december, settled.Recorded.CommandId);
        Assert.Single(h.Kernel.Journal, e => e.Entry.PostingDate == Dec(31) && e.Entry.Lines.Any(l => l.Ledger is null && l.Account == MaterialCost && l.CostObject == ProductionRef(docs.Order)));
    }

    // --- MF296 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF296_two_notices_in_two_months_are_applied_first_and_then_each_month_is_settled_once_oldest_first()
    {
        // [SCENARIO] MF296
        var (h, docs) = Mf117Givens(CreateV4());
        var gr2 = Gr2(h);
        var before = LastSequence(h.Kernel);
        var difference = Balance(h.Kernel, PriceDifference);
        h.StopProduction();

        h.Run(MatchInvoice(V1, "R-2", Nov(20), gr2, 1, 10m, 8.50m));
        var charge = h.Run(ChargeInvoice(V4, "V4-3", Dec(7), gr2, 1, 2.00m));

        // E95 as MF138's test reads it: after the inventory worker 4020's balance is unchanged (the charge's 2.00 is on R/PLANT's
        // layer; see the report: the invoice itself posts 4020 +2.00 and the worker moves it). MO-1's takes reach WIP:
        // 2.50 dated 20 Nov and 1.00 dated 7 Dec.
        Assert.Single(Emitted<PurchaseInvoicePosted>(charge));
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference) - difference);
        var takes = h.Kernel.Journal.Where(e => e.Sequence > before && e.Entry.DocumentNo is { } no && no.StartsWith("CA-", StringComparison.Ordinal)).ToArray();
        Assert.Equal(new[] { L(Wip, 3.50m) }, CaNetSince(h.Kernel, before, Wip));
        Assert.Equal(
            new[] { (Nov(20), 2.50m), (Dec(7), 1.00m) },
            takes.Select(e => (e.Entry.PostingDate, e.Entry.Lines.Where(l => l.Ledger is null && l.Account == Wip && l.CostObject == ProductionRef(docs.Order)).Sum(l => l.Amount.Amount))).Where(x => x.Item2 != 0m).OrderBy(x => x.PostingDate).ToArray());
        Assert.DoesNotContain(Settlements(h, docs.Order), s => s.Settled.Period == Dec1);
        var log = h.Kernel.Log.Count;

        h.StartProduction();

        var runs = NoticeRuns(h, docs.Order).Where(e => IndexOf(h, e) >= log).ToArray();
        Assert.NotEmpty(runs);
        var settlements = Settlements(h, docs.Order).Where(s => IndexOf(h, s.Recorded) >= log).ToArray();
        // November again, then December; no settlement between the notice runs.
        Assert.Equal(new[] { Nov1, Dec1 }, settlements.Select(s => s.Settled.Period).ToArray());
        Assert.True(runs.Max(e => IndexOf(h, e)) < settlements.Min(s => IndexOf(h, s.Recorded)), "A settlement was sent before both notices were applied.");
        var november = AssertWorkerSettled(h, docs.Order, Nov1);
        var december = AssertWorkerSettled(h, docs.Order, Dec1);
        Assert.Equal(Sorted([L(MaterialCost, 2.50m), L(Wip, -2.50m)]), NetOfCommand(h, november));
        Assert.All(EntriesOf(h, november), e => Assert.Equal(Nov(30), e.Entry.PostingDate));
        Assert.Equal(Sorted([L(MaterialCost, 1.00m), L(Wip, -1.00m)]), NetOfCommand(h, december));
        Assert.All(EntriesOf(h, december), e => Assert.Equal(Dec(31), e.Entry.PostingDate));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));

        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Nov1))));
        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Dec1))));
    }

    // --- MF297 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF297_a_settlement_refused_period_not_open_stays_pending_and_is_sent_again_on_period_reopened()
    {
        // [SCENARIO] MF297
        var (h, docs) = Mf117Givens();
        var before = LastSequence(h.Kernel);
        h.Stop();
        h.Run(Pi2(h, Dec(5)));
        h.Run(new ClosePeriod(Id(), Nov1));
        h.Run(new SoftClosePeriod(Id(), Dec1, ["cost.adjust", "production.adjust-cost"]));
        var attemptsBefore = h.ProductionAttempts.Count;

        h.Start();

        // The workers' batches commit as in MF294.
        var batches = h.Kernel.Journal.Where(e => e.Sequence > before && e.Entry.DocumentNo is { } no && no.StartsWith("CA-", StringComparison.Ordinal)).ToArray();
        Assert.Equal(Sorted([L(InventoryAccount, -2.50m, R, Plant), L(Wip, 2.50m)]), Net(batches, InventoryAccount, Wip));
        Assert.All(batches, e => Assert.Equal(Dec(5), e.Entry.PostingDate));
        Assert.Equal(Inbox(h, docs.Order)!.Counter, Inbox(h, docs.Order)!.Applied);

        // The December settlement is refused period.soft-closed (outcome PeriodNotOpen) and returned with its error; nothing is settled.
        var expected = ExpectedId(h, docs.Order, Dec1);
        // One refused attempt per wake-up of MO-1, all with the same id (spec as clarified in ed44b9d8).
        var refusals = h.ProductionAttempts.Skip(attemptsBefore).Where(a => a.CommandId == expected).ToArray();
        Assert.NotEmpty(refusals);
        Assert.All(refusals, refused =>
        {
            Assert.Equal((Company, docs.Order, CostBatchOutcome.PeriodNotOpen), (refused.Company, refused.OrderNo, refused.Outcome));
            Assert.Equal("period.soft-closed", refused.Error?.Code);
        });
        Assert.DoesNotContain(Settlements(h, docs.Order), s => s.Settled.Period == Dec1);
        Assert.Empty(EntriesOf(h, expected));

        // MO-1 stays pending: the blocker lists it for December, and the record offers December.
        Assert.True(PendingOf(h, docs.Order)?.Pending);
        var blocker = CloseBlocker(h, Dec1, "production.variance-unsettled", docs.Order);
        Assert.True(blocker is not null, "production.variance-unsettled must list MO-1 for December.");
        Assert.Equal("2026-12", Arg(blocker, "period"));
        var record = await ProductionWeb.ProductionWebKit.RecordAsync(h.Kernel, "production-order", docs.Order, Dec(10));
        Assert.Equal("2026-12-01", ProductionWeb.ProductionWebKit.Opt(record, "variancesUnsettledFrom"));

        // period.reopened: the worker settles December as MF294, with the same id.
        h.Run(new ReopenPeriod(Id(), Dec1));

        var december = AssertWorkerSettled(h, docs.Order, Dec1);
        Assert.Equal(expected, december);
        Assert.Equal(Sorted([L(MaterialCost, 2.50m), L(Wip, -2.50m)]), NetOfCommand(h, december));
        Assert.All(EntriesOf(h, december), e => Assert.Equal(Dec(31), e.Entry.PostingDate));
        Assert.False(PendingOf(h, docs.Order)?.Pending ?? false);
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));
    }

    // --- MF298 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF298_a_reopened_order_waits_and_its_next_close_settles_December_with_the_same_id()
    {
        // [SCENARIO] MF298
        var (h, docs) = Mf117Givens();
        h.Run(ReopenOrder(docs.Order, Dec(3)));
        Assert.Equal(ProductionOrderStatus.Released, Order(h.Kernel, docs.Order)!.Status);
        var before = LastSequence(h.Kernel);
        var settled = Settlements(h, docs.Order).Length;
        var commands = SettleCommands(h, docs.Order).Length;

        h.Run(Pi2(h, Dec(5)));

        Assert.Equal(ProductionOrderStatus.Released, Order(h.Kernel, docs.Order)!.Status);
        Assert.Equal(Sorted([L(InventoryAccount, -2.50m, R, Plant), L(Wip, 2.50m)]), CaNetSince(h.Kernel, before, InventoryAccount, Wip));
        Assert.Equal(settled, Settlements(h, docs.Order).Length);
        Assert.Equal(commands, SettleCommands(h, docs.Order).Length);
        Assert.True(PendingOf(h, docs.Order)?.Pending);

        h.Run(CloseOrder(docs.Order, Dec(6)));

        var december = AssertWorkerSettled(h, docs.Order, Dec1);
        Assert.Equal(Sorted([L(MaterialCost, 2.50m), L(Wip, -2.50m)]), NetOfCommand(h, december));
        Assert.All(EntriesOf(h, december), e => Assert.Equal(Dec(31), e.Entry.PostingDate));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));
        Assert.False(PendingOf(h, docs.Order)?.Pending ?? false);
    }

    // --- MF299 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF299_a_late_notice_on_a_closed_actual_cost_order_reaches_its_output_and_sends_no_settlement()
    {
        // [SCENARIO] MF299: MF103 (G-K before MP-6, K's BOM V2 tolerating 150%, MO-2 closed 6 Nov); the late part-C notice is
        // MF117's PI-2 on GR-2 under rule 2, 5 Dec: MO-2 took 5 of L-R1's 10, so its share is 2.50.
        var h = NewHarness([LateCostRule(2, Nov(1)), .. KTolerances(150m, 150m)]);
        var docs = GK(h, secondOutput: false);
        h.Run(CloseOrder(docs.Order, Nov(6)));
        Assert.Equal(50.00m, OutputLine(h.Kernel, docs.Order).Attributed.Total);
        var before = LastSequence(h.Kernel);

        h.Run(Pi2(h, Dec(5)));

        var inbox = Inbox(h, docs.Order);
        Assert.True(inbox is not null && inbox.Counter > 0 && inbox.Applied == inbox.Counter, "The notice must reach MO-2 and be applied.");
        Assert.Equal(52.50m, OutputLine(h.Kernel, docs.Order).Attributed.Total);
        Assert.Equal(Sorted([L(InventoryAccount, -2.50m, R, Plant), L(FinishedGoods, 2.50m, K, Plant)]), CaNetSince(h.Kernel, before, InventoryAccount, FinishedGoods));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));
        Assert.Empty(SettleCommands(h, docs.Order));
        Assert.Empty(Settlements(h, docs.Order));
        Assert.Null(PendingOf(h, docs.Order));
        Assert.DoesNotContain(h.Kernel.Log, e => e.Stream == ProductionStreams.VariancePending(Company, docs.Order));
    }

    // --- MF300 (property) -----------------------------------------------------------------------------------------------------

    private enum LateCost
    {
        PriceDifference,
        Charge,
        Credit,
    }

    private static readonly DateOnly FirstLate = Nov(6);

    private static Gen<(int CloseDay, bool Second, (LateCost Kind, int Day, int Cents)[] Costs)> Histories =>
        Gen.Select(
            Gen.Int[6, 30],
            Gen.Bool,
            Gen.Select(Gen.Int[0, 2].Select(i => (LateCost)i), Gen.Int[0, 86], Gen.Int[1, 900]).Array[1, 6]);

    [Fact]
    public void MF300_property_late_costs_on_closed_orders_leave_no_closed_order_unsettled_without_a_pass()
    {
        // [SCENARIO] MF300, over price differences (rule 2), landed-cost charges and their credit memos on GR-2 (L-R1), in any
        // order and dated from 6 Nov to 31 Jan, every period open, no period-end pass. Fixed overhead reductions and cycle
        // notices are not generated (see the report).
        Histories.Sample(
            history =>
            {
                var (closeDay, second, costs) = history;
                var h = NewHarness(LateCostRule(2, Nov(1)), CreateV4());
                var gr2 = Gr2(h);
                var orders = new List<string> { GMo1(h).Order };
                if (second)
                {
                    var o = OrderNo(h.Run(CreateOrder(T, 2m, Nov(2))));
                    h.Run(Release(o, Nov(2)));
                    h.Run(Consume(o, Nov(5), Comp(3, 1m, lot: "L-R1")));
                    h.Run(Output(o, Nov(5), 2m, lot: "T-2"));
                    orders.Add(o);
                }

                foreach (var o in orders)
                {
                    h.Run(CloseOrder(o, Nov(closeDay)));
                }

                var invoiced = false;
                var charged = 0m;
                var lastCharge = FirstLate;
                var n = 0;
                foreach (var (kind, day, cents) in costs)
                {
                    var date = FirstLate.AddDays(day);
                    n++;
                    switch (kind)
                    {
                        case LateCost.PriceDifference when !invoiced:
                            // 8.00 ± up to 4.50 per unit, never 8.00 itself.
                            var price = 8.00m + ((cents % 2 == 0 ? 1 : -1) * Math.Max(0.01m, cents % 450 / 100m));
                            h.Run(MatchInvoice(V1, "R-2", date, gr2, 1, 10m, price));
                            invoiced = true;
                            break;
                        case LateCost.Charge:
                            h.Run(ChargeInvoice(V4, $"V4-{n}", date, gr2, 1, cents / 100m));
                            charged += cents / 100m;
                            lastCharge = date > lastCharge ? date : lastCharge;
                            break;
                        case LateCost.Credit when charged > 0m:
                            var credit = Math.Min(charged, cents / 100m);
                            h.Run(ChargeCredit(V4, $"V4-C{n}", date > lastCharge ? date : lastCharge, gr2, 1, credit));
                            charged -= credit;
                            break;
                    }
                }

                foreach (var o in orders)
                {
                    Assert.Equal(ProductionOrderStatus.Closed, Order(h.Kernel, o)!.Status);
                    var cost = CostOf(h.Kernel, o)!;
                    var settlements = h.Kernel.State<ProductionVarianceState>(ProductionStreamsM2.Variance(Company, o));
                    foreach (var m in new[] { Nov1, Dec1, Jan(1) })
                    {
                        Assert.False(ProductionVariances.Unsettled(cost, settlements, m), $"{o} is unsettled for {m:yyyy-MM}.");
                        Assert.Null(CloseBlocker(h, m, "production.variance-unsettled", o));
                    }

                    Assert.False(PendingOf(h, o)?.Pending ?? false);
                    Assert.Equal(0m, WipOf(h.Kernel, o));

                    // One settlement per month after all costs posts the outputs' cumulative variances: per type and in total.
                    var outputs = cost.Outputs.Where(x => !x.Reversed).ToArray();
                    var types = Enum.GetValues<VarianceType>();
                    for (var i = 0; i < types.Length; i++)
                    {
                        Assert.Equal(outputs.Sum(x => Variance(x, types[i])), ByOrder(h.Kernel, VarianceAccounts[i], o));
                    }
                }

                foreach (var entry in h.Kernel.Journal)
                {
                    Assert.Equal(0m, entry.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount));
                }
            },
            iter: 10,
            threads: 1,
            print: x => $"close {x.CloseDay} Nov, second {x.Second}: " + string.Join(" ", x.Costs.Select(c => $"{c.Kind}@+{c.Day}:{c.Cents}")));
    }

    // --- MF301 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF301_simulating_the_notice_run_and_the_settlement_previews_both_and_writes_nothing()
    {
        // [SCENARIO] MF301
        var (h, docs, n) = Mf301State();
        var footprint = Footprint(h.Kernel);
        var cost = KernelJson.Canonical(CostOf(h.Kernel, docs.Order));
        var inbox = Inbox(h, docs.Order);
        var fingerprint = ProductionVariances.Fingerprint(CostOf(h.Kernel, docs.Order)!, Dec1);
        Assert.False(PendingOf(h, docs.Order)?.Pending ?? false);

        var plan = new CommandPlan(Id(), [new AdjustProductionCost(Id(), docs.Order, Sources: new CostNoticeRun(n, n)), SettleVariances(docs.Order, Dec1)]);
        var simulated = h.Kernel.Simulate(TestContexts.Default, plan);

        Assert.True(simulated.Succeeded, $"The plan must simulate: {KernelJson.Canonical(simulated.Errors)}");
        Assert.False(simulated.Committed);
        Assert.Equal(2, simulated.Steps.Count);
        var applied = Assert.Single(simulated.Steps[0].Events.Select(e => e.Event).OfType<ProductionCostApplied>());
        Assert.Equal((docs.Order, (long?)n, (long?)n, (string?)null), (applied.OrderNo, applied.FromNotice, applied.ToNotice, applied.DocumentNo));
        Assert.Empty(simulated.Steps[0].JournalEntries);
        var settlement = simulated.Steps[1];
        Assert.Single(settlement.Events.Select(e => e.Event).OfType<ProductionVariancesSettled>(), s => s.OrderNo == docs.Order && s.Period == Dec1);
        Assert.Equal(
            Sorted([L(MaterialCost, 2.50m), L(Wip, -2.50m)]),
            Sorted(settlement.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).GroupBy(l => l.Account).Select(g => L(g.Key, g.Sum(l => l.Amount.Amount))).Where(x => x.Amount != 0m)));
        Assert.All(settlement.JournalEntries, e => Assert.Equal(Dec(31), e.PostingDate));
        Assert.All(settlement.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == Wip), l => Assert.Equal(ProductionRef(docs.Order), l.CostObject));
        Assert.Contains(settlement.Numbers, x => x.Series == InventoryNumberSeries.CostAdjustment);

        // Nothing written.
        Assert.Equal(footprint, Footprint(h.Kernel));
        Assert.Equal(cost, KernelJson.Canonical(CostOf(h.Kernel, docs.Order)));
        Assert.Equal(inbox, Inbox(h, docs.Order));
        Assert.Equal(fingerprint, ProductionVariances.Fingerprint(CostOf(h.Kernel, docs.Order)!, Dec1));
        Assert.NotNull(CloseBlocker(h, Dec1, "production.cost-pending", docs.Order));
        Assert.False(PendingOf(h, docs.Order)?.Pending ?? false);
    }

    // --- MF302 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF302_a_persons_adjust_cost_applies_the_notice_and_the_worker_then_settles_December()
    {
        // [SCENARIO] MF302 (clarified: sources {n, n}, the unapplied notice): the person's command goes through the kernel as the
        // REST adapter sends it (TestContexts.Default, a person); the production worker handles only its production.cost-applied.
        var (h, docs, n) = Mf301State();
        var person = new AdjustProductionCost(Id(), docs.Order, Sources: new CostNoticeRun(n, n));

        var result = h.Kernel.Execute(TestContexts.Default, CommandPlan.Of(person));

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        Assert.Equal(Inbox(h, docs.Order)!.Counter, Inbox(h, docs.Order)!.Applied);
        Assert.DoesNotContain(Settlements(h, docs.Order), s => s.Settled.Period == Dec1);
        var applied = Assert.Single(h.Kernel.Log, e => e.CommandId == person.CommandId && e.Event is ProductionCostApplied);
        h.MarkProductionDelivered();

        var attempts = await h.Production.HandleAsync(applied, Ct);
        h.Quiesce();

        var december = AssertWorkerSettled(h, docs.Order, Dec1);
        var attempt = Assert.Single(attempts);
        Assert.Equal((december, CostBatchOutcome.Committed), (attempt.CommandId, attempt.Outcome));
        Assert.Null(attempt.Error);
        Assert.Equal(Sorted([L(MaterialCost, 2.50m), L(Wip, -2.50m)]), NetOfCommand(h, december));
        Assert.All(EntriesOf(h, december), e => Assert.Equal(Dec(31), e.Entry.PostingDate));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));
        Assert.False(PendingOf(h, docs.Order)?.Pending ?? false);
    }

    // --- MF303 --------------------------------------------------------------------------------------------------------------

    /// <summary>A kernel that crashes the worker when it sends <c>production.settle-variances</c>; everything else goes through.</summary>
    private sealed class CrashBeforeSettlement(IKernel inner) : IKernel
    {
        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            plan.Commands.Any(c => c is SettleProductionVariances) ? throw new InvalidOperationException("crash") : inner.SimulateAsync(context, plan, cancellationToken);

        public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            plan.Commands.Any(c => c is SettleProductionVariances) ? throw new InvalidOperationException("crash") : inner.ExecuteAsync(context, plan, cancellationToken);
    }

    [Fact]
    public async Task MF303_a_crash_between_the_notice_run_and_the_settlement_still_settles_December_once_on_restart()
    {
        // [SCENARIO] MF303
        var (reference, _, _) = Mf294();
        var (h, docs, n) = Mf301State();
        var sender = NoticeSender(h, docs.Order);
        h.MarkProductionDelivered();

        // The worker commits the notice run, then crashes as it sends the settlement.
        var crashing = new ProductionCostingWorker(new CrashBeforeSettlement(h.Kernel), h.Kernel, Tenant) { Explain = h.Kernel.Explainer() };
        try
        {
            await crashing.HandleAsync(sender, Ct);
        }
        catch (InvalidOperationException)
        {
            // The crash.
        }

        Assert.Equal(Inbox(h, docs.Order)!.Counter, Inbox(h, docs.Order)!.Applied);
        Assert.DoesNotContain(Settlements(h, docs.Order), s => s.Settled.Period == Dec1);
        var run = NoticeRuns(h, docs.Order).Last();
        var log = h.Kernel.Log.Count;

        // Restart: a fresh worker handles the notice's cost.applied and MO-1's production.cost-applied again.
        var restarted = new ProductionCostingWorker(h.Kernel, h.Kernel, Tenant) { Explain = h.Kernel.Explainer() };
        var attempts = new List<ProductionCostBatchAttempt>();
        attempts.AddRange(await restarted.HandleAsync(sender, Ct));
        attempts.AddRange(await restarted.HandleAsync(run, Ct));

        // The notice run is not committed again (a duplicate, or not sent); December is settled once.
        Assert.Single(NoticeRuns(h, docs.Order), e => ((ProductionCostApplied)e.Event).FromNotice == n);
        Assert.DoesNotContain(h.Kernel.Log.Skip(log), e => e.Event is ProductionCostApplied);
        var december = AssertWorkerSettled(h, docs.Order, Dec1);
        Assert.Single(attempts, a => a.CommandId == december && a.Outcome == CostBatchOutcome.Committed);
        Assert.All(attempts.Where(a => a.CommandId != december), a => Assert.Equal(CostBatchOutcome.Duplicate, a.Outcome));
        Assert.Single(Settlements(h, docs.Order), s => s.Settled.Period == Dec1);
        Assert.Equal(reference.Values(), h.Values());
    }

    // --- MF304 --------------------------------------------------------------------------------------------------------------

    /// <summary>MF304's givens: MO-1 released (the release row applied), then the workers stopped; MP-1 (3 Nov) and MP-2 (4 Nov).</summary>
    private static (ManufacturingHarness H, string Order, RecordedEvent Mp1, RecordedEvent Mp2) Mf304Givens(bool stopProduction)
    {
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        Assert.NotNull(CostOf(h.Kernel, order));
        h.StopCosting();
        if (stopProduction)
        {
            h.StopProduction();
        }

        var mp1 = PostingNo(h.Run(Consume(order, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1"))));
        var mp2 = PostingNo(h.Run(Time(order, Nov(4), Op(10, 3.5m), Op(20, 5.5m))));
        RecordedEvent Posted(string no) => Assert.Single(h.Kernel.Log, e => e.Event is ProductionPosted p && p.DocumentNo == no);
        return (h, order, Posted(mp1), Posted(mp2));
    }

    [Fact]
    public async Task MF304_the_worker_woken_by_an_earlier_event_costs_everything_pending_in_one_batch_per_date()
    {
        // [SCENARIO] MF304
        var (reference, _, _, _) = Mf304Givens(stopProduction: false);
        var (h, order, mp1, mp2) = Mf304Givens(stopProduction: true);
        h.MarkProductionDelivered();
        var log = h.Kernel.Log.Count;

        var attempts = await h.Production.HandleAsync(mp1, Ct);

        Assert.Equal(2, attempts.Count);
        Assert.All(attempts, a =>
        {
            Assert.Equal((Company, order, CostBatchOutcome.Committed), (a.Company, a.OrderNo, a.Outcome));
            Assert.Equal(ProductionCostingWorker.BatchCommandId(Tenant, Company, order, a.FromVersion, a.ToVersion), a.CommandId);
            Assert.Null(a.Error);
        });
        Assert.True(attempts[0].ToVersion < attempts[1].FromVersion, "The 3 Nov rows come before the 4 Nov rows.");
        var batches = attempts.Select(a => Assert.Single(h.Kernel.Log.Skip(log), e => e.CommandId == a.CommandId && e.Event is ProductionCostApplied)).Select(e => (ProductionCostApplied)e.Event).ToArray();
        Assert.Equal(new[] { Nov(3), Nov(4) }, batches.Select(b => b.BatchDate).ToArray());
        Assert.Equal(reference.Values(), h.Values());

        var after = h.Kernel.Log.Count;
        Assert.Empty(await h.Production.HandleAsync(mp2, Ct));
        Assert.Equal(after, h.Kernel.Log.Count);
        Assert.Equal(reference.Values(), h.Values());
    }
}
