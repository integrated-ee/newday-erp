namespace NewDay.Modules.EInvoicing;

/// <summary>
/// The e-invoicing module's views: lists as data (web ADR 0004 item 8), served by <c>GET /views</c>. A grid view is a
/// navigation entry; the forms of the commands come from their contracts.
/// </summary>
internal static class EInvoicingViews
{
    /// <summary>The inbound e-invoices, newest first (spec N58, N79).</summary>
    internal const string InboundList = """
        {
          "id": "e-invoice.inbound-list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Saabunud elektroonilised arved", "en": "Inbound e-invoices" },
          "query": "e-invoice.inbound-list",
          "section": { "id": "purchases", "title": { "en": "Purchases", "et": "Ost" }, "order": 20 },
          "navOrder": 40,
          "columns": [
            { "field": "receivedAt" },
            { "field": "seller" },
            { "field": "number" },
            { "field": "issueDate" },
            { "field": "dueDate" },
            { "field": "total" },
            { "field": "vendor" },
            { "field": "status" },
            { "field": "purchaseInvoiceNo" }
          ],
          "filters": [
            { "field": "status" }
          ]
        }
        """;

    /// <summary>Every view, in navigation order.</summary>
    internal static IReadOnlyList<string> All { get; } = [InboundList];
}
