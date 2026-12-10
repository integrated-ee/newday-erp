using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Payments;

/// <summary>Names of the payments module's read surface: record entities, queries, lookups and views.</summary>
public static class PaymentReadNames
{
    /// <summary>The open item record (<c>/records/open-item/{document no}</c>) and lookup (open items of the company).</summary>
    public const string OpenItem = "open-item";

    /// <summary>The open items of the company, by party, posting date and number; rows <see cref="OpenItemListRow"/>, filters <c>partyId</c>, <c>status</c>.</summary>
    public const string OpenItemList = "open-item.list";

    /// <summary>The lookup of bank and cash accounts: unblocked asset accounts that allow direct posting.</summary>
    public const string BankAccount = "bank-account";

    /// <summary>
    /// The lookup of the company's parties: the options of the customer and the vendor lookups together, the open items'
    /// party picker (docs/specs/filter-pickers.md section 2).
    /// </summary>
    public const string Party = "party";

    /// <summary>The form to record a received payment (view id).</summary>
    public const string ReceiveView = "payment.receive";

    /// <summary>The form to record a payment made (view id).</summary>
    public const string PayView = "payment.pay";

    /// <summary>The form to record a refund from a vendor (view id, spec docs/specs/refunds.md RF53).</summary>
    public const string VendorRefundView = "payment.vendor-refund";

    /// <summary>The form to record a refund to a customer (view id, spec docs/specs/refunds.md RF53).</summary>
    public const string CustomerRefundView = "payment.customer-refund";

    /// <summary>The form to apply a recorded payment (view id).</summary>
    public const string ApplyView = "settlement.apply-payment";

    /// <summary>The open item list (view id).</summary>
    public const string OpenItemListView = "open-item.list";
}

/// <summary>The kinds of an open item's party the payments module opens items for (docs/specs/filter-pickers.md section 3).</summary>
public static class OpenItemPartyKinds
{
    /// <summary>A customer's item: a receivable.</summary>
    public const string Customer = SalesStreams.CustomerPartyKind;

    /// <summary>A vendor's item: a payable.</summary>
    public const string Vendor = PurchaseStreams.VendorPartyKind;
}

/// <summary>The status of an open item as lists and records show it.</summary>
public static class OpenItemStatus
{
    /// <summary>Something is open.</summary>
    public const string Open = "open";

    /// <summary>Settled in full.</summary>
    public const string Closed = "closed";

    /// <summary>Its document was reversed.</summary>
    public const string Reversed = "reversed";
}

/// <summary>The codes of the facts the payments module adds to the lines of a settlement's exchange-difference entry.</summary>
public static class SettlementFacts
{
    /// <summary>The settlement's id; source: the settlement's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Settlement"), Text("et", "Sidumine")]
    public const string Id = "settlement.id";

    /// <summary>One item's part: <c>{document}: {amount} {currency}, {amount accounting} {base currency}</c>; source: the item's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Settled item"), Text("et", "Tasutud dokument")]
    public const string Item = "settlement.item";

    /// <summary>The realised exchange difference, positive a gain.</summary>
    [FactKind(FactKind.Amount)]
    [Text("en", "Realised exchange difference (gain positive)"), Text("et", "Realiseeritud kursivahe (kasum positiivne)")]
    public const string Realized = "settlement.realized";

    /// <summary>The base-currency amount a write-off took off the item, signed like the item (spec fx-payments-write-off WO12).</summary>
    [FactKind(FactKind.Amount)]
    [Text("en", "Written off"), Text("et", "Maha kantud")]
    public const string WrittenOff = "settlement.written-off";

    /// <summary>The reason given for a write-off (spec fx-payments-write-off WO12).</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Reason"), Text("et", "Põhjus")]
    public const string Reason = "settlement.reason";
}

/// <summary>One row of the open item list (<c>GET /queries/open-item.list</c>).</summary>
/// <param name="Id">The document number (the record's id).</param>
/// <param name="Number">The document number.</param>
/// <param name="Kind">What the document is, e.g. <c>sales-invoice</c> (<see cref="OpenItemKinds"/>; another module may open other kinds, listed by their code).</param>
/// <param name="PartyKind">
/// The kind of the item's party: <c>customer</c> (a receivable) or <c>vendor</c> (a payable), <see cref="OpenItemPartyKinds"/>;
/// another module's party kind is listed by its code (docs/specs/filter-pickers.md section 3).
/// </param>
/// <param name="PartyId">The party's id (a customer or vendor id).</param>
/// <param name="PartyName">The party's name.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Currency">The item currency.</param>
/// <param name="Amount">The original amount, in the item currency, signed.</param>
/// <param name="Remaining">What is open, in the item currency, signed.</param>
/// <param name="PaymentReference">The payment reference, or null.</param>
/// <param name="Status"><see cref="OpenItemStatus"/>.</param>
[Label("en", "Open item")]
[Label("et", "Avatud kanne")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record OpenItemListRow(
    [Hidden] string Id,
    [Label("en", "Number"), Label("et", "Number"), Searchable, Sortable] string Number,
    [Label("en", "Kind"), Label("et", "Liik"), Filter,
     Option(OpenItemKinds.SalesInvoice, "en", "Sales invoice"), Option(OpenItemKinds.SalesInvoice, "et", "Müügiarve"),
     Option(OpenItemKinds.SalesCreditMemo, "en", "Sales credit memo"), Option(OpenItemKinds.SalesCreditMemo, "et", "Müügi kreeditarve"),
     Option(OpenItemKinds.Payment, "en", "Payment"), Option(OpenItemKinds.Payment, "et", "Makse"),
     Option(OpenItemKinds.PurchaseInvoice, "en", "Purchase invoice"), Option(OpenItemKinds.PurchaseInvoice, "et", "Ostuarve"),
     Option(OpenItemKinds.PurchaseCreditMemo, "en", "Purchase credit memo"), Option(OpenItemKinds.PurchaseCreditMemo, "et", "Ostu kreeditarve"),
     Option(OpenItemKinds.VendorRefund, "en", "Refund from vendor"), Option(OpenItemKinds.VendorRefund, "et", "Hankija tagasimakse"),
     Option(OpenItemKinds.CustomerRefund, "en", "Refund to customer"), Option(OpenItemKinds.CustomerRefund, "et", "Tagasimakse kliendile")] string Kind,
    [Label("en", "Receivables / payables"), Label("et", "Nõuded / võlad"), Filter,
     Option(OpenItemPartyKinds.Customer, "en", "Receivables"), Option(OpenItemPartyKinds.Customer, "et", "Nõuded"),
     Option(OpenItemPartyKinds.Vendor, "en", "Payables"), Option(OpenItemPartyKinds.Vendor, "et", "Võlad")] string PartyKind,
    [Label("en", "Party"), Label("et", "Osapool"), Hidden, Filter(Lookup = PaymentReadNames.Party)] string PartyId,
    [Label("en", "Party"), Label("et", "Osapool"), Searchable, Sortable] string PartyName,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Sortable, RangeFilter] DateOnly PostingDate,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg"), Sortable(SortOrder.Ascending), RangeFilter] DateOnly DueDate,
    [Label("en", "Currency"), Label("et", "Valuuta"), Filter(Lookup = FinanceReadNames.Currency)] string Currency,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Open"), Label("et", "Avatud"), Money("currency")] decimal Remaining,
    [Label("en", "Payment reference"), Label("et", "Viitenumber"), Searchable] string? PaymentReference,
    [Label("en", "Status"), Label("et", "Olek"), Filter,
     Option(OpenItemStatus.Open, "en", "Open"), Option(OpenItemStatus.Open, "et", "Avatud"),
     Option(OpenItemStatus.Closed, "en", "Closed"), Option(OpenItemStatus.Closed, "et", "Suletud"),
     Option(OpenItemStatus.Reversed, "en", "Reversed"), Option(OpenItemStatus.Reversed, "et", "Storneeritud")] string Status);

/// <summary>One settlement on an open item's record.</summary>
/// <param name="SettlementId">The settlement.</param>
/// <param name="PostingDate">The settlement date.</param>
/// <param name="Documents">The other items of the settlement.</param>
/// <param name="Amount">The part settled, in the item currency, signed like the item.</param>
/// <param name="AmountAccounting">The part settled, in the base currency.</param>
/// <param name="UnappliedOn">When it was unapplied, or null.</param>
[Label("en", "Settlement")]
[Label("et", "Sidumine")]
public sealed record OpenItemSettlementView(
    [Label("en", "Settlement"), Label("et", "Sidumine")] string SettlementId,
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly PostingDate,
    [Label("en", "Documents"), Label("et", "Dokumendid")] string Documents,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Amount (base currency)"), Label("et", "Summa (arvestusvaluutas)"), Money] decimal AmountAccounting,
    [Label("en", "Unapplied on"), Label("et", "Sidumine tühistatud")] DateOnly? UnappliedOn);

/// <summary>An open item as its record shows it (<c>GET /records/open-item/{document no}</c>).</summary>
/// <param name="Number">The document number.</param>
/// <param name="Kind">What the document is.</param>
/// <param name="Role">invoice, credit-memo or payment.</param>
/// <param name="Party">The party.</param>
/// <param name="Account">The control account.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Currency">The item currency.</param>
/// <param name="Amount">The original amount, signed.</param>
/// <param name="Remaining">What is open, signed.</param>
/// <param name="AmountAccounting">The original amount in the base currency.</param>
/// <param name="RemainingAccounting">What is open in the base currency.</param>
/// <param name="PaymentReference">The payment reference, or null.</param>
/// <param name="Status"><see cref="OpenItemStatus"/>.</param>
/// <param name="Settlements">Its settlements, in order.</param>
[Label("en", "Open item")]
[Label("et", "Avatud kanne")]
public sealed record OpenItemView(
    [Label("en", "Number"), Label("et", "Number"), Importance(FieldImportance.Primary)] string Number,
    [Label("en", "Kind"), Label("et", "Liik")] string Kind,
    [Hidden] string Role,
    [Label("en", "Party"), Label("et", "Osapool"), Importance(FieldImportance.Primary)] RecordRef Party,
    [Label("en", "Control account"), Label("et", "Kontrollkonto")] string Account,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly DueDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency"), Importance(FieldImportance.Primary)] decimal Amount,
    [Label("en", "Open"), Label("et", "Avatud"), Money("currency"), Importance(FieldImportance.Primary)] decimal Remaining,
    [Label("en", "Amount (base currency)"), Label("et", "Summa (arvestusvaluutas)"), Money] decimal AmountAccounting,
    [Label("en", "Open (base currency)"), Label("et", "Avatud (arvestusvaluutas)"), Money] decimal RemainingAccounting,
    [Label("en", "Payment reference"), Label("et", "Viitenumber")] string? PaymentReference,
    [Label("en", "Status"), Label("et", "Olek")] string Status,
    [Label("en", "Settlements"), Label("et", "Sidumised")] IReadOnlyList<OpenItemSettlementView> Settlements);
