using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Inventory.Tests.A2.InventoryA2TestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.A2;

/// <summary>
/// docs/specs/inventory.md §6 Counts, part A2: INV60–INV68 and INV67b. G6 is INV35 (W/MAIN: A-01 6, A-02 5, 139.70);
/// JAAN counted, and ANNA posts.
/// </summary>
public sealed class CountTests
{
    private static InMemoryKernel G6(params Command[] more) => NewKernelA2([Inv21(), Inv35(), .. more]);

    private static (string? Bin, decimal Book, decimal Counted, decimal Difference, decimal Value)[] CountLines(ExecutionResult result) =>
        [.. Assert.Single(Emitted<StockCountPosted>(result)).Lines.Select(l => (l.Bin, l.BookQuantity, l.CountedQuantity, l.Difference, l.Value))];

    [Fact]
    public async Task INV60_a_count_posts_its_differences_as_one_movement_against_the_adjustment_account()
    {
        var result = GivenA2(Inv21(), Inv35()).When(Inv60());
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;

        // ST-3, stock.count-posted in the document's stream, with the count fields.
        Assert.Equal(new[] { "ST-3" }, result.Executed.Numbers.Select(n => n.Value));
        var posted = Assert.IsType<StockCountPosted>(Assert.Single(result.Executed.Events, e => e.Stream == InventoryStreams.Document(Company, "ST-3")).Event);
        Assert.Equal(("ST-3", Nov30, Nov30, Main, Anna, MonthEnd), (posted.No, posted.PostingDate, posted.CountDate, posted.LocationCode, posted.ApprovedBy, posted.Reason));
        Assert.Equal(new[] { Jaan }, posted.CountedBy);

        // Per line: book / counted / difference / value.
        Assert.Equal(
            new (string?, decimal, decimal, decimal, decimal)[] { (A01, 6m, 5m, -1m, -12.70m), (A02, 5m, 7m, 2m, 25.40m) },
            CountLines(result.Executed));

        // Movement version 3: A-01 −1 at round(139.70 × 1 / 11) = 12.70 (outbound); A-02 +2 at round(127.00 × 2 / 10) = 25.40 (stated).
        var movement = Assert.Single(Emitted<StockMovementPosted>(result.Executed));
        Assert.Equal((W, Main, 3L, "ST-3", Nov30), (movement.ItemNo, movement.LocationCode, movement.Version, movement.DocumentNo, movement.PostingDate));
        Assert.Equal((StockMovementKind.Count, StockMovementKind.Count), (movement.Kind, Movement(kernel, W, Main, 3)!.Kind));
        Assert.Equal(
            new (string?, string?, decimal, decimal, StockValuation)[] { (A01, null, -1m, -12.70m, StockValuation.Outbound), (A02, null, 2m, 25.40m, StockValuation.Stated) },
            RowLines(kernel, W, Main, 3));
        Assert.All(Movement(kernel, W, Main, 3)!.Lines, l => Assert.Equal(Adjustment, l.OffsetAccount));

        // Entry ST-3: 1500 −12.70, 1500 +25.40 (W/MAIN), 4000 −12.70 (one grouped offset line).
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("ST-3", Nov30), (entry.DocumentNo, entry.PostingDate));
        AssertLines(entry, L(InventoryAccount, -12.70m, W, Main), L(InventoryAccount, 25.40m, W, Main), L(Adjustment, -12.70m));

        Assert.Equal((12m, 152.40m), Position(kernel, W, Main));
        Assert.Equal((5m, 7m), (Bucket(kernel, W, Main, A01), Bucket(kernel, W, Main, A02)));
        Assert.Equal(152.40m, StockBalance(kernel, W, Main));
        Assert.DoesNotContain(result.Executed.Warnings, w => w.Code == "count.approver-is-counter");

        // The stock ledger tells a shortage from a surplus.
        var ledger = await All<StockLedgerRow>(kernel, InventoryReadNames.Ledger, Filter(("documentNo", "ST-3")));
        Assert.Equal(
            new[] { (StockMovementKind.CountShortage, A01, -1m, -12.70m), (StockMovementKind.CountSurplus, A02, 2m, 25.40m) },
            ledger.Select(r => (r.Kind, r.Bin!, r.Quantity, r.Value)).OrderBy(r => r.Item2, StringComparer.Ordinal));

        // The count document records date, location, counters, approver, reason and per-line book / counted.
        var view = await View<StockDocumentView>(kernel, InventoryReadNames.StockDocument, "ST-3");
        Assert.Equal((StockDocumentKind.Count, Nov30, (string?)Main, (DateOnly?)Nov30, (string?)Anna, (string?)MonthEnd), (view.Kind, view.PostingDate, view.LocationCode, view.CountDate, view.ApprovedBy, view.Reason));
        Assert.Equal(new[] { Jaan }, view.CountedBy ?? []);
        Assert.Equal(new[] { -12.70m, 25.40m }, view.Lines.Select(l => l.Value));
    }

    [Fact]
    public void INV61_a_count_without_differences_is_on_record_but_moves_nothing_and_posts_no_entry()
    {
        var kernel = G6();
        var journal = kernel.Journal.Count;

        var result = Run(kernel, Count(Nov30, Main, CLine(W, 6m, A01, expected: 6m), CLine(W, 5m, A02)), AnnaPosts);

        Assert.Equal(new[] { "ST-3" }, result.Numbers.Select(n => n.Value));
        Assert.Equal(new (string?, decimal, decimal, decimal, decimal)[] { (A01, 6m, 6m, 0m, 0m), (A02, 5m, 5m, 0m, 0m) }, CountLines(result));
        Assert.Empty(Emitted<StockMovementPosted>(result));
        Assert.Empty(result.JournalEntries);
        Assert.Equal(journal, kernel.Journal.Count);
        Assert.Equal(2L, StreamVersion(kernel, W, Main));
        Assert.Equal((11m, 139.70m), Position(kernel, W, Main));
        Assert.Equal(StockDocumentKind.Count, kernel.State<StockDocumentState>(InventoryStreams.Document(Company, "ST-3"))!.Kind);
    }

    [Fact]
    public void INV62_a_count_whose_book_moved_after_counting_is_refused_and_without_expected_it_posts_against_the_current_book()
    {
        var kernel = G6(Issue(Nov(6), Main, ILine(W, 1m, A01)));

        var error = Error(Refuse(kernel, Count(Nov30, Main, CLine(W, 5m, A01, expected: 6m)), AnnaPosts), "count.book-changed", "lines[0].expectedQuantity");
        Assert.Equal((5m, 6m), (NumberArg(error, "book"), NumberArg(error, "expected")));

        var result = Run(kernel, Count(Nov30, Main, CLine(W, 5m, A01)), AnnaPosts);
        Assert.Equal(new (string?, decimal, decimal, decimal, decimal)[] { (A01, 5m, 5m, 0m, 0m) }, CountLines(result));
        Assert.Empty(result.JournalEntries);
        Assert.Empty(Emitted<StockMovementPosted>(result));
        Assert.Equal(10m, Position(kernel, W, Main).Quantity);
    }

    [Fact]
    public void INV62_a_matching_expected_quantity_posts()
    {
        var kernel = G6();
        var result = Run(kernel, Count(Nov30, Main, CLine(W, 4m, A01, expected: 6m)), AnnaPosts);
        Assert.Equal(new (string?, decimal, decimal, decimal, decimal)[] { (A01, 6m, 4m, -2m, -25.40m) }, CountLines(result));
    }

    [Fact]
    public void INV63_a_surplus_where_there_is_no_stock_needs_a_unit_cost_and_is_valued_at_it()
    {
        var kernel = NewKernelA2();

        Error(Refuse(kernel, Count(Nov30, Shop, CLine(W, 3m)), AnnaPosts), "count.unit-cost-required", "lines[0].unitCost");

        var result = Run(kernel, Count(Nov30, Shop, CLine(W, 3m, unitCost: 12.00m)), AnnaPosts);
        Assert.Equal(
            new (string?, string?, decimal, decimal, StockValuation)[] { (null, null, 3m, 36.00m, StockValuation.Stated) },
            RowLines(kernel, W, Shop, 1));
        AssertLines(Assert.Single(result.JournalEntries), L(InventoryAccount, 36.00m, W, Shop), L(Adjustment, -36.00m));
        Assert.Equal((3m, 36.00m), Position(kernel, W, Shop));
    }

    [Fact]
    public void A_surplus_with_a_stated_unit_cost_uses_it_instead_of_the_average()
    {
        // G6 average is 139.70 / 11 = 12.70; a stated 20.00 gives 2 × 20.00 = 40.00.
        var kernel = G6();
        Run(kernel, Count(Nov30, Main, CLine(W, 7m, A02, unitCost: 20.00m)), AnnaPosts);
        Assert.Equal(40.00m, Assert.Single(Movement(kernel, W, Main, 3)!.Lines).Value);
        Assert.Equal((13m, 179.70m), Position(kernel, W, Main));
    }

    [Fact]
    public void A_count_to_zero_takes_exactly_the_value_that_is_left()
    {
        var kernel = G6();
        var result = Run(kernel, Count(Nov30, Main, CLine(W, 0m, A01), CLine(W, 0m, A02)), AnnaPosts);
        Assert.Equal(new[] { -76.20m, -63.50m }, CountLines(result).Select(l => l.Value));
        Assert.Equal((0m, 0.00m), Position(kernel, W, Main));
        AssertLines(Assert.Single(result.JournalEntries), L(InventoryAccount, -76.20m, W, Main), L(InventoryAccount, -63.50m, W, Main), L(Adjustment, 139.70m));
    }

    [Fact]
    public void INV64_a_serial_count_takes_a_missing_serial_out_and_brings_a_found_one_in()
    {
        var kernel = NewKernelA2(Inv26());

        var refused = Refuse(kernel, Count(Nov30, Main, CLine(S, 0m, A02, serial: "SN-2"), CLine(S, 1m, A02, serial: "SN-9", unitCost: 340.00m), CLine(S, 2m, A02, serial: "SN-1")), AnnaPosts);
        Error(refused, "count.serial-quantity", "lines[2].countedQuantity");

        var result = Run(kernel, Count(Nov30, Main, CLine(S, 0m, A02, serial: "SN-2"), CLine(S, 1m, A02, serial: "SN-9", unitCost: 340.00m)), AnnaPosts);

        Assert.Equal(new[] { (-1m, -350.00m), (1m, 340.00m) }, CountLines(result).Select(l => (l.Difference, l.Value)));
        Assert.False(Serial(kernel, S, "SN-2")!.InStock);
        var sn9 = Serial(kernel, S, "SN-9")!;
        Assert.Equal((true, (string?)Main, (string?)A02), (sn9.InStock, sn9.LocationCode, sn9.Bin));
        Assert.True(Serial(kernel, S, "SN-1")!.InStock);
        Assert.Equal(2m, Bucket(kernel, S, Main, A02));
        Assert.Equal((2m, 690.00m), Position(kernel, S, Main));
        AssertLines(Assert.Single(result.JournalEntries), L(InventoryAccount, -350.00m, S, Main), L(InventoryAccount, 340.00m, S, Main), L(Adjustment, 10.00m));
    }

    [Fact]
    public void A_serial_count_of_1_for_a_serial_already_there_changes_nothing()
    {
        var kernel = NewKernelA2(Inv26());
        var result = Run(kernel, Count(Nov30, Main, CLine(S, 1m, A02, serial: "SN-1")), AnnaPosts);
        Assert.Equal(new[] { (1m, 1m, 0m) }, CountLines(result).Select(l => (l.Book, l.Counted, l.Difference)));
        Assert.Empty(result.JournalEntries);
        Assert.Equal((2m, 700.00m), Position(kernel, S, Main));
    }

    // --- INV65 -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("duplicate", "count.duplicate-line", "lines[1]")]
    [InlineData("negative", "stock.quantity-invalid", "lines[0].countedQuantity")]
    [InlineData("seven-decimals", "stock.quantity-invalid", "lines[0].countedQuantity")]
    [InlineData("lot-item-without-lot", "stock.lot-required", "lines[0].lot")]
    [InlineData("no-bin-at-main", "stock.bin-required", "lines[0].bin")]
    [InlineData("bin-at-shop", "stock.bin-not-used", "lines[0].bin")]
    [InlineData("unknown-item", "item.not-found", "lines[0].itemNo")]
    [InlineData("no-lines", "stock.no-lines", "lines")]
    [InlineData("unit-cost-negative", "stock.unit-cost-invalid", "lines[0].unitCost")]
    [InlineData("unknown-location", "location.not-found", "locationCode")]
    [InlineData("dimension", "dimension.value-not-found", "lines[0].dimensions[0]")]
    public void INV65_count_line_refusals_post_nothing(string @case, string code, string field)
    {
        var kernel = G6();
        var command = @case switch
        {
            "duplicate" => Count(Nov30, Main, CLine(W, 5m, A01), CLine(W, 6m, A01)),
            "negative" => Count(Nov30, Main, CLine(W, -1m, A01)),
            "seven-decimals" => Count(Nov30, Main, CLine(W, 1.0000001m, A01)),
            "lot-item-without-lot" => Count(Nov30, Main, CLine(P, 1m, A01, unitCost: 1m)),
            "no-bin-at-main" => Count(Nov30, Main, CLine(W, 5m)),
            "bin-at-shop" => Count(Nov30, Shop, CLine(W, 5m, A01, unitCost: 1m)),
            "unknown-item" => Count(Nov30, Main, CLine("NOPE", 5m, A01)),
            "no-lines" => Count(Nov30, Main),
            "unit-cost-negative" => Count(Nov30, Main, CLine(W, 7m, A02, unitCost: -0.01m)),
            "unknown-location" => Count(Nov30, "NOPE", CLine(W, 5m, A01)),
            _ => Count(Nov30, Main, CLine(W, 5m, A01, dimensions: [new DimensionValueRef(Dept, "XYZ")])),
        };

        Error(Refuse(kernel, command, AnnaPosts), code, field);
        Assert.Equal((11m, 139.70m), Position(kernel, W, Main));
    }

    [Fact]
    public void INV65_a_counted_quantity_of_0_is_allowed()
    {
        var kernel = G6();
        Run(kernel, Count(Nov30, Main, CLine(W, 0m, A02)), AnnaPosts);
        Assert.Equal((6m, 0m), (Bucket(kernel, W, Main, A01), Bucket(kernel, W, Main, A02)));
    }

    [Fact]
    public void INV65_a_lot_count_counts_one_lot_bucket()
    {
        var kernel = NewKernelA2(Inv24(), Receipt(Nov(3), Shop, RLine(P, 4m, 5.00m, lot: "L-2")));
        Run(kernel, Count(Nov30, Shop, CLine(P, 18m, lot: "L-1")), AnnaPosts);
        Assert.Equal((18m, 4m), (Bucket(kernel, P, Shop, null, "L-1"), Bucket(kernel, P, Shop, null, "L-2")));
    }

    // --- INV66 -------------------------------------------------------------------------------------------------------

    [Fact]
    public void INV66_the_adjustment_offset_carries_the_lines_dimensions_and_the_inventory_lines_none()
    {
        var kernel = G6();
        var result = Run(kernel, Count(Nov30, Main, CLine(W, 5m, A01, dimensions: DeptOf("OPS")), CLine(W, 7m, A02, dimensions: DeptOf("OPS"))), AnnaPosts);

        var entry = Assert.Single(result.JournalEntries);
        AssertLines(entry, L(InventoryAccount, -12.70m, W, Main), L(InventoryAccount, 25.40m, W, Main), L(Adjustment, -12.70m));
        Assert.Equal(DimensionSets.IdOf(DeptOf("OPS")), Assert.Single(entry.Lines, l => l.Account == Adjustment).Dimensions.DimensionSetId);
        Assert.All(entry.Lines.Where(l => l.Account == InventoryAccount), l => Assert.Equal(Dimensions.None, l.Dimensions));
    }

    [Fact]
    public void INV66_offset_lines_are_grouped_per_dimension_set()
    {
        var kernel = G6();
        var result = Run(kernel, Count(Nov30, Main, CLine(W, 5m, A01, dimensions: DeptOf("SALES")), CLine(W, 7m, A02, dimensions: DeptOf("OPS"))), AnnaPosts);

        var offsets = Assert.Single(result.JournalEntries).Lines.Where(l => l.Account == Adjustment).ToArray();
        Assert.Equal(2, offsets.Length);
        Assert.Equal(12.70m, Assert.Single(offsets, l => l.Dimensions.DimensionSetId == DimensionSets.IdOf(DeptOf("SALES"))).Amount.Amount);
        Assert.Equal(-25.40m, Assert.Single(offsets, l => l.Dimensions.DimensionSetId == DimensionSets.IdOf(DeptOf("OPS"))).Amount.Amount);
    }

    [Fact]
    public void INV66_buckets_not_listed_are_not_touched()
    {
        var kernel = G6();
        Run(kernel, Count(Nov30, Main, CLine(W, 5m, A01)), AnnaPosts);
        Assert.Equal((5m, 5m), (Bucket(kernel, W, Main, A01), Bucket(kernel, W, Main, A02)));
        Assert.Single(Movement(kernel, W, Main, 3)!.Lines);
    }

    // --- INV67, INV67b, INV68 ----------------------------------------------------------------------------------------

    [Fact]
    public void INV67_a_count_needs_counters_who_are_members()
    {
        var kernel = G6();
        Error(Refuse(kernel, Inv60() with { CountedBy = [] }, AnnaPosts), "count.counted-by-required", "countedBy");

        var outsider = Error(Refuse(kernel, Inv60() with { CountedBy = [Outsider] }, AnnaPosts), "count.person-not-member", "countedBy[0]");
        Assert.Equal(Outsider, Arg(outsider, "person"));

        // Not an active member: a revoked membership is refused the same way, on the counter's index.
        var former = Error(Refuse(kernel, Inv60() with { CountedBy = [Jaan, Former] }, AnnaPosts), "count.person-not-member", "countedBy[1]");
        Assert.Equal(Former, Arg(former, "person"));
    }

    [Fact]
    public void INV67_a_count_needs_a_reason()
    {
        var kernel = G6();
        Error(Refuse(kernel, Inv60() with { Reason = "" }, AnnaPosts), "count.reason-required", "reason");
        Error(Refuse(kernel, Inv60() with { Reason = "   " }, AnnaPosts), "count.reason-required", "reason");
    }

    [Fact]
    public void INV67_the_count_date_is_not_after_the_posting_date()
    {
        var kernel = G6();
        Error(Refuse(kernel, Inv60() with { CountDate = Dec1 }, AnnaPosts), "count.date-after-posting", "countDate");

        // On or before the posting date is fine.
        Run(kernel, Inv60() with { CountDate = Nov(29) }, AnnaPosts);
    }

    [Fact]
    public void INV67_an_agent_with_no_person_behind_it_cannot_post_a_count()
    {
        var kernel = G6();
        Error(Refuse(kernel, Inv60(), LoneAgent), "count.needs-person");
    }

    [Fact]
    public async Task INV67b_an_approver_who_also_counted_posts_with_a_warning_in_the_result_and_on_the_document()
    {
        var result = GivenA2(Inv21(), Inv35()).When(Inv60() with { CountedBy = [Anna] });
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));

        var posted = Assert.Single(Emitted<StockCountPosted>(result.Executed));
        Assert.Equal(("ST-3", Anna), (posted.No, posted.ApprovedBy));
        Assert.Equal(new[] { Anna }, posted.CountedBy);
        Assert.Equal(new[] { -12.70m, 25.40m }, posted.Lines.Select(l => l.Value));
        var warning = Assert.Single(result.Executed.Warnings, w => w.Code == "count.approver-is-counter" && w.Field == "countedBy[0]");
        Assert.Null(ShippedWarnings.Violation(warning, ShippedWarnings.All)); // command-warnings.md section 8: `person` is a principal id
        Assert.Equal(Json(result.Executed.Warnings), Json(Assert.Single(result.Kernel.Audit, a => a.CommandId == result.Executed.Steps[0].Command.CommandId).Warnings));

        var view = await View<StockDocumentView>(result.Kernel, InventoryReadNames.StockDocument, "ST-3");
        Assert.Single(view.Warnings ?? [], w => w.Code == "count.approver-is-counter" && w.Field == "countedBy[0]");
    }

    [Fact]
    public void INV67b_the_warning_names_the_index_of_the_approver_among_the_counters()
    {
        var kernel = G6();
        var result = Run(kernel, Inv60() with { CountedBy = [Jaan, Anna] }, AnnaPosts);
        Assert.Single(result.Warnings, w => w.Code == "count.approver-is-counter" && w.Field == "countedBy[1]");
    }

    // --- review of PR #472 (#194): m1, counter ids -------------------------------------------------------------------

    [Fact]
    public async Task Review_m1_a_counter_id_sent_in_upper_case_is_stored_canonical_and_still_matches_the_approver()
    {
        // #194 m1: counter ids are stored and compared in canonical GUID form.
        var kernel = G6();
        var result = Run(kernel, Inv60() with { CountedBy = [Kadri.ToUpperInvariant()] }, KadriPosts);

        var posted = Assert.Single(Emitted<StockCountPosted>(result));
        Assert.Equal(new[] { Kadri }, posted.CountedBy);
        Assert.Equal(Kadri, posted.ApprovedBy);
        Assert.Single(result.Warnings, w => w.Code == "count.approver-is-counter" && w.Field == "countedBy[0]");

        var view = await View<StockDocumentView>(kernel, InventoryReadNames.StockDocument, "ST-3");
        Assert.Equal(new[] { Kadri }, view.CountedBy ?? []);
    }

    [Fact]
    public void Review_m1_a_counter_named_twice_is_refused_on_the_second()
    {
        var kernel = G6();
        Error(Refuse(kernel, Inv60() with { CountedBy = [Anna, Anna] }, AnnaPosts), "count.counter-duplicate", "countedBy[1]");
        Error(Refuse(kernel, Inv60() with { CountedBy = [Jaan, Anna, Jaan] }, AnnaPosts), "count.counter-duplicate", "countedBy[2]");

        // The same person in two spellings of one GUID is the same counter.
        Error(Refuse(kernel, Inv60() with { CountedBy = [Kadri, Kadri.ToUpperInvariant()] }, AnnaPosts), "count.counter-duplicate", "countedBy[1]");
    }

    // --- review of PR #472 (#194): M1, a serial on two lines --------------------------------------------------------

    [Fact]
    public void Review_M1_a_serial_counted_on_two_lines_is_refused_whatever_the_bin()
    {
        // SN-9 is not in stock; counting it into A-01 and into A-02 would bring the same unit in twice.
        var kernel = NewKernelA2();
        var error = Error(
            Refuse(kernel, Count(Nov30, Main, CLine(S, 1m, A01, serial: "SN-9", unitCost: 10m), CLine(S, 1m, A02, serial: "SN-9", unitCost: 10m)), AnnaPosts),
            "stock.serial-duplicate",
            "lines[1].serial");
        Assert.NotNull(error);
        Assert.Null(Serial(kernel, S, "SN-9"));
        Assert.Equal((0m, 0m), Position(kernel, S, Main));
    }

    [Fact]
    public void Review_M1_a_serial_counted_twice_in_the_same_bin_is_refused_too()
    {
        // In the same bin the second line is also the same bucket, so count.duplicate-line on lines[1] is an equally
        // right refusal; either way the second line is refused and nothing posts.
        var kernel = NewKernelA2(Inv26());
        var refused = Refuse(kernel, Count(Nov30, Main, CLine(S, 1m, A02, serial: "SN-1"), CLine(S, 0m, A02, serial: "SN-1")), AnnaPosts);
        Assert.Contains(refused.Errors, e => (e.Code, e.Field) is ("stock.serial-duplicate", "lines[1].serial") or ("count.duplicate-line", "lines[1]"));
        Assert.True(Serial(kernel, S, "SN-1")!.InStock);
    }

    [Fact]
    public void INV68_an_agent_acting_for_ANNA_posts_the_count_with_ANNA_as_approver_and_the_audit_records_both()
    {
        var kernel = G6();
        var command = Inv60();

        var result = Run(kernel, command, AgentForAnna);

        Assert.Equal(Anna, Assert.Single(Emitted<StockCountPosted>(result)).ApprovedBy);
        Assert.DoesNotContain(result.Warnings, w => w.Code == "count.approver-is-counter");
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == command.CommandId);
        Assert.Equal(AgentForAnna.Actor, audit.Actor);
        Assert.Equal(AgentForAnna.OnBehalfOf, audit.OnBehalfOf);
    }

    [Fact]
    public void INV68_an_agent_for_a_counter_gets_the_approver_is_counter_warning()
    {
        var kernel = G6();
        var result = Run(kernel, Inv60() with { CountedBy = [Anna] }, AgentForAnna);
        Assert.Single(result.Warnings, w => w.Code == "count.approver-is-counter");
    }

    // --- dates and periods -------------------------------------------------------------------------------------------

    [Fact]
    public void A_count_is_not_backdated_before_the_latest_movement_of_a_stream_it_moves()
    {
        var kernel = G6();
        var error = Error(Refuse(kernel, Count(Nov(4), Main, CLine(W, 5m, A01)), AnnaPosts), "stock.backdated", "postingDate");
        Assert.Equal("2026-11-05", Arg(error, "lastDate"));
    }

    [Fact]
    public void A_count_into_a_closed_period_is_refused()
    {
        // Part B (#141): November closes once its stock is costed (two batches: 2 Nov and 5 Nov).
        var kernel = G6(new AdjustCost(Id(), W, Main), new AdjustCost(Id(), W, Main), new ClosePeriod(Id(), new DateOnly(2026, 11, 1)));
        Error(Refuse(kernel, Inv60(), AnnaPosts), "period.closed", "postingDate");
    }

    [Fact]
    public void A_count_date_in_a_closed_period_posts_when_the_posting_date_is_open()
    {
        // Decided on #194: countDate only has to be on or before the posting date; the period check is on the posting date.
        // October is closed, November open: the count posts, carrying its count date.
        var kernel = G6();
        Error(Refuse(kernel, Inv60() with { CountDate = Dec1 }, AnnaPosts), "count.date-after-posting", "countDate");

        var result = Run(kernel, Inv60() with { CountDate = Oct31 }, AnnaPosts);
        var posted = Assert.Single(Emitted<StockCountPosted>(result));
        Assert.Equal((Oct31, Nov30), (posted.CountDate, posted.PostingDate));
        Assert.DoesNotContain(result.Warnings, w => w.Field == "countDate");
        Assert.Equal((12m, 152.40m), Position(kernel, W, Main));
    }

    [Fact]
    public void A_count_simulates_exactly_what_it_executes_and_its_retry_is_a_duplicate()
    {
        var kernel = G6();
        var command = Inv60();
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(AnnaPosts, CommandPlan.Of(command));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal(new[] { "ST-3" }, simulated.Numbers.Select(n => n.Value));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal((11m, 139.70m), Position(kernel, W, Main));

        var executed = Run(kernel, command, AnnaPosts);
        Assert.Equal(Json(simulated.Events), Json(executed.Events));
        Assert.Equal(Json(simulated.JournalEntries), Json(executed.JournalEntries));

        Assert.True(Run(kernel, command, AnnaPosts).Duplicate);
        Assert.Equal((12m, 152.40m), Position(kernel, W, Main));
        Assert.Equal(3L, kernel.LastSequence(Company, Series));
    }
}
