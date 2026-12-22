using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalFits.ReversalFitsKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversalFits;

/// <summary>
/// #922 (docs/specs/inventory.md, "Reversal", erratum of 22 Dec 2026, point 3): the posted line of a standard item says what it moved into
/// stock. For any other item neither the event nor the document's state changes by a byte, so a replay of old events still gives
/// what is stored.
/// </summary>
public sealed class MovedValueTests
{
    [Theory]
    [InlineData(Kind.Receipt, "6.00")]
    [InlineData(Kind.OpeningReceipt, "6.00")]
    [InlineData(Kind.SalesReturn, "4.00")]
    public void Only_a_standard_items_line_says_what_it_moved(Kind kind, string value)
    {
        // Two pieces each: the receipts state 3.00 a piece, the standard is 2.00, and the shipment took the standard item out at it.
        var doc = new Doc(kind, new Ware(ItemTracking.None, CostingMethod.Standard), new Size(1, 1, 2)) { More = [(new Ware(ItemTracking.None, CostingMethod.Average), new Size(1, 1, 2))] };
        var kernel = NewCompany(Limit, Before(doc));

        var posted = Run(kernel, Posting(doc));

        var (document, state) = kind == Kind.SalesReturn
            ? ((Event)Assert.Single(Emitted<SalesReturnReceiptPosted>(posted)), (object?)kernel.State<SalesReturnState>(OrderStreams.SalesReturn(Company, posted.Numbers.Single().Value)))
            : (Assert.Single(Emitted<StockReceiptPosted>(posted)), kernel.State<StockDocumentState>(InventoryStreams.Document(Company, No(posted, "ST"))));
        foreach (var lines in new[] { Lines(document), Lines(state) })
        {
            Assert.Equal(value, lines[0]["value"]!.ToJsonString());
            Assert.Equal("4.00", lines[0]["movedValue"]?.ToJsonString());
            Assert.False(lines[1].ContainsKey("movedValue"), lines[1].ToJsonString());
        }
    }

    /// <summary>The lines as they are stored; those of a customer return's state wrap the posted line.</summary>
    private static JsonObject[] Lines(object? stored) =>
        [.. JsonNode.Parse(KernelJson.Serialize(stored))!["lines"]!.AsArray().Select(l => (l!["line"] as JsonObject) ?? l.AsObject())];
}
