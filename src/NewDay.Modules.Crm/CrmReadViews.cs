using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Crm;

/// <summary>A party a contact is linked to, as the contact's record shows it.</summary>
/// <param name="Kind"><c>customer</c> or <c>vendor</c>.</param>
/// <param name="Party">The party: its id, and the customer's name (a vendor shows its id).</param>
[Label("en", "Linked party")]
[Label("et", "Seotud osapool")]
public sealed record ContactPartyView(
    [Label("en", "Kind"), Label("et", "Liik"), Option("customer", "en", "Customer"), Option("customer", "et", "Klient"), Option("vendor", "en", "Vendor"), Option("vendor", "et", "Hankija")] string Kind,
    [Label("en", "Party"), Label("et", "Osapool")] RecordRef Party);

/// <summary>A contact as its record shows it (<c>GET /records/contact/{contactId}</c>).</summary>
/// <param name="Id">The contact id.</param>
/// <param name="Name">The name.</param>
/// <param name="Kind"><c>company</c> or <c>person</c>.</param>
/// <param name="Company">A person's company contact, or null.</param>
/// <param name="JobTitle">The job title, or null.</param>
/// <param name="Email">The email, or null.</param>
/// <param name="Phone">The phone, or null.</param>
/// <param name="RegistrationNumber">A company's registration number, or null.</param>
/// <param name="Address">The address, or null.</param>
/// <param name="Parties">The customers and vendors the contact is linked to.</param>
[Label("en", "Contact")]
[Label("et", "Kontakt")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ContactView(
    [Hidden] string Id,
    [Label("en", "Name"), Label("et", "Nimi"), Importance(FieldImportance.Primary)] string Name,
    [Label("en", "Kind"), Label("et", "Liik"), Importance(FieldImportance.Primary), Option("company", "en", "Company"), Option("company", "et", "Ettevõte"), Option("person", "en", "Person"), Option("person", "et", "Isik")] string Kind,
    [Label("en", "Company"), Label("et", "Ettevõte"), Reference(CrmReadNames.Contact)] RecordRef? Company,
    [Label("en", "Job title"), Label("et", "Ametikoht")] string? JobTitle,
    [Label("en", "Email"), Label("et", "E-post"), Importance(FieldImportance.Primary)] string? Email,
    [Label("en", "Phone"), Label("et", "Telefon")] string? Phone,
    [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNumber,
    [Label("en", "Address"), Label("et", "Aadress")] string? Address,
    [Label("en", "Linked parties"), Label("et", "Seotud osapooled")] IReadOnlyList<ContactPartyView> Parties);

/// <summary>A row of <see cref="CrmReadNames.ContactList"/>.</summary>
/// <param name="Id">The contact id.</param>
/// <param name="Name">The name.</param>
/// <param name="Kind"><c>company</c> or <c>person</c> (filter).</param>
/// <param name="CompanyContactId">A person's company contact id (filter), or null.</param>
/// <param name="CompanyName">A person's company name, or null.</param>
/// <param name="JobTitle">The job title, or null.</param>
/// <param name="Email">The email, or null.</param>
/// <param name="Phone">The phone, or null.</param>
[Label("en", "Contacts")]
[Label("et", "Kontaktid")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ContactListRow(
    [Hidden] string Id,
    [Label("en", "Name"), Label("et", "Nimi"), Searchable, Sortable(SortOrder.Ascending)] string Name,
    [Label("en", "Kind"), Label("et", "Liik"), Filter, Option("company", "en", "Company"), Option("company", "et", "Ettevõte"), Option("person", "en", "Person"), Option("person", "et", "Isik")] string Kind,
    [Hidden, Filter] string? CompanyContactId,
    [Label("en", "Company"), Label("et", "Ettevõte"), Searchable] string? CompanyName,
    [Label("en", "Job title"), Label("et", "Ametikoht")] string? JobTitle,
    [Label("en", "Email"), Label("et", "E-post"), Searchable] string? Email,
    [Label("en", "Phone"), Label("et", "Telefon")] string? Phone);

/// <summary>An opportunity as its record shows it (<c>GET /records/opportunity/{opportunityId}</c>).</summary>
/// <param name="Id">The opportunity id.</param>
/// <param name="Name">The name.</param>
/// <param name="Contact">The contact.</param>
/// <param name="Status"><c>open</c>, <c>won</c> or <c>lost</c>.</param>
/// <param name="Stage">The stage code.</param>
/// <param name="StageName">The stage's name in the current pipeline (the code when the stage was removed).</param>
/// <param name="Probability">The stage's probability in percent, or null when the stage was removed.</param>
/// <param name="Amount">The expected value, without tax.</param>
/// <param name="Currency">The currency.</param>
/// <param name="ExpectedCloseDate">The expected close date.</param>
/// <param name="OwnerId">The owner's principal id.</param>
/// <param name="ClosedOn">The day it was won or lost, or null.</param>
/// <param name="CloseReason">The win or loss reason, or null.</param>
[Label("en", "Opportunity")]
[Label("et", "Müügivõimalus")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record OpportunityView(
    [Hidden] string Id,
    [Label("en", "Name"), Label("et", "Nimetus")] string Name,
    [Label("en", "Contact"), Label("et", "Kontakt"), Reference(CrmReadNames.Contact), Importance(FieldImportance.Primary)] RecordRef Contact,
    [Label("en", "Status"), Label("et", "Olek"), Option("open", "en", "Open"), Option("open", "et", "Avatud"), Option("won", "en", "Won"), Option("won", "et", "Võidetud"), Option("lost", "en", "Lost"), Option("lost", "et", "Kaotatud")] string Status,
    [Label("en", "Stage"), Label("et", "Etapp"), Importance(FieldImportance.Primary)] string Stage,
    [Label("en", "Stage name"), Label("et", "Etapi nimetus")] string StageName,
    [Label("en", "Probability (%)"), Label("et", "Tõenäosus (%)")] int? Probability,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency"), Importance(FieldImportance.Primary)] decimal Amount,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Expected close date"), Label("et", "Eeldatav sulgemise kuupäev"), Importance(FieldImportance.Primary)] DateOnly ExpectedCloseDate,
    [Label("en", "Owner"), Label("et", "Vastutaja")] string OwnerId,
    [Label("en", "Closed on"), Label("et", "Suletud")] DateOnly? ClosedOn,
    [Label("en", "Reason"), Label("et", "Põhjus")] string? CloseReason);

/// <summary>A row of <see cref="CrmReadNames.OpportunityList"/>.</summary>
/// <param name="Id">The opportunity id.</param>
/// <param name="Name">The name.</param>
/// <param name="ContactId">The contact id (filter).</param>
/// <param name="ContactName">The contact's name.</param>
/// <param name="Stage">The stage code (filter).</param>
/// <param name="StageName">The stage's name.</param>
/// <param name="Amount">The expected value.</param>
/// <param name="Currency">The currency.</param>
/// <param name="ExpectedCloseDate">The expected close date.</param>
/// <param name="OwnerId">The owner (filter).</param>
/// <param name="Status"><c>open</c>, <c>won</c> or <c>lost</c> (filter).</param>
[Label("en", "Opportunities")]
[Label("et", "Müügivõimalused")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record OpportunityListRow(
    [Hidden] string Id,
    [Label("en", "Name"), Label("et", "Nimetus"), Searchable, Sortable] string Name,
    [Label("en", "Contact"), Label("et", "Kontakt"), Hidden, Filter(Lookup = CrmReadNames.Contact)] string ContactId,
    [Label("en", "Contact"), Label("et", "Kontakt"), Searchable] string ContactName,
    [Label("en", "Stage"), Label("et", "Etapp"), Filter, FixedCodes("QUALIFY", "ANALYSIS", "PROPOSAL", "NEGOTIATION")] string Stage,
    [Label("en", "Stage name"), Label("et", "Etapi nimetus")] string StageName,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Expected close date"), Label("et", "Eeldatav sulgemise kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly ExpectedCloseDate,
    [Label("en", "Owner"), Label("et", "Vastutaja"), Filter] string OwnerId,
    [Label("en", "Status"), Label("et", "Olek"), Filter, Option("open", "en", "Open"), Option("open", "et", "Avatud"), Option("won", "en", "Won"), Option("won", "et", "Võidetud"), Option("lost", "en", "Lost"), Option("lost", "et", "Kaotatud")] string Status);

/// <summary>An interaction as its record shows it (<c>GET /records/interaction/{interactionId}</c>).</summary>
/// <param name="Id">The interaction id.</param>
/// <param name="Subject">The subject.</param>
/// <param name="Kind"><c>call</c>, <c>meeting</c>, <c>email</c> or <c>task</c>.</param>
/// <param name="Status">A task's <c>open</c> or <c>done</c>; <c>done</c> for the other kinds.</param>
/// <param name="OccurredAt">When it happened (UTC, ISO 8601), or null.</param>
/// <param name="DueDate">A task's due date, or null.</param>
/// <param name="Contact">The contact, or null.</param>
/// <param name="Opportunity">The opportunity, or null.</param>
/// <param name="OwnerId">Who did it or must do it.</param>
/// <param name="Notes">The notes, or null.</param>
/// <param name="CompletedAt">When a task was completed (UTC, ISO 8601), or null.</param>
/// <param name="Outcome">A completed task's outcome, or null.</param>
[Label("en", "Interaction")]
[Label("et", "Suhtlus")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record InteractionView(
    [Hidden] string Id,
    [Label("en", "Subject"), Label("et", "Teema")] string Subject,
    [Label("en", "Kind"), Label("et", "Liik"), Importance(FieldImportance.Primary), Option("call", "en", "Call"), Option("call", "et", "Kõne"), Option("meeting", "en", "Meeting"), Option("meeting", "et", "Kohtumine"), Option("email", "en", "Email"), Option("email", "et", "E-kiri"), Option("task", "en", "Task"), Option("task", "et", "Ülesanne")] string Kind,
    [Label("en", "Status"), Label("et", "Olek"), Option("open", "en", "Open"), Option("open", "et", "Avatud"), Option("done", "en", "Done"), Option("done", "et", "Tehtud")] string Status,
    [Label("en", "When"), Label("et", "Millal"), Importance(FieldImportance.Primary)] string? OccurredAt,
    [Label("en", "Due date"), Label("et", "Tähtaeg")] DateOnly? DueDate,
    [Label("en", "Contact"), Label("et", "Kontakt"), Reference(CrmReadNames.Contact)] RecordRef? Contact,
    [Label("en", "Opportunity"), Label("et", "Müügivõimalus"), Reference(CrmReadNames.Opportunity)] RecordRef? Opportunity,
    [Label("en", "Owner"), Label("et", "Vastutaja")] string OwnerId,
    [Label("en", "Notes"), Label("et", "Märkmed")] string? Notes,
    [Label("en", "Completed at"), Label("et", "Tehtud")] string? CompletedAt,
    [Label("en", "Outcome"), Label("et", "Tulemus")] string? Outcome);

/// <summary>A row of <see cref="CrmReadNames.InteractionList"/>.</summary>
/// <param name="Id">The interaction id.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Subject">The subject.</param>
/// <param name="When">When it happened (UTC, ISO 8601), or a task's due date, or null.</param>
/// <param name="ContactId">The contact id (filter), or null.</param>
/// <param name="ContactName">The contact's name, or null.</param>
/// <param name="OpportunityId">The opportunity id (filter), or null.</param>
/// <param name="OwnerId">The owner.</param>
/// <param name="Status">A task's <c>open</c> or <c>done</c>; <c>done</c> for the other kinds.</param>
[Label("en", "Interactions")]
[Label("et", "Suhtlused")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record InteractionListRow(
    [Hidden] string Id,
    [Label("en", "Kind"), Label("et", "Liik"), Option("call", "en", "Call"), Option("call", "et", "Kõne"), Option("meeting", "en", "Meeting"), Option("meeting", "et", "Kohtumine"), Option("email", "en", "Email"), Option("email", "et", "E-kiri"), Option("task", "en", "Task"), Option("task", "et", "Ülesanne")] string Kind,
    [Label("en", "Subject"), Label("et", "Teema")] string Subject,
    [Label("en", "When"), Label("et", "Millal")] string? When,
    [Hidden, Filter] string? ContactId,
    [Label("en", "Contact"), Label("et", "Kontakt")] string? ContactName,
    [Hidden, Filter] string? OpportunityId,
    [Label("en", "Owner"), Label("et", "Vastutaja")] string OwnerId,
    [Label("en", "Status"), Label("et", "Olek"), Option("open", "en", "Open"), Option("open", "et", "Avatud"), Option("done", "en", "Done"), Option("done", "et", "Tehtud")] string Status);

/// <summary>One line of a quote as its record shows it; its first fields are those of a sales line, so "Create invoice" can copy them.</summary>
/// <param name="LineNo">The line's position, from 1.</param>
/// <param name="Description">What is offered.</param>
/// <param name="Quantity">How many.</param>
/// <param name="UnitPrice">Price of one unit, without tax, in the quote's currency.</param>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="TaxCategory">The tax category named on the quote line; null when the line was defaulted from its product group (hidden: "Create invoice" copies it by name, so only a named category reaches the invoice, spec vat-from-item T40).</param>
/// <param name="Dimensions">The dimension values, or null.</param>
/// <param name="EffectiveTaxCategory">The tax category the line got: the named one, or the default the quote resolved (T40).</param>
/// <param name="TaxRate">The tax rate in percent on the quote date.</param>
/// <param name="Amount">Quantity × unit price, in the quote's currency.</param>
/// <param name="TaxAmount">The line's tax, in the quote's currency.</param>
[Label("en", "Line")]
[Label("et", "Rida")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record QuoteLineView(
    [Label("en", "Line"), Label("et", "Rida"), Hidden] int LineNo,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Money("currency")] decimal UnitPrice,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string ProductGroup,
    [Label("en", "Tax category named on the line"), Label("et", "Real nimetatud maksukategooria"), Hidden] string? TaxCategory,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid"), Hidden] IReadOnlyList<DimensionValueRef>? Dimensions,
    [Label("en", "Tax category"), Label("et", "Maksukategooria")] string EffectiveTaxCategory,
    [Label("en", "Tax rate (%)"), Label("et", "Maksumäär (%)")] decimal TaxRate,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Tax"), Label("et", "Maks"), Money("currency")] decimal TaxAmount);

/// <summary>A quote as its record shows it (<c>GET /records/sales-quote/{quoteId}</c>).</summary>
/// <param name="Id">The quote id.</param>
/// <param name="Number">The number with its revision (<c>SQ-1</c>, <c>SQ-1/2</c>); null for a first draft.</param>
/// <param name="Title">The number, or the customer's name for a first draft.</param>
/// <param name="Status"><c>draft</c>, <c>sent</c>, <c>accepted</c>, <c>declined</c> or <c>expired</c>.</param>
/// <param name="Customer">The customer.</param>
/// <param name="QuoteDate">The quote date.</param>
/// <param name="ValidUntil">The valid-until date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="Reference">The customer's reference, or null.</param>
/// <param name="Contact">The contact, or null.</param>
/// <param name="Opportunity">The opportunity, or null.</param>
/// <param name="Lines">The lines.</param>
/// <param name="Net">The sum of the line amounts.</param>
/// <param name="Tax">The tax.</param>
/// <param name="Total">Net plus tax.</param>
/// <param name="AnsweredOn">The day it was accepted or declined, or null.</param>
/// <param name="DeclineReason">Why it was declined, or null.</param>
/// <param name="InvoiceNo">The invoice it became, or null.</param>
/// <param name="NotInvoiceable">
/// Why no invoice is made from the quote: <c>invoiced</c> (it has its invoice) or <c>nothing-to-invoice</c> (every line
/// amounts to zero, so the invoice would be refused; spec R28e); null when one can be, once accepted. It hides
/// "Create invoice" (the record action's <c>unless</c>).
/// </param>
[Label("en", "Quote")]
[Label("et", "Pakkumine")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesQuoteView(
    [Hidden] string Id,
    [Label("en", "Number"), Label("et", "Number")] string? Number,
    [Hidden] string Title,
    [Label("en", "Status"), Label("et", "Olek"), Importance(FieldImportance.Primary), Option("draft", "en", "Draft"), Option("draft", "et", "Mustand"), Option("sent", "en", "Sent"), Option("sent", "et", "Saadetud"), Option("accepted", "en", "Accepted"), Option("accepted", "et", "Kinnitatud"), Option("declined", "en", "Declined"), Option("declined", "et", "Tagasi lükatud"), Option("expired", "en", "Expired"), Option("expired", "et", "Aegunud")] string Status,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer), Importance(FieldImportance.Primary)] RecordRef Customer,
    [Label("en", "Quote date"), Label("et", "Pakkumise kuupäev"), Importance(FieldImportance.Primary)] DateOnly QuoteDate,
    [Label("en", "Valid until"), Label("et", "Kehtib kuni"), Importance(FieldImportance.Primary)] DateOnly ValidUntil,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference,
    [Label("en", "Contact"), Label("et", "Kontakt"), Reference(CrmReadNames.Contact)] RecordRef? Contact,
    [Label("en", "Opportunity"), Label("et", "Müügivõimalus"), Reference(CrmReadNames.Opportunity)] RecordRef? Opportunity,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<QuoteLineView> Lines,
    [Label("en", "Net"), Label("et", "Netosumma"), Money("currency")] decimal Net,
    [Label("en", "VAT"), Label("et", "Käibemaks"), Money("currency")] decimal Tax,
    [Label("en", "Total"), Label("et", "Kokku"), Money("currency"), Importance(FieldImportance.Primary)] decimal Total,
    [Label("en", "Answered on"), Label("et", "Vastuse kuupäev")] DateOnly? AnsweredOn,
    [Label("en", "Decline reason"), Label("et", "Tagasilükkamise põhjus")] string? DeclineReason,
    [Label("en", "Invoice"), Label("et", "Arve"), Reference(SalesReadNames.Invoice), Importance(FieldImportance.Primary)] RecordRef? InvoiceNo,
    [Hidden] string? NotInvoiceable);

/// <summary>A row of <see cref="CrmReadNames.QuoteList"/>.</summary>
/// <param name="Id">The quote id.</param>
/// <param name="Number">The number with its revision; null for a first draft.</param>
/// <param name="CustomerId">The customer id (filter).</param>
/// <param name="CustomerName">The customer's name on the quote.</param>
/// <param name="OpportunityId">The opportunity id (filter), or null.</param>
/// <param name="QuoteDate">The quote date.</param>
/// <param name="ValidUntil">The valid-until date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="Total">The total.</param>
/// <param name="Status">The status (filter).</param>
/// <param name="InvoiceNo">The invoice it became, or null.</param>
[Label("en", "Quotes")]
[Label("et", "Pakkumised")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesQuoteListRow(
    [Hidden] string Id,
    [Label("en", "Number"), Label("et", "Number"), Searchable, Sortable] string? Number,
    [Label("en", "Customer"), Label("et", "Klient"), Hidden, Filter(Lookup = SalesReadNames.Customer)] string CustomerId,
    [Label("en", "Customer"), Label("et", "Klient"), Searchable, Sortable] string CustomerName,
    [Hidden, Filter] string? OpportunityId,
    [Label("en", "Quote date"), Label("et", "Pakkumise kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly QuoteDate,
    [Label("en", "Valid until"), Label("et", "Kehtib kuni"), Sortable, RangeFilter] DateOnly ValidUntil,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Total"), Label("et", "Kokku"), Money("currency")] decimal Total,
    [Label("en", "Status"), Label("et", "Olek"), Filter, Option("draft", "en", "Draft"), Option("draft", "et", "Mustand"), Option("sent", "en", "Sent"), Option("sent", "et", "Saadetud"), Option("accepted", "en", "Accepted"), Option("accepted", "et", "Kinnitatud"), Option("declined", "en", "Declined"), Option("declined", "et", "Tagasi lükatud"), Option("expired", "en", "Expired"), Option("expired", "et", "Aegunud")] string Status,
    [Label("en", "Invoice"), Label("et", "Arve")] string? InvoiceNo);
