using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// Explains the inventory lines of a stock document's entry: each line with a stock reference names the item, the
/// location, the document and the movement kind of the movement the command posted for that stock. Pure: reads the
/// posting command's events.
/// </summary>
internal sealed class InventoryLineExplainer : ILineExplainer
{
    public IEnumerable<ExplainFact> Explain(LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Line.Stock is not { } stock)
        {
            return [];
        }

        var movement = context.Events
            .Select(e => e.Event)
            .OfType<StockMovementPosted>()
            .FirstOrDefault(m => m.ItemNo == stock.Item && m.LocationCode == stock.Location && m.DocumentNo == context.Entry.Entry.DocumentNo);
        if (movement is null)
        {
            return [];
        }

        var company = context.Audit.Company;
        return
        [
            Fact(InventoryLineFacts.Item, stock.Item, InventoryStreams.Item(company, stock.Item)),
            Fact(InventoryLineFacts.Location, stock.Location, InventoryStreams.Location(company, stock.Location)),
            Fact(InventoryLineFacts.Document, movement.DocumentNo, InventoryStreams.Document(company, movement.DocumentNo)),
            Fact(InventoryLineFacts.Kind, InventoryRules.Wire(movement.Kind), InventoryStreams.Stock(company, stock.Item, stock.Location)),
        ];
    }

    private static ExplainFact Fact(string code, string value, StreamId source) => new(code, CodeTexts.Of(typeof(InventoryLineFacts), code), value, source);
}
