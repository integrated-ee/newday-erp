using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.PageKit;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The #788 amendment, C3 (decision 100): each stream row records where its run's scan of movement rows and notices ended
/// (<see cref="CostCycleStreamState.ScanVersion"/>, <see cref="CostCycleStreamState.LaterVersions"/> and the notice marks),
/// and the next period starts there (MF336); and C2's "no page of a period while an earlier one has a page left"
/// (MF334 (c)).
/// </summary>
public sealed class CycleScanMarkTests
{
    private const string Thinner = "THINNER";

    /// <summary>
    /// MF336's history: G-CYC; GR-51 SOLVENT 100 l lot S-3 dated 5 Jan entered before December is settled; the worker's
    /// pass of 1 Jan settles December; November and December closed; then MF220's January (MO-55, V4's 18.00 charge on
    /// GR-50 on 8 Jan). With <paramref name="withoutMarks"/>, December's stream rows are replaced through SeedRecord by rows
    /// without marks, as rows written before #788, before January is settled.
    /// </summary>
    private static (ManufacturingHarness H, long Gr51, CostCycleStreamState SolventDec, CostCycleStreamState SpentDec) Mf336(bool withoutMarks)
    {
        var h = CycHarness();
        var docs = Cyc(h);
        var po = No(h.Run(Po(V1, Jan(5), Plant, PoLine(Solvent, 100m, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Jan(5), RcLine(1, 100m, "S-3")));
        var gr51 = StockVersion(h.Kernel, Solvent, Plant);
        Assert.Equal(Jan(5), Movement(h.Kernel, Solvent, Plant, gr51)!.PostingDate);

        h.Today = Jan(1);
        h.Quiesce();
        h.Today = null;
        Assert.Null(CycleOf(h.Kernel, Solvent, Dec26)!.Cursor);
        var solventDec = CycleStreamOf(h.Kernel, Solvent, Plant, Dec26)!;
        var spentDec = CycleStreamOf(h.Kernel, Spent, Plant, Dec26)!;
        CloseThrough(h, Dec(1));
        if (withoutMarks)
        {
            h.Kernel.SeedRecord(InventoryM3bStreams.CostCycleStream(Company, Solvent, Plant, Dec26), Unmarked(solventDec)!);
            h.Kernel.SeedRecord(InventoryM3bStreams.CostCycleStream(Company, Spent, Plant, Dec26), Unmarked(spentDec)!);
        }

        var mo55 = OrderNo(h.Run(CoOrder(Coating, 10m, Jan(5))));
        h.Run(Release(mo55, Jan(5)));
        h.Run(Consume(mo55, Jan(6), Comp(1, 100m, lot: "S-3")));
        h.Run(Time(mo55, Jan(6), Op(10, 5m)));
        h.Run(OutputLines(mo55, Jan(7), OutLine(1, 10m), OutLine(2, 80m, "SP-3")));
        h.Run(ChargeInvoice(V4, "V4-51", Jan(8), docs.Gr50, 1, 18.00m));
        return (h, gr51, solventDec, spentDec);
    }

    /// <summary>The movement rows of a stream a result read are GR-51 or above the stream's December mark, none dated in December.</summary>
    private static void ReadsFromTheMarks(ManufacturingHarness h, ExecutionResult result, string item, CostCycleStreamState december, long? gr51)
    {
        var reads = MovementReads(result, item, Plant);
        Assert.All(reads, v => Assert.True(v == gr51 || v > december.ScanVersion, $"{item}/PLANT version {v} is neither listed nor above the mark {december.ScanVersion}."));
        Assert.All(reads, v => Assert.False(Movement(h.Kernel, item, Plant, v) is { PostingDate: { Year: 2026, Month: 12 } }, $"{item}/PLANT version {v} is dated in December."));
        var above = Enumerable.Range((int)december.ScanVersion!.Value + 1, (int)(StockVersion(h.Kernel, item, Plant) - december.ScanVersion.Value)).Select(v => (long)v);
        Assert.All(above, v => Assert.Contains(v, reads));
        if (gr51 is { } listed)
        {
            Assert.Contains(listed, reads);
        }
    }

    [Fact]
    public void MF336_Decembers_rows_record_the_scan_marks_and_January_reads_only_GR_51_and_the_rows_above_them()
    {
        // [SCENARIO] MF336: December's SOLVENT/PLANT row records scanVersion (its last movement version on 1 Jan) and
        // laterVersions [GR-51's version]; SPENT/PLANT's lists none. The January settlement's and the January close's reads
        // hold GR-51's movement row and the rows above the marks, and no movement row of SOLVENT/PLANT or SPENT/PLANT dated
        // in December. January's values are MF220's.
        var (h, gr51, solventDec, spentDec) = Mf336(withoutMarks: false);
        var k = h.Kernel;
        Assert.Equal(gr51, solventDec.ScanVersion);
        Assert.Equal(new[] { gr51 }, solventDec.LaterVersions);
        Assert.NotNull(solventDec.ScanNotice);
        Assert.Equal(Array.Empty<long>(), solventDec.LaterNotices);
        Assert.NotNull(spentDec.ScanVersion);
        Assert.Equal(Array.Empty<long>(), spentDec.LaterVersions);
        Assert.NotNull(spentDec.ScanNotice);
        Assert.Equal(Array.Empty<long>(), spentDec.LaterNotices);

        var january = SettlePage(h, Solvent, Jan27);
        Assert.Null(january.Cursor);
        ReadsFromTheMarks(h, january.Result, Solvent, solventDec, gr51);
        ReadsFromTheMarks(h, january.Result, Spent, spentDec, null);

        Assert.Equal("109/50", CycleStreamOf(k, Solvent, Plant, Jan27)!.UnitCostFraction);
        Assert.Equal("67/30", CycleStreamOf(k, Spent, Plant, Jan27)!.UnitCostFraction);
        Assert.Equal((144m, 321.60m), (Position(k, Spent, Plant).Quantity, Inv(k, Spent)));

        var close = new ClosePeriod(Id(), Jan(1));
        var simulated = k.Simulate(TestContexts.Default, CommandPlan.Of(close));
        var closed = h.Run(close);
        Assert.Equal(Sorted(Names(simulated)), Sorted(Names(closed)));
        ReadsFromTheMarks(h, closed, Solvent, solventDec, gr51);
        ReadsFromTheMarks(h, closed, Spent, spentDec, null);
    }

    /// <summary>The notices of SOLVENT/PLANT's inbox, by number.</summary>
    private static List<CostNoticeState> SolventNotices(InMemoryKernel k)
    {
        var target = InventoryM2Streams.StockTarget(Solvent, Plant);
        var counter = k.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, target))?.Counter ?? 0;
        return [.. Enumerable.Range(1, (int)counter).Select(n => k.State<CostNoticeState>(InventoryM2Streams.CostNotice(Company, target, n))).OfType<CostNoticeState>()];
    }

    /// <summary>The notice numbers of SOLVENT/PLANT's inbox a result read.</summary>
    private static long[] SolventNoticeReads(ExecutionResult result)
    {
        var prefix = $"{Company.Value:D}:{InventoryM2Streams.StockTarget(Solvent, Plant)}:";
        return [.. result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream)
            .Where(st => st.Category == InventoryM2Streams.CostNoticeCategory && st.Key.StartsWith(prefix, StringComparison.Ordinal))
            .Select(st => long.Parse(st.Key[prefix.Length..], System.Globalization.CultureInfo.InvariantCulture))
            .Distinct().Order()];
    }

    [Fact]
    public void MF336_notice_marks_a_notice_dated_after_the_period_is_listed_and_January_reads_it_and_no_other_notice_below_the_mark()
    {
        // [SCENARIO] MF336, the notice marks (scanNotice, laterNotices). A member stock stream gets a cost notice only from
        // an output posted before its item became a member: SOLVENT has no recovery BOM yet; MO-A (THINNER, FIFO, from
        // WATER, a non-member) outputs SOLVENT 80 l lot S-A at PLANT on 3 Nov as a co-product, not a cycle output. The
        // recovery BOM valid from 1 Dec then closes the loop (December is the cycle's first month) and G-CYC runs in
        // December. A late WATER consumption on MO-A dated 4 Dec sends SOLVENT/PLANT a notice dated in December; another
        // dated 5 Jan, posted (with GR-51) before the worker settles December on 1 Jan, sends one dated after the period.
        // December's SOLVENT/PLANT row lists the January notice in laterNotices; the January settlement reads it and no
        // notice numbered at or below December's scanNotice other than the listed ones.
        var h = CycHarness(
            new CycGivens(WithSolventBom: false),
            Item(Thinner, "Thinner", "L", Goods, CostingMethod.Fifo),
            CoBom(Thinner, V1Code, Oct(1), [Line(Water, 1m)], [new BomOutput(Thinner, 1m), new BomOutput(Solvent, 1m)], new BomAllocation(AllocationMethod.Physical)),
            Certify(Thinner, V1Code));
        var waterPo = No(h.Run(Po(V1, Nov(1), Plant, PoLine(Water, 200m, 1.00m))), "PO");
        h.Run(IssuePo(waterPo));
        h.Run(Receive(waterPo, Nov(1), RcLine(1, 200m)));
        var moA = OrderNo(h.Run(CreateOrder(Thinner, 80m, Nov(2))));
        h.Run(Release(moA, Nov(2)));
        h.Run(Consume(moA, Nov(2), Comp(1, 80m)));
        h.Run(OutputLines(moA, Nov(3), OutLine(1, 80m), OutLine(2, 80m, "S-A")));
        foreach (var command in SolventBom(new CycGivens(SolventBomFrom: Dec(1))))
        {
            h.Run(command);
        }

        var docs = Cyc(h);
        h.Run(Consume(moA, Dec(4), Comp(1, 5m)));
        var po = No(h.Run(Po(V1, Jan(5), Plant, PoLine(Solvent, 100m, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Jan(5), RcLine(1, 100m, "S-3")));
        h.Run(Consume(moA, Jan(5), Comp(1, 5m)));

        h.Today = Jan(1);
        h.Quiesce();
        h.Today = null;
        var k = h.Kernel;
        Assert.Null(CycleOf(k, Solvent, Dec26)!.Cursor);
        var december = CycleStreamOf(k, Solvent, Plant, Dec26)!;
        var notices = SolventNotices(k);
        Record("marks " + Json(new { december.ScanNotice, december.LaterNotices }) + " notices " + Json(notices.Select(x => new { x.N, x.Date, x.Source })));
        var inDecember = Assert.Single(notices, x => x.Date.Year == 2026 && x.Date.Month == 12).N;
        var afterPeriod = Assert.Single(notices, x => x.Date > Dec(31)).N;
        Assert.True(december.ScanNotice >= Math.Max(inDecember, afterPeriod), $"December's scanNotice {december.ScanNotice} covers the applied notices {inDecember} and {afterPeriod}.");
        Assert.Equal(new[] { afterPeriod }, december.LaterNotices);

        // MF336's givens close December before January (as the movement-row test's history does): January's settlement first
        // checks the earlier period (decisions 57 and 72), and an open December's status builds December's system, which has
        // no November row and so reads SOLVENT/PLANT's notices from 1. Once December is closed, only the marks apply.
        CloseThrough(h, Dec(1));

        // January: MF220's MO-55 on GR-51's lot and V4's 18.00 on GR-50 (8 Jan).
        var mo55 = OrderNo(h.Run(CoOrder(Coating, 10m, Jan(5))));
        h.Run(Release(mo55, Jan(5)));
        h.Run(Consume(mo55, Jan(6), Comp(1, 100m, lot: "S-3")));
        h.Run(Time(mo55, Jan(6), Op(10, 5m)));
        h.Run(OutputLines(mo55, Jan(7), OutLine(1, 10m), OutLine(2, 80m, "SP-3")));
        h.Run(ChargeInvoice(V4, "V4-51", Jan(8), docs.Gr50, 1, 18.00m));

        var january = SettlePage(h, Solvent, Jan27);

        Assert.Null(january.Cursor);
        var reads = SolventNoticeReads(january.Result);
        Assert.Contains(afterPeriod, reads);
        Assert.DoesNotContain(inDecember, reads);
        Assert.All(reads, r => Assert.True(r > december.ScanNotice || december.LaterNotices!.Contains(r), $"Notice {r} is at or below December's scanNotice {december.ScanNotice} and not listed."));
        Assert.All(notices.Where(x => x.N > december.ScanNotice), x => Assert.Contains(x.N, reads));
        EveryEntryBalances(k);
    }

    [Fact]
    public void MF336_without_marks_as_rows_written_before_788_the_reads_start_at_version_1_and_values_and_fingerprint_are_the_same()
    {
        // [SCENARIO] MF336, second part: December's stream rows replaced through SeedRecord by rows without marks.
        var (marked, _, _, _) = Mf336(withoutMarks: false);
        SettlePage(marked, Solvent, Jan27);
        var (h, _, _, _) = Mf336(withoutMarks: true);
        Assert.Null(CycleStreamOf(h.Kernel, Solvent, Plant, Dec26)!.ScanVersion);

        var january = SettlePage(h, Solvent, Jan27);

        Assert.Contains(1L, MovementReads(january.Result, Solvent, Plant));
        Assert.Contains(1L, MovementReads(january.Result, Spent, Plant));
        Assert.Equal(CycleOf(marked.Kernel, Solvent, Jan27)!.Fingerprint, CycleOf(h.Kernel, Solvent, Jan27)!.Fingerprint);
        Assert.Equal(marked.Values(), h.Values());
        foreach (var item in new[] { Solvent, Spent })
        {
            Assert.Equal(Json(Unmarked(CycleStreamOf(marked.Kernel, item, Plant, Jan27))), Json(Unmarked(CycleStreamOf(h.Kernel, item, Plant, Jan27))));
        }

        Assert.Equal("109/50", CycleStreamOf(h.Kernel, Solvent, Plant, Jan27)!.UnitCostFraction);
        Assert.Equal(321.60m, Inv(h.Kernel, Spent));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_notice_dated_after_the_period_holds_its_settlement_only_while_it_is_applied_in_part(bool begun)
    {
        // [SCENARIO] #1005. A notice of more than 500 lines, stored before, is applied in parts. One of January does not concern December, but
        // once a part of it is in the item's pool, December waits for the rest: the settlement takes only whole notices back out of the pool.
        var h = CycHarness();
        Cyc(h);
        var target = InventoryM2Streams.StockTarget(Solvent, Plant);
        h.Kernel.SeedRecord(InventoryM2Streams.CostInbox(Company, target), new CostInboxState(target, 1, 0, Jan(5)) { AppliedLines = begun ? 500 : null });

        var settled = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(Settle(Solvent, Dec26)));

        (string, string?)[] refused = begun ? [(CycleErrors.Pending, "cost.adjust")] : [];
        Assert.Equal(refused, settled.Errors.Select(e => (e.Code, e.Suggestion?.Command)));
    }

    [Fact]
    public async Task MF334c_a_period_waits_for_the_earlier_periods_pages_even_with_fixed_values_and_then_settles_on_the_fixed_basis()
    {
        // [SCENARIO] MF334 (c): MF262's givens (steps 1–2 in November) with the page budget set to 10 names by the test
        // option. November's settlement is run once and leaves a page (its final block, with the re-take of December's four
        // costed lines, does not fit in 10). cost.settle-cycle SOLVENT 2026-12 with useFixedValues: true is refused
        // cost.cycle-previous-unsettled (field and args period 2026-11), nothing written. Once November's pages are done,
        // the same command commits with basis fixed (MF262).
        var h = PagedHarness(10);
        Cyc(h, new CycRun(StepsOneTwoInNovember: true));
        h.Run(Settle(Solvent, Nov26));
        Assert.NotNull(CycleOf(h.Kernel, Solvent, Nov26)!.Cursor);
        Assert.Contains(await Cycles(h.Kernel, Nov26), r => r.CycleKey == Solvent && r.Status == CycleStatus.Posting);

        var command = Settle(Solvent, Dec26, useFixedValues: true);
        var refused = h.Refuse(command);

        var error = Assert.Single(refused.Errors, e => e.Code == "cost.cycle-previous-unsettled");
        Assert.Equal("period", error.Field);
        Assert.Equal(Nov26, Arg(error, "period"));
        Assert.Null(CycleOf(h.Kernel, Solvent, Dec26));

        for (var run = 0; run < 20 && CycleOf(h.Kernel, Solvent, Nov26)!.Cursor is not null; run++)
        {
            h.Run(Settle(Solvent, Nov26));
        }

        Assert.Null(CycleOf(h.Kernel, Solvent, Nov26)!.Cursor);
        var committed = h.Run(command);
        Assert.Single(Emitted<CostCycleSettled>(committed));
        Assert.Equal(CycleBasis.Fixed, CycleOf(h.Kernel, Solvent, Dec26)!.Basis);
    }
}
