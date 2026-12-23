using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// One line of a sales invoice draft (docs/specs/sales-invoice-drafts.md decisions 7 and 8): the members of
/// <see cref="SalesLine"/>, all optional, without its person text.
/// </summary>
/// <param name="Description">What is sold, or null while not typed.</param>
/// <param name="Quantity">How many; when given, greater than 0 and at most 6 decimals.</param>
/// <param name="UnitPrice">Price of one unit, without tax, in the draft's currency; when given, 0 or more and at most 6 decimals.</param>
/// <param name="ProductGroup">The product posting group; checked at posting.</param>
/// <param name="TaxCategory">The tax category; checked at posting.</param>
/// <param name="Dimensions">Dimension values of the line; checked at posting.</param>
/// <param name="ShipmentNo">The shipment the line invoices; checked at posting.</param>
/// <param name="ShipmentLineNo">The shipment line the line invoices; checked at posting.</param>
/// <param name="SupplyDate">The line's own delivery date.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesInvoiceDraftLine(
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal? Quantity = null,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6), Money("currency")] decimal? UnitPrice = null,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string? ProductGroup = null,
    [Label("en", "Tax category"), Label("et", "Maksukategooria"), Reference(FinanceReadNames.TaxCategory), Hint("en", "Left empty, the product posting group's default for this customer."), Hint("et", "Tühjaks jättes toote konteerimisgrupi vaikimisi kategooria selle kliendi jaoks.")] string? TaxCategory = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null,
    [Label("en", "Shipment no."), Label("et", "Lähetuse nr"), Reference(SalesReadNames.ShipmentToInvoice), Importance(FieldImportance.Tertiary)] string? ShipmentNo = null,
    [Label("en", "Shipment line no."), Label("et", "Lähetuse rea nr"), Reference(SalesReadNames.ShipmentLineToInvoice), Importance(FieldImportance.Tertiary)] int? ShipmentLineNo = null,
    [Label("en", "Supply date"), Label("et", "Tarne kuupäev"), Importance(FieldImportance.Tertiary)] DateOnly? SupplyDate = null);

/// <summary>
/// Saves a sales invoice draft (docs/specs/sales-invoice-drafts.md decision 5): without <paramref name="DraftId"/> a new
/// draft whose id is the command's own id, with it the whole new content of that draft. Posts nothing.
/// </summary>
/// <param name="CommandId">The idempotency key; the id of a new draft.</param>
/// <param name="CustomerId">The customer; must exist.</param>
/// <param name="Lines">The lines as typed, finished or not; null for none.</param>
/// <param name="PostingDate">The posting date the person set, or null: decided at posting.</param>
/// <param name="DocumentDate">The invoice date, or null.</param>
/// <param name="SupplyDate">The delivery or service date, or null.</param>
/// <param name="DueDate">The due date, or null.</param>
/// <param name="Currency">ISO 4217 code; when given it must exist. Null means decided at posting.</param>
/// <param name="Reference">The customer's reference, or null.</param>
/// <param name="QuoteId">The quote the invoice comes from, or null; checked at posting.</param>
/// <param name="Custom">Custom field values: a key left out keeps the stored value, null clears it.</param>
/// <param name="IssuedNo">The number the invoice was issued under elsewhere, or null; checked at posting.</param>
/// <param name="DraftId">The draft to change; null saves a new one.</param>
/// <param name="DraftVersion">The version of the draft the caller saw; required with <paramref name="DraftId"/>.</param>
/// <param name="On">The saving date: the kernel's UTC date, never sent.</param>
[ContractName("sales.save-invoice-draft")]
[Label("en", "Save invoice draft")]
[Label("et", "Salvesta arve mustand")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SaveSalesInvoiceDraft(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesInvoiceDraftLine>? Lines = null,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly? PostingDate = null,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly? DocumentDate = null,
    [Label("en", "Supply date"), Label("et", "Tarne kuupäev")] DateOnly? SupplyDate = null,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly? DueDate = null,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference = null,
    [Label("en", "Quote"), Label("et", "Pakkumine"), Reference("sales-quote")] Guid? QuoteId = null,
    [AgentVisible("custom field values a principal of the company entered")] [UnattributedPersonalData("custom field values (spec slice-4/custom-fields): JSON values the company defines, so they can hold a person's data, but the inventory does not walk them yet; erasure and export do not reach them (a later increment)")] [Label("en", "Custom fields"), Label("et", "Lisaväljad"), CustomFields("sales-invoice", Partial = true)] CustomValues? Custom = null,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr")] string? IssuedNo = null,
    [Hidden, Label("en", "Draft"), Label("et", "Mustand"), Reference(SalesReadNames.InvoiceDraft), Hint("en", "The draft to change. Left empty, a new draft is saved."), Hint("et", "Muudetav mustand. Tühjaks jättes salvestatakse uus mustand.")] Guid? DraftId = null,
    [Hidden, Label("en", "Draft version"), Label("et", "Mustandi versioon"), Hint("en", "The version the draft's record read returned; required with the draft."), Hint("et", "Versioon, mille mustandi kirje lugemine andis; mustandi korral kohustuslik.")] long? DraftVersion = null,
    [ServerFilled, ClockDate, Label("en", "Saved on"), Label("et", "Salvestatud")] DateOnly? On = null) : Command(CommandId);

/// <summary>Discards an open sales invoice draft for good (docs/specs/sales-invoice-drafts.md decision 10).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="DraftId">The draft; must be open.</param>
/// <param name="DraftVersion">The version of the draft the caller saw; required.</param>
[ContractName("sales.discard-invoice-draft")]
[Label("en", "Discard invoice draft")]
[Label("et", "Loobu arve mustandist")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record DiscardSalesInvoiceDraft(
    Guid CommandId,
    [Label("en", "Draft"), Label("et", "Mustand"), Reference(SalesReadNames.InvoiceDraft), Hint("en", "The draft to discard."), Hint("et", "Mustand, millest loobutakse.")] Guid DraftId,
    [Hidden, Label("en", "Draft version"), Label("et", "Mustandi versioon"), Hint("en", "The version the draft's record read returned; required."), Hint("et", "Versioon, mille mustandi kirje lugemine andis; kohustuslik.")] long? DraftVersion = null) : Command(CommandId);

/// <summary>A sales invoice draft was saved: its whole content, also on a change.</summary>
/// <param name="DraftId">The draft.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="CustomerName">The customer's name at the save, sealed under the customer's master key (decision 12).</param>
/// <param name="SavedOn">The UTC date of the save.</param>
/// <param name="Lines">The lines as given.</param>
/// <param name="PostingDate">The posting date given, or null.</param>
/// <param name="DocumentDate">The invoice date given, or null.</param>
/// <param name="SupplyDate">The supply date given, or null.</param>
/// <param name="DueDate">The due date given, or null.</param>
/// <param name="Currency">The currency given, or null: decided at posting (decision 17).</param>
/// <param name="Reference">The customer's reference, or null.</param>
/// <param name="QuoteId">The quote, or null.</param>
/// <param name="Custom">The custom field values, or null.</param>
/// <param name="IssuedNo">The number issued elsewhere, or null.</param>
/// <param name="Net">The sum of the line amounts, each rounded to <paramref name="NetCurrency"/>.</param>
/// <param name="NetCurrency">The currency <paramref name="Net"/> was rounded in: the given one, or the company's base currency.</param>
[ContractName("sales.invoice-draft-saved")]
[Label("et", "Arve mustand salvestatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesInvoiceDraftSaved(
    [Label("en", "Draft"), Label("et", "Mustand")] Guid DraftId,
    [Label("en", "Customer"), Label("et", "Klient")] Guid CustomerId,
    [Label("en", "Customer name"), Label("et", "Kliendi nimi")] [PersonalData("customer", nameof(CustomerId))] string CustomerName,
    [Label("en", "Saved on"), Label("et", "Salvestatud")] DateOnly SavedOn,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesInvoiceDraftLine> Lines,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly? PostingDate,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly? DocumentDate,
    [Label("en", "Supply date"), Label("et", "Tarne kuupäev")] DateOnly? SupplyDate,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly? DueDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference,
    [Label("en", "Quote"), Label("et", "Pakkumine")] Guid? QuoteId,
    [Label("en", "Custom fields"), Label("et", "Lisaväljad")] [AgentVisible("custom field values a principal of the company entered")] [UnattributedPersonalData("custom field values (spec slice-4/custom-fields): JSON values the company defines, so they can hold a person's data, but the inventory does not walk them yet; erasure and export do not reach them (a later increment)")] CustomValues? Custom,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr")] string? IssuedNo,
    [Label("en", "Net"), Label("et", "Netosumma")] decimal Net,
    [Label("en", "Net currency"), Label("et", "Netosumma valuuta")] string NetCurrency) : Event;

/// <summary>A sales invoice draft was discarded; it cannot be opened again.</summary>
/// <param name="DraftId">The draft.</param>
[ContractName("sales.invoice-draft-discarded")]
[Label("et", "Arve mustandist loobutud")]
public sealed record SalesInvoiceDraftDiscarded(
    [Label("en", "Draft"), Label("et", "Mustand")] Guid DraftId) : Event;

/// <summary>A sales invoice draft was posted, in the same step as its invoice.</summary>
/// <param name="DraftId">The draft.</param>
/// <param name="InvoiceNo">The invoice it became.</param>
[ContractName("sales.invoice-draft-posted")]
[Label("et", "Arve mustand kinnitatud arvena")]
public sealed record SalesInvoiceDraftPosted(
    [Label("en", "Draft"), Label("et", "Mustand")] Guid DraftId,
    [Label("en", "Invoice no."), Label("et", "Arve nr")] string InvoiceNo) : Event;

/// <summary>Where a sales invoice draft stands; <see cref="Posted"/> and <see cref="Discarded"/> are final.</summary>
public enum SalesInvoiceDraftStatus
{
    /// <summary>Open: can be changed, discarded and posted.</summary>
    Draft,

    /// <summary>Became an invoice.</summary>
    Posted,

    /// <summary>Discarded.</summary>
    Discarded,
}

/// <summary>The state of a sales invoice draft (stream <see cref="SalesStreams.InvoiceDraft"/>).</summary>
/// <param name="Content">The last saved content.</param>
/// <param name="Status">Where the draft stands.</param>
/// <param name="InvoiceNo">The invoice it became, once posted.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesInvoiceDraftState(SalesInvoiceDraftSaved Content, SalesInvoiceDraftStatus Status, string? InvoiceNo);
