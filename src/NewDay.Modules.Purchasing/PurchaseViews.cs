namespace NewDay.Modules.Purchasing;

/// <summary>
/// The purchasing module's views: designed layouts and lists as data (web ADR 0004 item 8), served by <c>GET /views</c>,
/// the twins of the sales views. They name only fields of the generated contracts, which the web app checks
/// (<c>validateView</c>) before it uses a view. Pickers come from <c>[Reference]</c> on the commands.
/// </summary>
internal static class PurchaseViews
{
    /// <summary>The designed purchase invoice (P57): header, lines, live simulate preview with totals from the posted event.</summary>
    internal const string Invoice = """
        {
          "id": "purchase.invoice",
          "version": 1,
          "kind": "form",
          "title": { "et": "Uus ostuarve", "en": "New purchase invoice" },
          "command": "purchase.post-invoice",
          "preview": "journal-lines",
          "attachments": true,
          "fieldHints": {
            "lines[].taxCategory": { "defaultFrom": { "event": "purchase.invoice-posted", "field": "lines[].taxCategory" } }
          },
          "totals": [
            { "label": { "et": "Netosumma", "en": "Net" }, "event": "purchase.invoice-posted", "field": "net" },
            { "label": { "et": "Käibemaks", "en": "VAT" }, "event": "purchase.invoice-posted", "field": "tax" },
            { "label": { "et": "Kokku", "en": "Total" }, "event": "purchase.invoice-posted", "field": "total" }
          ],
          "sections": [
            {
              "id": "header",
              "columns": 3,
              "fields": [
                { "field": "vendorId" },
                { "field": "vendorInvoiceNo" },
                { "field": "currency" },
                { "field": "documentDate" },
                { "field": "postingDate" },
                { "field": "dueDate" },
                { "field": "supplyDate" }
              ]
            },
            { "id": "lines", "title": { "et": "Arve read", "en": "Invoice lines" }, "columns": 1, "fields": [{ "field": "lines" }] }
          ]
        }
        """;

    /// <summary>The credit memo of a purchase invoice (P58), with its simulated reversing lines.</summary>
    internal const string CreditMemo = """
        {
          "id": "purchase.credit-memo",
          "version": 1,
          "kind": "form",
          "title": { "et": "Ostu kreeditarve", "en": "Purchase credit memo" },
          "command": "purchase.post-credit-memo",
          "preview": "journal-lines",
          "totals": [
            { "label": { "et": "Netosumma", "en": "Net" }, "event": "purchase.credit-memo-posted", "field": "net" },
            { "label": { "et": "Käibemaks", "en": "VAT" }, "event": "purchase.credit-memo-posted", "field": "tax" },
            { "label": { "et": "Kokku", "en": "Total" }, "event": "purchase.credit-memo-posted", "field": "total" }
          ],
          "sections": [
            {
              "id": "header",
              "columns": 2,
              "fields": [{ "field": "invoiceNo" }, { "field": "vendorCreditMemoNo" }, { "field": "postingDate" }, { "field": "documentDate" }]
            }
          ]
        }
        """;

    /// <summary>
    /// The credit memo with its own lines, for a vendor's credit note whose invoice is not in New Day
    /// (docs/specs/standalone-credit-memos.md SCM70): the twin of the invoice form.
    /// </summary>
    internal const string StandaloneCreditMemo = """
        {
          "id": "purchase.standalone-credit-memo",
          "version": 1,
          "kind": "form",
          "title": { "et": "Ostu kreeditarve ridadega", "en": "Purchase credit memo with lines" },
          "command": "purchase.post-standalone-credit-memo",
          "preview": "journal-lines",
          "attachments": true,
          "fieldHints": {
            "lines[].taxCategory": { "defaultFrom": { "event": "purchase.credit-memo-posted", "field": "lines[].taxCategory" } }
          },
          "totals": [
            { "label": { "et": "Netosumma", "en": "Net" }, "event": "purchase.credit-memo-posted", "field": "net" },
            { "label": { "et": "Käibemaks", "en": "VAT" }, "event": "purchase.credit-memo-posted", "field": "tax" },
            { "label": { "et": "Kokku", "en": "Total" }, "event": "purchase.credit-memo-posted", "field": "total" }
          ],
          "sections": [
            {
              "id": "header",
              "columns": 3,
              "fields": [
                { "field": "vendorId" },
                { "field": "vendorCreditMemoNo" },
                { "field": "currency" },
                { "field": "documentDate" },
                { "field": "postingDate" },
                { "field": "originalInvoiceNo" },
                { "field": "originalInvoiceDate" }
              ]
            },
            { "id": "lines", "title": { "et": "Kreeditarve read", "en": "Credit memo lines" }, "columns": 1, "fields": [{ "field": "lines" }] }
          ]
        }
        """;

    /// <summary>The vendor form (P55).</summary>
    internal const string CreateVendor = """
        {
          "id": "vendor.create",
          "version": 1,
          "kind": "form",
          "title": { "et": "Uus hankija", "en": "New vendor" },
          "command": "vendor.create",
          "defaults": { "vatTreatment": "domestic" }
        }
        """;

    /// <summary>The vendor change form.</summary>
    internal const string UpdateVendor = """
        {
          "id": "vendor.update",
          "version": 1,
          "kind": "form",
          "title": { "et": "Muuda hankijat", "en": "Change vendor" },
          "command": "vendor.update"
        }
        """;

    /// <summary>The vendor list (P54).</summary>
    internal const string VendorList = """
        {
          "id": "vendor.list",
          "version": 2,
          "kind": "grid",
          "title": { "et": "Hankijad", "en": "Vendors" },
          "query": "vendor.list",
          "section": { "id": "purchases", "title": { "en": "Purchases", "et": "Ost" }, "order": 20 },
          "navOrder": 10,
          "columns": [
            { "field": "number" },
            { "field": "name" },
            { "field": "registrationNumber" },
            { "field": "vatNumber" },
            { "field": "paymentTermsDays" },
            { "field": "balance" }
          ],
          "filters": [
            { "field": "unknownCountry" }
          ]
        }
        """;

    /// <summary>The purchase invoice list (P54).</summary>
    internal const string InvoiceList = """
        {
          "id": "purchase.invoice-list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Ostuarved", "en": "Purchase invoices" },
          "query": "purchase.invoice-list",
          "section": { "id": "purchases", "title": { "en": "Purchases", "et": "Ost" }, "order": 20 },
          "navOrder": 20,
          "create": { "view": "purchase.invoice" },
          "columns": [
            { "field": "number" },
            { "field": "vendorName" },
            { "field": "vendorInvoiceNo" },
            { "field": "postingDate" },
            { "field": "dueDate" },
            { "field": "total" },
            { "field": "status" }
          ],
          "filters": [
            { "field": "vendorId" },
            { "field": "status" },
            { "field": "postingDate" }
          ]
        }
        """;

    /// <summary>The posted purchase credit memos (docs/specs/slice-4/list-usability.md LU62), after the invoice list.</summary>
    internal const string CreditMemoList = """
        {
          "id": "purchase.credit-memo-list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Ostu kreeditarved", "en": "Purchase credit memos" },
          "query": "purchase.credit-memo-list",
          "section": { "id": "purchases", "title": { "en": "Purchases", "et": "Ost" }, "order": 20 },
          "navOrder": 30,
          "create": { "view": "purchase.standalone-credit-memo" },
          "columns": [
            { "field": "number" },
            { "field": "invoiceNo" },
            { "field": "vendorName" },
            { "field": "vendorCreditMemoNo" },
            { "field": "postingDate" },
            { "field": "total" }
          ],
          "filters": [
            { "field": "vendorId" },
            { "field": "postingDate" }
          ]
        }
        """;

    /// <summary>Every view, in navigation order.</summary>
    internal static IReadOnlyList<string> All { get; } = [CreateVendor, UpdateVendor, Invoice, CreditMemo, StandaloneCreditMemo, VendorList, InvoiceList, CreditMemoList];
}
