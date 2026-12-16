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
/// The #788 amendment, C2 (decision 99): a settlement page covers the valued lines whose names fit in its budget, reads
/// and writes the rows of its own lines only, and the final block goes on the last page or a page of its own (MF331,
/// MF332, MF335, MF337, MF341). The exact boundaries are asserted with the budget fixed through the Manufacturing module's
/// test option (<see cref="CycleSettlementOptions.PageBudget"/>, 1,940; 1,937 for MF337 where B = 63; 500 for MF341);
/// with the product's budget only the run count, "names ≤ budget and the next line would not fit" and the footprint
/// bound, as the spec says.
/// </summary>
public sealed class CyclePageTests
{
    private static readonly CycGivens Tolerant = new(CoatTolerance: 50m);

    /// <summary>The valued lines [from, to) of the rounding order.</summary>
    private static List<PageKit.StreamLine> Range(List<PageKit.StreamLine> valued, int from, int to) => valued.Skip(from).Take(to - from).ToList();

    /// <summary>
    /// A page with an exact budget: it read the line rows of exactly <paramref name="own"/> and GR-50, wrote a line row for
    /// each of <paramref name="changed"/>, posted one CA entry (or none) and left the cursor at <paramref name="cursor"/>.
    /// </summary>
    private static void AssertPage(PageRun run, IReadOnlyList<PageKit.StreamLine> own, IReadOnlyList<PageKit.StreamLine> changed, PageKit.StreamLine gr50, long? cursor, bool entry = true)
    {
        Assert.Equal(Keys([.. own, gr50]), LineRowReads(run.Result));
        Assert.Equal(Keys(changed), LineRowsWritten(run.Result));
        Assert.Equal(cursor, run.Cursor);
        Assert.Equal(cursor, run.State.Cursor);
        if (entry)
        {
            Assert.Single(run.Result.JournalEntries);
            Assert.Single(run.Result.Numbers, n => n.Series == CaSeries);
        }
        else
        {
            NothingPosted(run.Result);
            Assert.DoesNotContain(run.Result.Numbers, n => n.Series == CaSeries);
        }
    }

    /// <summary>E76's values after MF331's settlement: the issues total 5028.84, SOLVENT/PLANT closes 0 l at 0.00.</summary>
    private static void AssertE76Values(ManufacturingHarness h, Mf264Docs docs, int entries)
    {
        var k = h.Kernel;
        var c = Q.Parse("523/260");
        Assert.Equal("523/260", CycleStreamOf(k, Solvent, Plant, Dec26)!.UnitCostFraction);
        Assert.Equal((c * Q.Of(2680m)).Round() - (c * Q.Of(180m)).Round(), Balance(k, Adjustment) - docs.AdjustmentBefore);
        Assert.Equal(5028.84m, Balance(k, Adjustment) - docs.AdjustmentBefore);
        Assert.Equal((c * Q.Of(100m)).Round(), ConsumedValue(k, docs.Mo50, Solvent));
        Assert.Equal((c * Q.Of(180m)).Round() - (c * Q.Of(100m)).Round(), ConsumedValue(k, docs.Mo52, Solvent));
        var solvent = CycleStreamOf(k, Solvent, Plant, Dec26)!;
        Assert.Equal((0m, 0.00m), (solvent.ClosingQuantity, solvent.ClosingValue));
        Assert.Equal(0.00m, Inv(k, Solvent));
        Assert.Equal(entries, CycleOf(k, Solvent, Dec26)!.Entries.Count);
        EveryEntryBalances(k);
    }

    // --- MF331 ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF331_with_the_budget_fixed_at_1940_three_pages_split_after_issue_965_and_issue_1935_and_each_reads_only_its_own_lines()
    {
        // [SCENARIO] MF331: run 1 covers the three SOLVENT order lines and issues 1–965 (9 + 1,930 = 1,939), cursor 968; run 2
        // issues 966–1,935 (1,940), cursor 1,938; run 3 issues 1,936–2,500 and SPENT/PLANT's three lines (1,130 + 9) and the
        // final block, cursor null. Every run simulated first; one CA entry each; then cost.cycle-up-to-date.
        var h = PagedHarness(SpecBudget, Tolerant);
        var docs = Mf264History(h);
        var (valued, gr50) = Mf264Lines(h.Kernel);
        Assert.Equal(2_506, valued.Count);
        Assert.Equal((1_939, 1_940, 1_139), (PageNames(Range(valued, 0, 968)), PageNames(Range(valued, 968, 1_938)), PageNames(Range(valued, 1_938, 2_506))));
        Assert.True(PageNames(Range(valued, 0, 969)) > SpecBudget && PageNames(Range(valued, 968, 1_939)) > SpecBudget, "The next line would not fit.");

        var run1 = SettlePage(h, Solvent, Dec26);
        AssertPage(run1, Range(valued, 0, 968), Range(valued, 0, 968), gr50, 968);
        Assert.Equal("posting", Arg(CycleBlocker(h.Refuse(new ClosePeriod(Id(), Dec(1)))), "reason"));
        var run2 = SettlePage(h, Solvent, Dec26);
        AssertPage(run2, Range(valued, 968, 1_938), Range(valued, 968, 1_938), gr50, 1_938);
        Assert.Equal(run1.State.Fingerprint, run2.State.Fingerprint);
        var run3 = SettlePage(h, Solvent, Dec26);
        AssertPage(run3, Range(valued, 1_938, 2_506), Range(valued, 1_938, 2_506), gr50, null);

        foreach (var run in new[] { run1, run2, run3 })
        {
            Assert.True(ModuleNames(run.Names) <= 2_000, $"A page's footprint is at most 2,000 plus its entry's own names: {ModuleNames(run.Names)} module names of {run.Names.Count}.");
        }

        Refused(h, Solvent, Dec26, "cost.cycle-up-to-date");
        AssertE76Values(h, docs, entries: 3);
        h.Run(new ClosePeriod(Id(), Dec(1)));
    }

    [Fact]
    public void MF331_with_the_products_budget_three_runs_each_filled_to_its_budget_within_the_footprint_bound()
    {
        // [SCENARIO] MF331 with the product's budget max(2,000 − B, 500): three runs for every B up to 327. Each page's
        // names are at most its budget and the next line would not fit, with B taken from the run's own reads (every read
        // that is not one of the page's own names). The kernel's own reads and those made after the first line (the
        // entry's), which the settlement does not count in B, make that estimate up to 4 names high today, hence the
        // slack of 6; every page's module names at most 2,000.
        const int slack = 6;
        var h = PagedHarness(null, Tolerant);
        var docs = Mf264History(h);
        var (valued, gr50) = Mf264Lines(h.Kernel);

        var runs = SettleAll(h, Solvent, Dec26);

        Assert.Equal(3, runs.Count);
        var from = 0;
        foreach (var run in runs)
        {
            var to = run.Cursor is { } c ? (int)c : valued.Count;
            Assert.True(to > from, "Every page covers at least one line.");
            var own = Range(valued, from, to);
            Assert.Equal(Keys([.. own, gr50]), LineRowReads(run.Result));
            var reads = run.Result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream).ToHashSet();
            var ownRows = own.Count * 2;
            // B: every name the run read that is not one of the page's own names. The page's own reads are its lines' two
            // rows and the notice row of each distinct production order its lines name (the base holds the inboxes); every
            // other read, cost notices of the members included, is B's.
            var orderNotices = own.Select(l => l.Line.CostObject).OfType<CostObjectRef>().Distinct().Count();
            var b = reads.Count - ownRows - orderNotices;
            var budget = Math.Max(2_000 - b, 500);
            var names = PageNames(own);
            Record($"MF331 product budget, page {from}–{to}: B ≈ {b}, budget {budget}, names {names}");
            Assert.True(names <= budget + slack, $"Page {from}–{to}: {names} names against a budget of {budget} (B ≈ {b}).");
            if (run.Cursor is not null)
            {
                Assert.True(PageNames(Range(valued, from, to + 1)) > budget - slack, $"Page {from}–{to}: the next line would fit in {budget}.");
            }

            Assert.True(ModuleNames(run.Names) <= 2_000, $"Page {from}–{to}: {ModuleNames(run.Names)} module names.");
            Assert.Single(run.Result.JournalEntries);
            from = to;
        }

        Assert.Equal(valued.Count, from);
        Refused(h, Solvent, Dec26, "cost.cycle-up-to-date");
        AssertE76Values(h, docs, entries: 3);
    }

    // --- MF332 ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF332_four_shipments_of_500_lines_cost_three_names_a_line_and_settle_in_four_pages_moving_23_07_to_COGS()
    {
        // [SCENARIO] MF332 (budget 1,940): run 1 covers the three order lines and shipment lines 1–643 (9 + 1,929), cursor
        // 646; runs 2 and 3 646 shipment lines each, cursors 1,292 and 1,938; run 4 shipment lines 1,936–2,000 and SPENT's
        // three lines (195 + 9) and the final block. c stays 523/260; the shipments' 4,000.00 settle at 4,023.07.
        var h = PagedHarness(SpecBudget, Tolerant);
        var docs = Mf264History(h, new Mf264Shape(ShipmentDocuments: 4));
        var (valued, gr50) = Mf264Lines(h.Kernel);
        Assert.Equal(2_006, valued.Count);
        var cogs = Balance(h.Kernel, Cogs);
        var bounds = new (int From, int To, long? Cursor)[] { (0, 646, 646), (646, 1_292, 1_292), (1_292, 1_938, 1_938), (1_938, 2_006, null) };
        Assert.Equal(new[] { 1_938, 1_938, 1_938, 204 }, bounds.Select(p => PageNames(Range(valued, p.From, p.To))).ToArray());

        var runs = new List<PageRun>();
        foreach (var (from, to, cursor) in bounds)
        {
            var run = SettlePage(h, Solvent, Dec26);
            AssertPage(run, Range(valued, from, to), Range(valued, from, to), gr50, cursor);
            runs.Add(run);
        }

        var k = h.Kernel;
        Refused(h, Solvent, Dec26, "cost.cycle-up-to-date");
        Assert.Equal("523/260", CycleStreamOf(k, Solvent, Plant, Dec26)!.UnitCostFraction);
        Assert.Equal(4, CycleOf(k, Solvent, Dec26)!.Entries.Count);
        var cogsLines = runs.SelectMany(r => r.Result.JournalEntries).SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == Cogs).ToArray();
        Assert.Equal(23.07m, cogsLines.Sum(l => l.Amount.Amount));
        Assert.All(cogsLines, l => Assert.Equal(Customer(C1), l.Party));
        Assert.Equal(23.07m, Balance(k, Cogs) - cogs);
        var c = Q.Parse("523/260");
        Assert.Equal(4023.07m, (c * Q.Of(2180m)).Round() - (c * Q.Of(180m)).Round());
        var rows = await All<CogsAdjustmentRow>(k, InventoryM2ReadNames.CogsAdjustments, F(("from", "2026-12-01"), ("to", "2026-12-31")), limit: 200);
        var solventRows = rows.Where(r => r.ItemNo == Solvent).ToArray();
        Assert.Equal(2_000, solventRows.Length);
        Assert.Equal(23.07m, solventRows.Sum(r => r.Amount));
        Assert.Equal(docs.Shipments.Order(StringComparer.Ordinal), solventRows.Select(r => r.ShipmentNo).Distinct().Order(StringComparer.Ordinal));
        var solvent = CycleStreamOf(k, Solvent, Plant, Dec26)!;
        Assert.Equal((500m, 1005.77m), (solvent.ClosingQuantity, solvent.ClosingValue));
        Assert.Equal((c * Q.Of(500m)).Round(), Inv(k, Solvent));
        EveryEntryBalances(k);
    }

    [Fact]
    public void MF332_with_the_products_budget_four_runs_within_the_footprint_bound()
    {
        // [SCENARIO] MF332 with the product's budget: four runs for every B up to 494; every page's module names at most 2,000.
        var h = PagedHarness(null, Tolerant);
        Mf264History(h, new Mf264Shape(ShipmentDocuments: 4));

        var runs = SettleAll(h, Solvent, Dec26);

        Assert.Equal(4, runs.Count);
        Assert.All(runs, r => Assert.True(ModuleNames(r.Names) <= 2_000, $"{ModuleNames(r.Names)} module names."));
        Assert.Equal(1005.77m, CycleStreamOf(h.Kernel, Solvent, Plant, Dec26)!.ClosingValue);
    }

    // --- MF335 ------------------------------------------------------------------------------------------------------------------

    /// <summary>MF331's three runs with the budget 1,940: the reference values of MF335 and MF341.</summary>
    private static ManufacturingHarness Mf331Settled()
    {
        var h = PagedHarness(SpecBudget, Tolerant);
        Mf264History(h);
        SettleAll(h, Solvent, Dec26, simulate: false);
        return h;
    }

    /// <summary>December's stream rows, marks aside (C3's marks are MF336's; here the histories' movement rows differ).</summary>
    private static string StreamRows(ManufacturingHarness h) =>
        Json(new[] { Unmarked(CycleStreamOf(h.Kernel, Solvent, Plant, Dec26)), Unmarked(CycleStreamOf(h.Kernel, Spent, Plant, Dec26)) });

    [Fact]
    public void MF335_a_cursor_stored_as_changes_lagging_the_lines_resumes_there_and_lines_already_at_target_post_nothing()
    {
        // [SCENARIO] MF335 (a): MF331 after run 1 with the cursor set to 600. Run 2 covers lines 601–1,570 (⌊1,940 / 2⌋ =
        // 970 lines): 601–968 are at their target and post nothing; run 3 covers 1,571–2,506 (933 issues and SPENT's three
        // lines, 1,875) and the final block. Every value equals MF331's.
        var reference = Mf331Settled();
        var h = PagedHarness(SpecBudget, Tolerant);
        var docs = Mf264History(h);
        var (valued, gr50) = Mf264Lines(h.Kernel);
        SettlePage(h, Solvent, Dec26);
        SeedCursor(h, Solvent, Dec26, 600);
        Assert.Equal(1_875, PageNames(Range(valued, 1_570, 2_506)));

        var run2 = SettlePage(h, Solvent, Dec26);
        AssertPage(run2, Range(valued, 600, 1_570), Range(valued, 968, 1_570), gr50, 1_570);
        var run3 = SettlePage(h, Solvent, Dec26);
        AssertPage(run3, Range(valued, 1_570, 2_506), Range(valued, 1_570, 2_506), gr50, null);

        Refused(h, Solvent, Dec26, "cost.cycle-up-to-date");
        Assert.Equal(reference.Values(), h.Values());
        Assert.Equal(StreamRows(reference), StreamRows(h));
        AssertE76Values(h, docs, entries: 3);
    }

    [Fact]
    public async Task MF335_an_old_cursor_inside_the_rests_is_clamped_and_the_next_run_is_the_final_block_alone_posting_nothing()
    {
        // [SCENARIO] MF335 (b): MF331 after run 3 with the cursor set to 2,510. It is clamped to 2,506; the next run is the
        // final block alone: the rests are already posted, so it posts nothing and saves the stream rows; cursor null, then
        // cost.cycle-up-to-date. Every value equals MF331's.
        var reference = Mf331Settled();
        var h = Mf331Settled();
        var rows = StreamRows(h);
        SeedCursor(h, Solvent, Dec26, 2_510);
        Assert.Contains(await Cycles(h.Kernel, Dec26), r => r.CycleKey == Solvent && r.Status == CycleStatus.Posting);

        var run = SettlePage(h, Solvent, Dec26);

        Assert.Empty(LineRowsWritten(run.Result));
        Assert.Null(run.Cursor);
        NothingPosted(run.Result);
        Assert.DoesNotContain(run.Result.Numbers, n => n.Series == CaSeries);
        Assert.Contains(run.Result.Steps.SelectMany(s => s.Records), r => r.Record == InventoryM3bStreams.CostCycleStream(Company, Solvent, Plant, Dec26));
        Refused(h, Solvent, Dec26, "cost.cycle-up-to-date");
        Assert.Equal(reference.Values(), h.Values());
        Assert.Equal(rows, StreamRows(h));
        Assert.Equal(3, CycleOf(h.Kernel, Solvent, Dec26)!.Entries.Count);
    }

    // --- MF337 ------------------------------------------------------------------------------------------------------------------

    /// <summary>MF337's history: MF264's with GR-50 of 3,100 l; then GR-55 SOLVENT 600 l × 2.00 lot S-5 on 2 Jan and issues of 500 and 100 lines × 1 l on 3 Jan, all costed.</summary>
    private static (Mf264Docs Docs, List<PageKit.StreamLine> January) Mf337History(ManufacturingHarness h)
    {
        var docs = Mf264History(h, new Mf264Shape(Receipt: 3_100m));
        var po = No(h.Run(Po(V1, Jan(2), Plant, PoLine(Solvent, 600m, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Jan(2), RcLine(1, 600m, "S-5")));
        h.Run(StockOut(Jan(3), Plant, [.. Enumerable.Range(0, 500).Select(_ => ILine(Solvent, 1m, "S-5"))]));
        h.Run(StockOut(Jan(3), Plant, [.. Enumerable.Range(0, 100).Select(_ => ILine(Solvent, 1m, "S-5"))]));
        Assert.False(CostPending(h.Kernel, Solvent, Plant), "The January rows are costed.");
        var january = InRoundingOrder(LinesOf(h.Kernel, Solvent, Plant).Where(l => l.Date.Year == 2027)).ToList();
        Assert.Equal(601, january.Count);
        return (docs, january);
    }

    /// <summary>Each line's value: as costed (<c>cost-movement</c>) plus the settlement's change (<c>cost-cycle-line</c>).</summary>
    private static Dictionary<string, decimal> LineValues(InMemoryKernel kernel, IEnumerable<PageKit.StreamLine> lines) =>
        lines.ToDictionary(
            l => l.Key.ToString(),
            l => (kernel.State<CostMovementRow>(InventoryStreams.CostMovement(Company, l.Key.Item, l.Key.Location, l.Key.Version, l.Key.Line))?.Actual ?? 0m)
                + (kernel.State<CostCycleLineState>(CycleSettlementStreams.Line(Company, l.Key.Item, l.Key.Location, l.Key.Version, l.Key.Line))?.Delta ?? 0m),
            StringComparer.Ordinal);

    /// <summary>
    /// MF337's pages: with c = 623/310 some 1 l issues are already at their target 2.00 and post nothing (as MF335 (a)), so a
    /// page reads both rows of every line it covers but writes the <c>cost-cycle-line</c> row of exactly the lines whose
    /// value it changes, a subset of them.
    /// </summary>
    private static PageRun ChangingPage(ManufacturingHarness h, IReadOnlyList<PageKit.StreamLine> own, PageKit.StreamLine gr50, long? cursor)
    {
        var before = LineValues(h.Kernel, own);
        var run = SettlePage(h, Solvent, Dec26);
        var after = LineValues(h.Kernel, own);
        var changed = own.Where(l => before[l.Key.ToString()] != after[l.Key.ToString()]).ToList();
        Assert.Equal(Keys([.. own, gr50]), LineRowReads(run.Result));
        Assert.Subset(Keys(own).ToHashSet(StringComparer.Ordinal), LineRowsWritten(run.Result).ToHashSet(StringComparer.Ordinal));
        Assert.Equal(Keys(changed), LineRowsWritten(run.Result));
        Assert.Equal((cursor, cursor), (run.Cursor, run.State.Cursor));
        Assert.Single(run.Result.JournalEntries);
        Assert.Single(run.Result.Numbers, n => n.Series == CaSeries);

        // The issues of 1 l take round(c × S_i) − round(c × S_(i−1)): 2.00 or 2.01, so some stay at 2.00 and most change.
        var issues = own.Where(l => l.Kind == StockMovementKind.Issue && Math.Abs(l.Line.Quantity) == 1m).ToList();
        Assert.All(issues, l => Assert.Contains(Math.Abs(after[l.Key.ToString()]), new[] { 2.00m, 2.01m }));
        var unchanged = issues.Count(l => Math.Abs(after[l.Key.ToString()]) == 2.00m);
        Assert.InRange(unchanged, 1, issues.Count / 10);
        return run;
    }

    private static bool CostPending(InMemoryKernel kernel, string item, string location) =>
        Movement(kernel, item, location, (CostStateOf(kernel, item, location)?.Position ?? 0) + 1) is not null;

    [Fact]
    public void MF337_a_re_take_that_does_not_fit_goes_on_a_page_of_its_own_and_the_close_waits_for_it()
    {
        // [SCENARIO] MF337: B = 63 (three January movement rows), b = 1,937, fixed through the test option. Run 1 covers the
        // three order lines and issues 1–964; run 2 issues 965–1,932; run 3 issues 1,933–2,500 and SPENT's three lines
        // (1,145), not the final block (its re-take of 601 lines needs 1,202): cursor 2,506, still open, the close refused
        // with reason posting. Run 4 is the final block alone. Every value equals the one-page settlement.
        const int budget = 1_937;
        var h = PagedHarness(budget, Tolerant);
        var (_, january) = Mf337History(h);
        var (valued, gr50) = Mf264Lines(h.Kernel);
        Assert.Equal((1_937, 1_936, 1_145, 1_202), (PageNames(Range(valued, 0, 967)), PageNames(Range(valued, 967, 1_935)), PageNames(Range(valued, 1_935, 2_506)), PageNames(january)));

        ChangingPage(h, Range(valued, 0, 967), gr50, 967);
        ChangingPage(h, Range(valued, 967, 1_935), gr50, 1_935);
        var run3 = ChangingPage(h, Range(valued, 1_935, 2_506), gr50, 2_506);
        Assert.DoesNotContain(run3.Result.Steps.SelectMany(s => s.Records), r => r.Record == InventoryM3bStreams.CostCycleStream(Company, Solvent, Plant, Dec26));
        Assert.Equal("posting", Arg(CycleBlocker(h.Refuse(new ClosePeriod(Id(), Dec(1)))), "reason"));

        var run4 = SettlePage(h, Solvent, Dec26);
        Assert.Null(run4.Cursor);
        Assert.Equal(Keys([.. january, gr50]), LineRowReads(run4.Result));
        Assert.Contains(run4.Result.Steps.SelectMany(s => s.Records), r => r.Record == InventoryM3bStreams.CostCycleStream(Company, Solvent, Plant, Dec26));
        Refused(h, Solvent, Dec26, "cost.cycle-up-to-date");

        var onePage = PagedHarness(Unbounded, Tolerant, maxPlanFootprint: NoFootprintLimit);
        Mf337History(onePage);
        var single = SettlePage(onePage, Solvent, Dec26);
        Assert.Null(single.Cursor);
        Assert.Equal(onePage.Values(), h.Values());
        Assert.Equal(StreamRows(onePage), StreamRows(h));
        var solvent = CycleStreamOf(h.Kernel, Solvent, Plant, Dec26)!;
        Assert.Equal(("623/310", 500m, 1004.84m), (solvent.UnitCostFraction, solvent.ClosingQuantity, solvent.ClosingValue));
        EveryEntryBalances(h.Kernel);
    }

    // --- MF341 ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF341_2500_single_line_documents_with_the_floor_budget_of_500_settle_in_eleven_pages_and_the_figures_are_recorded()
    {
        // [SCENARIO] MF341 (a limit scenario, outside decision 17's measurement): budget 500 by the test option. Run 1
        // covers the three order lines and issues 1–245 (9 + 490 = 499), cursor 248; runs 2–10 250 issues each (246–2,495);
        // run 11 issues 2,496–2,500, SPENT's three lines and the final block. Every value equals MF331's. The test records
        // each run's footprint, the close's and those of the cost batches of the 10 Dec documents.
        const int budget = 500;
        var reference = Mf331Settled();
        var h = PagedHarness(budget, Tolerant);
        var batchesBefore = h.Kernel.Log.Count;
        Mf264History(h, new Mf264Shape(IssueDocuments: 2_500, LinesPerDocument: 1));
        var (valued, gr50) = Mf264Lines(h.Kernel);
        Assert.Equal(2_506, valued.Count);

        var bounds = new List<(int From, int To)> { (0, 248) };
        for (var page = 0; page < 9; page++)
        {
            bounds.Add((248 + (page * 250), 248 + ((page + 1) * 250)));
        }

        bounds.Add((2_498, 2_506));
        Assert.Equal(499, PageNames(Range(valued, 0, 248)));
        Assert.All(bounds.Skip(1).SkipLast(1), b => Assert.Equal(500, PageNames(Range(valued, b.From, b.To))));

        for (var i = 0; i < bounds.Count; i++)
        {
            var (from, to) = bounds[i];
            var run = SettlePage(h, Solvent, Dec26);
            AssertPage(run, Range(valued, from, to), Range(valued, from, to), gr50, i == bounds.Count - 1 ? null : to);
            Record($"MF341 run {i + 1}: lines {from + 1}–{to}, footprint {run.Names.Count} ({ModuleNames(run.Names)} module names)");
        }

        var close = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), Dec(1))));
        Record($"MF341 close: footprint {Names(close).Count}");
        foreach (var e in h.Kernel.Log.Skip(batchesBefore).Where(e => e.Event is CostApplied { ItemNo: Solvent, LocationCode: Plant, MovementDate: var d } && d == Dec(10)))
        {
            Record($"MF341 cost batch {((CostApplied)e.Event).FromVersion}–{((CostApplied)e.Event).ToVersion}: footprint {AuditNames(h.Kernel, e.CommandId).Count}");
        }

        Refused(h, Solvent, Dec26, "cost.cycle-up-to-date");
        Assert.Equal(reference.Values(), h.Values());
        Assert.Equal(StreamRows(reference), StreamRows(h));
    }
}
