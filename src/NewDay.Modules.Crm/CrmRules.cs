using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Crm;

/// <summary>Checks and errors shared by the CRM handlers.</summary>
internal static partial class CrmRules
{
    /// <summary>The contract name of a command type, for suggestions.</summary>
    public static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    /// <summary>True when the context's company has been created (a value read: only its existence matters).</summary>
    public static bool CompanyExists(IReadContext reads) =>
        reads.Use<CompanyState, bool>(FinanceStreams.Company(reads.Context.Company), s => s is not null);

    /// <summary>The refusal for a command whose company does not exist (finance's code).</summary>
    public static TypedError CompanyNotFound() => new(
        FinanceErrors.CompanyNotFound,
        "The company of this context has not been created.",
        rule: "company-exists",
        suggestion: new SuggestedCommand(Name<CreateCompany>(), "Create the company first."));

    /// <summary>
    /// The principal a new opportunity or interaction belongs to when the caller names none: the person an agent
    /// acts for, else the actor (spec R14, open question 8). Recorded as data; never decides anything.
    /// </summary>
    public static string DefaultOwner(IReadContext reads) => reads.Context.OnBehalfOf?.Id ?? reads.Context.Actor.Id;

    /// <summary>Optional text as stored: blank becomes null.</summary>
    public static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>
    /// The currency of a quote or opportunity: the company's base currency for null or its code, else a currency of
    /// the company's master data. No exchange rate is needed (spec R30, open question 6), so this is not
    /// <see cref="ExchangeRates.Lookup"/>, which refuses a currency without a rate on the date.
    /// </summary>
    public static (Currency Currency, TypedError? Error) Currency(CompanyId company, string? code, string field, IReadContext reads)
    {
        var accounting = reads.Use<CompanyState, (string Code, int Decimals)?>(
            FinanceStreams.Company(company), s => s is null ? null : (s.BaseCurrency, s.BaseCurrencyDecimals));
        if (accounting is not { } baseCurrency)
        {
            return (default, CompanyNotFound());
        }

        if (string.IsNullOrWhiteSpace(code) || string.Equals(code, baseCurrency.Code, StringComparison.Ordinal))
        {
            return (new Currency(baseCurrency.Code, baseCurrency.Decimals), null);
        }

        var decimals = CurrencyCode().IsMatch(code)
            ? reads.Use<CurrencyState, int?>(FinanceStreams.Currency(company, code), s => s?.Decimals)
            : null;
        return decimals is { } d
            ? (new Currency(code, d), null)
            : (default, new TypedError(
                FinanceErrors.CurrencyNotFound,
                $"Currency '{code}' does not exist.",
                field,
                "currency-exists",
                new SuggestedCommand(Name<CreateCurrency>(), $"Create currency {code} first."),
                ErrorArgs.Of(("currency", code))));
    }

    /// <summary>The customer of the context's company, or null.</summary>
    public static CustomerState? Customer(Guid customerId, IReadContext reads) =>
        customerId == Guid.Empty ? null : reads.Get<CustomerState>(SalesStreams.Customer(reads.Context.Company, customerId));

    /// <summary>The refusal for a reference to a customer that does not exist (the sales module's code).</summary>
    public static TypedError CustomerNotFound(Guid customerId, string field) => new(
        SalesErrors.CustomerNotFound,
        $"Customer {customerId:D} does not exist.",
        field,
        "customer-exists",
        new SuggestedCommand(Name<CreateCustomer>(), "Create the customer first."));

    /// <summary>The contact of the context's company, or null.</summary>
    public static ContactState? Contact(Guid contactId, IReadContext reads) =>
        contactId == Guid.Empty ? null : reads.Get<ContactState>(CrmStreams.Contact(reads.Context.Company, contactId));

    /// <summary>The refusal for a reference to a contact that does not exist.</summary>
    public static TypedError ContactNotFound(Guid contactId, string field) => new(
        CrmErrors.ContactNotFound,
        $"Contact {contactId:D} does not exist.",
        field,
        "contact-exists",
        new SuggestedCommand(Name<CreateContact>(), "Create the contact first."));

    /// <summary>The opportunity of the context's company, or null.</summary>
    public static OpportunityState? Opportunity(Guid opportunityId, IReadContext reads) =>
        opportunityId == Guid.Empty ? null : reads.Get<OpportunityState>(CrmStreams.Opportunity(reads.Context.Company, opportunityId));

    /// <summary>The refusal for a reference to an opportunity that does not exist.</summary>
    public static TypedError OpportunityNotFound(Guid opportunityId, string field) => new(
        CrmErrors.OpportunityNotFound,
        $"Opportunity {opportunityId:D} does not exist.",
        field,
        "opportunity-exists",
        new SuggestedCommand(Name<CreateOpportunity>(), "Create the opportunity first."));

    /// <summary>The company's current pipeline: its own once defined, else <see cref="CrmDefaults.Pipeline"/>.</summary>
    public static PipelineState Pipeline(IReadContext reads) =>
        reads.Get<PipelineState>(CrmStreams.Pipeline(reads.Context.Company)) ?? CrmDefaults.Pipeline;

    /// <summary>The refusal for a stage that is not a stage of the current pipeline.</summary>
    public static TypedError StageNotFound(string? stage, PipelineState pipeline) => new(
        CrmErrors.OpportunityStageNotFound,
        $"Stage '{stage}' is not a stage of the pipeline ({string.Join(", ", pipeline.Stages.Select(s => s.Code))}).",
        "stage",
        "stage-in-pipeline",
        new SuggestedCommand(Name<DefinePipeline>(), "Pick a stage of the pipeline, or add the stage to it."));

    /// <summary>True when two lists hold equal items in the same order (records holding lists compare by reference, so states compare with this).</summary>
    public static bool Same<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b) =>
        a is null || b is null ? a is null && b is null : a.SequenceEqual(b);

    [GeneratedRegex("^[A-Z]{3}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyCode();
}
