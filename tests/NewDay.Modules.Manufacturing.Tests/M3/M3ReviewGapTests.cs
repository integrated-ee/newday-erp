using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The gaps the code review of PR #520 found (errata E36–E41): a goods match and a charge on one invoice (M1), per-group
/// variance accounts and period deltas of standard co-products (M2), reversing a charged receipt (M3), changing a
/// co-product order's batches (M4), a credit memo keeps its original's rule (M5), and the minor refusals.
/// </summary>
public sealed class M3ReviewGapTests
{
    private const string GoodsMaterialCost = "4152";
    private const string GoodsLabourEfficiency = "4154";

    private static StockMovementRow[] RowsOf(InMemoryKernel kernel, string item, string location, string documentNo) =>
        [.. Enumerable.Range(1, (int)StockVersion(kernel, item, location)).Select(v => Movement(kernel, item, location, v)!).Where(m => m.DocumentNo == documentNo)];

    private static decimal PoolOrLayers(InMemoryKernel kernel, string item, string location, CostingMethod method) =>
        method == CostingMethod.Average
            ? CostStateOf(kernel, item, location)?.PoolValue ?? 0m
            : LayersOf(kernel, item, location).Sum(l => l.BaseLeft + l.RevaluationLeft);

    private static Command[] Rule(int rule) => rule == 2 ? [LateCostRule(2, Nov(1))] : [];

    private static string ItemFor(CostingMethod method) => method == CostingMethod.Average ? Glue : Paste;

    private static CreateItem ItemCommand(CostingMethod method) =>
        Item(ItemFor(method), method == CostingMethod.Average ? "Glue" : "Paste", "KG", Goods, method);

    /// <summary>A PO from V1 of <paramref name="lines"/> lines of 10 × 1.00 at PLANT received on 1 Dec; the receipt number.</summary>
    private static string Receive10(ManufacturingHarness h, string item, int lines = 1)
    {
        var po = No(h.Run(Po(V1, Dec(1), Plant, [.. Enumerable.Range(0, lines).Select(_ => PoLine(item, 10m, 1.00m))])), "PO");
        h.Run(IssuePo(po));
        return No(h.Run(Receive(po, Dec(1), [.. Enumerable.Range(1, lines).Select(l => RcLine(l, 10m))])), "GR");
    }

    private sealed record Totals(decimal Stock, decimal Cogs, decimal Difference)
    {
        public static Totals Of(InMemoryKernel kernel, string item) =>
            new(StockBalance(kernel, InventoryAccount, item, Plant), Balance(kernel, ManufacturingTestData.Cogs), Balance(kernel, PriceDifference));

        public Totals Minus(Totals other) => new(Stock - other.Stock, Cogs - other.Cogs, Difference - other.Difference);
    }

    // --- M1: a goods match and a charge on one invoice ---------------------------------------------------------------------

    [Theory]
    [InlineData(CostingMethod.Fifo, 1, 4.20, 0.80, 2.00)]
    [InlineData(CostingMethod.Fifo, 2, 4.20, 2.80, 0.00)]
    [InlineData(CostingMethod.Average, 1, 4.20, 0.00, 2.80)]
    [InlineData(CostingMethod.Average, 2, 4.20, 2.80, 0.00)]
    public void M1_a_price_difference_and_a_charge_on_the_same_receipt_line_are_both_costed(CostingMethod method, int rule, double stock, double cogs, double difference)
    {
        // Erratum E36. Receipt 10 × 1.00, 4 sold; one invoice matches the line at 1.50 (D 5.00) and charges freight 2.00
        // on it. On hand 6 of 10: D's provisional share 3.00 and the charge's 1.20 stay in stock either way. Rule 2 (and
        // FIFO's layer for the charge under either rule) forwards the taken 4/10 to COGS (2.00 and 0.80); rule 1 leaves
        // D's taken share on 4020, and on an average item the charge's taken share too (MF134).
        var item = ItemFor(method);
        var h = NewHarness([.. Rule(rule), ItemCommand(method)]);
        var receipt = Receive10(h, item);
        ShipLot(h, C1, item, 4m, null, Dec(2));
        var before = Totals.Of(h.Kernel, item);

        var invoice = h.RunSimulated(new PostPurchaseInvoice(Id(), V1, "X-1", Dec(5), Dec(5),
        [
            new PurchaseLine("Goods", 10m, 1.50m, Account: null, ReceiptNo: receipt, ReceiptLineNo: 1),
            new PurchaseLine("Freight", 1m, 2.00m, Account: null).WithCharge(receipt, 1),
        ]));

        var rows = RowsOf(h.Kernel, item, Plant, No(invoice, PiSeries));
        Assert.Equal(new[] { StockMovementKind.PriceDifference, M3PendingMembers.LandedCost }.Order(), rows.Select(r => r.Kind).Order());
        Assert.All(rows, r => Assert.Equal(rule, r.RuleOf() ?? 1));
        Assert.Equal(new Totals((decimal)stock, (decimal)cogs, (decimal)difference), Totals.Of(h.Kernel, item).Minus(before));
        Assert.Equal(PoolOrLayers(h.Kernel, item, Plant, method), StockBalance(h.Kernel, InventoryAccount, item, Plant));
        EveryEntryBalances(h.Kernel);

        var values = h.Values();
        h.Redeliver();
        h.Redeliver(freshWorkers: true);
        Assert.Equal(values, h.Values());

        // The credit memo of the invoice takes both back.
        h.RunSimulated(new PostPurchaseCreditMemo(Id(), No(invoice, PiSeries), Dec(8)));
        Assert.Equal(new Totals(0m, 0m, 0m), Totals.Of(h.Kernel, item).Minus(before));
        Assert.Equal(PoolOrLayers(h.Kernel, item, Plant, method), StockBalance(h.Kernel, InventoryAccount, item, Plant));
    }

    [Theory]
    [InlineData(CostingMethod.Fifo, 1)]
    [InlineData(CostingMethod.Fifo, 2)]
    [InlineData(CostingMethod.Average, 1)]
    [InlineData(CostingMethod.Average, 2)]
    public void M1_the_charge_on_another_receipt_line_of_the_same_stream_is_costed_with_the_match(CostingMethod method, int rule)
    {
        // Erratum E36. Lines 1 and 2 of one receipt, 10 × 1.00 each; 14 sold (FIFO: all of line 1, 4 of line 2). The
        // invoice matches line 1 at 1.50 (D 5.00) and charges 2.00 on line 2.
        var item = ItemFor(method);
        var h = NewHarness([.. Rule(rule), ItemCommand(method)]);
        var receipt = Receive10(h, item, lines: 2);
        ShipLot(h, C1, item, 14m, null, Dec(2));
        var before = Totals.Of(h.Kernel, item);

        var invoice = h.RunSimulated(new PostPurchaseInvoice(Id(), V1, "X-2", Dec(5), Dec(5),
        [
            new PurchaseLine("Goods", 10m, 1.50m, Account: null, ReceiptNo: receipt, ReceiptLineNo: 1),
            new PurchaseLine("Freight", 1m, 2.00m, Account: null).WithCharge(receipt, 2),
        ]));

        var rows = RowsOf(h.Kernel, item, Plant, No(invoice, PiSeries));
        Assert.Equal(new[] { StockMovementKind.PriceDifference, M3PendingMembers.LandedCost }.Order(), rows.Select(r => r.Kind).Order());
        var delta = Totals.Of(h.Kernel, item).Minus(before);
        Assert.Equal(7.00m, delta.Stock + delta.Cogs + delta.Difference);
        Assert.True(delta.Cogs >= 0m && delta.Stock >= 0m, $"{delta}");
        if (rule == 2)
        {
            Assert.Equal(0m, delta.Difference);
        }

        if (method == CostingMethod.Fifo && rule == 2)
        {
            // Line 1's layer is gone: D 5.00 to COGS; line 2's layer had 4 of 10 taken: 0.80 to COGS, 1.20 stays.
            Assert.Equal(new Totals(1.20m, 5.80m, 0m), delta);
        }

        Assert.Equal(PoolOrLayers(h.Kernel, item, Plant, method), StockBalance(h.Kernel, InventoryAccount, item, Plant));
        var values = h.Values();
        h.Redeliver(freshWorkers: true);
        h.Redeliver(freshWorkers: true);
        Assert.Equal(values, h.Values());

        h.Run(new PostPurchaseCreditMemo(Id(), No(invoice, PiSeries), Dec(8)));
        Assert.Equal(new Totals(0m, 0m, 0m), Totals.Of(h.Kernel, item).Minus(before));
    }

    // --- M2: standard co-products in different groups ------------------------------------------------------------------------

    [Fact]
    public void M2_each_co_products_variance_posts_to_its_own_groups_accounts_and_December_settles_only_Decembers_change()
    {
        // Erratum E37 (decision 29). GRADE-B is in GOODS, whose manufacturing setup has its own material cost (4152) and
        // labour efficiency (4154) accounts. SORT 6 h instead of 5 (tolerance 100%): labour efficiency 43.00 shared by
        // sales value, settled for November. A late charge of 355.00 on GR-20 dated 3 Dec raises each grade's material
        // cost variance by its share (B 90.00, the others 265.00); December's settlement posts only that change.
        var h = TimberHarness(
            new TimberBom(GradesMethod: CostingMethod.Standard, SortTolerance: 100m, GradeBGroup: Goods),
            Account(GoodsMaterialCost, "Materjali hinna hälve (kaubad)"),
            Account(GoodsLabourEfficiency, "Tööjõu efektiivsuse hälve (kaubad)"),
            new SetManufacturingPostingSetup(Id(), Goods, Wip, MaterialUsage, GoodsMaterialCost, LabourRate, GoodsLabourEfficiency, MachineRate, MachineEfficiency, OverheadVariance, SubcontractingVariance, CostDifference, AbnormalLoss));
        var docs = Timber(h, throughStep: 2, new TimberRun(SortHours: 6m));
        var efficiency = Grades.Select(g => Variance(LineOf(h.Kernel, docs.Mo20, g), VarianceType.LabourEfficiency)).ToArray();
        Assert.Equal(Cumulative(43.00m, [800m, 900m, 800m, 750m, 300m]), efficiency);

        var november = h.RunSimulated(SettleVariances(docs.Mo20, Nov1));

        var nov = november.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Equal(efficiency[1], nov.Where(l => l.Account == GoodsLabourEfficiency).Sum(l => l.Amount.Amount));
        Assert.Equal(efficiency.Sum() - efficiency[1], nov.Where(l => l.Account == LabourEfficiency).Sum(l => l.Amount.Amount));
        Assert.Equal(-43.00m, nov.Where(l => l.Account == Wip).Sum(l => l.Amount.Amount));
        var materialBefore = Grades.Select(g => Variance(LineOf(h.Kernel, docs.Mo20, g), VarianceType.MaterialCost)).ToArray();

        h.Run(ChargeInvoice(V4, "V4-D", Dec(3), docs.Gr20, 1, 355.00m));
        var changed = Grades.Select((g, i) => Variance(LineOf(h.Kernel, docs.Mo20, g), VarianceType.MaterialCost) - materialBefore[i]).ToArray();
        Assert.Equal(new[] { 80.00m, 90.00m, 80.00m, 75.00m, 30.00m }, changed);
        Assert.Equal(efficiency, Grades.Select(g => Variance(LineOf(h.Kernel, docs.Mo20, g), VarianceType.LabourEfficiency)).ToArray());

        var december = h.RunSimulated(SettleVariances(docs.Mo20, Dec1));

        var dec = december.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Equal(90.00m, dec.Where(l => l.Account == GoodsMaterialCost).Sum(l => l.Amount.Amount));
        Assert.Equal(265.00m, dec.Where(l => l.Account == MaterialCost).Sum(l => l.Amount.Amount));
        Assert.Equal(-355.00m, dec.Where(l => l.Account == Wip).Sum(l => l.Amount.Amount));
        Assert.DoesNotContain(dec, l => l.Account is LabourEfficiency or GoodsLabourEfficiency);
        Assert.All(december.JournalEntries, e => Assert.Equal(Dec(31), e.PostingDate));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo20));
    }

    // --- M3: reversing a charged receipt ---------------------------------------------------------------------------------------

    [Fact]
    public void M3_a_charged_receipt_is_reversed_only_after_its_charge_is_credited()
    {
        // Erratum E38.
        var h = TimberHarness();
        var docs = Timber(h, throughStep: 1);
        var invoice = No(h.Run(ChargeInvoice(V4, "V4-R", Nov(2), docs.Gr20, 1, 355.00m)), PiSeries);

        Error(h.Refuse(new ReversePurchaseReceipt(Id(), docs.Gr20, Nov(3))), "purchase.receipt-charged-uncredited");

        h.Run(ChargeCredit(V4, "V4-RC", Nov(3), docs.Gr20, 1, 355.00m));
        h.RunSimulated(new ReversePurchaseReceipt(Id(), docs.Gr20, Nov(4)));

        Assert.Equal((0m, 0m), Position(h.Kernel, Mix, Plant));
        Assert.Equal(0m, StockBalance(h.Kernel, InventoryAccount, Mix, Plant));
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference, Vendor(V4)));

        // The whole charging invoice can no longer be credited: its charge is credited and its receipt reversed.
        var whole = h.Refuse(new PostPurchaseCreditMemo(Id(), invoice, Nov(5)));
        Assert.NotEmpty(whole.Errors);
        Assert.All(whole.Errors, e => Assert.False(e.Code.StartsWith("kernel.", StringComparison.Ordinal), $"A typed refusal, not {e.Code}."));
    }

    // --- M4: changing a co-product order --------------------------------------------------------------------------------------

    [Fact]
    public void M4_a_co_product_order_changes_its_batches_not_its_quantity()
    {
        // Erratum E39.
        var h = TimberHarness();
        Timber(h, throughStep: 1, new TimberRun(WithM2: true));
        var po = No(h.Run(Po(V1, Nov(1), Plant, PoLine(Mix, 10m, 300.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Nov(1), RcLine(1, 10m, "M-3")));
        var order = OrderNo(h.Run(CoOrder(GradeA, 2m, Nov(2))));
        h.Run(Release(order, Nov(2)));

        var quantity = Error(h.Refuse(new ChangeProductionOrder(Id(), order, Nov(3), Quantity: 5m)), "production.co-product-quantity");
        Assert.Equal("quantity", quantity.Field);

        h.RunSimulated(new ChangeProductionOrder(Id(), order, Nov(3)).WithBatches(3m));

        var state = Order(h.Kernel, order)!;
        Assert.Equal(3m, state.Batches);
        Assert.Equal(new[] { 6.0m, 9.0m, 12.0m, 15.0m, 18.0m, 3.0m }, state.Outputs.Select(o => o.PlannedQuantity).ToArray());
        Assert.Equal(30m, Assert.Single(state.Components).ExpectedQuantity);
        Assert.Equal(15m, Assert.Single(state.Operations).ExpectedHours);

        // Three batches' MIX is within the allowance: no abnormal loss.
        h.Run(Consume(order, Nov(4), Comp(1, 10m, lot: "M-1"), Comp(1, 10m, lot: "M-2"), Comp(1, 10m, lot: "M-3")));
        Assert.Equal(0m, CostOf(h.Kernel, order)!.AbnormalLoss);
        Assert.Equal(0m, Balance(h.Kernel, AbnormalLoss));
        Assert.Equal(8800.00m, WipOf(h.Kernel, order));
    }

    // --- M5: a credit memo keeps its original's rule ------------------------------------------------------------------------

    [Theory]
    [InlineData(CostingMethod.Average)]
    [InlineData(CostingMethod.Fifo)]
    public void M5_a_credit_memo_dated_under_rule_2_uses_its_invoices_rule_1(CostingMethod method)
    {
        // Erratum E40. A sold-out receipt invoiced under rule 1: D 5.00 stays on 4020 (no row). Rule 2 from 10 Dec; the
        // invoice's credit memo on 12 Dec takes the 5.00 back from 4020 and leaves COGS alone.
        var item = ItemFor(method);
        var h = NewHarness(ItemCommand(method));
        var receipt = Receive10(h, item);
        ShipLot(h, C1, item, 10m, null, Dec(3));
        var before = Totals.Of(h.Kernel, item);
        var invoice = No(h.Run(MatchInvoice(V1, "S-1", Dec(5), receipt, 1, 10m, 1.50m)), PiSeries);
        Assert.Equal(new Totals(0m, 0m, 5.00m), Totals.Of(h.Kernel, item).Minus(before));

        h.Run(LateCostRule(2, Dec(10)));
        var credit = h.RunSimulated(new PostPurchaseCreditMemo(Id(), invoice, Dec(12)));

        Assert.Equal(new Totals(0m, 0m, 0m), Totals.Of(h.Kernel, item).Minus(before));
        Assert.All(RowsOf(h.Kernel, item, Plant, No(credit, PcSeries)), r => Assert.Equal(1, r.RuleOf() ?? 1));
        EveryEntryBalances(h.Kernel);
    }

    // --- minors (erratum E41) -------------------------------------------------------------------------------------------------

    [Fact]
    public void A_negative_residue_is_restated_and_given_back_by_the_reversal()
    {
        // MF279 with the invoice below the receipt price (0.50, D −5.00): SHOP's sold-out pool holds −3.00. The method
        // change restates it (1500 +3.00, 4000 −3.00) and the reversal gives it back. Built from commands, not a seeded
        // event: the event's residue is the M2 field (E19), so the reversal reads it as written.
        var h = NewHarness(LateCostRule(2, Nov(1)), Item(Glue, "Glue", "KG", Goods, CostingMethod.Average));
        var receipt = Receive10(h, Glue);
        h.Run(new PostStockTransfer(Id(), Dec(2), Plant, Shop, [new StockTransferLine(Glue, 6m)]));
        ShipLot(h, C1, Glue, 6m, null, Dec(3), Shop);
        h.Run(MatchInvoice(V1, "G-N", Dec(5), receipt, 1, 10m, 0.50m));
        Assert.Equal(-3.00m, CostStateOf(h.Kernel, Glue, Shop)!.PoolValue);

        var change = h.Run(new ChangeCostingMethod(Id(), Glue, Dec(10), CostingMethod.Fifo, OpeningValueBasis.Carrying, null));
        Assert.Equal(-3.00m, Assert.Single(Emitted<CostingMethodChanged>(change)).Streams.Single(s => s.LocationCode == Shop).Residue);
        Assert.Equal(new[] { L(InventoryAccount, 3.00m, Glue, Shop) }, NetOf(change, InventoryAccount));

        var reversed = h.RunSimulated(new ReverseCostingMethodChange(Id(), Glue, Dec(10)));

        Assert.Equal(new[] { L(InventoryAccount, -3.00m, Glue, Shop) }, NetOf(reversed, InventoryAccount));
        Assert.Equal(3.00m, NetOf(reversed, Adjustment).Sum(l => l.Amount));
        Assert.Equal(-3.00m, StockBalance(h.Kernel, InventoryAccount, Glue, Shop));
        Assert.Equal(-3.00m, CostStateOf(h.Kernel, Glue, Shop)!.PoolValue);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void An_order_allocation_with_a_bad_weight_or_item_is_refused(int which)
    {
        var h = TimberHarness();
        BomWeight[] weights = which < 0
            ? [.. Grades.Select((g, i) => new BomWeight(g, i == 2 ? -1m : 1m))]
            : [.. Grades.Select(g => new BomWeight(g, 1m)), new BomWeight("NO-SUCH-ITEM", 1m)];

        var result = h.Refuse(CoOrder(GradeA, 1m, Nov(2)).WithAllocation(new BomAllocation(AllocationMethod.Physical, Weights: weights)));

        Assert.Contains(result.Errors, e => e.Field is { } f && f.StartsWith("allocation", StringComparison.Ordinal));
    }

    [Fact]
    public void Release_refuses_a_sales_value_co_product_without_a_price_on_the_release_date()
    {
        // A version of the price list from 3 Nov lacks GRADE-D: an order released on 3 Nov cannot weigh D.
        var h = TimberHarness();
        Command[] bom =
        [
            CoBom(GradeC, V1Code, Oct(1), [Line(Mix, 1m)], [new BomOutput(GradeC, 1m), new BomOutput(GradeD, 1m)], new BomAllocation(
                AllocationMethod.SalesValue,
                PriceList:
                [
                    new BomPriceListVersion(Oct(1), [new BomPrice(GradeC, 200m), new BomPrice(GradeD, 150m)]),
                    new BomPriceListVersion(Nov(3), [new BomPrice(GradeC, 210m)]),
                ])),
            Certify(GradeC, V1Code),
        ];
        foreach (var command in bom)
        {
            h.Run(command);
        }

        var early = OrderNo(h.Run(CoOrder(GradeC, 1m, Nov(2))));
        h.Run(Release(early, Nov(2)));
        var late = OrderNo(h.Run(CoOrder(GradeC, 1m, Nov(2))));

        var error = Error(h.Refuse(Release(late, Nov(3))), "production.co-product-price-missing");

        Assert.NotNull(error.Args);
        Assert.Contains(GradeD, error.Args.Values);
    }

    [Fact]
    public void An_invoice_line_cannot_both_match_and_charge_a_receipt()
    {
        var h = TimberHarness();
        var docs = Timber(h, throughStep: 1);

        var result = h.Refuse(new PostPurchaseInvoice(Id(), V1, "X-3", Nov(20), Nov(20),
            [new PurchaseLine("Goods", 10m, 310.00m, Account: null, ReceiptNo: docs.Gr20, ReceiptLineNo: 1).WithCharge(docs.Gr20, 1)]));

        Assert.Contains(result.Errors, e => e.Field is { } f && f.StartsWith("lines[0]", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_charge_line_must_be_positive(int amount)
    {
        var h = TimberHarness();
        var docs = Timber(h, throughStep: 1);

        var result = h.Refuse(ChargeInvoice(V4, "V4-Z", Nov(20), docs.Gr20, 1, amount));

        Assert.Contains(result.Errors, e => e.Field == "lines[0].unitPrice");
    }

    [Fact]
    public void Under_rule_2_a_reversed_shipment_gets_no_share()
    {
        // GLUE 10 received, 4 shipped and the shipment reversed; the invoice at 1.50 (D 5.00) finds all 10 on hand. Any
        // share forwarded to the shipment comes back with its reversal (as MF83), so COGS nets to 0 and the pool has all 5.00.
        var h = NewHarness(LateCostRule(2, Nov(1)), Item(Glue, "Glue", "KG", Goods, CostingMethod.Average));
        var receipt = Receive10(h, Glue);
        var so = No(h.Run(new CreateSalesOrder(Id(), C1, Dec(2), Plant, [new SalesOrderLineInput(Glue, 4m, 5.00m)])), "SO");
        h.Run(new ReleaseSalesOrder(Id(), so));
        var shipment = No(h.Run(new PostSalesShipment(Id(), so, Dec(2), [new SalesShipmentLineInput(1, 4m)])), "SH");
        h.Run(new ReverseSalesShipment(Id(), shipment, Dec(3)));
        var before = Totals.Of(h.Kernel, Glue);

        h.Run(MatchInvoice(V1, "G-R", Dec(5), receipt, 1, 10m, 1.50m));

        Assert.Equal(new Totals(5.00m, 0m, 0m), Totals.Of(h.Kernel, Glue).Minus(before));
        Assert.Equal((10m, 15.00m), (CostStateOf(h.Kernel, Glue, Plant)!.PoolQuantity, CostStateOf(h.Kernel, Glue, Plant)!.PoolValue));
    }

    [Fact]
    public async Task The_BOM_record_lists_every_alternative()
    {
        var h = DoorHarness();

        var bom = await View<BomView>(h.Kernel, ManufacturingReadNames.Bom, Blank);

        Assert.Equal(new[] { Coil1000, Coil1250, Coil2000 }, bom.Versions.Select(v => Assert.Single(v.Lines).ComponentItemNo).Order(StringComparer.Ordinal));
        Assert.All(bom.Versions, v => Assert.Equal(VersionStatus.Certified, v.Status));

        // #528: multi-alternative BOM snapshot carries every alternative's stream so watchers can track all alternatives.
        var read = Assert.Single(h.Kernel.Catalog.RecordReads, r => r.Entity == ManufacturingReadNames.Bom);
        var snapshot = await read.Read(new ReadScope(TestContexts.Default.Tenant, Company, h.Kernel, h.Kernel, h.Kernel.Explainer()), Blank, Ct);
        Assert.NotNull(snapshot?.Streams);
        Assert.Equal(3, snapshot.Streams.Count);
        Assert.Equal(snapshot.Stream, snapshot.Streams[0]);

        // #528: bom-version lookup disambiguates identical version codes across alternatives via the `alternative` filter.
        var lookup = Assert.Single(h.Kernel.Catalog.Lookups, l => l.Entity == ManufacturingListNames.BomVersion);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, h.Kernel, h.Kernel, h.Kernel.Explainer());
        var all = await lookup.FilteredSearch!(scope, new LookupRequest(string.Empty, 20, new Dictionary<string, string> { ["itemNo"] = Blank }), Ct);
        Assert.Equal(3, all.Count);
        var secondAlt = bom.Versions.First(v => v.Alternative != "1").Alternative!;
        var filtered = await lookup.FilteredSearch!(scope, new LookupRequest(string.Empty, 20, new Dictionary<string, string> { ["itemNo"] = Blank, ["alternative"] = secondAlt }), Ct);
        var only = Assert.Single(filtered);
        Assert.Equal("V1", only.Id);
        Assert.Contains($"({secondAlt})", only.Label, StringComparison.Ordinal);
    }

    [Fact]
    public void Issue528_variance_settlement_refuses_missing_co_product_setup_instead_of_falling_back()
    {
        // GRADE-B is moved to NO-MFG (a product posting group with no manufacturing posting setup): settlement must refuse
        // manufacturing.setup-missing with a SetManufacturingPostingSetup next step instead of falling back to the order's setup.
        const string noMfg = "NO-MFG";
        var h = TimberHarness(
            new TimberBom(GradesMethod: CostingMethod.Standard, SortTolerance: 100m),
            new NewDay.Modules.Finance.CreateProductPostingGroup(Id(), noMfg, "No Mfg Setup"),
            new SetInventoryPostingSetup(Id(), noMfg, InventoryAccount, PriceDifference, PurchasePriceVarianceAccount: PriceDifference, StandardRevaluationAccount: PriceDifference));
        h.Run(new UpdateItem(Id(), GradeB, "Timber " + GradeB, "M3", noMfg));
        var docs = Timber(h, throughStep: 2, new TimberRun(SortHours: 6m));

        var refused = h.Refuse(SettleVariances(docs.Mo20, Nov1));
        var err = Error(refused, ManufacturingErrors.SetupMissing);
        Assert.Equal(noMfg, err.Args!["group"]);
        Assert.Equal(ManufacturingRules.Name<SetManufacturingPostingSetup>(), err.Suggestion?.Command);
    }

    [Fact]
    public void Issue528_zero_difference_invoice_records_rule_from_movement_date_not_invoice_date()
    {
        // Rule 1 on Nov 1, Rule 2 from Dec 4. Stock stream already moved on Dec 5 (shipment).
        // Zero-difference invoice dated Dec 2 has movement date max(Dec 2, Dec 5) = Dec 5 -> must record rule 2, not rule 1.
        var h = NewHarness(LateCostRule(1, Nov(1)), LateCostRule(2, Dec(4)), Item(Glue, "Glue", "KG", Goods, CostingMethod.Average));
        var receipt = Receive10(h, Glue);
        ShipLot(h, C1, Glue, 2m, null, Dec(5));

        h.Run(MatchInvoice(V1, "Z-1", Dec(2), receipt, 1, 10m, 1.00m));

        var state = h.Kernel.State<PurchaseReceiptState>(OrderStreams.PurchaseReceipt(Company, receipt))!;
        var take = Assert.Single(state.Lines[0].Takes);
        Assert.Equal(2, take.Rule);
    }

    [Fact]
    public void Issue528_multi_month_co_product_order_with_unit_direct_costs_does_not_double_allocate_unit_pool()
    {
        // Cycle co-product order (CP-SIDE is a cycle member -> period pooling activates across Nov and Dec) with per-unit
        // direct CNC time on lot L-U1 across both months:
        // Nov: direct 1 h CNC for L-U1 + output 1 of L-U1 (takes Nov's Direct); shared material 40.00.
        // Dec: direct 0.5 h CNC for L-U1 + output 1 of L-U1 and 2 of CP-SIDE + close.
        // Dec's L-U1 output must get ONLY Dec's 0.5 h Direct (not 1.5 h!), Shared must stay positive, and WIP must clear to 0.
        var h = NewHarness(
            Item("CP-LOT", "Co-product lot", "EA", Products, CostingMethod.Specific, ItemTracking.Lot),
            Item("CP-SIDE", "Co-product side", "EA", Products, CostingMethod.Average),
            Item("CP-CYC", "Cycle partner", "EA", Products, CostingMethod.Average),
            CoBom(
                "CP-LOT",
                "V1",
                Nov(1),
                [Line(B, 10m), Line("CP-CYC", 0.5m)],
                [new BomOutput("CP-LOT", 1m, BomOutputRole.CoProduct, Weight: 1m), new BomOutput("CP-SIDE", 1m, BomOutputRole.CoProduct, Weight: 1m) { ProvisionalUnitCost = 10.00m }],
                new BomAllocation(AllocationMethod.Ratio)),
            Certify("CP-LOT", "V1"),
            Bom("CP-CYC", "V1", Nov(1), Line("CP-SIDE", 1m)),
            Certify("CP-CYC", "V1"),
            Routing("CP-LOT", "V1", Nov(1), 1m, new RoutingOperation(10, Cnc, "CNC", RunHours: 1m)),
            CertifyRouting("CP-LOT", "V1"),
            StockIn(Nov(1), Plant, RLine(B, 30m, 4.00m), RLine("CP-CYC", 10m, 10.00m)));

        var order = OrderNo(h.Run(new CreateProductionOrder(Id(), "CP-LOT", Plant, Nov(2), 2m, Batches: 2m)));
        h.Run(Release(order, Nov(2)));
        var unit = new ProductionUnit("CP-LOT", "L-U1", null);
        h.Run(Consume(order, Nov(2), Comp(1, 20m)));
        h.Run(Time(order, Nov(3), Op(10, 1m, forUnit: unit)));
        h.Run(new PostProductionOutput(Id(), order, Nov(4), [new ProductionOutputLine(1m, OutputLineNo: 1, Lot: "L-U1")]));

        h.Run(Time(order, Dec(2), Op(10, 0.5m, forUnit: unit)));
        h.Run(new PostProductionOutput(Id(), order, Dec(3), [new ProductionOutputLine(1m, OutputLineNo: 1, Lot: "L-U1"), new ProductionOutputLine(2m, OutputLineNo: 2)]));
        h.Run(CloseOrder(order, Dec(4)));

        var cost = h.Kernel.State<ProductionCostState>(ProductionStreams.Cost(Company, order))!;
        var novOut = cost.Outputs.First(o => o.Date == Nov(4));
        var decLotOut = cost.Outputs.First(o => o.Date == Dec(3) && o.ItemNo == "CP-LOT");

        Assert.True(novOut.Direct.Total > 0m, $"nov={novOut}");
        Assert.Equal(novOut.Direct.Total / 2m, decLotOut.Direct.Total);
        Assert.True(decLotOut.Shared.Total > 0m, $"nov={novOut}; dec={decLotOut}; all={string.Join("; ", cost.Outputs)}");
        Assert.Equal(0m, WipOf(h.Kernel, order));
    }
}
