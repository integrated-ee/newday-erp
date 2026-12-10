using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Section 13, landed cost through a multi-stage chain (M3): MF123–MF126, MF135, MF137 (with erratum E23's credit memos)
/// and MF168 in memory (the PostgreSQL run is in ManufacturingM3PostgresTests). G-TIMBER has no late-cost setting, so its
/// rows are rule 1: the charge reaches stock only through the layer it revalues (MIX is specific).
/// </summary>
public sealed class LandedCostTests
{
    /// <summary>The CA lines MF123 nets to, 4020 and WIP left out (they are checked on their own).</summary>
    private static readonly (string Account, decimal Amount, string? Stock, string? Party)[] Mf123Stock =
        Sorted([
            L(FinishedGoods, 80.00m, GradeC, Plant), L(FinishedGoods, 45.00m, GradeD, Plant), L(FinishedGoods, 30.00m, GradeE, Plant),
            L(FinishedGoods, 54.00m, Pb, Plant), L(Cogs, 110.00m, party: Customer(C1)), L(Cogs, 36.00m, party: Customer(C2)),
        ]);

    private sealed record Charged(ManufacturingHarness H, TimberDocs Docs, string Invoice, ExecutionResult Result, long Before, string ValuesBefore);

    /// <summary>G-TIMBER, then MF123's PI-21 (20 Nov, V4, "Freight" 355.00 on GR-20 line 1).</summary>
    private static Charged Mf123(bool stopWorkers = false)
    {
        var h = TimberHarness();
        var docs = Timber(h);
        var before = LastSequence(h.Kernel);
        var values = h.Values();
        if (stopWorkers)
        {
            h.Stop();
        }

        var result = h.RunSimulated(ChargeInvoice(V4, "V4-21", Nov(20), docs.Gr20, 1, 355.00m));
        return new Charged(h, docs, No(result, PiSeries), result, before, values);
    }

    private static decimal[] OutputTotals(InMemoryKernel kernel, TimberDocs docs) =>
        [.. GradeTotals(kernel, docs.Mo20), OutputLine(kernel, docs.Mo21!).Attributed.Total];

    [Fact]
    public void MF123_the_charge_on_the_bundle_reaches_every_hop_of_the_chain()
    {
        // [SCENARIO] MF123
        var (h, docs, invoice, result, before, _) = Mf123();

        // The invoice: 4020 +355.00 with V4; a landed-cost movement on MIX/PLANT with provisional 0 (nothing on 1500).
        var difference = NetOf(result, PriceDifference);
        Assert.Equal(355.00m, difference.Sum(l => l.Amount));
        Assert.All(difference, l => Assert.Equal(Vendor(V4).ToString(), l.Party));
        Assert.Empty(NetOf(result, InventoryAccount, FinishedGoods, Wip));
        var movement = Assert.Single(Emitted<StockMovementPosted>(result));
        Assert.Equal((Mix, Plant, M3PendingMembers.LandedCost), (movement.ItemNo, movement.LocationCode, movement.Kind));
        Assert.Equal(0m, movement.Lines.Sum(l => l.Value));
        Assert.Equal(1, Movement(h.Kernel, Mix, Plant, movement.Version)!.RuleOf() ?? 1);

        // The workers: MIX's layer M-1 revalued by 355.00, all of it taken by MO-20's consumption.
        var layer = Assert.Single(LayersOf(h.Kernel, Mix, Plant));
        Assert.Equal((355.00m, 0m, 0m), (layer.Revaluation, layer.RevaluationLeft, layer.QuantityLeft));
        Assert.Equal(-355.00m, CaAmountsSince(h.Kernel, before, PriceDifference).Sum());
        // MO-20: joint 3,550.00 by sales value; MO-21: PB 990.00.
        Assert.Equal(new[] { 800.00m, 900.00m, 800.00m, 750.00m, 300.00m, 990.00m }, OutputTotals(h.Kernel, docs));
        Assert.Equal(3570.00m, CostOf(h.Kernel, docs.Mo20)!.Charged);
        // Every stock and COGS hop, netted per stock reference and party.
        Assert.Equal(Mf123Stock, CaNetSince(h.Kernel, before, FinishedGoods, InventoryAccount, Cogs));
        // The WIP lines: +355.00 and −355.00 on MO-20, +90.00 and −90.00 on MO-21.
        var wip = CaEntries(h.Kernel).Where(e => e.Sequence > before).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == Wip).ToArray();
        Assert.Equal(new[] { -355.00m, 355.00m }, wip.Where(l => l.CostObject == ProductionRef(docs.Mo20)).Select(l => l.Amount.Amount).Order().ToArray());
        Assert.Equal(new[] { -90.00m, 90.00m }, wip.Where(l => l.CostObject == ProductionRef(docs.Mo21!)).Select(l => l.Amount.Amount).Order().ToArray());
        // Every entry is dated on the charge's date.
        Assert.All(CaEntries(h.Kernel).Where(e => e.Sequence > before), e => Assert.Equal(Nov(20), e.Entry.PostingDate));
    }

    [Fact]
    public void MF124_the_charge_splits_between_COGS_and_inventory_and_4020_nets_to_zero()
    {
        // [SCENARIO] MF124
        var (h, docs, _, _, before, _) = Mf123();
        var lines = h.Kernel.Journal.Where(e => e.Sequence > before).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null).ToArray();

        var cogs = lines.Where(l => l.Account == Cogs).Sum(l => l.Amount.Amount);
        var inventory = lines.Where(l => l.Account is FinishedGoods or InventoryAccount).Sum(l => l.Amount.Amount);
        Assert.Equal((146.00m, 209.00m), (cogs, inventory));
        Assert.Equal(355.00m, cogs + inventory);
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference, Vendor(V4)));
        Assert.Equal((0m, 0m), (WipOf(h.Kernel, docs.Mo20), WipOf(h.Kernel, docs.Mo21!)));
        // PB/PLANT 1.5 m³ at 594.00 = 1.5 × 396.00 on the ledger and the layers; the stock stream keeps its provisional
        // 540.00, because cost.adjust never writes stock (MF165; erratum E34).
        Assert.Equal(Round2(1.5m * 396.00m), StockBalance(h.Kernel, FinishedGoods, Pb, Plant));
        Assert.Equal(594.00m, LayersOf(h.Kernel, Pb, Plant).Sum(l => l.BaseLeft + l.RevaluationLeft));
        Assert.Equal((1.5m, 540.00m), Position(h.Kernel, Pb, Plant));
        foreach (var item in new[] { GradeC, GradeD, GradeE, Pb })
        {
            InventoryEqualsTheLayers(h.Kernel, item, Plant, FinishedGoods);
        }

        EveryEntryBalances(h.Kernel);
    }

    [Fact]
    public async Task MF125_explain_of_the_COGS_line_lists_the_whole_chain()
    {
        // [SCENARIO] MF125 (erratum E27: one hop per fact, back to the charge).
        var (h, docs, invoice, _, before, _) = Mf123();
        var entry = CaEntries(h.Kernel).Where(e => e.Sequence > before)
            .Single(e => e.Entry.Lines.Any(l => l.Ledger is null && l.Account == Cogs && l.Party == Customer(C2) && l.Amount.Amount == 36.00m));
        var index = entry.Entry.Lines.Select((l, i) => (l, i)).Single(x => x.l.Ledger is null && x.l.Account == Cogs && x.l.Party == Customer(C2)).i;

        var explanation = await h.Kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(entry.Sequence, index)), Ct);

        var line = Assert.Single(Assert.Single(explanation!.Entries).Lines);
        var text = string.Join(" | ", line.Facts.Select(f => f.Value));
        foreach (var hop in new[] { invoice, "M-1", docs.Consumption20, docs.Mo20, "B-1", docs.Consumption21!, docs.Mo21!, "PB-1", docs.ShipPb!.Shipment })
        {
            Assert.Contains(hop, text, StringComparison.Ordinal);
        }

        Assert.All(line.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label)));
    }

    [Fact]
    public void MF126_the_workers_stopped_until_30_Nov_reach_the_same_cents_dated_20_Nov()
    {
        // [SCENARIO] MF126
        var reference = Mf123();
        var late = Mf123(stopWorkers: true);
        Assert.DoesNotContain(CaEntries(late.H.Kernel), e => e.Sequence > late.Before);

        late.H.Start();

        Assert.Equal(reference.H.Values(), late.H.Values());
        Assert.Equal(Mf123Stock, CaNetSince(late.H.Kernel, late.Before, FinishedGoods, InventoryAccount, Cogs));
        Assert.All(CaEntries(late.H.Kernel).Where(e => e.Sequence > late.Before), e => Assert.Equal(Nov(20), e.Entry.PostingDate));
    }

    [Fact]
    public void MF135_a_charge_on_a_standard_items_receipt_goes_to_PPV()
    {
        // [SCENARIO] MF135: B is standard; G-STOCK's B receipt is the first movement of B/PLANT.
        var h = TimberHarness();
        var receipt = Movement(h.Kernel, B, Plant, 1)!.DocumentNo;
        var position = Position(h.Kernel, B, Plant);
        var version = StockVersion(h.Kernel, B, Plant);
        var before = LastSequence(h.Kernel);

        var result = h.RunSimulated(ChargeInvoice(V4, "V4-1", Nov(20), receipt, 1, 10.00m));

        Assert.Equal(new[] { L(Ppv, 10.00m, party: Vendor(V4)) }, NetOf(result, Ppv));
        Assert.Empty(NetOf(result, PriceDifference, InventoryAccount));
        Assert.Empty(Emitted<StockMovementPosted>(result));
        Assert.Equal(version, StockVersion(h.Kernel, B, Plant));
        Assert.Equal(position, Position(h.Kernel, B, Plant));
        Assert.DoesNotContain(CaEntries(h.Kernel), e => e.Sequence > before);
    }

    [Fact]
    public void MF137_crediting_the_charge_flows_back_through_every_hop_and_its_reversal_charges_again()
    {
        // [SCENARIO] MF137 (erratum E23: the charge's credit memo is a standalone credit memo line naming the charge).
        var charged = Mf123();
        var h = charged.H;
        var valuesCharged = h.Values();
        var before = LastSequence(h.Kernel);

        var credit = h.RunSimulated(ChargeCredit(V4, "V4-C1", Nov(25), charged.Docs.Gr20, 1, 355.00m));

        var movement = Assert.Single(Emitted<StockMovementPosted>(credit));
        Assert.Equal((Mix, Plant, M3PendingMembers.LandedCost), (movement.ItemNo, movement.LocationCode, movement.Kind));
        Assert.Equal(-355.00m, NetOf(credit, PriceDifference).Sum(l => l.Amount));
        var back = Sorted(Mf123Stock.Select(l => (l.Account, -l.Amount, l.Stock, l.Party)));
        Assert.Equal(back, CaNetSince(h.Kernel, before, FinishedGoods, InventoryAccount, Cogs));
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference, Vendor(V4)));
        Assert.Equal(new[] { 720.00m, 810.00m, 720.00m, 675.00m, 270.00m, 900.00m }, OutputTotals(h.Kernel, charged.Docs));
        Assert.Equal(charged.ValuesBefore, h.Values());

        var creditNo = No(credit, PcSeries);
        h.RunSimulated(new ReversePurchaseCreditMemo(Id(), creditNo, Nov(26)));

        Assert.Equal(valuesCharged, h.Values());
        Assert.Equal(new[] { 800.00m, 900.00m, 800.00m, 750.00m, 300.00m, 990.00m }, OutputTotals(h.Kernel, charged.Docs));
        EveryEntryBalances(h.Kernel);
    }

    [Fact]
    public void MF137_a_charge_cannot_be_credited_beyond_what_is_left()
    {
        // [SCENARIO] MF137, the refusal (erratum E23: on lines[n].unitPrice, args notCredited).
        var charged = Mf123();
        var h = charged.H;

        var over = Error(h.Refuse(ChargeCredit(V4, "V4-C2", Nov(25), charged.Docs.Gr20, 1, 400.00m)), "purchase.charge-over-credited", "lines[0].unitPrice");
        Assert.Equal(355.00m, Num(Arg(over, "notCredited")));

        // After a partial credit the rest is what may still be credited.
        h.Run(ChargeCredit(V4, "V4-C3", Nov(25), charged.Docs.Gr20, 1, 100.00m));
        var rest = Error(h.Refuse(ChargeCredit(V4, "V4-C4", Nov(26), charged.Docs.Gr20, 1, 255.01m)), "purchase.charge-over-credited", "lines[0].unitPrice");
        Assert.Equal(255.00m, Num(Arg(rest, "notCredited")));
    }

    [Fact]
    public void MF137_the_whole_invoice_credited_takes_the_charge_back_too()
    {
        // Erratum E23: purchase.post-credit-memo of the charging invoice posts the negative landed-cost movement.
        var charged = Mf123();
        var h = charged.H;

        var credit = h.RunSimulated(new PostPurchaseCreditMemo(Id(), charged.Invoice, Nov(25)));

        var movement = Assert.Single(Emitted<StockMovementPosted>(credit));
        Assert.Equal((Mix, M3PendingMembers.LandedCost), (movement.ItemNo, movement.Kind));
        Assert.Equal(charged.ValuesBefore, h.Values());
        Assert.Equal(new[] { 720.00m, 810.00m, 720.00m, 675.00m, 270.00m, 900.00m }, OutputTotals(h.Kernel, charged.Docs));
    }

    [Fact]
    public void A_charge_before_the_bundle_is_consumed_stays_on_the_layer()
    {
        // The charge's first hop on its own: before MO-20 consumes M-1, the 355.00 is M-1's R and stays on 1500.
        var h = TimberHarness();
        var docs = Timber(h, throughStep: 1);

        h.Run(ChargeInvoice(V4, "V4-21", Nov(1), docs.Gr20, 1, 355.00m));

        var layer = Assert.Single(LayersOf(h.Kernel, Mix, Plant));
        Assert.Equal((355.00m, 355.00m), (layer.Revaluation, layer.RevaluationLeft));
        Assert.Equal(3355.00m, StockBalance(h.Kernel, InventoryAccount, Mix, Plant));
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference, Vendor(V4)));

        // The consumption then takes base and R: MO-20's joint cost is 3,570.00 and the shares MF123's.
        var order = OrderNo(h.Run(CoOrder(GradeA, 1m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(3), Comp(1, 10m, lot: "M-1")));
        h.Run(Time(order, Nov(4), Op(10, 5m)));
        h.Run(OutputLines(order, Nov(5), OutLine(1, 2.0m, "A-1"), OutLine(2, 3.0m, "B-1"), OutLine(3, 4.0m, "C-1"), OutLine(4, 5.0m, "D-1"), OutLine(5, 6.0m, "E-1"), OutLine(6, 1.0m)));
        Assert.Equal(new[] { 800.00m, 900.00m, 800.00m, 750.00m, 300.00m }, GradeTotals(h.Kernel, order));
        Assert.Equal((0m, 0m), (Assert.Single(LayersOf(h.Kernel, Mix, Plant)).RevaluationLeft, StockBalance(h.Kernel, InventoryAccount, Mix, Plant)));
        Assert.Equal(0m, WipOf(h.Kernel, order));
    }

    [Fact]
    public void MF168_redelivering_every_hops_events_twice_changes_no_cent()
    {
        // [SCENARIO] MF168 (in memory; ManufacturingM3PostgresTests runs it on PostgreSQL)
        var (h, _, _, _, _, _) = Mf123();
        var values = h.Values();
        var ca = CaEntries(h.Kernel).Length;
        var journal = h.Kernel.Journal.Count;

        h.Redeliver();
        h.Redeliver(freshWorkers: true);

        Assert.Equal(values, h.Values());
        Assert.Equal(ca, CaEntries(h.Kernel).Length);
        Assert.Equal(journal, h.Kernel.Journal.Count);
        EveryInboxIsCaughtUp(h.Kernel);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }
}
