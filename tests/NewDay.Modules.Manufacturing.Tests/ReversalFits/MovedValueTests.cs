using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalFits.ReversalFitsKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversalFits;

/// <summary>
/// #922 (docs/specs/inventory.md, "Reversal", erratum of 22 Dec 2026, point 3): a receipt's line of a standard item says what it moved into
/// stock. For any other item neither the event nor the document's state changes by a byte, so a replay of old events still gives
/// what is stored. The same holds for every line of a customer's return, whose reversal does not need the value.
/// </summary>
public sealed class MovedValueTests
{
    private const string MovedValue = "movedValue";

    /// <summary>Two pieces of a standard item and two of an average one.</summary>
    private static Doc Of(Kind kind) =>
        new(kind, new Ware(ItemTracking.None, CostingMethod.Standard), new Size(1, 1, 2)) { More = [(new Ware(ItemTracking.None, CostingMethod.Average), new Size(1, 1, 2))] };

    [Theory]
    [InlineData(Kind.Receipt)]
    [InlineData(Kind.OpeningReceipt)]
    public void Only_a_standard_items_line_says_what_it_moved(Kind kind)
    {
        var kernel = NewCompany(Limit, Before(Of(kind)));

        var posted = Run(kernel, Posting(Of(kind)));

        // The receipt states 3.00 a piece, and the standard is 2.00.
        foreach (var lines in new[] { Lines(Assert.Single(Emitted<StockReceiptPosted>(posted))), Lines(kernel.State<StockDocumentState>(InventoryStreams.Document(Company, No(posted, "ST")))) })
        {
            Assert.Equal("6.00", lines[0]["value"]!.ToJsonString());
            Assert.Equal("4.00", lines[0][MovedValue]?.ToJsonString());
            Assert.False(lines[1].ContainsKey(MovedValue), lines[1].ToJsonString());
        }
    }

    [Fact]
    public void A_customers_return_does_not_say_it_and_goes_back_without_reading_it()
    {
        // So a return posted before the change is stored just like this one, and goes back in the same way.
        var doc = Of(Kind.SalesReturn);
        var kernel = NewCompany(Limit, Before(doc));
        var posted = Run(kernel, Posting(doc));
        foreach (var lines in new[] { Lines(Assert.Single(Emitted<SalesReturnReceiptPosted>(posted))), Lines(kernel.State<SalesReturnState>(OrderStreams.SalesReturn(Company, posted.Numbers.Single().Value))) })
        {
            Assert.Equal(2, lines.Length);
            Assert.All(lines, l => Assert.False(l.ContainsKey(MovedValue), l.ToJsonString()));
        }

        var before = kernel.Streams();
        var reversed = Run(kernel, Reversal(doc, posted));

        var movements = Names(kernel.Catalog, before, reversed).Count(n => n.StartsWith("inventory.movement", StringComparison.Ordinal));
        Assert.Equal((2, 2), (Emitted<StockMovementPosted>(reversed).Length, movements));
    }

    /// <summary>The lines as they are stored; those of a customer return's state wrap the posted line.</summary>
    private static JsonObject[] Lines(object? stored) =>
        [.. JsonNode.Parse(KernelJson.Serialize(stored))!["lines"]!.AsArray().Select(l => (l!["line"] as JsonObject) ?? l.AsObject())];
}
