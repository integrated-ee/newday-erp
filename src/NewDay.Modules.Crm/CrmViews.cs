namespace NewDay.Modules.Crm;

/// <summary>
/// The CRM module's views (spec R46): designed forms and lists as data (web ADR 0004 item 8), served by
/// <c>GET /views</c>. They name only fields of the generated contracts, which the web app checks before use.
/// A new record's id is not in any section: the web app draws it once per intent (a hidden client id).
/// </summary>
internal static class CrmViews
{
    /// <summary>The contact form.</summary>
    internal const string CreateContact = """
        {
          "id": "contact.create",
          "version": 1,
          "kind": "form",
          "title": { "et": "Uus kontakt", "en": "New contact" },
          "command": "contact.create",
          "sections": [
            { "id": "contact", "columns": 2, "fields": [{ "field": "kind" }, { "field": "name" }, { "field": "companyContactId" }, { "field": "jobTitle" }] },
            { "id": "details", "columns": 2, "fields": [{ "field": "email" }, { "field": "phone" }, { "field": "registrationNumber" }, { "field": "address" }] }
          ]
        }
        """;

    /// <summary>The opportunity form.</summary>
    internal const string CreateOpportunity = """
        {
          "id": "crm.opportunity",
          "version": 1,
          "kind": "form",
          "title": { "et": "Uus müügivõimalus", "en": "New opportunity" },
          "command": "crm.create-opportunity",
          "sections": [
            {
              "id": "deal",
              "columns": 2,
              "fields": [
                { "field": "name" },
                { "field": "contactId" },
                { "field": "amount" },
                { "field": "currency" },
                { "field": "expectedCloseDate" },
                { "field": "stage" },
                { "field": "ownerId" }
              ]
            }
          ]
        }
        """;

    /// <summary>The interaction form: a call, meeting, email note or task.</summary>
    internal const string LogInteraction = """
        {
          "id": "crm.interaction",
          "version": 1,
          "kind": "form",
          "title": { "et": "Lisa suhtlus", "en": "Log interaction" },
          "command": "crm.log-interaction",
          "sections": [
            {
              "id": "interaction",
              "columns": 2,
              "fields": [
                { "field": "kind" },
                { "field": "subject" },
                { "field": "occurredAt" },
                { "field": "dueDate" },
                { "field": "contactId" },
                { "field": "opportunityId" },
                { "field": "ownerId" }
              ]
            },
            { "id": "notes", "columns": 1, "fields": [{ "field": "notes" }] }
          ]
        }
        """;

    /// <summary>
    /// The quote form (spec R46, R49): header, lines, and a live simulation that shows only the totals of the
    /// simulated <c>sales.quote-created</c>, because a quote posts nothing (preview <c>totals</c>, open question 10).
    /// </summary>
    internal const string Quote = """
        {
          "id": "sales.quote",
          "version": 1,
          "kind": "form",
          "title": { "et": "Uus pakkumine", "en": "New quote" },
          "command": "sales.create-quote",
          "preview": "totals",
          "fieldHints": {
            "lines[].taxCategory": { "defaultFrom": { "event": "sales.quote-created", "field": "lines[].taxCategory" } }
          },
          "totals": [
            { "label": { "et": "Netosumma", "en": "Net" }, "event": "sales.quote-created", "field": "net" },
            { "label": { "et": "Käibemaks", "en": "VAT" }, "event": "sales.quote-created", "field": "tax" },
            { "label": { "et": "Kokku", "en": "Total" }, "event": "sales.quote-created", "field": "total" }
          ],
          "sections": [
            {
              "id": "header",
              "columns": 3,
              "fields": [
                { "field": "customerId" },
                { "field": "quoteDate" },
                { "field": "validUntil" },
                { "field": "currency" },
                { "field": "contactId" },
                { "field": "opportunityId" },
                { "field": "reference" }
              ]
            },
            { "id": "lines", "title": { "et": "Pakkumise read", "en": "Quote lines" }, "columns": 1, "fields": [{ "field": "lines" }] }
          ]
        }
        """;

    /// <summary>The contact list.</summary>
    internal const string ContactList = """
        {
          "id": "contact.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Kontaktid", "en": "Contacts" },
          "query": "contact.list",
          "section": { "id": "crm", "title": { "en": "CRM", "et": "Kliendisuhted" }, "order": 50 },
          "navOrder": 10,
          "columns": [
            { "field": "name" },
            { "field": "kind" },
            { "field": "companyName" },
            { "field": "jobTitle" },
            { "field": "email" },
            { "field": "phone" }
          ],
          "filters": [
            { "field": "kind" }
          ]
        }
        """;

    /// <summary>The opportunity list, in pipeline order with the stage column (the board widget comes later).</summary>
    internal const string OpportunityList = """
        {
          "id": "crm.opportunity-list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Müügivõimalused", "en": "Opportunities" },
          "query": "crm.opportunity-list",
          "section": { "id": "crm", "title": { "en": "CRM", "et": "Kliendisuhted" }, "order": 50 },
          "navOrder": 20,
          "columns": [
            { "field": "name" },
            { "field": "contactName" },
            { "field": "stage" },
            { "field": "stageName" },
            { "field": "amount" },
            { "field": "expectedCloseDate" },
            { "field": "status" }
          ],
          "filters": [
            { "field": "contactId" },
            { "field": "status" },
            { "field": "expectedCloseDate" }
          ]
        }
        """;

    /// <summary>The quote list.</summary>
    internal const string QuoteList = """
        {
          "id": "sales.quote-list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Pakkumised", "en": "Quotes" },
          "query": "sales.quote-list",
          "section": { "id": "sales", "title": { "en": "Sales", "et": "Müük" }, "order": 10 },
          "navOrder": 20,
          "columns": [
            { "field": "number" },
            { "field": "customerName" },
            { "field": "quoteDate" },
            { "field": "validUntil" },
            { "field": "total" },
            { "field": "status" },
            { "field": "invoiceNo" }
          ],
          "filters": [
            { "field": "customerId" },
            { "field": "status" },
            { "field": "quoteDate" },
            { "field": "validUntil" }
          ]
        }
        """;

    /// <summary>Every view, in navigation order.</summary>
    internal static IReadOnlyList<string> All { get; } = [CreateContact, CreateOpportunity, LogInteraction, Quote, ContactList, OpportunityList, QuoteList];
}
