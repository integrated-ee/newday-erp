using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Crm;

/// <summary>Where a quote stands.</summary>
public enum QuoteStatus
{
    /// <summary>Being prepared; can be changed. No number yet on the first revision.</summary>
    Draft,

    /// <summary>Issued to the customer (<c>sales.issue-quote</c>); waiting for an answer.</summary>
    Sent,

    /// <summary>The customer accepted it; it can be invoiced once.</summary>
    Accepted,

    /// <summary>The customer declined it.</summary>
    Declined,

    /// <summary>Its validity passed without an answer.</summary>
    Expired,
}

/// <summary>
/// Creates a draft quote to a customer (spec R27–R30). Its lines are sales invoice lines
/// (<see cref="SalesLine"/>): line amount = quantity × unit price rounded half away from zero to the
/// currency's precision, tax per line by the finance tax engine with the quote date as the tax point, so
/// the invoice it becomes has the same totals. Never posts; no number until it is issued.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="QuoteId">The new quote's id; not empty, unique in the company.</param>
/// <param name="CustomerId">The customer; must exist.</param>
/// <param name="QuoteDate">The quote date: decides the tax rates.</param>
/// <param name="ValidUntil">The last day the quote can be accepted; not before the quote date.</param>
/// <param name="Lines">The lines; at least one.</param>
/// <param name="Currency">ISO 4217 code; null means the company's base currency. Must exist; no exchange rate is needed.</param>
/// <param name="ContactId">The contact (usually a person) the quote is for; optional, must exist.</param>
/// <param name="OpportunityId">The opportunity the quote belongs to; optional, must exist.</param>
/// <param name="Reference">The customer's reference; optional.</param>
[ContractName("sales.create-quote")]
[Label("en", "New quote")]
[Label("et", "Uus pakkumine")]
public sealed record CreateSalesQuote(
    Guid CommandId,
    [Label("en", "Quote"), Label("et", "Pakkumine"), NewId] Guid QuoteId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Quote date"), Label("et", "Pakkumise kuupäev")] DateOnly QuoteDate,
    [Label("en", "Valid until"), Label("et", "Kehtib kuni")] DateOnly ValidUntil,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesLine> Lines,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Contact"), Label("et", "Kontakt"), Reference(CrmReadNames.Contact)] Guid? ContactId = null,
    [Label("en", "Opportunity"), Label("et", "Müügivõimalus"), Reference(CrmReadNames.Opportunity)] Guid? OpportunityId = null,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference = null) : Command(CommandId);

/// <summary>
/// Changes a draft quote (spec R31). Null keeps a field; an empty text clears the reference and an empty
/// id (<see cref="Guid.Empty"/>) clears the contact or opportunity. The event carries the whole new
/// content and totals; a change that changes nothing emits nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="QuoteId">The quote; must be a draft.</param>
/// <param name="CustomerId">The new customer, or null.</param>
/// <param name="QuoteDate">The new quote date, or null.</param>
/// <param name="ValidUntil">The new valid-until date, or null.</param>
/// <param name="Lines">The new lines (all of them), or null to keep them.</param>
/// <param name="Currency">The new currency, or null.</param>
/// <param name="ContactId">The new contact, empty to clear it, or null.</param>
/// <param name="OpportunityId">The new opportunity, empty to clear it, or null.</param>
/// <param name="Reference">The new reference, empty to clear it, or null.</param>
[ContractName("sales.update-quote")]
[Label("en", "Change quote")]
[Label("et", "Muuda pakkumist")]
public sealed record UpdateSalesQuote(
    Guid CommandId,
    [Label("en", "Quote"), Label("et", "Pakkumine"), Reference(CrmReadNames.Quote)] Guid QuoteId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid? CustomerId = null,
    [Label("en", "Quote date"), Label("et", "Pakkumise kuupäev")] DateOnly? QuoteDate = null,
    [Label("en", "Valid until"), Label("et", "Kehtib kuni")] DateOnly? ValidUntil = null,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesLine>? Lines = null,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Contact"), Label("et", "Kontakt"), Reference(CrmReadNames.Contact)] Guid? ContactId = null,
    [Label("en", "Opportunity"), Label("et", "Müügivõimalus"), Reference(CrmReadNames.Opportunity)] Guid? OpportunityId = null,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference = null) : Command(CommandId);

/// <summary>
/// Issues a draft quote to the customer: it becomes final and sent (spec R32, R36; design doc, Documents:
/// "Quote becomes final when sales.issue-quote commits"). The first issue draws the number from series
/// <see cref="CrmNumberSeries.Quote"/>; a revision keeps it.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="QuoteId">The quote; must be a draft.</param>
[ContractName("sales.issue-quote")]
[Label("en", "Issue quote")]
[Label("et", "Väljasta pakkumine")]
public sealed record IssueSalesQuote(
    Guid CommandId,
    [Label("en", "Quote"), Label("et", "Pakkumine"), Reference(CrmReadNames.Quote)] Guid QuoteId) : Command(CommandId);

/// <summary>Records that the customer accepted a sent quote (spec R33). Proposes nothing by itself: the invoice is <c>sales.post-invoice</c> with the quote's id.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="QuoteId">The quote; must be sent.</param>
/// <param name="AcceptedOn">The day the customer accepted; from the quote date to the valid-until date.</param>
[ContractName("sales.accept-quote")]
[Label("en", "Accept quote")]
[Label("et", "Kinnita pakkumine")]
public sealed record AcceptSalesQuote(
    Guid CommandId,
    [Label("en", "Quote"), Label("et", "Pakkumine"), Reference(CrmReadNames.Quote)] Guid QuoteId,
    [Label("en", "Accepted on"), Label("et", "Kinnitatud")] DateOnly AcceptedOn) : Command(CommandId);

/// <summary>Records that the customer declined a sent quote (spec R34).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="QuoteId">The quote; must be sent.</param>
/// <param name="DeclinedOn">The day the customer declined.</param>
/// <param name="Reason">Why; optional.</param>
[ContractName("sales.decline-quote")]
[Label("en", "Decline quote")]
[Label("et", "Lükka pakkumine tagasi")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record DeclineSalesQuote(
    Guid CommandId,
    [Label("en", "Quote"), Label("et", "Pakkumine"), Reference(CrmReadNames.Quote)] Guid QuoteId,
    [Label("en", "Declined on"), Label("et", "Tagasi lükatud")] DateOnly DeclinedOn,
    [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null) : Command(CommandId);

/// <summary>Marks a sent quote expired once its validity has passed (spec R35); the scheduler can run it later.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="QuoteId">The quote; must be sent.</param>
/// <param name="AsOf">The day of the check; must be after the valid-until date.</param>
[ContractName("sales.expire-quote")]
[Label("en", "Expire quote")]
[Label("et", "Märgi pakkumine aegunuks")]
public sealed record ExpireSalesQuote(
    Guid CommandId,
    [Label("en", "Quote"), Label("et", "Pakkumine"), Reference(CrmReadNames.Quote)] Guid QuoteId,
    [Label("en", "As of"), Label("et", "Seisuga")] DateOnly AsOf) : Command(CommandId);

/// <summary>Opens a new draft revision of a sent, declined or expired quote (spec R36); the number stays, the revision goes up by one.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="QuoteId">The quote.</param>
[ContractName("sales.revise-quote")]
[Label("en", "Revise quote")]
[Label("et", "Koosta pakkumisest uus versioon")]
public sealed record ReviseSalesQuote(
    Guid CommandId,
    [Label("en", "Quote"), Label("et", "Pakkumine"), Reference(CrmReadNames.Quote)] Guid QuoteId) : Command(CommandId);

/// <summary>One line of a quote, as calculated (in the quote's currency).</summary>
/// <param name="LineNo">The line's position, from 1.</param>
/// <param name="Description">What is offered.</param>
/// <param name="Quantity">How many.</param>
/// <param name="UnitPrice">Price of one unit, without tax.</param>
/// <param name="Amount">Quantity × unit price, rounded to the currency's precision.</param>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="TaxCategory">The tax category.</param>
/// <param name="TaxRate">The tax rate in percent valid on the quote date.</param>
/// <param name="TaxAmount">The line's tax.</param>
/// <param name="Dimensions">The dimension values as given, or null.</param>
/// <param name="TaxDefault">How the category was defaulted; null when the line named it (spec vat-from-item T25).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record QuotedLine(
    int LineNo,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal Amount,
    string ProductGroup,
    string TaxCategory,
    decimal TaxRate,
    decimal TaxAmount,
    IReadOnlyList<DimensionValueRef>? Dimensions,
    TaxCategoryDefault? TaxDefault = null);

/// <summary>A draft quote was created.</summary>
/// <param name="QuoteId">The quote.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="CustomerName">The customer's name at the time.</param>
/// <param name="QuoteDate">The quote date.</param>
/// <param name="ValidUntil">The valid-until date.</param>
/// <param name="Currency">The currency code (the base currency's code when none was given).</param>
/// <param name="Reference">The reference, or null.</param>
/// <param name="ContactId">The contact, or null.</param>
/// <param name="OpportunityId">The opportunity, or null.</param>
/// <param name="Lines">The calculated lines.</param>
/// <param name="Net">The sum of the line amounts.</param>
/// <param name="Tax">The sum of the line taxes.</param>
/// <param name="Total">Net plus tax.</param>
[ContractName("sales.quote-created")]
[Label("et", "Pakkumine loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesQuoteCreated(
    Guid QuoteId,
    Guid CustomerId,
    [PersonalData("customer", nameof(CustomerId))] string CustomerName,
    DateOnly QuoteDate,
    DateOnly ValidUntil,
    string Currency,
    string? Reference,
    Guid? ContactId,
    Guid? OpportunityId,
    IReadOnlyList<QuotedLine> Lines,
    decimal Net,
    decimal Tax,
    decimal Total) : Event;

/// <summary>A draft quote changed: its whole new content and totals.</summary>
/// <param name="QuoteId">The quote.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="CustomerName">The customer's name at the time.</param>
/// <param name="QuoteDate">The quote date.</param>
/// <param name="ValidUntil">The valid-until date.</param>
/// <param name="Currency">The currency code.</param>
/// <param name="Reference">The reference, or null.</param>
/// <param name="ContactId">The contact, or null.</param>
/// <param name="OpportunityId">The opportunity, or null.</param>
/// <param name="Lines">The calculated lines.</param>
/// <param name="Net">The sum of the line amounts.</param>
/// <param name="Tax">The sum of the line taxes.</param>
/// <param name="Total">Net plus tax.</param>
[ContractName("sales.quote-updated")]
[Label("et", "Pakkumine muudetud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesQuoteUpdated(
    Guid QuoteId,
    Guid CustomerId,
    [PersonalData("customer", nameof(CustomerId))] string CustomerName,
    DateOnly QuoteDate,
    DateOnly ValidUntil,
    string Currency,
    string? Reference,
    Guid? ContactId,
    Guid? OpportunityId,
    IReadOnlyList<QuotedLine> Lines,
    decimal Net,
    decimal Tax,
    decimal Total) : Event;

/// <summary>A quote was issued (sent).</summary>
/// <param name="QuoteId">The quote.</param>
/// <param name="No">Its number from series SQ, e.g. <c>SQ-1</c>; the same for every revision.</param>
/// <param name="Revision">The revision issued, from 1.</param>
[ContractName("sales.quote-issued")]
[Label("et", "Pakkumine välja antud")]
public sealed record SalesQuoteIssued(Guid QuoteId, string No, int Revision) : Event;

/// <summary>The customer accepted a quote.</summary>
/// <param name="QuoteId">The quote.</param>
/// <param name="AcceptedOn">The day.</param>
[ContractName("sales.quote-accepted")]
[Label("et", "Pakkumine aktsepteeritud")]
public sealed record SalesQuoteAccepted(Guid QuoteId, DateOnly AcceptedOn) : Event;

/// <summary>The customer declined a quote.</summary>
/// <param name="QuoteId">The quote.</param>
/// <param name="DeclinedOn">The day.</param>
/// <param name="Reason">Why, or null.</param>
[ContractName("sales.quote-declined")]
[Label("et", "Pakkumine tagasi lükatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesQuoteDeclined(Guid QuoteId, DateOnly DeclinedOn, string? Reason) : Event;

/// <summary>A quote's validity passed without an answer.</summary>
/// <param name="QuoteId">The quote.</param>
/// <param name="AsOf">The day of the check.</param>
[ContractName("sales.quote-expired")]
[Label("et", "Pakkumine aegunud")]
public sealed record SalesQuoteExpired(Guid QuoteId, DateOnly AsOf) : Event;

/// <summary>A new draft revision of a quote was opened.</summary>
/// <param name="QuoteId">The quote.</param>
/// <param name="Revision">The new revision, from 2.</param>
[ContractName("sales.quote-revised")]
[Label("et", "Pakkumisest uus versioon")]
public sealed record SalesQuoteRevised(Guid QuoteId, int Revision) : Event;

/// <summary>An accepted quote was invoiced by a posted sales invoice (emitted with <c>sales.post-invoice</c>).</summary>
/// <param name="QuoteId">The quote.</param>
/// <param name="InvoiceNo">The invoice, e.g. <c>SI-1</c>.</param>
[ContractName("sales.quote-invoiced")]
[Label("et", "Pakkumise põhjal arve koostatud")]
public sealed record SalesQuoteInvoiced(Guid QuoteId, string InvoiceNo) : Event;

/// <summary>The state of a quote (stream <see cref="CrmStreams.Quote"/>).</summary>
/// <param name="QuoteId">The quote.</param>
/// <param name="Status">Its status.</param>
/// <param name="No">Its number once issued, e.g. <c>SQ-1</c>; null before the first issue.</param>
/// <param name="Revision">The current revision, from 1.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="CustomerName">The customer's name on the quote.</param>
/// <param name="QuoteDate">The quote date.</param>
/// <param name="ValidUntil">The valid-until date.</param>
/// <param name="Currency">The currency code.</param>
/// <param name="Reference">The reference, or null.</param>
/// <param name="ContactId">The contact, or null.</param>
/// <param name="OpportunityId">The opportunity, or null.</param>
/// <param name="Lines">The calculated lines.</param>
/// <param name="Net">The sum of the line amounts.</param>
/// <param name="Tax">The sum of the line taxes.</param>
/// <param name="Total">Net plus tax.</param>
/// <param name="AnsweredOn">The day it was accepted or declined, or null.</param>
/// <param name="DeclineReason">The decline reason, or null.</param>
/// <param name="InvoiceNo">The invoice it became, or null.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesQuoteState(
    Guid QuoteId,
    QuoteStatus Status,
    string? No,
    int Revision,
    Guid CustomerId,
    [PersonalData("customer", nameof(CustomerId))] string CustomerName,
    DateOnly QuoteDate,
    DateOnly ValidUntil,
    string Currency,
    string? Reference,
    Guid? ContactId,
    Guid? OpportunityId,
    IReadOnlyList<QuotedLine> Lines,
    decimal Net,
    decimal Tax,
    decimal Total,
    DateOnly? AnsweredOn,
    string? DeclineReason,
    string? InvoiceNo);

/// <summary>The number series the CRM module draws from. A country pack defines them per company.</summary>
public static class CrmNumberSeries
{
    /// <summary>Sales quotes.</summary>
    public const string Quote = "SQ";

    /// <summary>The document kind of a quote in <c>numbering.series</c> (docs/specs/reservation-due-date-numbering-rules.md Model §3).</summary>
    public const string QuoteKind = "sales.quote";
}

/// <summary>Pure helpers for quotes shared by the handlers, the read surface and callers.</summary>
public static class SalesQuotes
{
    /// <summary>
    /// The number a quote revision is shown with: the number itself for revision 1 (<c>SQ-1</c>), the
    /// number and the revision after a slash from revision 2 (<c>SQ-1/2</c>; design doc, "Series plus revision").
    /// </summary>
    /// <param name="no">The quote's number.</param>
    /// <param name="revision">The revision, from 1.</param>
    public static string DisplayNo(string no, int revision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(no);
        return revision <= 1 ? no : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{no}/{revision}");
    }

    /// <summary>
    /// The invoice an accepted quote proposes (spec R37): <c>sales.post-invoice</c> to the quote's
    /// customer on <paramref name="postingDate"/> with the quote's id and no lines, so the CRM module's
    /// defaulter fills the quote's lines, currency and reference. Simulate it, then execute it.
    /// </summary>
    /// <param name="quote">The quote.</param>
    /// <param name="commandId">The invoice command's idempotency key.</param>
    /// <param name="postingDate">The posting date.</param>
    public static PostSalesInvoice InvoiceProposal(SalesQuoteState quote, Guid commandId, DateOnly postingDate)
    {
        ArgumentNullException.ThrowIfNull(quote);
        return new PostSalesInvoice(commandId, quote.CustomerId, postingDate, [], QuoteId: quote.QuoteId);
    }
}
