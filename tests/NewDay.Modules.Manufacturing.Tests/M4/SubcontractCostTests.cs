using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M4Data;
using static NewDay.Modules.Manufacturing.Tests.M4PendingMembers;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Subcontract cost on a standard order (section 14): the output at standard, the subcontracting variance, the invoice
/// difference moved to WIP by the Manufacturing contributor, the close's settlement and a late invoice on a closed order:
/// MF141, MF142, MF143, MF149, and the credit memo ("Credit memos and their reversals do the opposite").
/// </summary>
public sealed class SubcontractCostTests
{
    private static readonly VarianceType[] Types = Enum.GetValues<VarianceType>();

    /// <summary>MF141's given: G-SUB, GR-6 on 8 Nov (MF140), output TP 5 lot TP-1 on 8 Nov, the workers.</summary>
    private static (ManufacturingHarness H, GSubDocs Docs, string Gr6, ExecutionResult Output) Mf141()
    {
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 5m)));
        var output = h.Run(Output(docs.Mo6, Nov(8), 5m, lot: "TP-1"));
        return (h, docs, gr6, output);
    }

    private static decimal[] VarianceTypes(ProductionOutputCost line) => [.. Types.Select(t => Variance(line, t))];

    [Fact]
    public void MF141_the_output_goes_in_at_standard_397_35_and_shows_a_subcontracting_variance_of_2_50()
    {
        // [SCENARIO] MF141
        var (h, docs, _, output) = Mf141();

        // Output at standard round(5 × 79.47) = 397.35 against WIP.
        Assert.Equal(Sorted([L(FinishedGoods, 397.35m, Tp, Plant), L(Wip, -397.35m)]), NetOf(output));
        Assert.Equal((5m, 397.35m), Position(h.Kernel, Tp, Plant));
        var line = OutputLine(h.Kernel, docs.Mo6);
        Assert.Equal(new CostElements(Material: 337.35m, Subcontracting: 60.00m), line.StandardCredit);
        Assert.Equal(new CostElements(Material: 337.35m, Subcontracting: 62.50m), line.Attributed);
        // Variance shown: subcontracting 62.50 − 60.00 = 2.50, every other type 0.
        Assert.Equal(new[] { 0m, 0m, 0m, 0m, 0m, 0m, 0m, 2.50m }, VarianceTypes(line));
        // Nothing posted yet; WIP holds the variance.
        Assert.Equal(0m, Balance(h.Kernel, SubcontractingVariance));
        Assert.Equal(2.50m, WipOf(h.Kernel, docs.Mo6));
    }

    [Fact]
    public void MF141_Novembers_settlement_posts_4058_plus_2_50_against_WIP_on_30_Nov()
    {
        // [SCENARIO] MF141 (the settlement)
        var (h, docs, _, _) = Mf141();

        var result = h.RunSimulated(SettleVariances(docs.Mo6, Nov1));

        Assert.Equal(Sorted([L(SubcontractingVariance, 2.50m), L(Wip, -2.50m)]), NetOf(result));
        Assert.All(result.JournalEntries, e => Assert.Equal(Nov(30), e.PostingDate));
        Assert.All(result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null), l => Assert.Equal(ProductionRef(docs.Mo6), l.CostObject));
        var settled = Assert.Single(Emitted<ProductionVariancesSettled>(result));
        Assert.Equal(2.50m, settled.Posted.Where(p => p.Type == VarianceType.Subcontracting).Sum(p => p.Amount));
        Assert.Equal(0m, settled.Posted.Where(p => p.Type != VarianceType.Subcontracting).Sum(p => Math.Abs(p.Amount)));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo6));
    }

    [Fact]
    public void MF142_the_invoice_at_13_00_clears_GRNI_and_the_contributor_moves_the_2_50_difference_into_MO6s_WIP()
    {
        // [SCENARIO] MF142
        var (h, docs, gr6, _) = Mf141();

        var invoice = h.RunSimulated(SubInvoice(gr6, Nov(20), 5m, 13.00m));

        // 2110 +62.50 (V3); 4020 +2.50 (V3) from Purchasing, and the contributor's 1520 +2.50 (MO-6), 4020 −2.50: both
        // 4020 lines carry V3 (erratum E50), so 4020 nets to 0 for the invoice.
        Assert.Equal(Sorted([L(Wip, 2.50m), L(Grni, 62.50m, party: Vendor(V3))]), NetOf(invoice, Wip, Grni, PriceDifference));
        Assert.Equal(new[] { -2.50m, 2.50m }, LinesOn(invoice, PriceDifference).Select(l => l.Amount.Amount).Order().ToArray());
        Assert.All(LinesOn(invoice, PriceDifference), l => Assert.Equal(Vendor(V3), l.Party));
        Assert.Equal(2.50m, WipIn(invoice, docs.Mo6));
        Assert.All(invoice.JournalEntries, e => Assert.Equal(Nov(20), e.PostingDate));
        Assert.Equal(0m, GrniV3(h.Kernel));
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference));

        // The workers: variance shown 5.00 on subcontracting.
        var line = OutputLine(h.Kernel, docs.Mo6);
        Assert.Equal(new CostElements(Material: 337.35m, Subcontracting: 65.00m), line.Attributed);
        Assert.Equal(new[] { 0m, 0m, 0m, 0m, 0m, 0m, 0m, 5.00m }, VarianceTypes(line));
        Assert.Equal(ConsumedT + 65.00m, CostOf(h.Kernel, docs.Mo6)!.Charged);
    }

    [Fact]
    public void MF142_Novembers_settlement_posts_4058_plus_5_00()
    {
        // [SCENARIO] MF142 (the settlement)
        var (h, docs, gr6, _) = Mf141();
        h.Run(SubInvoice(gr6, Nov(20), 5m, 13.00m));

        var result = h.Run(SettleVariances(docs.Mo6, Nov1));

        Assert.Equal(Sorted([L(SubcontractingVariance, 5.00m), L(Wip, -5.00m)]), NetOf(result));
        Assert.All(result.JournalEntries, e => Assert.Equal(Nov(30), e.PostingDate));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo6));
    }

    [Fact]
    public void MF143_the_close_settles_November_at_once_and_a_December_invoice_on_the_closed_order_is_settled_at_once_in_December()
    {
        // [SCENARIO] MF143
        var (h, docs, gr6, _) = Mf141();

        h.Run(CloseOrder(docs.Mo6, Nov(9)));

        // The close settles November at once: 4058 +2.50 dated 30 Nov.
        Assert.Equal(new[] { (Nov(30), 2.50m) }, CaOn(h.Kernel, SubcontractingVariance, docs.Mo6));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo6));

        var invoice = h.Run(SubInvoice(gr6, Dec(3), 5m, 13.00m));

        // PI-6: 1520 +2.50 (MO-6) on 3 Dec, though the order is closed.
        Assert.Equal(2.50m, WipIn(invoice, docs.Mo6));
        Assert.All(invoice.JournalEntries, e => Assert.Equal(Dec(3), e.PostingDate));
        // The worker sends December's settlement at once: 4058 +2.50, 1520 −2.50 dated 31 Dec.
        Assert.Equal(new[] { (Nov(30), 2.50m), (Dec(31), 2.50m) }, CaOn(h.Kernel, SubcontractingVariance, docs.Mo6));
        Assert.Equal(new[] { (Nov(30), -2.50m), (Dec(31), -2.50m) }, CaOn(h.Kernel, Wip, docs.Mo6));
        // Variance 5.00 in total; WIP 0.
        Assert.Equal(5.00m, ByOrder(h.Kernel, SubcontractingVariance, docs.Mo6));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo6));
        Assert.Equal(5.00m, Variance(OutputLine(h.Kernel, docs.Mo6), VarianceType.Subcontracting));
    }

    [Fact]
    public async Task MF149_subcontracting_named_for_lot_TP2_goes_direct_to_TP2_and_the_variances_net_to_2_50()
    {
        // [SCENARIO] MF149
        var (h, docs) = GSubHarness();
        h.Run(Gr6(docs.Po6!, Nov(8), 5m, TpLot("TP-2")));
        h.Run(Output(docs.Mo6, Nov(8), 3m, lot: "TP-2"));
        h.Run(Output(docs.Mo6, Nov(8), 2m, lot: "TP-3"));

        var cost = CostOf(h.Kernel, docs.Mo6)!;
        var tp2 = Assert.Single(cost.Outputs, o => o.Lot == "TP-2");
        var tp3 = Assert.Single(cost.Outputs, o => o.Lot == "TP-3");
        // Material (shared) 337.35: TP-2 round(337.35 × 3 / 5) = 202.41, TP-3 134.94. Subcontracting 62.50 direct to TP-2.
        Assert.Equal(new CostElements(Material: 202.41m, Subcontracting: 62.50m), tp2.Attributed);
        Assert.Equal(new CostElements(Material: 134.94m), tp3.Attributed);
        Assert.Equal(new CostElements(Subcontracting: 62.50m), tp2.Direct);
        Assert.Equal(new CostElements(), tp3.Direct);
        // Standards TP-2 238.41 (202.41, 36.00), TP-3 158.94 (134.94, 24.00).
        Assert.Equal(new CostElements(Material: 202.41m, Subcontracting: 36.00m), tp2.StandardCredit);
        Assert.Equal(new CostElements(Material: 134.94m, Subcontracting: 24.00m), tp3.StandardCredit);
        // Subcontracting variances TP-2 +26.50, TP-3 −24.00; Σ 2.50.
        Assert.Equal(new[] { 0m, 0m, 0m, 0m, 0m, 0m, 0m, 26.50m }, VarianceTypes(tp2));
        Assert.Equal(new[] { 0m, 0m, 0m, 0m, 0m, 0m, 0m, -24.00m }, VarianceTypes(tp3));

        var rows = await All<ProductionUnitCostRow>(h.Kernel, ProductionReadNames.UnitCosts, F(("orderNo", docs.Mo6)));
        var r2 = Assert.Single(rows, r => r.Lot == "TP-2");
        var r3 = Assert.Single(rows, r => r.Lot == "TP-3");
        Assert.Equal((62.50m, 202.41m, 264.91m, (decimal?)238.41m, (decimal?)26.50m), (r2.Direct, r2.Shared, r2.Attributed, r2.Standard, r2.Variance));
        Assert.Equal((0m, 134.94m, 134.94m, (decimal?)158.94m, (decimal?)-24.00m), (r3.Direct, r3.Shared, r3.Attributed, r3.Standard, r3.Variance));
    }

    [Fact]
    public void MF149_Novembers_settlement_posts_the_net_2_50()
    {
        // [SCENARIO] MF149 (the settlement)
        var (h, docs) = GSubHarness();
        h.Run(Gr6(docs.Po6!, Nov(8), 5m, TpLot("TP-2")));
        h.Run(Output(docs.Mo6, Nov(8), 3m, lot: "TP-2"));
        h.Run(Output(docs.Mo6, Nov(8), 2m, lot: "TP-3"));

        var result = h.Run(SettleVariances(docs.Mo6, Nov1));

        Assert.Equal(Sorted([L(SubcontractingVariance, 2.50m), L(Wip, -2.50m)]), NetOf(result));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo6));
        Assert.Equal((5m, 397.35m), Position(h.Kernel, Tp, Plant));
    }

    [Fact]
    public void The_credit_memo_of_PI6_takes_the_difference_back_out_of_WIP_and_GR6_is_received_not_invoiced_again()
    {
        // "Credit memos and their reversals do the opposite" (section "Subcontracting (M4)").
        var (h, docs, gr6, _) = Mf141();
        var pi6 = PiNo(h.Run(SubInvoice(gr6, Nov(20), 5m, 13.00m)));

        var credit = h.Run(CreditOf(pi6, Nov(21)));

        Assert.Equal(Sorted([L(Wip, -2.50m), L(Grni, -62.50m, party: Vendor(V3))]), NetOf(credit, Wip, Grni, PriceDifference));
        Assert.Equal(-2.50m, WipIn(credit, docs.Mo6));
        Assert.Equal(new[] { -2.50m, 2.50m }, LinesOn(credit, PriceDifference).Select(l => l.Amount.Amount).Order().ToArray());
        Assert.Equal(-62.50m, GrniV3(h.Kernel));
        // The variance shown is back to 2.50, and the order's cost lines to 62.50 of subcontracting.
        Assert.Equal(2.50m, Variance(OutputLine(h.Kernel, docs.Mo6), VarianceType.Subcontracting));
        Assert.Equal(ConsumedT + 62.50m, CostOf(h.Kernel, docs.Mo6)!.Charged);
    }

    [Fact]
    public void A_credit_memo_after_the_close_still_reaches_the_closed_orders_units()
    {
        // MF143 with the credit memo: "open or closed" holds both ways.
        var (h, docs, gr6, _) = Mf141();
        h.Run(CloseOrder(docs.Mo6, Nov(9)));
        var pi6 = PiNo(h.Run(SubInvoice(gr6, Dec(3), 5m, 13.00m)));

        var credit = h.Run(CreditOf(pi6, Dec(4)));

        Assert.Equal(-2.50m, WipIn(credit, docs.Mo6));
        Assert.Equal(2.50m, ByOrder(h.Kernel, SubcontractingVariance, docs.Mo6));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo6));
    }

    [Fact]
    public void An_invoice_at_the_receipt_price_posts_no_difference_and_nothing_to_WIP()
    {
        // D = A − C = 0: Purchasing posts no price difference and the contributor moves nothing.
        var (h, docs, gr6, _) = Mf141();

        var invoice = h.Run(SubInvoice(gr6, Nov(20), 5m, 12.50m));

        Assert.Empty(LinesOn(invoice, Wip));
        Assert.Equal(0m, LinesOn(invoice, PriceDifference).Sum(l => Math.Abs(l.Amount.Amount)));
        Assert.Equal(2.50m, Variance(OutputLine(h.Kernel, docs.Mo6), VarianceType.Subcontracting));
    }

    [Fact]
    public void An_invoice_below_the_receipt_price_lowers_WIP()
    {
        // 5 × 12.00 = 60.00 against 62.50: D = −2.50 reaches MO-6 as −2.50, so the variance is 0.
        var (h, docs, gr6, _) = Mf141();

        var invoice = h.Run(SubInvoice(gr6, Nov(20), 5m, 12.00m));

        Assert.Equal(-2.50m, WipIn(invoice, docs.Mo6));
        Assert.Equal(0m, Variance(OutputLine(h.Kernel, docs.Mo6), VarianceType.Subcontracting));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo6));
    }

    [Fact]
    public void With_a_capitalisation_account_the_invoice_difference_also_posts_the_services_pair()
    {
        // "Setup and accounts": a subcontract invoice difference also posts the pair, services debit, capitalisation credit.
        var (h, docs, gr6, _) = Mf141();
        h.Run(new SetManufacturingSettings(Id(), AppliedLabour, AppliedMachine).WithCapitalisationAccount(Capitalisation));

        var invoice = h.Run(SubInvoice(gr6, Nov(20), 5m, 13.00m));

        Assert.Equal(2.50m, WipIn(invoice, docs.Mo6));
        Assert.Equal(-2.50m, LinesOn(invoice, Capitalisation).Sum(l => l.Amount.Amount));
        Assert.Equal(2.50m, LinesOn(invoice, PriceDifference).Sum(l => l.Amount.Amount));
    }

    [Fact]
    public void A_partial_invoice_moves_only_its_own_difference()
    {
        // Matching 2 of GR-6's 5 at 13.00: C = round(62.50 × 2 / 5) = 25.00, A = 26.00, D = 1.00.
        var (h, docs, gr6, _) = Mf141();

        var invoice = h.Run(SubInvoice(gr6, Nov(20), 2m, 13.00m));

        Assert.Equal(1.00m, WipIn(invoice, docs.Mo6));
        Assert.Equal(-37.50m, GrniV3(h.Kernel));
        Assert.Equal(3.50m, Variance(OutputLine(h.Kernel, docs.Mo6), VarianceType.Subcontracting));
    }
}
