using NewDay.Kernel;

namespace NewDay.Modules.Crm;

/// <summary>
/// The records and event streams of the CRM module. Every key starts with the company id, because the
/// kernel's streams are per tenant and CRM data is per company.
/// </summary>
public static class CrmStreams
{
    /// <summary>Record category of contacts (versioned master data).</summary>
    public const string ContactCategory = "crm.contact";

    /// <summary>Record category of the pipeline (a versioned setting, one per company).</summary>
    public const string PipelineCategory = "crm.pipeline";

    /// <summary>Category of opportunity streams.</summary>
    public const string OpportunityCategory = "crm.opportunity";

    /// <summary>Category of interaction streams.</summary>
    public const string InteractionCategory = "crm.interaction";

    /// <summary>Category of quote streams (a sales document, hence <c>sales.</c>).</summary>
    public const string QuoteCategory = "sales.quote";

    /// <summary>A contact's record.</summary>
    /// <param name="company">The company.</param>
    /// <param name="contactId">The contact.</param>
    public static StreamId Contact(CompanyId company, Guid contactId) => StreamId.For(ContactCategory, Key(company, contactId));

    /// <summary>The company's pipeline record (key: the company id).</summary>
    /// <param name="company">The company.</param>
    public static StreamId Pipeline(CompanyId company) => StreamId.For(PipelineCategory, company.Value.ToString("D"));

    /// <summary>An opportunity's stream.</summary>
    /// <param name="company">The company.</param>
    /// <param name="opportunityId">The opportunity.</param>
    public static StreamId Opportunity(CompanyId company, Guid opportunityId) => StreamId.For(OpportunityCategory, Key(company, opportunityId));

    /// <summary>An interaction's stream.</summary>
    /// <param name="company">The company.</param>
    /// <param name="interactionId">The interaction.</param>
    public static StreamId Interaction(CompanyId company, Guid interactionId) => StreamId.For(InteractionCategory, Key(company, interactionId));

    /// <summary>A quote's stream, keyed by its id (a draft has no number).</summary>
    /// <param name="company">The company.</param>
    /// <param name="quoteId">The quote.</param>
    public static StreamId Quote(CompanyId company, Guid quoteId) => StreamId.For(QuoteCategory, Key(company, quoteId));

    private static string Key(CompanyId company, Guid id) => company.Value.ToString("D") + ":" + id.ToString("D");
}

/// <summary>Names of the CRM module's read surface: record entities, queries and lookups (spec R44).</summary>
public static class CrmReadNames
{
    /// <summary>The contact record (<c>/records/contact/{contactId}</c>) and lookup.</summary>
    public const string Contact = "contact";

    /// <summary>The opportunity record (<c>/records/opportunity/{opportunityId}</c>) and lookup.</summary>
    public const string Opportunity = "opportunity";

    /// <summary>The interaction record (<c>/records/interaction/{interactionId}</c>).</summary>
    public const string Interaction = "interaction";

    /// <summary>The quote record (<c>/records/sales-quote/{quoteId}</c>) and lookup.</summary>
    public const string Quote = "sales-quote";

    /// <summary>The lookup of the current pipeline's stages.</summary>
    public const string Stage = "crm-stage";

    /// <summary>The company's contacts by name; filters <c>kind</c>, <c>companyContactId</c>.</summary>
    public const string ContactList = "contact.list";

    /// <summary>The company's opportunities; filters <c>contactId</c>, <c>stage</c>, <c>status</c>, <c>ownerId</c>.</summary>
    public const string OpportunityList = "crm.opportunity-list";

    /// <summary>The company's interactions, newest first; filters <c>contactId</c>, <c>opportunityId</c>.</summary>
    public const string InteractionList = "crm.interaction-list";

    /// <summary>The company's quotes; filters <c>customerId</c>, <c>opportunityId</c>, <c>status</c>.</summary>
    public const string QuoteList = "sales.quote-list";
}
