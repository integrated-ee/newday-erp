using CsCheck;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalFits.ReversalFitsKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversalFits;

using Size = ReversalFitsKit.Size;

/// <summary>
/// #922, docs/specs/inventory.md "Everything that can be posted can be reversed" (INV110–INV113, INV117): the reversal of a
/// document never needs more names than its posting, for every kind of document that moves goods or production.
/// </summary>
public sealed class ReversalFitsTests
{
    private const string CostPosted = "inventory.cost-posted";

    public static TheoryData<Kind> Kinds => [.. Enum.GetValues<Kind>()];

    /// <summary>The names without the rows of the cost list: at most 256 for any document, so they say nothing about growth.</summary>
    private static int Growing(HashSet<string> names) => names.Count(n => !n.StartsWith(CostPosted, StringComparison.Ordinal));

    [Theory]
    [MemberData(nameof(Kinds))]
    public void INV110_a_reversal_never_needs_more_names_than_its_posting_at_any_size(Kind kind)
    {
        // [SCENARIO] INV110. Names grow evenly with items, lines and pieces, so two sizes on each axis say it for all sizes: the
        // larger document's reversal fits in its posting, and each further item, line or piece costs the reversal no more.
        (Size Small, Size Large)[] axes = [(new(1, 1, 2), new(6, 1, 2)), (new(1, 1, 2), new(1, 6, 2)), (new(1, 1, 2), new(1, 1, 7))];
        List<string> wrong = [];
        var seen = 0;
        foreach (var (ware, bins, known, (small, large)) in from w in Wares from b in new[] { false, true } from k in new[] { true, false } from a in axes select (w, b, k, a))
        {
            var (little, much) = (new Doc(kind, ware, small, bins, known), new Doc(kind, ware, large, bins, known));
            if (kind == Kind.Time)
            {
                (little, much) = (little with { Size = new(1, 1, 1) }, much with { Size = new(1, 6, 1) });
            }

            if (!Allowed(little) || !Allowed(much))
            {
                continue;
            }

            seen++;
            var (a, b) = (Measure(little), Measure(much));
            var (posting, reversal) = (Growing(b.Posting) - Growing(a.Posting), Growing(b.Reversal) - Growing(a.Reversal));
            if (a.Reversal.Count > a.Posting.Count || b.Reversal.Count > b.Posting.Count || reversal > posting)
            {
                wrong.Add($"{much}: posting {b.Posting.Count} names, reversal {b.Reversal.Count}; from {small} they grow by {posting} and {reversal}. The reversal's: {PerCategory(b.Reversal)}");
            }
        }

        Assert.True(seen > 0, $"No document of kind {kind} was tried.");
        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    [Fact]
    public void INV111_every_kind_of_stock_movement_has_a_row_in_the_rule_or_a_reason_why_not()
    {
        // [SCENARIO] INV111. A new kind of movement fails here until someone gives it a row in Kind (or a reason).
        var covered = new Dictionary<StockMovementKind, Kind[]>
        {
            [StockMovementKind.Receipt] = [Kind.Receipt, Kind.OpeningReceipt],
            [StockMovementKind.Issue] = [Kind.Issue],
            [StockMovementKind.TransferOut] = [Kind.Transfer],
            [StockMovementKind.TransferIn] = [Kind.Transfer],
            [StockMovementKind.BinMove] = [Kind.BinMove],
            [StockMovementKind.Count] = [Kind.CountSurplus, Kind.CountShortage],
            [StockMovementKind.PurchaseReceipt] = [Kind.PurchaseReceipt],
            [StockMovementKind.Shipment] = [Kind.Shipment],
            [StockMovementKind.PurchaseReturn] = [Kind.PurchaseReturn],
            [StockMovementKind.SalesReturn] = [Kind.SalesReturn],
            [StockMovementKind.Consumption] = [Kind.Consumption],
            [StockMovementKind.Output] = [Kind.Output],
        };
        var exempt = new Dictionary<StockMovementKind, string>
        {
            [StockMovementKind.BinMoveOut] = "a line of a bin move",
            [StockMovementKind.BinMoveIn] = "a line of a bin move",
            [StockMovementKind.CountSurplus] = "a line of a count",
            [StockMovementKind.CountShortage] = "a line of a count",
            [StockMovementKind.Reversal] = "the reversal itself",
            [StockMovementKind.PriceDifference] = "moves no goods",
            [StockMovementKind.LandedCost] = "moves no goods",
            [StockMovementKind.StandardRevaluation] = "one item, no goods moved",
            [StockMovementKind.MethodChange] = "one item, no goods moved",
        };
        Assert.Equal(Enum.GetValues<StockMovementKind>().Order(), covered.Keys.Concat(exempt.Keys).Order());

        // The row really is of that kind: its document posts movements of it.
        foreach (var (movement, kinds) in covered)
        {
            foreach (var kind in kinds)
            {
                var doc = new Doc(kind, new Ware(ItemTracking.Lot, CostingMethod.Fifo), new Size(1, 1, 2), Bins: kind == Kind.BinMove);
                var kernel = NewCompany(Limit, Before(doc));
                var posted = Emitted<StockMovementPosted>(Run(kernel, Posting(doc)));
                Assert.Contains(posted, e => e.Kind == movement);
            }
        }
    }

    // --- the documents of the issue ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ItemTracking.Lot, 480, 1, 3_845)]
    [InlineData(ItemTracking.Lot, 499, 1, 3_997)]
    [InlineData(ItemTracking.Lot, 500, 1, 4_005)]
    [InlineData(ItemTracking.Serial, 100, 14, 4_705)]
    public void INV112_the_largest_transfers_go_back_under_the_default_limit_and_ask_for_no_trace_row(ItemTracking tracking, int items, int units, int expected)
    {
        // [SCENARIO] INV112. Today: 5,061, 5,251 and 7,651 names for the first, the second and the last, so they are refused.
        // Which of the cost list's 256 rows a line touches depends on its item number, so they are left out of the exact count.
        var doc = new Doc(Kind.Transfer, new Ware(tracking, CostingMethod.Fifo), new Size(items, 1, units));
        var kernel = NewCompany(Limit, Before(doc));
        var (holdings, trace) = (Holdings(kernel), TraceRows(kernel.Streams()));
        var (posted, posting) = RunCounted(kernel, Posting(doc));
        var before = kernel.Streams();

        var reversed = RunSimulated(kernel, Reversal(doc, posted));

        var names = Names(kernel.Catalog, before, reversed);
        Assert.DoesNotContain(names, n => n.StartsWith(InventoryTraceStreams.EdgeCategory, StringComparison.Ordinal));
        Assert.True(Growing(names) == expected, $"{Growing(names)} names, not {expected}: {PerCategory(names)}");
        Assert.True(names.Count <= posting.Count);
        Assert.Equal(holdings, Holdings(kernel));
        Assert.Equal(trace, TraceRows(kernel.Streams()));
    }

    [Fact]
    public void INV112_a_bin_move_goes_back_without_asking_for_a_trace_row()
    {
        // [SCENARIO] INV112, bin move.
        var doc = new Doc(Kind.BinMove, new Ware(ItemTracking.Serial, CostingMethod.Specific), new Size(3, 2, 4), Bins: true) { More = [(new Ware(ItemTracking.Lot, CostingMethod.Average), new Size(3, 2, 4))] };
        var kernel = NewCompany(Limit, Before(doc));
        var (holdings, trace) = (Holdings(kernel), TraceRows(kernel.Streams()));
        var posted = Run(kernel, Posting(doc));
        var before = kernel.Streams();
        Assert.DoesNotContain(Names(kernel.Catalog, before, RunSimulated(kernel, Reversal(doc, posted))), n => n.StartsWith(InventoryTraceStreams.EdgeCategory, StringComparison.Ordinal));
        Assert.Equal(holdings, Holdings(kernel));
        Assert.Equal(trace, TraceRows(kernel.Streams()));
    }

    // --- the largest documents -----------------------------------------------------------------------------------------------------

    public static TheoryData<Kind, ItemTracking, CostingMethod> Largest => new(
        from kind in Enum.GetValues<Kind>()
        from ware in new[] { new Ware(ItemTracking.None, CostingMethod.Standard), new Ware(ItemTracking.Lot, CostingMethod.Standard), new Ware(ItemTracking.Serial, CostingMethod.Standard), new Ware(ItemTracking.Serial, CostingMethod.Specific) }
        where kind != Kind.Time
        select (kind, ware.Tracking, ware.Method));

    [Theory]
    [MemberData(nameof(Largest))]
    public void INV113_the_largest_document_that_can_be_posted_is_reversed_under_the_default_limit(Kind kind, ItemTracking tracking, CostingMethod method)
    {
        // [SCENARIO] INV113. Goods with serial numbers: as many pieces as the posting's names allow. Others: 500 lines.
        var ware = new Ware(tracking, method);
        var bins = kind == Kind.BinMove;
        Doc Of(Size size) => new(kind, ware, size, bins);
        Doc doc;
        if (tracking != ItemTracking.Serial)
        {
            doc = Of(kind == Kind.Output ? new Size(1, tracking == ItemTracking.Lot ? 500 : 1, 2) : new Size(500, 1, 2));
        }
        else if (kind is Kind.CountSurplus or Kind.CountShortage)
        {
            doc = Of(new Size(100, 1, 5)); // a count has one line for each serial number, and at most 500 lines
        }
        else
        {
            // Every kind posts the same names for each further piece: the size at which the next piece on each line no longer fits.
            var items = kind == Kind.Output ? 1 : 100;
            var (one, two) = (Measure(Of(new(items, 1, 1))).Posting.Count, Measure(Of(new(items, 1, 2))).Posting.Count);
            doc = Of(new Size(items, 1, 1 + ((Limit - one) / (two - one))));
        }

        // The company raised its limit for what comes before (a shipment for a return); the document itself is held to the default.
        var kernel = NewCompany(1_000_000, Before(doc));
        var holdings = Holdings(kernel);
        var (posted, names) = RunCounted(kernel, Posting(doc));
        var posting = names.Count;
        Assert.InRange(posting, tracking == ItemTracking.Serial && kind is not (Kind.CountSurplus or Kind.CountShortage) ? Limit - 500 : 1, Limit);

        var reversal = RunCounted(kernel, Reversal(doc, posted)).Names;

        Assert.True(reversal.Count <= Limit, $"{doc}: {posting} names to post, {reversal.Count} to reverse: {PerCategory(reversal)}");
        Assert.Equal(holdings, Holdings(kernel));
    }

    // --- property ------------------------------------------------------------------------------------------------------------------

    private static readonly Gen<Size> GenSize = Gen.Select(Gen.Int[1, 7], Gen.Int[1, 3], Gen.Int[1, 5], (i, l, u) => new Size(i, l, u));

    private static readonly Gen<Doc> GenDoc =
        from kind in Gen.Enum<Kind>()
        from count in Gen.Int[1, 3]
        from wares in Gen.Shuffle(Wares)
        from sizes in GenSize.Array[3]
        from bins in Gen.Bool
        from known in Gen.Bool
        select Fit(new Doc(kind, wares[0], sizes[0], bins, known) { More = [.. wares.Skip(1).Zip(sizes.Skip(1)).Take(count - 1)] });

    /// <summary>The nearest document that a company can post.</summary>
    private static Doc Fit(Doc doc)
    {
        if (doc.Kind == Kind.Time)
        {
            return new Doc(Kind.Time, new Ware(ItemTracking.None, CostingMethod.Average), new Size(1, doc.Size.Lines, 1));
        }

        if (doc.Kind == Kind.Output)
        {
            return doc with { Ware = doc.Ware.Method == CostingMethod.Average ? doc.Ware with { Method = CostingMethod.Fifo } : doc.Ware, Size = doc.Size with { Items = 1 }, More = [] };
        }

        Size Counted(Ware ware, Size size) => doc.Kind is Kind.CountSurplus or Kind.CountShortage && ware.Tracking == ItemTracking.None ? size with { Lines = 1 } : size;
        return doc with
        {
            Size = Counted(doc.Ware, doc.Size),
            More = [.. doc.More.Select(m => (m.Ware, Counted(m.Ware, m.Size)))],
            Bins = doc.Bins || doc.Kind == Kind.BinMove,
            Known = doc.Known || !(doc.Kind is Kind.Receipt or Kind.OpeningReceipt or Kind.Transfer or Kind.PurchaseReceipt or Kind.CountSurplus),
        };
    }

    [Fact]
    public void INV117_property_any_document_goes_back_with_no_more_names_than_it_took_and_leaves_nothing_behind()
    {
        // [PROPERTY] INV117: random kinds, goods (up to three on a document), sizes and places.
        GenDoc.Sample(
            doc =>
            {
                var kernel = NewCompany(Limit, Before(doc));
                var holdings = Holdings(kernel);
                var (posted, posting) = RunCounted(kernel, Posting(doc));
                var reversal = RunCounted(kernel, Reversal(doc, posted)).Names;
                Assert.True(reversal.Count <= posting.Count, $"{doc}: {posting.Count} names to post, {reversal.Count} to reverse: {PerCategory(reversal)}");
                Assert.Equal(holdings, Holdings(kernel));
            },
            iter: 60,
            threads: 1,
            print: d => d.ToString());
    }
}
