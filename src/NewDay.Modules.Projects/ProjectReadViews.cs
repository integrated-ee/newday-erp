using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Projects;

/// <summary>A task as the project record shows it.</summary>
/// <param name="Code">The task code.</param>
/// <param name="Name">The name.</param>
/// <param name="Billable">Whether its entries are billable by default.</param>
[Label("en", "Task")]
[Label("et", "Ülesanne")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectTaskView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Billable"), Label("et", "Arveldatav")] bool Billable);

/// <summary>A budget line as the project record shows it.</summary>
/// <param name="TaskCode">The task.</param>
/// <param name="ResourceId">The resource planned (by name), or null; named as <see cref="ProjectBudgetLine"/> names it so <i>Edit</i> copies it.</param>
/// <param name="Description">What is planned.</param>
/// <param name="Quantity">Hours or units.</param>
/// <param name="UnitCost">Cost of one unit.</param>
/// <param name="UnitPrice">Value of one unit.</param>
[Label("en", "Budget line")]
[Label("et", "Eelarverida")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectBudgetView(
    [Label("en", "Task"), Label("et", "Ülesanne")] string TaskCode,
    [Label("en", "Resource"), Label("et", "Ressurss"), Reference(ProjectReadNames.Resource)] RecordRef? ResourceId,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6)] decimal UnitCost,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6)] decimal UnitPrice);

/// <summary>A billing plan line with its completion and invoice, as the project record shows it.</summary>
/// <param name="Code">The line code.</param>
/// <param name="Description">The invoice line text.</param>
/// <param name="Amount">The net amount.</param>
/// <param name="Date">The instalment's date or the milestone's planned date.</param>
/// <param name="CompletedOn">The milestone's completion date, or null.</param>
/// <param name="InvoiceNo">The invoice that billed it, or null.</param>
[Label("en", "Billing plan line")]
[Label("et", "Arveldusplaani rida")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectPlanLineView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Amount"), Label("et", "Summa"), Scale(2)] decimal Amount,
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly Date,
    [Label("en", "Completed"), Label("et", "Valmis")] DateOnly? CompletedOn,
    [Label("en", "Invoice"), Label("et", "Arve"), Reference(SalesReadNames.Invoice)] string? InvoiceNo);

/// <summary>A resource's project price as the project record shows it, named as <see cref="ProjectResourcePrice"/> names it so <i>Edit</i> copies it.</summary>
/// <param name="ResourceId">The resource, by name.</param>
/// <param name="UnitPrice">The sales price of one hour on this project.</param>
[Label("en", "Resource price")]
[Label("et", "Ressursi hind")]
public sealed record ProjectResourcePriceView(
    [Label("en", "Resource"), Label("et", "Ressurss"), Reference(ProjectReadNames.Resource)] RecordRef ResourceId,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6)] decimal UnitPrice);

/// <summary>A project invoice as the project record shows it.</summary>
/// <param name="Invoice">The sales invoice.</param>
/// <param name="PostingDate">Its posting date.</param>
/// <param name="Net">Its net amount.</param>
/// <param name="CreditMemoNo">The credit memo that credited it, or null.</param>
[Label("en", "Project invoice")]
[Label("et", "Projekti arve")]
public sealed record ProjectInvoiceView(
    [Label("en", "Invoice"), Label("et", "Arve"), Reference(SalesReadNames.Invoice)] RecordRef Invoice,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Net"), Label("et", "Netosumma"), Scale(2)] decimal Net,
    [Label("en", "Credit memo"), Label("et", "Kreeditarve"), Reference(SalesReadNames.CreditMemo)] string? CreditMemoNo);

/// <summary>
/// A project as its record shows it (<c>GET /records/project/{code}</c>, spec services J65): budget beside actual cost and
/// WIP from the position. It carries every list and date <see cref="UpdateProject"/> takes, line fields named as the
/// command names them, so <i>Edit</i> prefills them by name (J75–J76).
/// </summary>
/// <param name="Code">The project code.</param>
/// <param name="Name">The name.</param>
/// <param name="Customer">The customer billed.</param>
/// <param name="BillingMethod">How the project is billed.</param>
/// <param name="HasBillingPlan">"true" when the project has a billing plan.</param>
/// <param name="ProductGroup">The product posting group of its invoice lines.</param>
/// <param name="TaxCategory">The tax category of its invoice lines.</param>
/// <param name="StartDate">The start date, or null.</param>
/// <param name="EndDate">The end date, or null.</param>
/// <param name="BudgetCost">The budget's cost.</param>
/// <param name="BudgetValue">The budget's value.</param>
/// <param name="ActualCost">Cost of approved time and expenses.</param>
/// <param name="SubmittedHours">Hours waiting for approval.</param>
/// <param name="ApprovedHours">Approved hours.</param>
/// <param name="UnbilledHours">Approved, billable, uninvoiced hours.</param>
/// <param name="UnbilledValue">Value of approved, billable, uninvoiced entries.</param>
/// <param name="InvoicedNet">Net invoiced less credit memos.</param>
/// <param name="PostedWip">The WIP posted so far.</param>
/// <param name="WipAsOf">The as-of date of the last WIP posting, or null.</param>
/// <param name="Tasks">The tasks.</param>
/// <param name="Budget">The budget lines.</param>
/// <param name="BillingPlan">The billing plan with completion and invoice per line.</param>
/// <param name="ResourcePrices">The resources' project prices.</param>
/// <param name="Dimensions">The dimension values of its invoice and WIP lines, as codes (spec services open question 18).</param>
/// <param name="Invoices">The project's invoices.</param>
/// <param name="PersonOnInvoiceLines">The effective person on invoice lines (<c>name</c>, <c>role</c>, <c>none</c>; spec invoice-line-person-names, <i>Read side</i>).</param>
/// <param name="PersonOnInvoiceLinesFrom">Where the effective value comes from: <c>project</c> (the override) or <c>company</c>.</param>
[Label("en", "Project")]
[Label("et", "Projekt")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectView(
    [Label("en", "Code"), Label("et", "Kood"), Importance(FieldImportance.Primary)] string Code,
    [Label("en", "Name"), Label("et", "Nimi"), Importance(FieldImportance.Primary)] string Name,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer), Importance(FieldImportance.Primary)] RecordRef Customer,
    [Label("en", "Billing method"), Label("et", "Arveldusviis"), Importance(FieldImportance.Primary),
     Option("time-and-materials", "en", "Time and materials"), Option("time-and-materials", "et", "Aja ja materjali järgi"),
     Option("fixed-price", "en", "Fixed price"), Option("fixed-price", "et", "Fikseeritud hind"),
     Option("milestones", "en", "Milestones"), Option("milestones", "et", "Verstapostid")] string BillingMethod,
    [Hidden] string HasBillingPlan,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string ProductGroup,
    [Label("en", "Tax category"), Label("et", "Maksukategooria"), Reference(FinanceReadNames.TaxCategory)] string TaxCategory,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly? StartDate,
    [Label("en", "End date"), Label("et", "Lõppkuupäev")] DateOnly? EndDate,
    [Label("en", "Budget cost"), Label("et", "Eelarve kulu"), Scale(2), Importance(FieldImportance.Primary)] decimal BudgetCost,
    [Label("en", "Budget value"), Label("et", "Eelarve väärtus"), Scale(2)] decimal BudgetValue,
    [Label("en", "Actual cost"), Label("et", "Tegelik kulu"), Scale(2), Importance(FieldImportance.Primary)] decimal ActualCost,
    [Label("en", "Hours waiting for approval"), Label("et", "Kinnitamata tunnid"), Scale(2)] decimal SubmittedHours,
    [Label("en", "Approved hours"), Label("et", "Kinnitatud tunnid"), Scale(2)] decimal ApprovedHours,
    [Label("en", "Unbilled hours"), Label("et", "Arveldamata tunnid"), Scale(2), Importance(FieldImportance.Primary)] decimal UnbilledHours,
    [Label("en", "Unbilled value"), Label("et", "Arveldamata väärtus"), Scale(2), Importance(FieldImportance.Primary)] decimal UnbilledValue,
    [Label("en", "Invoiced"), Label("et", "Arveldatud"), Scale(2)] decimal InvoicedNet,
    [Label("en", "Posted WIP"), Label("et", "Kirjendatud lõpetamata töö"), Scale(2), ExplainBalance(ProjectStreams.ProjectPartyKind)] decimal PostedWip,
    [Label("en", "WIP as of"), Label("et", "Lõpetamata töö seisuga")] DateOnly? WipAsOf,
    [Label("en", "Tasks"), Label("et", "Ülesanded")] IReadOnlyList<ProjectTaskView> Tasks,
    [Label("en", "Budget"), Label("et", "Eelarve")] IReadOnlyList<ProjectBudgetView> Budget,
    [Label("en", "Billing plan"), Label("et", "Arveldusplaan")] IReadOnlyList<ProjectPlanLineView> BillingPlan,
    [Label("en", "Resource prices"), Label("et", "Ressursside hinnad")] IReadOnlyList<ProjectResourcePriceView> ResourcePrices,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef> Dimensions,
    [Label("en", "Invoices"), Label("et", "Arved")] IReadOnlyList<ProjectInvoiceView> Invoices,
    [Label("en", "Person on invoice lines"), Label("et", "Isik arve ridadel"),
     Option("name", "en", "Name"), Option("name", "et", "Nimi"),
     Option("role", "en", "Role"), Option("role", "et", "Roll"),
     Option("none", "en", "Not shown"), Option("none", "et", "Ei näidata")] string? PersonOnInvoiceLines = null,
    [Label("en", "Person on invoice lines from"), Label("et", "Isik arve ridadel pärit"),
     Option("project", "en", "from the project"), Option("project", "et", "projektist"),
     Option("company", "en", "from the company"), Option("company", "et", "ettevõttelt")] string? PersonOnInvoiceLinesFrom = null);

/// <summary>A price row as the resource record shows it.</summary>
/// <param name="ValidFrom">The first day it applies; null for the creation row.</param>
/// <param name="UnitCost">The cost of one hour.</param>
/// <param name="UnitPrice">The sales price of one hour.</param>
[Label("en", "Price")]
[Label("et", "Hind")]
public sealed record ResourcePriceView(
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly? ValidFrom,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6)] decimal UnitCost,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6)] decimal UnitPrice);

/// <summary>A resource as its record shows it (<c>GET /records/resource/{id}</c>, spec services J66).</summary>
/// <param name="ResourceId">The id.</param>
/// <param name="Name">The name.</param>
/// <param name="CalendarCode">The working calendar.</param>
/// <param name="UserId">The sign-in user, or null.</param>
/// <param name="Blocked">True when no new entries are accepted.</param>
/// <param name="UnitCost">Today's unit cost.</param>
/// <param name="UnitPrice">Today's unit price.</param>
/// <param name="Prices">The price list.</param>
/// <param name="RoleCode">The resource's role (spec invoice-line-person-names decision 5), or null.</param>
/// <param name="PostingGroup">The resource's posting group (spec posting-groups-setup PG14), or null.</param>
/// <param name="Capacity">
/// Capacity this month and next (spec services §12, J81–J93): two rows, this month first; empty when
/// <paramref name="CapacityProblem"/> is set.
/// </param>
/// <param name="HolidaySet">The resource's calendar's holiday set, or null (whether public holidays were subtracted).</param>
/// <param name="CapacityProblem">Why no capacity is shown, or null.</param>
[Label("en", "Resource")]
[Label("et", "Ressurss")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ResourceView(
    [Hidden] string ResourceId,
    [Label("en", "Name"), Label("et", "Nimi"), Importance(FieldImportance.Primary)] string Name,
    [Label("en", "Calendar"), Label("et", "Kalender"), Reference(FinanceReadNames.Calendar), Importance(FieldImportance.Primary)] string CalendarCode,
    [Label("en", "User"), Label("et", "Kasutaja")] string? UserId,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked,
    [Label("en", "Unit cost today"), Label("et", "Ühiku omahind täna"), Scale(6), Importance(FieldImportance.Primary)] decimal UnitCost,
    [Label("en", "Unit price today"), Label("et", "Ühikuhind täna"), Scale(6), Importance(FieldImportance.Primary)] decimal UnitPrice,
    [Label("en", "Prices"), Label("et", "Hinnad")] IReadOnlyList<ResourcePriceView> Prices,
    [Label("en", "Role"), Label("et", "Roll"), Reference(ProjectReadNames.ResourceRole)] string? RoleCode = null,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp"), Reference(FinanceReadNames.ResourcePostingGroup)] string? PostingGroup = null,
    [Label("en", "Capacity"), Label("et", "Tööaja maht")] IReadOnlyList<ResourceCapacityView>? Capacity = null,
    [Label("en", "Holiday set"), Label("et", "Pühade komplekt")] string? HolidaySet = null,
    [Label("en", "Capacity not shown"), Label("et", "Tööaja maht puudub"),
     Option("calendar-not-found", "en", "Calendar not found"), Option("calendar-not-found", "et", "Kalendrit ei leitud"),
     Option("holidays-unavailable", "en", "Public holidays not available"), Option("holidays-unavailable", "et", "Riigipühad pole saadaval")] ResourceCapacityProblem? CapacityProblem = null);

/// <summary>
/// A month of a resource's capacity as its record shows it (spec services §12): the working days of the resource's
/// calendar in the month and the hours they make available.
/// </summary>
/// <param name="From">The month's first day.</param>
/// <param name="To">The month's last day.</param>
/// <param name="WorkingDays">Working days: working weekdays that are neither a public holiday nor a company day off.</param>
/// <param name="PublicHolidays">The set's public holidays that fall on a working weekday of the calendar.</param>
/// <param name="CompanyDaysOff">The calendar's own non-working days on a working weekday that is not a public holiday.</param>
/// <param name="Hours">Hours per day × working days.</param>
public sealed record ResourceCapacityView(
    [Label("en", "From"), Label("et", "Alates")] DateOnly From,
    [Label("en", "To"), Label("et", "Kuni")] DateOnly To,
    [Label("en", "Working days"), Label("et", "Tööpäevad")] int WorkingDays,
    [Label("en", "Public holidays"), Label("et", "Riigipühad")] int PublicHolidays,
    [Label("en", "Company days off"), Label("et", "Ettevõtte vabad päevad")] int CompanyDaysOff,
    [Label("en", "Hours"), Label("et", "Tunnid"), Scale(2)] decimal Hours);

/// <summary>
/// Why a resource record shows no capacity (spec services §12; wire <c>calendar-not-found</c>,
/// <c>holidays-unavailable</c>).
/// </summary>
public enum ResourceCapacityProblem
{
    /// <summary>The resource's calendar has no record.</summary>
    CalendarNotFound,

    /// <summary>The calendar's holiday set has no answer for a year the two months touch, or asking for it failed.</summary>
    HolidaysUnavailable,
}

/// <summary>A time or expense entry as its record shows it (<c>GET /records/project-entry/{id}</c>, spec services J67).</summary>
/// <param name="EntryId">The id.</param>
/// <param name="Kind">Time or expense.</param>
/// <param name="Project">The project.</param>
/// <param name="TaskCode">The task.</param>
/// <param name="Resource">The resource, or null.</param>
/// <param name="Date">The entry's date.</param>
/// <param name="Description">The description.</param>
/// <param name="Quantity">Hours, or 1 for an expense.</param>
/// <param name="UnitCost">The unit cost.</param>
/// <param name="UnitPrice">The unit price.</param>
/// <param name="Cost">The cost.</param>
/// <param name="Value">The value billing charges.</param>
/// <param name="Billable">Whether it is billable.</param>
/// <param name="Status">Where it is in its approval.</param>
/// <param name="InvoiceNo">The invoice that billed it, or null.</param>
[Label("en", "Time or expense")]
[Label("et", "Aeg või kulu")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectEntryView(
    [Hidden] string EntryId,
    [Label("en", "Kind"), Label("et", "Liik"), Option("time", "en", "Time"), Option("time", "et", "Aeg"), Option("expense", "en", "Expense"), Option("expense", "et", "Kulu")] string Kind,
    [Label("en", "Project"), Label("et", "Projekt"), Reference(ProjectReadNames.Project), Importance(FieldImportance.Primary)] RecordRef Project,
    [Label("en", "Task"), Label("et", "Ülesanne")] string TaskCode,
    [Label("en", "Resource"), Label("et", "Ressurss"), Reference(ProjectReadNames.Resource)] RecordRef? Resource,
    [Label("en", "Date"), Label("et", "Kuupäev"), Importance(FieldImportance.Primary)] DateOnly Date,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Importance(FieldImportance.Primary)] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(2), Importance(FieldImportance.Primary)] decimal Quantity,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6)] decimal UnitCost,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6)] decimal UnitPrice,
    [Label("en", "Cost"), Label("et", "Kulu"), Scale(2)] decimal Cost,
    [Label("en", "Value"), Label("et", "Väärtus"), Scale(2), Importance(FieldImportance.Primary)] decimal Value,
    [Label("en", "Billable"), Label("et", "Arveldatav")] bool Billable,
    [Label("en", "Status"), Label("et", "Olek"), Option("submitted", "en", "Waiting for approval"), Option("submitted", "et", "Ootab kinnitamist"), Option("approved", "en", "Approved"), Option("approved", "et", "Kinnitatud"), Option("rejected", "en", "Rejected"), Option("rejected", "et", "Tagasi lükatud"), Option("reversed", "en", "Reversed"), Option("reversed", "et", "Storneeritud")] string Status,
    [Label("en", "Invoice"), Label("et", "Arve"), Reference(SalesReadNames.Invoice)] RecordRef? InvoiceNo);

/// <summary>A row of <see cref="ProjectReadNames.ProjectList"/>.</summary>
/// <param name="Id">The project code (the record id).</param>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="BillingMethod">How it is billed.</param>
/// <param name="StartDate">The start date, or null.</param>
/// <param name="EndDate">The end date, or null.</param>
/// <param name="BudgetValue">The budget's value.</param>
[Label("en", "Projects")]
[Label("et", "Projektid")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectListRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Name"), Label("et", "Nimi"), Searchable, Sortable] string Name,
    [Label("en", "Billing method"), Label("et", "Arveldusviis"),
     Option("time-and-materials", "en", "Time and materials"), Option("time-and-materials", "et", "Aja ja materjali järgi"),
     Option("fixed-price", "en", "Fixed price"), Option("fixed-price", "et", "Fikseeritud hind"),
     Option("milestones", "en", "Milestones"), Option("milestones", "et", "Verstapostid"), Filter] string BillingMethod,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly? StartDate,
    [Label("en", "End date"), Label("et", "Lõppkuupäev")] DateOnly? EndDate,
    [Label("en", "Budget value"), Label("et", "Eelarve väärtus"), Scale(2)] decimal BudgetValue);

/// <summary>A row of <see cref="ProjectReadNames.ResourceList"/>.</summary>
/// <param name="Id">The resource id (the record id).</param>
/// <param name="Name">The name.</param>
/// <param name="CalendarCode">The working calendar.</param>
/// <param name="UnitPrice">Today's unit price.</param>
/// <param name="Blocked">True when blocked.</param>
[Label("en", "Resources")]
[Label("et", "Ressursid")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ResourceListRow(
    [Hidden] string Id,
    [Label("en", "Name"), Label("et", "Nimi"), Searchable, Sortable(SortOrder.Ascending)] string Name,
    [Label("en", "Calendar"), Label("et", "Kalender")] string CalendarCode,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6)] decimal UnitPrice,
    [Label("en", "Blocked"), Label("et", "Blokeeritud"), Filter] bool Blocked);

/// <summary>A row of <see cref="ProjectReadNames.EntryList"/>, newest first; filters <c>projectCode</c>, <c>kind</c>, <c>billable</c> and <c>status</c>, a date range.</summary>
/// <param name="Id">The entry id (the record id).</param>
/// <param name="Date">The entry's date.</param>
/// <param name="ProjectCode">The project.</param>
/// <param name="TaskCode">The task.</param>
/// <param name="Kind">Time or expense.</param>
/// <param name="ResourceName">The resource's name, or empty.</param>
/// <param name="Description">The description.</param>
/// <param name="Quantity">Hours, or 1 for an expense.</param>
/// <param name="Value">The value.</param>
/// <param name="Billable">Whether it is billable.</param>
/// <param name="Status">Where it is in its approval.</param>
/// <param name="InvoiceNo">The invoice that billed it, or null.</param>
[Label("en", "Time and expenses")]
[Label("et", "Aeg ja kulud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectEntryListRow(
    [Hidden] string Id,
    [Label("en", "Date"), Label("et", "Kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly Date,
    [Label("en", "Project"), Label("et", "Projekt"), Filter(Lookup = ProjectReadNames.Project), Searchable, Sortable] string ProjectCode,
    [Label("en", "Task"), Label("et", "Ülesanne")] string TaskCode,
    [Label("en", "Kind"), Label("et", "Liik"), Option("time", "en", "Time"), Option("time", "et", "Aeg"), Option("expense", "en", "Expense"), Option("expense", "et", "Kulu"), Filter] string Kind,
    [Label("en", "Resource"), Label("et", "Ressurss"), Searchable] string ResourceName,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(2)] decimal Quantity,
    [Label("en", "Value"), Label("et", "Väärtus"), Scale(2)] decimal Value,
    [Label("en", "Billable"), Label("et", "Arveldatav"), Filter] bool Billable,
    [Label("en", "Status"), Label("et", "Olek"), Filter, Option("submitted", "en", "Waiting for approval"), Option("submitted", "et", "Ootab kinnitamist"), Option("approved", "en", "Approved"), Option("approved", "et", "Kinnitatud"), Option("rejected", "en", "Rejected"), Option("rejected", "et", "Tagasi lükatud"), Option("reversed", "en", "Reversed"), Option("reversed", "et", "Storneeritud")] string Status,
    [Label("en", "Invoice"), Label("et", "Arve")] string? InvoiceNo);

/// <summary>
/// A resource role as its record shows it (<c>GET /records/resource-role/{code}</c>, spec invoice-line-person-names
/// decision 5): company master data, not personal data.
/// </summary>
/// <param name="Code">The role code.</param>
/// <param name="Name">The role's name as invoices show it.</param>
[Label("en", "Resource role")]
[Label("et", "Ressursi roll")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ResourceRoleView(
    [Label("en", "Code"), Label("et", "Kood"), Importance(FieldImportance.Primary)] string Code,
    [Label("en", "Name"), Label("et", "Nimi"), Importance(FieldImportance.Primary)] string Name);

/// <summary>A row of <see cref="ProjectReadNames.ResourceRoleList"/>.</summary>
/// <param name="Id">The role code (the record id).</param>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
[Label("en", "Resource roles")]
[Label("et", "Ressursside rollid")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ResourceRoleListRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Name"), Label("et", "Nimi"), Searchable, Sortable] string Name);

/// <summary>
/// The company's project billing settings as the Projects setup shows them (<c>GET /records/project-billing-settings/company</c>,
/// spec invoice-line-person-names decision 2): <c>role</c> when no record exists.
/// </summary>
/// <param name="Id">The record id (always <c>company</c>).</param>
/// <param name="PersonOnInvoiceLines">The company's value: <c>name</c>, <c>role</c> or <c>none</c>.</param>
[Label("en", "Project billing settings")]
[Label("et", "Projektide arveldamise seaded")]
public sealed record ProjectBillingSettingsView(
    [Hidden] string Id,
    [Label("en", "Person on invoice lines"), Label("et", "Isik arve ridadel"), Importance(FieldImportance.Primary),
     Option("name", "en", "Name"), Option("name", "et", "Nimi"),
     Option("role", "en", "Role"), Option("role", "et", "Roll"),
     Option("none", "en", "Not shown"), Option("none", "et", "Ei näidata")] string PersonOnInvoiceLines);

/// <summary>A row of the billing settings list: the company's one settings record (the Projects setup entry).</summary>
/// <param name="Id">The record id (always <c>company</c>).</param>
/// <param name="PersonOnInvoiceLines">The company's value.</param>
[Label("en", "Project billing settings")]
[Label("et", "Projektide arveldamise seaded")]
public sealed record ProjectBillingSettingsRow(
    [Hidden] string Id,
    [Label("en", "Person on invoice lines"), Label("et", "Isik arve ridadel"),
     Option("name", "en", "Name"), Option("name", "et", "Nimi"),
     Option("role", "en", "Role"), Option("role", "et", "Roll"),
     Option("none", "en", "Not shown"), Option("none", "et", "Ei näidata")] string PersonOnInvoiceLines);
