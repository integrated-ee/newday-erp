using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The code review of #531 (errata E74–E79): worker timing across the month boundary (decision 60), abnormal loss on a
/// cycle order, page splits, a revaluation inside the period, <c>cogs.adjustments</c> and an open period older than 24
/// months.
/// </summary>
public sealed class CycleReviewTests
{
    // --- E74: worker timing across the month boundary ------------------------------------------------------------------------

    /// <summary>MF229's January rows on MO-52 (16 batches): SOLVENT 80 in, consumed, COAT 4 h on 6 Jan, output 7 Jan.</summary>
    private static void January(ManufacturingHarness h, CycDocs docs)
    {
        var po = No(h.Run(Po(V1, Jan(5), Plant, PoLine(Solvent, 80m, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Jan(5), RcLine(1, 80m, "S-3")));
        h.Run(Consume(docs.Mo52, Jan(6), Comp(1, 80m, lot: "S-3")));
        h.Run(Time(docs.Mo52, Jan(6), Op(10, 4m)));
        h.Run(OutputLines(docs.Mo52, Jan(7), OutLine(1, 8m), OutLine(2, 64m, "SP-4")));
    }

    private static (ManufacturingHarness H, CycDocs Docs) Mf229(bool januaryFirst, bool workersStopped)
    {
        var h = CycHarness(new CycGivens(CoatTolerance: 50m));
        var docs = Cyc(h, new CycRun(Mo52Batches: 16m));
        if (!januaryFirst)
        {
            h.Run(Settle(Solvent, Dec26));
            CloseThrough(h, Dec(1));
            January(h, docs);
        }
        else
        {
            if (workersStopped)
            {
                h.Stop();
            }

            January(h, docs);
            if (workersStopped)
            {
                h.Start();
                h.Quiesce();
            }

            h.Run(Settle(Solvent, Dec26));
            CloseThrough(h, Dec(1));
        }

        h.Run(Settle(Solvent, Jan27));
        return (h, docs);
    }

    private static object Outcome(ManufacturingHarness h, CycDocs docs)
    {
        var k = h.Kernel;
        var outputs = CostOf(k, docs.Mo52)!.Outputs.Where(o => !o.Reversed).OrderBy(o => o.Version)
            .Select(o => (o.ItemNo, o.Lot, o.Attributed.Total)).ToArray();
        return new
        {
            outputs = string.Join(";", outputs),
            coating = Inv(k, Coating),
            spent = Inv(k, Spent),
            solvent = Inv(k, Solvent),
            cogs = Balance(k, Cogs),
            wip = Balance(k, Wip),
            dec = CycleStreamOf(k, Spent, Plant, Dec26)!.UnitCostFraction,
            jan = CycleStreamOf(k, Spent, Plant, Jan27)!.UnitCostFraction,
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void E74_the_6_Jan_COAT_hour_posted_before_Decembers_settlement_leaves_Decembers_COATING_at_78_40(bool workersStopped)
    {
        // Erratum E74 (decision 60): a cycle order's co-product outputs from an earlier month are valued as of that month's
        // end; later rows never change them. December's COATING output of MO-52 (8 of 16 batches) is
        // (80 × 2.30 + 120.00 − 147.20) × 8 / 16 = 78.40 whether January's rows on MO-52 came before December's
        // settlement or after it, and whether the workers ran across the boundary.
        var (reference, refDocs) = Mf229(januaryFirst: false, workersStopped: false);
        var (h, docs) = Mf229(januaryFirst: true, workersStopped);

        var coating = CostOf(h.Kernel, docs.Mo52)!.Outputs.Where(o => o.ItemNo == Coating && !o.Reversed).OrderBy(o => o.Version).ToArray();
        Assert.Equal(new[] { 78.40m, 230.40m }, coating.Select(o => o.Attributed.Total).ToArray());
        Assert.Equal(128.00m, CostOf(h.Kernel, docs.Mo52)!.Outputs.Single(o => o.Lot == "SP-4" && !o.Reversed).Attributed.Total);
        Assert.Equal(0.00m, WipOf(h.Kernel, docs.Mo52));
        Assert.Equal(Outcome(reference, refDocs), Outcome(h, docs));
        EveryEntryBalances(h.Kernel);
    }

    [Fact]
    public void E74_a_January_abnormal_hour_and_the_orders_close_before_Decembers_settlement_leave_December_as_settled_first()
    {
        // Erratum E74: December's result is read as of 31 Dec, so abnormal loss, close and progress after it do not reach
        // it. MO-52 (16 batches, COAT 0.5 h per batch, tolerance 50 %: allowance 12 h at close) gets 4 h in December and
        // 10 h on 6 Jan (2 h, 60.00, abnormal), its January output and its close on 8 Jan. Posted before December is
        // settled, December's COATING, unit costs and fingerprint equal those of the run that settles December first.
        static (ManufacturingHarness H, CycDocs Docs, string Fingerprint) Run(bool decemberFirst)
        {
            var h = CycHarness(new CycGivens(CoatTolerance: 50m));
            var docs = Cyc(h, new CycRun(Mo52Batches: 16m));
            string? fingerprint = null;
            if (decemberFirst)
            {
                h.Run(Settle(Solvent, Dec26));
                fingerprint = CycleOf(h.Kernel, Solvent, Dec26)!.Fingerprint;
            }

            var po = No(h.Run(Po(V1, Jan(5), Plant, PoLine(Solvent, 80m, 2.00m))), "PO");
            h.Run(IssuePo(po));
            h.Run(Receive(po, Jan(5), RcLine(1, 80m, "S-3")));
            h.Run(Consume(docs.Mo52, Jan(6), Comp(1, 80m, lot: "S-3")));
            h.Run(Time(docs.Mo52, Jan(6), Op(10, 10m)));
            h.Run(OutputLines(docs.Mo52, Jan(7), OutLine(1, 8m), OutLine(2, 64m, "SP-4")));
            h.Run(CloseOrder(docs.Mo52, Jan(8)));
            if (!decemberFirst)
            {
                h.Run(Settle(Solvent, Dec26));
                fingerprint = CycleOf(h.Kernel, Solvent, Dec26)!.Fingerprint;
            }

            return (h, docs, fingerprint!);
        }

        var (reference, refDocs, refFingerprint) = Run(decemberFirst: true);
        var (h, docs, fingerprint) = Run(decemberFirst: false);

        Assert.Equal(60.00m, Balance(h.Kernel, AbnormalLoss));
        Assert.Equal(refFingerprint, fingerprint);
        static decimal December(ManufacturingHarness x, CycDocs d) =>
            CostOf(x.Kernel, d.Mo52)!.Outputs.Where(o => o.ItemNo == Coating && !o.Reversed).OrderBy(o => o.Version).First().Attributed.Total;
        Assert.Equal(78.40m, December(h, docs));
        Assert.Equal(December(reference, refDocs), December(h, docs));
        foreach (var item in new[] { Solvent, Spent })
        {
            var expected = CycleStreamOf(reference.Kernel, item, Plant, Dec26)!;
            var actual = CycleStreamOf(h.Kernel, item, Plant, Dec26)!;
            Assert.Equal(("23/10", expected.ClosingValue), (actual.UnitCostFraction, actual.ClosingValue));
            Assert.Equal(expected.UnitCostFraction, actual.UnitCostFraction);
        }

        EveryEntryBalances(h.Kernel);
    }

    // --- E75: abnormal loss on an order whose only output is a cycle output --------------------------------------------------

    [Fact]
    public void E75_an_abnormal_REC_hour_on_MO_51_goes_to_4440_once_and_stays_out_of_the_cycle()
    {
        // MO-51's routing allows 80 × 0.0125 = 1 h REC; 2 h are posted on 4 Dec (G-CYC steps 1–4, no sale), so 1 h (30.00)
        // at REC's abnormalTolerancePercent 0 is abnormal (an operation without a tolerance is not checked, M2's rule). It
        // posts to 4440 once, is not part of MO-51's cost in the system (80 c_SP + 30.00, as MF212), and the settlement
        // is MF212's to the cent.
        var h = CycHarness(new CycGivens(RecTolerance: 0m));
        var po = No(h.Run(Po(V1, Dec(1), Plant, PoLine(Solvent, 100m, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Dec(1), RcLine(1, 100m, "S-1")));
        var mo50 = OrderNo(h.Run(CoOrder(Coating, 10m, Dec(1))));
        h.Run(Release(mo50, Dec(1)));
        h.Run(Consume(mo50, Dec(2), Comp(1, 100m, lot: "S-1")));
        h.Run(Time(mo50, Dec(2), Op(10, 5m)));
        h.Run(OutputLines(mo50, Dec(3), OutLine(1, 10m), OutLine(2, 80m, "SP-1")));
        var mo51 = OrderNo(h.Run(CreateOrder(Solvent, 80m, Dec(3))));
        h.Run(Release(mo51, Dec(3)));
        h.Run(Consume(mo51, Dec(4), Comp(1, 80m, lot: "SP-1")));
        h.Run(Time(mo51, Dec(4), Op(10, 2m)));
        h.Run(Output(mo51, Dec(5), 80m, lot: "S-2"));
        var mo52 = OrderNo(h.Run(CoOrder(Coating, 8m, Dec(5))));
        h.Run(Release(mo52, Dec(5)));
        h.Run(Consume(mo52, Dec(6), Comp(1, 80m, lot: "S-2")));
        h.Run(Time(mo52, Dec(6), Op(10, 4m)));
        h.Run(OutputLines(mo52, Dec(7), OutLine(1, 8m), OutLine(2, 64m, "SP-2")));
        var docs = new CycDocs { Mo50 = mo50, Mo51 = mo51, Mo52 = mo52 };

        var result = h.Run(Settle(Solvent, Dec26));

        var k = h.Kernel;
        Assert.Equal(30.00m, Balance(k, AbnormalLoss));
        Assert.Equal(
            N((InventoryAccount, S(Spent), 19.20m), (Wip, docs.Mo50, 6.00m), (Wip, docs.Mo51, -30.00m), (Wip, docs.Mo52, 4.80m)),
            NetByRef(result, InventoryAccount, Wip));
        Assert.DoesNotContain(result.JournalEntries.SelectMany(e => e.Lines), l => l.Account == AbnormalLoss);
        Assert.Equal("23/10", CycleStreamOf(k, Solvent, Plant, Dec26)!.UnitCostFraction);
        Assert.Equal(214.00m, OutputValue(k, docs.Mo51, Solvent));
        Assert.Equal(0.00m, WipOf(k, docs.Mo51));
        // Every cent: 200.00 + 150.00 + 30.00 + 120.00 + 30.00 = COATING + COGS (none) + SPENT + 4440.
        Assert.Equal(530.00m, Inv(k, Coating) + Balance(k, Cogs) + Inv(k, Spent) + Inv(k, Solvent) + Balance(k, AbnormalLoss) + Balance(k, Wip));
        InventoryEqualsTheLayers(k, Coating, Plant, FinishedGoods);
        Assert.Equal(CostStateOf(k, Spent, Plant)!.PoolValue, Inv(k, Spent));
        Assert.Equal(CostStateOf(k, Solvent, Plant)!.PoolValue, Inv(k, Solvent));
        EveryEntryBalances(k);
    }

    // --- E76: page splits ---------------------------------------------------------------------------------------------------

    [Fact]
    public void E76_a_paged_settlement_values_every_outbound_line_cumulatively_wherever_the_pages_split()
    {
        // MF264's history (c = 523/260; 100 into MO-50, 80 into MO-52, then 2,500 issues of 1 l on 10 Dec) settles in three
        // pages that split inside the issue documents. Cumulative rounding makes the issues' total
        // round(c × 2680) − round(c × 180) = 5390.92 − 362.08 = 5028.84, whatever the split; a page that restarted the
        // cumulative position, or rounded per line (2,500 × 2.01 = 5025.00), would not.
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
        var adjustment = Balance(h.Kernel, Adjustment);
        for (var document = 0; document < 5; document++)
        {
            h.Run(StockOut(Dec(10), Plant, [.. Enumerable.Range(0, 500).Select(_ => ILine(Solvent, 1m, "S-1"))]));
        }

        var runs = 0;
        do
        {
            h.Run(Settle(Solvent, Dec26));
        }
        while (CycleOf(h.Kernel, Solvent, Dec26)!.Cursor is not null && ++runs < 5);

        var k = h.Kernel;
        Assert.Equal(3, CycleOf(k, Solvent, Dec26)!.Entries.Count);
        var c = Q.Parse("523/260");
        Assert.Equal((c * Q.Of(2680m)).Round() - (c * Q.Of(180m)).Round(), Balance(k, Adjustment) - adjustment);
        Assert.Equal(5028.84m, Balance(k, Adjustment) - adjustment);
        Assert.Equal((c * Q.Of(100m)).Round(), ConsumedValue(k, mo50, Solvent));
        Assert.Equal((c * Q.Of(180m)).Round() - (c * Q.Of(100m)).Round(), ConsumedValue(k, mo52, Solvent));
        Assert.Equal(0.00m, Inv(k, Solvent));
        EveryEntryBalances(k);
    }

    // --- E77: a revaluation inside the period on a member stream -------------------------------------------------------------

    [Fact]
    public async Task E77_a_revaluation_dated_inside_the_period_is_counted_and_the_pool_closes_at_round_c_times_Q()
    {
        // A charge of 18.00 on GR-50 dated 1 Dec, while all 100 l are on hand: the provisional share revalues SOLVENT/PLANT
        // inside December (a revaluation notice the workers forward). The system counts it once: K_SOLVENT = 218.00, so
        // c = 248.00 / 100 = 62/25, as MF219. The closing value is round(c × Q) and the pool holds exactly that.
        var h = CycHarness();
        var docs = Cyc(h, new CycRun(AfterStep: (step, d) =>
        {
            if (step == 1)
            {
                h.Run(ChargeInvoice(V4, "V4-77", Dec(1), d.Gr50, 1, 18.00m));
            }
        }));

        h.Run(Settle(Solvent, Dec26));

        var k = h.Kernel;
        var solvent = Assert.Single(await CycleSystem(k, Solvent, Dec26), r => r.Kind == "stream" && r.ItemNo == Solvent);
        Assert.Equal(218.00m, solvent.KnownValue);
        foreach (var item in new[] { Solvent, Spent })
        {
            var row = CycleStreamOf(k, item, Plant, Dec26)!;
            Assert.Equal("62/25", row.UnitCostFraction);
            Assert.Equal((Q.Parse("62/25") * Q.Of(row.ClosingQuantity)).Round(), row.ClosingValue);
            Assert.Equal(row.ClosingValue, Inv(k, item));
            Assert.Equal(row.ClosingValue, CostStateOf(k, item, Plant)!.PoolValue);
            Assert.Equal(0.00m, row.Rest);
        }

        Assert.Equal(158.72m, Inv(k, Spent));
        Assert.Equal((248.00m, 198.40m), (ConsumedValue(k, docs.Mo50, Solvent), ConsumedValue(k, docs.Mo52, Solvent)));
        Assert.Equal(0.00m, Balance(k, PriceDifference, Vendor(V4)));
        Assert.All(new[] { docs.Mo50, docs.Mo51, docs.Mo52 }, o => Assert.Equal(0.00m, WipOf(k, o)));
        EveryEntryBalances(k);
    }

    // --- E78: cogs.adjustments ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task E78_cogs_adjustments_shows_the_COGS_change_a_cycle_settlement_causes()
    {
        // MF213 through MF185's read: MO-50's COATING +6.00 reaches SH-50 (2 of 10) as round(6.00 × 2 / 10) = 1.20 on 4010.
        var h = CycHarness();
        var docs = Cyc(h);
        Assert.NotNull(docs.Sh50);
        h.Run(Settle(Solvent, Dec26));

        var rows = await All<CogsAdjustmentRow>(h.Kernel, InventoryM2ReadNames.CogsAdjustments, F(("from", "2026-12-01"), ("to", "2026-12-31")), limit: 200);

        var row = Assert.Single(rows, r => r.ItemNo == Coating);
        Assert.Equal((Cogs, 1.20m, docs.Sh50, false), (row.Account, row.Amount, row.ShipmentNo, row.EarlierSale));
        Assert.Equal(Cogs1(h.Kernel) - 38.00m, rows.Where(r => r.Account == Cogs).Sum(r => r.Amount));
    }

    // --- E79: an open period older than 24 months ---------------------------------------------------------------------------

    [Fact]
    public void E79_an_unsettled_period_older_than_24_months_is_refused_not_skipped()
    {
        // G-CYC in December 2026 is never settled; the books move on to January 2029 (25 months later), where SOLVENT is
        // received. The January 2029 settlement is refused with the typed cost.cycle-history-too-long (field period, args
        // months 24 and period 2029-01), not run as if December 2026 did not exist. The worker's pass on 1 Feb 2029 settles
        // 2026-12 first; it does not skip it.
        var h = CycHarness();
        Cyc(h);
        h.Run(new OpenFiscalYear(Id(), new DateOnly(2028, 1, 1)));
        h.Run(new OpenFiscalYear(Id(), new DateOnly(2029, 1, 1)));
        var day = new DateOnly(2029, 1, 10);
        var po = No(h.Run(Po(V1, day, Plant, PoLine(Solvent, 10m, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, day, RcLine(1, 10m, "S-29")));

        var error = Refused(h, Solvent, "2029-01", "cost.cycle-history-too-long");
        Assert.Equal("period", error.Field);
        Assert.Equal(("24", "2029-01"), (Arg(error, "months"), Arg(error, "period")));

        h.Today = new DateOnly(2029, 2, 1);
        h.Quiesce();
        var first = h.CycleAttempts.First(a => a.Outcome == CostBatchOutcome.Committed);
        Assert.Equal("2026-12", first.Period);
        Assert.NotNull(CycleOf(h.Kernel, Solvent, Dec26));
    }
}
