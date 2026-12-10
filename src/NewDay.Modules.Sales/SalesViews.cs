namespace NewDay.Modules.Sales;

/// <summary>
/// The sales module's views: designed layouts and lists as data (web ADR 0004 item 8), served by
/// <c>GET /views</c>. They name only fields of the generated contracts, which the web app checks
/// (<c>validateView</c>) before it uses a view. Pickers come from <c>[Reference]</c> on the commands (the
/// generated <c>reference</c>, ADR 0009 item 9); a view hints only what the contract does not say, such as the
/// invoice currency of a unit price. Later they are stored with <c>ui.define-view</c>.
/// </summary>
internal static class SalesViews
{
    /// <summary>
    /// The designed sales invoice (U4): header, lines, live simulate preview with totals from the posted event.
    /// Opens with today's posting date and shows the supply date, which decides the VAT date (#238).
    /// </summary>
    internal const string Invoice = """
        {
          "id": "sales.invoice",
          "version": 1,
          "kind": "form",
          "title": { "et": "Uus müügiarve", "en": "New sales invoice" },
          "command": "sales.post-invoice",
          "preview": "journal-lines",
          "defaults": { "postingDate": "$today" },
          "fieldHints": {
            "lines[].taxCategory": { "defaultFrom": { "event": "sales.invoice-posted", "field": "lines[].taxCategory" } }
          },
          "totals": [
            { "label": { "et": "Neto", "en": "Net" }, "event": "sales.invoice-posted", "field": "net" },
            { "label": { "et": "Käibemaks", "en": "VAT" }, "event": "sales.invoice-posted", "field": "tax" },
            { "label": { "et": "Kokku", "en": "Total" }, "event": "sales.invoice-posted", "field": "total" }
          ],
          "sections": [
            {
              "id": "header",
              "columns": 3,
              "fields": [
                { "field": "customerId" },
                { "field": "postingDate" },
                { "field": "currency" },
                { "field": "documentDate" },
                { "field": "dueDate" },
                { "field": "supplyDate" },
                { "field": "reference" }
              ]
            },
            { "id": "lines", "title": { "et": "Arve read", "en": "Invoice lines" }, "columns": 1, "fields": [{ "field": "lines" }] }
          ]
        }
        """;

    /// <summary>The credit memo of an invoice (U6), with its simulated reversing lines.</summary>
    internal const string CreditMemo = """
        {
          "id": "sales.credit-memo",
          "version": 1,
          "kind": "form",
          "title": { "et": "Kreeditarve", "en": "Credit memo" },
          "command": "sales.post-credit-memo",
          "preview": "journal-lines",
          "totals": [
            { "label": { "et": "Neto", "en": "Net" }, "event": "sales.credit-memo-posted", "field": "net" },
            { "label": { "et": "Käibemaks", "en": "VAT" }, "event": "sales.credit-memo-posted", "field": "tax" },
            { "label": { "et": "Kokku", "en": "Total" }, "event": "sales.credit-memo-posted", "field": "total" }
          ],
          "sections": [
            {
              "id": "header",
              "columns": 2,
              "fields": [{ "field": "invoiceNo" }, { "field": "postingDate" }, { "field": "documentDate" }, { "field": "reason", "wide": true }]
            }
          ]
        }
        """;

    /// <summary>The customer form.</summary>
    internal const string CreateCustomer = """
        {
          "id": "customer.create",
          "version": 1,
          "kind": "form",
          "title": { "et": "Uus klient", "en": "New customer" },
          "command": "customer.create",
          "defaults": { "vatTreatment": "domestic" }
        }
        """;

    /// <summary>The customer change form.</summary>
    internal const string UpdateCustomer = """
        {
          "id": "customer.update",
          "version": 1,
          "kind": "form",
          "title": { "et": "Muuda klienti", "en": "Change customer" },
          "command": "customer.update"
        }
        """;

    /// <summary>The customer list.</summary>
    internal const string CustomerList = """
        {
          "id": "customer.list",
          "version": 2,
          "kind": "grid",
          "title": { "et": "Kliendid", "en": "Customers" },
          "query": "customer.list",
          "section": { "id": "sales", "title": { "en": "Sales", "et": "Müük" }, "order": 10 },
          "navOrder": 10,
          "columns": [
            { "field": "number" },
            { "field": "name" },
            { "field": "registrationNumber" },
            { "field": "vatNumber" },
            { "field": "paymentTermsDays" },
            { "field": "balance" }
          ]
        }
        """;

    /// <summary>The sales invoice list.</summary>
    internal const string InvoiceList = """
        {
          "id": "sales.invoice-list",
          "version": 2,
          "kind": "grid",
          "title": { "et": "Müügiarved", "en": "Sales invoices" },
          "query": "sales.invoice-list",
          "section": { "id": "sales", "title": { "en": "Sales", "et": "Müük" }, "order": 10 },
          "navOrder": 30,
          "create": { "view": "sales.invoice" },
          "columns": [
            { "field": "number" },
            { "field": "issuedNo" },
            { "field": "customerName" },
            { "field": "postingDate" },
            { "field": "dueDate" },
            { "field": "total" },
            { "field": "status" }
          ],
          "filters": [
            { "field": "customerId" },
            { "field": "status" },
            { "field": "postingDate" }
          ]
        }
        """;

    /// <summary>
    /// The credit memo with its own lines, for an invoice of the company's old system (docs/specs/standalone-credit-memos.md
    /// SCM71): the twin of the invoice form.
    /// </summary>
    internal const string StandaloneCreditMemo = """
        {
          "id": "sales.standalone-credit-memo",
          "version": 1,
          "kind": "form",
          "title": { "et": "Kreeditarve ridadega", "en": "Credit memo with lines" },
          "command": "sales.post-standalone-credit-memo",
          "preview": "journal-lines",
          "defaults": { "postingDate": "$today" },
          "fieldHints": {
            "lines[].taxCategory": { "defaultFrom": { "event": "sales.credit-memo-posted", "field": "lines[].taxCategory" } }
          },
          "totals": [
            { "label": { "et": "Neto", "en": "Net" }, "event": "sales.credit-memo-posted", "field": "net" },
            { "label": { "et": "Käibemaks", "en": "VAT" }, "event": "sales.credit-memo-posted", "field": "tax" },
            { "label": { "et": "Kokku", "en": "Total" }, "event": "sales.credit-memo-posted", "field": "total" }
          ],
          "sections": [
            {
              "id": "header",
              "columns": 3,
              "fields": [
                { "field": "customerId" },
                { "field": "originalInvoiceNo" },
                { "field": "originalInvoiceDate" },
                { "field": "currency" },
                { "field": "documentDate" },
                { "field": "postingDate" },
                { "field": "reason", "wide": true }
              ]
            },
            { "id": "lines", "title": { "et": "Kreeditarve read", "en": "Credit memo lines" }, "columns": 1, "fields": [{ "field": "lines" }] }
          ]
        }
        """;

    /// <summary>The posted credit memos (docs/specs/ui-polish.md U10), after the invoice list.</summary>
    internal const string CreditMemoList = """
        {
          "id": "sales.credit-memo-list",
          "version": 2,
          "kind": "grid",
          "title": { "et": "Müügi kreeditarved", "en": "Sales credit memos" },
          "query": "sales.credit-memo-list",
          "section": { "id": "sales", "title": { "en": "Sales", "et": "Müük" }, "order": 10 },
          "navOrder": 40,
          "create": { "view": "sales.standalone-credit-memo" },
          "columns": [
            { "field": "number" },
            { "field": "issuedNo" },
            { "field": "invoiceNo" },
            { "field": "customerName" },
            { "field": "postingDate" },
            { "field": "total" }
          ],
          "filters": [
            { "field": "customerId" },
            { "field": "postingDate" }
          ]
        }
        """;

    /// <summary>Every view, in navigation order.</summary>
    internal static IReadOnlyList<string> All { get; } = [CreateCustomer, UpdateCustomer, Invoice, CreditMemo, StandaloneCreditMemo, CustomerList, InvoiceList, CreditMemoList];
}
