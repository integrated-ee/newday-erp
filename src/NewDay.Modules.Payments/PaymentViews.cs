namespace NewDay.Modules.Payments;

/// <summary>
/// The payments module's views: designed forms and lists as data (web ADR 0004 item 8), served by <c>GET /views</c>.
/// They name only fields of the generated contracts; pickers come from <c>[Reference]</c> on the commands. The live
/// simulation shows the journal lines and, in the recorded event, the suggestions a payment reference makes (Y82).
/// </summary>
internal static class PaymentViews
{
    /// <summary>Record a received payment (Y82).</summary>
    internal const string Receive = """
        {
          "id": "payment.receive",
          "version": 1,
          "kind": "form",
          "title": { "et": "Registreeri laekumine", "en": "Record payment" },
          "command": "payment.record-received",
          "preview": "journal-lines",
          "fieldHints": {
            "applications[].documentNo": { "lookupFilter": { "partyId": "$customerId" } }
          },
          "sections": [
            {
              "id": "header",
              "columns": 2,
              "fields": [
                { "field": "customerId" },
                { "field": "postingDate" },
                { "field": "bankAccount" },
                { "field": "amount" },
                { "field": "currency" },
                { "field": "bankAmount" },
                { "field": "reference" }
              ]
            },
            { "id": "applications", "title": { "et": "Seotud dokumendid", "en": "Applies to" }, "columns": 1, "fields": [{ "field": "applications" }] }
          ]
        }
        """;

    /// <summary>Record a payment made to a vendor.</summary>
    internal const string Pay = """
        {
          "id": "payment.pay",
          "version": 1,
          "kind": "form",
          "title": { "et": "Registreeri tasumine", "en": "Record payment made" },
          "command": "payment.record-made",
          "preview": "journal-lines",
          "fieldHints": {
            "applications[].documentNo": { "lookupFilter": { "partyId": "$vendorId" } }
          },
          "sections": [
            {
              "id": "header",
              "columns": 2,
              "fields": [
                { "field": "vendorId" },
                { "field": "postingDate" },
                { "field": "bankAccount" },
                { "field": "amount" },
                { "field": "currency" },
                { "field": "bankAmount" },
                { "field": "reference" }
              ]
            },
            { "id": "applications", "title": { "et": "Seotud dokumendid", "en": "Applies to" }, "columns": 1, "fields": [{ "field": "applications" }] }
          ]
        }
        """;

    /// <summary>Record a refund from a vendor (spec docs/specs/refunds.md RF53): the money in, applied to the vendor's debit items.</summary>
    internal const string VendorRefund = """
        {
          "id": "payment.vendor-refund",
          "version": 1,
          "kind": "form",
          "title": { "et": "Registreeri hankija tagasimakse", "en": "Record refund from vendor" },
          "command": "payment.record-vendor-refund",
          "preview": "journal-lines",
          "fieldHints": {
            "applications[].documentNo": { "lookupFilter": { "partyId": "$vendorId" } }
          },
          "sections": [
            {
              "id": "header",
              "columns": 2,
              "fields": [
                { "field": "vendorId" },
                { "field": "postingDate" },
                { "field": "bankAccount" },
                { "field": "amount" },
                { "field": "currency" },
                { "field": "bankAmount" },
                { "field": "reference" }
              ]
            },
            { "id": "applications", "title": { "et": "Seotud dokumendid", "en": "Applies to" }, "columns": 1, "fields": [{ "field": "applications" }] }
          ]
        }
        """;

    /// <summary>Record a refund to a customer (spec docs/specs/refunds.md RF53): the money out, applied to the customer's credit items.</summary>
    internal const string CustomerRefund = """
        {
          "id": "payment.customer-refund",
          "version": 1,
          "kind": "form",
          "title": { "et": "Registreeri tagasimakse kliendile", "en": "Record refund to customer" },
          "command": "payment.record-customer-refund",
          "preview": "journal-lines",
          "fieldHints": {
            "applications[].documentNo": { "lookupFilter": { "partyId": "$customerId" } }
          },
          "sections": [
            {
              "id": "header",
              "columns": 2,
              "fields": [
                { "field": "customerId" },
                { "field": "postingDate" },
                { "field": "bankAccount" },
                { "field": "amount" },
                { "field": "currency" },
                { "field": "bankAmount" },
                { "field": "reference" }
              ]
            },
            { "id": "applications", "title": { "et": "Seotud dokumendid", "en": "Applies to" }, "columns": 1, "fields": [{ "field": "applications" }] }
          ]
        }
        """;

    /// <summary>Apply a recorded payment to open items.</summary>
    internal const string Apply = """
        {
          "id": "settlement.apply-payment",
          "version": 1,
          "kind": "form",
          "title": { "et": "Seo makse", "en": "Apply payment" },
          "command": "settlement.apply-payment",
          "preview": "journal-lines",
          "fieldHints": {
            "applications[].documentNo": { "lookupFilter": { "partyOf": "$paymentNo" } }
          },
          "sections": [
            { "id": "header", "columns": 2, "fields": [{ "field": "paymentNo" }, { "field": "postingDate" }] },
            { "id": "applications", "title": { "et": "Seotud dokumendid", "en": "Applies to" }, "columns": 1, "fields": [{ "field": "applications" }] }
          ]
        }
        """;

    /// <summary>Apply a credit memo to its party's open items (docs/specs/ui-polish.md U39a, #267).</summary>
    internal const string ApplyCreditMemo = """
        {
          "id": "settlement.apply-credit-memo",
          "version": 1,
          "kind": "form",
          "title": { "et": "Seo kreeditarve", "en": "Apply credit memo" },
          "command": "settlement.apply-credit-memo",
          "preview": "journal-lines",
          "fieldHints": {
            "applications[].documentNo": { "lookupFilter": { "partyOf": "$creditMemoNo" } }
          },
          "sections": [
            { "id": "header", "columns": 2, "fields": [{ "field": "creditMemoNo" }, { "field": "postingDate" }] },
            { "id": "applications", "title": { "et": "Seotud dokumendid", "en": "Applies to" }, "columns": 1, "fields": [{ "field": "applications" }] }
          ]
        }
        """;

    /// <summary>The open item list.</summary>
    internal const string OpenItemList = """
        {
          "id": "open-item.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Avatud kanded", "en": "Open items" },
          "query": "open-item.list",
          "section": { "id": "finance", "title": { "en": "Finance", "et": "Finants" }, "order": 30 },
          "navOrder": 30,
          "columns": [
            { "field": "number" },
            { "field": "kind" },
            { "field": "partyName" },
            { "field": "postingDate" },
            { "field": "dueDate" },
            { "field": "currency" },
            { "field": "amount" },
            { "field": "remaining" },
            { "field": "paymentReference" },
            { "field": "status" }
          ],
          "filters": [
            { "field": "kind" },
            { "field": "partyKind" },
            { "field": "partyId" },
            { "field": "currency" },
            { "field": "status" },
            { "field": "postingDate" },
            { "field": "dueDate" }
          ]
        }
        """;

    /// <summary>Every view, in navigation order.</summary>
    internal static IReadOnlyList<string> All { get; } = [Receive, Pay, VendorRefund, CustomerRefund, Apply, ApplyCreditMemo, OpenItemList];
}
