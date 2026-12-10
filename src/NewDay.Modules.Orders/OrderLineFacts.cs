using NewDay.Kernel;

namespace NewDay.Modules.Orders;

/// <summary>
/// Explain fact codes for the lines orders posts or matches (docs/specs/orders.md, "Read models and explain"): a matched
/// invoice's GRNI line, the price difference's inventory line, a receipt's GRNI line, and a matched sales invoice's COGS
/// and SNI lines.
/// </summary>
public static class OrderLineFacts
{
    /// <summary>The purchase receipt; source: the receipt's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Receipt"), Text("et", "Vastuvõtt")]
    public const string Receipt = "order.receipt";

    /// <summary>The receipt line.</summary>
    [FactKind(FactKind.Number)]
    [Text("en", "Receipt line"), Text("et", "Vastuvõtu rida")]
    public const string ReceiptLine = "order.receipt-line";

    /// <summary>The purchase order; source: the order's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Order"), Text("et", "Tellimus")]
    public const string Order = "order.order";

    /// <summary>The order line.</summary>
    [FactKind(FactKind.Number)]
    [Text("en", "Order line"), Text("et", "Tellimuse rida")]
    public const string OrderLine = "order.order-line";

    /// <summary>The invoice that matched the receipt line.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Invoice"), Text("et", "Arve")]
    public const string Invoice = "order.invoice";

    /// <summary>C: the GRNI the invoice cleared, at the receipt's value.</summary>
    [FactKind(FactKind.Amount)]
    [Text("en", "GRNI cleared"), Text("et", "Saabunud arveteta kaupadest maha")]
    public const string Cleared = "order.cleared";

    /// <summary>D = A − C: the price difference.</summary>
    [FactKind(FactKind.Amount)]
    [Text("en", "Price difference"), Text("et", "Hinnavahe")]
    public const string Difference = "order.difference";

    /// <summary>Q: the quantity on hand when the price difference was shared out.</summary>
    [FactKind(FactKind.Number)]
    [Text("en", "On hand"), Text("et", "Laos")]
    public const string OnHand = "order.on-hand";

    /// <summary>q: the quantity the invoice matched.</summary>
    [FactKind(FactKind.Number)]
    [Text("en", "Matched quantity"), Text("et", "Seotud kogus")]
    public const string MatchedQuantity = "order.matched-quantity";

    /// <summary>The part of the price difference that moved to stock.</summary>
    [FactKind(FactKind.Amount)]
    [Text("en", "Share to stock"), Text("et", "Lattu kantud osa")]
    public const string Share = "order.share";

    /// <summary>The quantity received.</summary>
    [FactKind(FactKind.Number)]
    [Text("en", "Quantity"), Text("et", "Kogus")]
    public const string Quantity = "order.quantity";

    /// <summary>The order line's unit price, in the order currency.</summary>
    [FactKind(FactKind.Number)]
    [Text("en", "Unit price"), Text("et", "Ühiku hind")]
    public const string UnitPrice = "order.unit-price";

    /// <summary>The sales shipment; source: the shipment's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Shipment"), Text("et", "Lähetus")]
    public const string Shipment = "order.shipment";

    /// <summary>The shipment line.</summary>
    [FactKind(FactKind.Number)]
    [Text("en", "Shipment line"), Text("et", "Lähetuse rida")]
    public const string ShipmentLine = "order.shipment-line";

    /// <summary>The return shipment to a vendor a credit memo line credits (O3); source: the return's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Return to vendor"), Text("et", "Tagastus hankijale")]
    public const string ReturnShipment = "order.return-shipment";

    /// <summary>The return line.</summary>
    [FactKind(FactKind.Number)]
    [Text("en", "Return line"), Text("et", "Tagastuse rida")]
    public const string ReturnLine = "order.return-line";

    /// <summary>The item's active standard unit cost a purchase price variance line was measured against (manufacturing M1).</summary>
    [FactKind(FactKind.Number)]
    [Text("en", "Standard cost"), Text("et", "Standardkulu")]
    public const string Standard = "order.standard";
}
