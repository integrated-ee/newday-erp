using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>Explain fact codes for the inventory lines of a stock document's entry (docs/specs/inventory.md, "Explain").</summary>
public static class InventoryLineFacts
{
    /// <summary>The item the line's value belongs to; source: the item's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Item"), Text("et", "Kaup")]
    public const string Item = "stock.item";

    /// <summary>The location the line's value belongs to; source: the location's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Location"), Text("et", "Ladu")]
    public const string Location = "stock.location";

    /// <summary>The stock document's number; source: the document's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Stock document"), Text("et", "Laodokument")]
    public const string Document = "stock.document";

    /// <summary>The movement kind, kebab-case (<c>receipt</c>); source: the stock stream.</summary>
    [FactKind(FactKind.Enum)]
    [Text("en", "Movement"), Text("et", "Liikumine")]
    [FactValue("receipt", "en", "Receipt"), FactValue("receipt", "et", "Vastuvõtt")]
    [FactValue("issue", "en", "Issue"), FactValue("issue", "et", "Väljastus")]
    [FactValue("transfer-out", "en", "Transfer out"), FactValue("transfer-out", "et", "Ümberpaigutus välja")]
    [FactValue("transfer-in", "en", "Transfer in"), FactValue("transfer-in", "et", "Ümberpaigutus sisse")]
    [FactValue("bin-move-out", "en", "Bin move out"), FactValue("bin-move-out", "et", "Riiulilt välja")]
    [FactValue("bin-move-in", "en", "Bin move in"), FactValue("bin-move-in", "et", "Riiulile sisse")]
    [FactValue("count-surplus", "en", "Count surplus"), FactValue("count-surplus", "et", "Inventuuri ülejääk")]
    [FactValue("count-shortage", "en", "Count shortage"), FactValue("count-shortage", "et", "Inventuuri puudujääk")]
    [FactValue("reversal", "en", "Reversal"), FactValue("reversal", "et", "Tühistamine")]
    [FactValue("purchase-receipt", "en", "Purchase receipt"), FactValue("purchase-receipt", "et", "Kauba vastuvõtt")]
    [FactValue("price-difference", "en", "Price difference"), FactValue("price-difference", "et", "Hinnavahe")]
    [FactValue("shipment", "en", "Shipment"), FactValue("shipment", "et", "Lähetus")]
    [FactValue("purchase-return", "en", "Return to vendor"), FactValue("purchase-return", "et", "Tagastus hankijale")]
    [FactValue("sales-return", "en", "Customer return"), FactValue("sales-return", "et", "Kliendi tagastus")]
    public const string Kind = "stock.kind";
}
