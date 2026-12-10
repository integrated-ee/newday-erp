using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Projects;

/// <summary>Validation rules, shared reads and shared errors of the projects module. Pure; reads through the context.</summary>
internal static class ProjectRules
{
    /// <summary>Most decimals of a unit cost or unit price.</summary>
    public const int UnitDecimals = 6;

    /// <summary>The contract name of a command type, for suggestions.</summary>
    public static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    public static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);

    /// <summary>True for a project, task or plan line code: 1–20 of A–Z, 0–9, '.', '-', '_', starting with a letter or digit.</summary>
    public static bool IsCode(string? value) => FinanceCodes.IsValid(value);

    /// <summary>True when <paramref name="value"/> has at most <paramref name="decimals"/> decimals.</summary>
    public static bool HasDecimals(decimal value, int decimals) => decimal.Round(value, decimals) == value;

    /// <summary>A unit cost or unit price: 0 or more, at most 6 decimals.</summary>
    public static bool IsUnitAmount(decimal value) => value >= 0m && HasDecimals(value, UnitDecimals);

    /// <summary>Rounds to the currency's precision, half away from zero.</summary>
    public static decimal Round(decimal amount, Currency currency) => decimal.Round(amount, currency.Decimals, MidpointRounding.AwayFromZero);

    public static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The company's accounting (base) currency, or null when the company does not exist (a value read).</summary>
    public static Currency? AccountingCurrency(IReadContext reads) =>
        reads.Use<CompanyState, (string Code, int Decimals)?>(FinanceStreams.Company(reads.Context.Company), s => s is null ? null : (s.BaseCurrency, s.BaseCurrencyDecimals)) is { } c
            ? new Currency(c.Code, c.Decimals)
            : null;

    public static TypedError CompanyNotFound() => new(
        FinanceErrors.CompanyNotFound,
        "The company of this context has not been created.",
        rule: "company-exists",
        suggestion: new SuggestedCommand(Name<CreateCompany>(), "Create the company first."));

    public static ResourceState? Resource(Guid resourceId, IReadContext reads) =>
        resourceId == Guid.Empty ? null : reads.Get<ResourceState>(ProjectStreams.Resource(reads.Context.Company, resourceId));

    public static bool ResourceExists(Guid resourceId, IReadContext reads) =>
        resourceId != Guid.Empty && reads.Use<ResourceState, bool>(ProjectStreams.Resource(reads.Context.Company, resourceId), s => s is not null);

    public static ProjectState? Project(string? code, IReadContext reads) =>
        IsCode(code) ? reads.Get<ProjectState>(ProjectStreams.Project(reads.Context.Company, code!)) : null;

    public static ProjectLedgerState? Ledger(string code, IReadContext reads) =>
        reads.Get<ProjectLedgerState>(ProjectStreams.Ledger(reads.Context.Company, code));

    public static ProjectUnbilledEntries? Unbilled(string code, IReadContext reads) =>
        reads.Get<ProjectUnbilledEntries>(ProjectStreams.Unbilled(reads.Context.Company, code));

    public static bool TaskInUse(string projectCode, string taskCode, IReadContext reads) =>
        reads.Use<ProjectTaskUse, bool>(ProjectStreams.TaskUse(reads.Context.Company, projectCode, taskCode), s => s is not null);

    public static ProjectInvoiceLink? InvoiceLink(string invoiceNo, IReadContext reads) =>
        reads.Get<ProjectInvoiceLink>(ProjectStreams.InvoiceLink(reads.Context.Company, invoiceNo));

    public static ProjectEntryState? Entry(Guid entryId, IReadContext reads) =>
        entryId == Guid.Empty ? null : reads.Get<ProjectEntryState>(ProjectStreams.Entry(reads.Context.Company, entryId));

    public static bool CalendarExists(string? code, IReadContext reads) =>
        IsCode(code) && reads.Use<CalendarState, bool>(FinanceStreams.Calendar(reads.Context.Company, code!), s => s is not null);

    public static TypedError CalendarNotFound(string? code, string field) => new(
        FinanceErrors.CalendarNotFound,
        $"Calendar '{code}' does not exist.",
        field,
        "calendar-exists",
        new SuggestedCommand(Name<CreateCalendar>(), "Create the calendar first."));

    public static TypedError ResourceNotFound(Guid resourceId, string field) => new(
        ProjectErrors.ResourceNotFound,
        $"Resource {resourceId:D} does not exist.",
        field,
        "resource-exists",
        new SuggestedCommand(Name<CreateResource>(), "Create the resource first."));

    public static TypedError ProjectNotFound(string? code, string field) => new(
        ProjectErrors.ProjectNotFound,
        $"Project '{code}' does not exist.",
        field,
        "project-exists",
        new SuggestedCommand(Name<CreateProject>(), "Create the project first."));

    public static TypedError CustomerNotFound(Guid customerId, string field) => new(
        SalesErrors.CustomerNotFound,
        $"Customer {customerId:D} does not exist.",
        field,
        "customer-exists",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateCustomer))!, "Create the customer first."));

    public static TypedError EntryNotFound(Guid entryId, string field) => new(
        ProjectErrors.EntryNotFound,
        $"Entry {entryId:D} does not exist.",
        field,
        "entry-exists");

    public static TypedError MethodMismatch(ProjectState project, string expected) => new(
        ProjectErrors.BillingMethodMismatch,
        $"Project {project.ProjectCode} is billed by {project.BillingMethod}; this command is for {expected} projects.",
        "projectCode",
        "billing-method-matches");

    /// <summary>The unit cost and unit price of a resource on a day: the dated row with the latest valid-from on or before it, else the creation row.</summary>
    public static ResourcePrice PriceOn(ResourceState resource, DateOnly date) =>
        resource.Prices.Where(p => p.ValidFrom is { } from && from <= date).OrderBy(p => p.ValidFrom).LastOrDefault()
        ?? resource.Prices.First(p => p.ValidFrom is null);

    /// <summary>A refusal with every error, or null when there are none.</summary>
    public static Decision? RefuseIfAny(List<TypedError> errors) => errors.Count > 0 ? Decision.Refuse(errors) : null;
}
