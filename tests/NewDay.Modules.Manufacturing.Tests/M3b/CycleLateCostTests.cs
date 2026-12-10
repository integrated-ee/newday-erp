using NewDay.Kernel;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Section 13c, late costs and reversals in settled cycles and the close (MF219, MF220, MF224, MF225, MF260, MF264,
/// MF267). Where the spec says "the workers" rerun a stale settlement, the harness runs the costing worker's period-end
/// pass on 1 Jan (<see cref="ManufacturingHarness.Today"/>).
/// </summary>
public sealed class CycleLateCostTests
{
    private static (ManufacturingHarness H, CycDocs Docs) Mf213(CycGivens? givens = null)
    {
        var h = CycHarness(givens);
        var docs = Cyc(h);
        h.Run(Settle(Solvent, Dec26));
        return (h, docs);
    }

    [Fact]
    public void MF219_a_charge_on_a_settled_members_receipt_makes_the_settlement_stale_and_the_worker_reruns_it()
    {
        // [SCENARIO] MF219
        var (h, docs) = Mf213();
        var k = h.Kernel;
        var cogs = Cogs1(k);
        var coating = Inv(k, Coating);
        var spent = Inv(k, Spent);
        h.Today = Jan(1);

        var invoice = No(h.Run(ChargeInvoice(V4, "V4-50", Dec(20), docs.Gr50, 1, 18.00m)), PiSeries);

        // SOLVENT has nothing on hand on 20 Dec: the provisional share is 0.00, so the invoice leaves 18.00 on 4020.
        Assert.Equal(0.00m, Net(k, invoice, InventoryAccount).Sum(l => l.Amount));
        Assert.Equal(18.00m, Net(k, invoice, PriceDifference).Sum(l => l.Amount));
        Assert.Contains(h.CycleAttempts, a => a.Outcome == CostBatchOutcome.Committed && a.Period == Dec26);

        Assert.Equal("62/25", CycleStreamOf(k, Solvent, Plant, Dec26)!.UnitCostFraction);
        Assert.Equal(2.480000m, CycleStreamOf(k, Spent, Plant, Dec26)!.UnitCost);
        Assert.Equal(0.00m, Balance(k, PriceDifference, Vendor(V4)));
        Assert.Equal((248.00m, 198.40m), (ConsumedValue(k, docs.Mo50, Solvent), ConsumedValue(k, docs.Mo52, Solvent)));
        Assert.Equal((228.40m, 198.40m), (OutputValue(k, docs.Mo51, Solvent), ConsumedValue(k, docs.Mo51, Spent)));
        Assert.Equal((198.40m, 158.72m), (OutputValue(k, docs.Mo50, Spent), OutputValue(k, docs.Mo52, Spent)));
        Assert.Equal((199.60m, 159.68m), (OutputValue(k, docs.Mo50, Coating), OutputValue(k, docs.Mo52, Coating)));
        // 18.00 = COGS 0.72 + COATING 5.76 + SPENT 11.52.
        Assert.Equal((0.72m, 5.76m, 11.52m), (Cogs1(k) - cogs, Inv(k, Coating) - coating, Inv(k, Spent) - spent));
        Assert.All(new[] { docs.Mo50, docs.Mo51, docs.Mo52 }, o => Assert.Equal(0.00m, WipOf(k, o)));
        EveryEntryBalances(k);
    }

    [Fact]
    public void MF260_a_price_difference_on_a_member_is_not_forwarded_but_taken_whole_into_the_settlement()
    {
        // [SCENARIO] MF260
        var (h, docs) = Mf213();
        var k = h.Kernel;
        h.Today = Jan(1);

        var invoice = No(h.Run(MatchInvoice(V1, "V1-52", Dec(20), docs.Gr50, 1, 100m, 2.10m)), PiSeries);

        Assert.Equal(0.00m, Net(k, invoice, InventoryAccount).Sum(l => l.Amount));
        Assert.Equal(200.00m, Net(k, invoice, Grni).Sum(l => l.Amount));
        Assert.Equal("12/5", CycleStreamOf(k, Solvent, Plant, Dec26)!.UnitCostFraction);
        Assert.Equal(0.00m, Balance(k, PriceDifference, Vendor(V1)));
        Assert.Equal((240.00m, 192.00m), (ConsumedValue(k, docs.Mo50, Solvent), ConsumedValue(k, docs.Mo52, Solvent)));
        Assert.Equal((222.00m, 192.00m), (OutputValue(k, docs.Mo51, Solvent), ConsumedValue(k, docs.Mo51, Spent)));
        Assert.Equal((192.00m, 153.60m), (OutputValue(k, docs.Mo50, Spent), OutputValue(k, docs.Mo52, Spent)));
        Assert.Equal((198.00m, 158.40m), (OutputValue(k, docs.Mo50, Coating), OutputValue(k, docs.Mo52, Coating)));
        Assert.Equal(39.60m, Cogs1(k));
        Assert.Equal(153.60m, Inv(k, Spent));
        EveryEntryBalances(k);
    }

    [Fact]
    public void MF267_under_rule_2_the_members_provisional_share_is_not_forwarded_and_the_settlement_credits_the_rest()
    {
        // [SCENARIO] MF267: rule 2 from 1 Nov; 5 Dec, after MO-51's output, PI-52 matches GR-50 at 2.10.
        var h = CycHarness(null, LateCostRule(2, Nov(1)));
        var docs = Cyc(h, new CycRun(AfterStep: (step, d) =>
        {
            if (step == 3)
            {
                h.Run(MatchInvoice(V1, "V1-52", Dec(5), d.Gr50, 1, 100m, 2.10m));
            }
        }));
        var k = h.Kernel;
        // SOLVENT/PLANT holds 80 of the receipt's 100: provisional share 8.00; MO-52 takes 168.00; no rule-2 forwarding.
        Assert.Equal(2.00m, Balance(k, PriceDifference, Vendor(V1)));
        Assert.Equal(168.00m, ConsumedValue(k, docs.Mo52, Solvent));
        Assert.Equal(200.00m, ConsumedValue(k, docs.Mo50, Solvent));

        var result = SettleSimulated(h, Solvent, Dec26);

        Assert.Equal(-2.00m, result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == PriceDifference && l.Party == Vendor(V1)).Sum(l => l.Amount.Amount));
        Assert.Equal(0.00m, Balance(k, PriceDifference, Vendor(V1)));
        Assert.Equal("12/5", CycleStreamOf(k, Solvent, Plant, Dec26)!.UnitCostFraction);
        Assert.Equal((240.00m, 192.00m), (ConsumedValue(k, docs.Mo50, Solvent), ConsumedValue(k, docs.Mo52, Solvent)));
        Assert.Equal(222.00m, OutputValue(k, docs.Mo51, Solvent));
        Assert.Equal((192.00m, 153.60m), (OutputValue(k, docs.Mo50, Spent), OutputValue(k, docs.Mo52, Spent)));
        Assert.Equal((198.00m, 158.40m), (OutputValue(k, docs.Mo50, Coating), OutputValue(k, docs.Mo52, Coating)));
    }

    [Fact]
    public void MF220_a_charge_after_the_close_enters_the_next_periods_settlement_and_December_stays_as_settled()
    {
        // [SCENARIO] MF220
        var (h, docs) = Mf213();
        CloseThrough(h, Dec(1));
        var k = h.Kernel;
        var december = CycleOf(k, Solvent, Dec26)!;
        var po = No(h.Run(Po(V1, Jan(5), Plant, PoLine(Solvent, 100m, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Jan(5), RcLine(1, 100m, "S-3")));
        var mo55 = OrderNo(h.Run(CoOrder(Coating, 10m, Jan(5))));
        h.Run(Release(mo55, Jan(5)));
        h.Run(Consume(mo55, Jan(6), Comp(1, 100m, lot: "S-3")));
        h.Run(Time(mo55, Jan(6), Op(10, 5m)));
        h.Run(OutputLines(mo55, Jan(7), OutLine(1, 10m), OutLine(2, 80m, "SP-3")));
        Assert.Equal((190.00m, 160.00m), (OutputValue(k, mo55, Coating), OutputValue(k, mo55, Spent)));
        h.Run(ChargeInvoice(V4, "V4-51", Jan(8), docs.Gr50, 1, 18.00m));

        var result = SettleSimulated(h, Solvent, Jan27);

        Assert.All(result.JournalEntries, e => Assert.Equal(Jan(31), e.PostingDate));
        Assert.Equal(
            N((InventoryAccount, S(Spent), 14.40m), (Wip, mo55, 3.60m)),
            NetByRef(result, InventoryAccount, Wip));
        Assert.Equal(-18.00m, result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == PriceDifference && l.Party == Vendor(V4)).Sum(l => l.Amount.Amount));
        Assert.Equal("109/50", CycleStreamOf(k, Solvent, Plant, Jan27)!.UnitCostFraction);
        Assert.Equal("67/30", CycleStreamOf(k, Spent, Plant, Jan27)!.UnitCostFraction);
        Assert.Equal(2.233333m, CycleStreamOf(k, Spent, Plant, Jan27)!.UnitCost);
        Assert.Equal((218.00m, 174.40m), (ConsumedValue(k, mo55, Solvent), OutputValue(k, mo55, Spent)));
        Assert.Equal(193.60m, OutputValue(k, mo55, Coating));
        Assert.Equal((144m, 321.60m), (Position(k, Spent, Plant).Quantity, Inv(k, Spent)));
        Assert.Equal(Json(december), Json(CycleOf(k, Solvent, Dec26)));
        Assert.Equal((230.00m, 184.00m), (ConsumedValue(k, docs.Mo50, Solvent), ConsumedValue(k, docs.Mo52, Solvent)));
    }

    [Fact]
    public void MF224_reversing_a_cycle_orders_time_in_the_open_period_brings_every_value_back_to_MF211()
    {
        // [SCENARIO] MF224
        var (h, docs) = Mf213();
        var k = h.Kernel;
        h.Today = Jan(1);

        var reversal = h.Run(ReversePosting(docs.Time51, Dec(20)));

        Assert.Equal(N((Wip, docs.Mo51, -30.00m)), NetByRef(reversal, Wip));
        Assert.Equal(30.00m, reversal.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == AppliedLabour).Sum(l => l.Amount.Amount));
        Assert.Equal("2/1", CycleStreamOf(k, Solvent, Plant, Dec26)!.UnitCostFraction);
        Assert.Equal((200.00m, 160.00m), (ConsumedValue(k, docs.Mo50, Solvent), ConsumedValue(k, docs.Mo52, Solvent)));
        Assert.Equal((160.00m, 160.00m), (OutputValue(k, docs.Mo51, Solvent), ConsumedValue(k, docs.Mo51, Spent)));
        Assert.Equal((160.00m, 128.00m), (OutputValue(k, docs.Mo50, Spent), OutputValue(k, docs.Mo52, Spent)));
        Assert.Equal((190.00m, 152.00m), (OutputValue(k, docs.Mo50, Coating), OutputValue(k, docs.Mo52, Coating)));
        Assert.Equal(38.00m, Cogs1(k));
        Assert.All(new[] { docs.Mo50, docs.Mo51, docs.Mo52 }, o => Assert.Equal(0.00m, WipOf(k, o)));
        Assert.Equal(128.00m, Inv(k, Spent));
        EveryEntryBalances(k);
    }

    [Fact]
    public async Task MF225_the_close_is_blocked_until_the_cycle_is_settled_and_again_when_a_cycle_order_changes()
    {
        // [SCENARIO] MF225 (COAT tolerance set so the extra hour is normal cost: erratum E58).
        var h = CycHarness(new CycGivens(CoatTolerance: 50m));
        var docs = Cyc(h);
        h.Run(new ClosePeriod(Id(), Nov(1)));

        var notRun = CycleBlocker(h.Refuse(new ClosePeriod(Id(), Dec(1))));
        Assert.Equal(("not-run", Dec26), (Arg(notRun, "reason"), Arg(notRun, "period")));
        Assert.Contains(Spent, Arg(notRun, "items"), StringComparison.Ordinal);
        Assert.Equal(Solvent, (await CycleBlockerAsync(h.Kernel, Dec(1))).Subject);

        h.Run(Settle(Solvent, Dec26));
        h.Run(Time(docs.Mo52, Dec(28), Op(10, 1m)));
        Assert.Equal(186.80m, OutputValue(h.Kernel, docs.Mo52, Coating));

        var stale = CycleBlocker(h.Refuse(new ClosePeriod(Id(), Dec(1))));
        Assert.Equal("stale", Arg(stale, "reason"));
        Assert.Contains(await Cycles(h.Kernel, Dec26), r => r.CycleKey == Solvent && r.Status == CycleStatus.Stale);

        var fingerprint = CycleOf(h.Kernel, Solvent, Dec26)!.Fingerprint;
        var rerun = h.Run(Settle(Solvent, Dec26));
        NothingPosted(rerun);
        Assert.NotEqual(fingerprint, CycleOf(h.Kernel, Solvent, Dec26)!.Fingerprint);
        Assert.Equal("23/10", CycleStreamOf(h.Kernel, Solvent, Plant, Dec26)!.UnitCostFraction);
        h.Run(new ClosePeriod(Id(), Dec(1)));
    }

    // --- MF264: pages of 1,000 line changes ------------------------------------------------------------------------------

    /// <summary>
    /// G-CYC with GR-50 of 2,600 l and five issues on 10 Dec of 500 lines × 1 l from lot S-1: the settlement (c = 523/260 ≈
    /// 2.011538 against the provisional 2.00) changes every one of the 2,500 issue lines, so it takes three pages.
    /// </summary>
    private static (ManufacturingHarness H, string Mo52) Mf264(bool timeFirst)
    {
        var h = CycHarness(new CycGivens(CoatTolerance: 50m));
        var po = No(h.Run(Po(V1, Dec(1), Plant, PoLine(Solvent, 2600m, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Dec(1), RcLine(1, 2600m, "S-1")));
        var mo50 = OrderNo(h.Run(CoOrder(Coating, 10m, Dec(1))));
        h.Run(Release(mo50, Dec(1)));
        h.Run(Consume(mo50, Dec(2), Comp(1, 100m, lot: "S-1")));
        h.Run(Time(mo50, Dec(2), Op(10, 5m)));
        h.Run(OutputLines(mo50, Dec(3), OutLine(1, 10m), OutLine(2, 80m, "SP-1")));
        var mo51 = OrderNo(h.Run(CreateOrder(Solvent, 80m, Dec(3))));
        h.Run(Release(mo51, Dec(3)));
        h.Run(Consume(mo51, Dec(4), Comp(1, 80m, lot: "SP-1")));
        h.Run(Time(mo51, Dec(4), Op(10, 1m)));
        h.Run(Output(mo51, Dec(5), 80m, lot: "S-2"));
        var mo52 = OrderNo(h.Run(CoOrder(Coating, 8m, Dec(5))));
        h.Run(Release(mo52, Dec(5)));
        h.Run(Consume(mo52, Dec(6), Comp(1, 80m, lot: "S-2")));
        h.Run(Time(mo52, Dec(6), Op(10, 4m)));
        h.Run(OutputLines(mo52, Dec(7), OutLine(1, 8m), OutLine(2, 64m, "SP-2")));
        for (var document = 0; document < 5; document++)
        {
            h.Run(StockOut(Dec(10), Plant, [.. Enumerable.Range(0, 500).Select(_ => ILine(Solvent, 1m, "S-1"))]));
        }

        if (timeFirst)
        {
            h.Run(Time(mo52, Dec(20), Op(10, 1m)));
        }

        h.Run(new ClosePeriod(Id(), Nov(1)));
        return (h, mo52);
    }

    [Fact]
    public void MF264_a_settlement_of_2500_line_changes_posts_in_three_pages_and_blocks_the_close_until_the_last()
    {
        // [SCENARIO] MF264
        var (h, _) = Mf264(timeFirst: false);

        var run1 = h.Run(Settle(Solvent, Dec26));
        Assert.Single(run1.JournalEntries);
        Assert.NotNull(CycleOf(h.Kernel, Solvent, Dec26)!.Cursor);
        Assert.Equal("posting", Arg(CycleBlocker(h.Refuse(new ClosePeriod(Id(), Dec(1)))), "reason"));
        var fingerprint = CycleOf(h.Kernel, Solvent, Dec26)!.Fingerprint;

        var run2 = h.Run(Settle(Solvent, Dec26));
        Assert.Single(run2.JournalEntries);
        Assert.Equal(fingerprint, CycleOf(h.Kernel, Solvent, Dec26)!.Fingerprint);
        Assert.NotNull(CycleOf(h.Kernel, Solvent, Dec26)!.Cursor);
        Assert.Equal("posting", Arg(CycleBlocker(h.Refuse(new ClosePeriod(Id(), Dec(1)))), "reason"));

        h.Run(Settle(Solvent, Dec26));
        Assert.Null(CycleOf(h.Kernel, Solvent, Dec26)!.Cursor);
        Refused(h, Solvent, Dec26, "cost.cycle-up-to-date");

        var stream = CycleStreamOf(h.Kernel, Solvent, Plant, Dec26)!;
        Assert.Equal("523/260", stream.UnitCostFraction);
        Assert.Equal((Q.Parse("523/260") * Q.Of(stream.ClosingQuantity)).Round(), Inv(h.Kernel, Solvent));
        Assert.Equal(3, CycleOf(h.Kernel, Solvent, Dec26)!.Entries.Count);
        EveryEntryBalances(h.Kernel);
        h.Run(new ClosePeriod(Id(), Dec(1)));
    }

    [Fact]
    public void MF264_a_posting_after_the_first_page_changes_the_fingerprint_and_the_next_run_starts_again_from_line_1()
    {
        // [SCENARIO] MF264 (a time posting on a cycle order dated 20 Dec after run 1): the result equals the settlement of
        // the history that had the time posting from the start.
        var (reference, _) = Mf264(timeFirst: true);
        var runs = 0;
        do
        {
            reference.Run(Settle(Solvent, Dec26));
        }
        while (CycleOf(reference.Kernel, Solvent, Dec26)!.Cursor is not null && ++runs < 5);

        var (h, mo52) = Mf264(timeFirst: false);
        h.Run(Settle(Solvent, Dec26));
        var fingerprint = CycleOf(h.Kernel, Solvent, Dec26)!.Fingerprint;
        h.Run(Time(mo52, Dec(20), Op(10, 1m)));

        var run2 = h.Run(Settle(Solvent, Dec26));
        var settled = Assert.Single(Emitted<CostCycleSettled>(run2));
        Assert.NotEqual(fingerprint, settled.Fingerprint);
        for (var run = 0; run < 5 && CycleOf(h.Kernel, Solvent, Dec26)!.Cursor is not null; run++)
        {
            h.Run(Settle(Solvent, Dec26));
        }

        Assert.Null(CycleOf(h.Kernel, Solvent, Dec26)!.Cursor);
        Assert.Equal(reference.Values(), h.Values());
        EveryEntryBalances(h.Kernel);
    }
}
