using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Projects;

/// <summary>How a project is billed (spec services J11–J13, J32–J48).</summary>
public enum BillingMethod
{
    /// <summary>Approved, billable time and expenses are invoiced at their values.</summary>
    TimeAndMaterials,

    /// <summary>A fixed price invoiced by the billing plan's dated lines; entries track cost only.</summary>
    FixedPrice,

    /// <summary>Billing plan lines are milestones, invoiced once completed; entries track cost only.</summary>
    Milestones,
}

/// <summary>A task (or phase) of a project, on which time and expenses are recorded.</summary>
/// <param name="Code">1–20 characters: uppercase letters, digits, '.', '-' or '_'; unique within the project.</param>
/// <param name="Name">The task's name; required.</param>
/// <param name="Billable">Whether entries on it are billable by default (time-and-materials projects only).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectTask(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Billable"), Label("et", "Arveldatav")] bool Billable = true);

/// <summary>A budget line of a project: planned quantity, cost and value on a task.</summary>
/// <param name="TaskCode">The task; must be one of the project's.</param>
/// <param name="ResourceId">The resource planned, or null.</param>
/// <param name="Description">What is planned.</param>
/// <param name="Quantity">Hours (or units); more than 0, at most 6 decimals.</param>
/// <param name="UnitCost">Cost of one unit; 0 or more.</param>
/// <param name="UnitPrice">Value of one unit; 0 or more.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectBudgetLine(
    [Label("en", "Task"), Label("et", "Ülesanne")] string TaskCode,
    [Label("en", "Resource"), Label("et", "Ressurss"), Reference(ProjectReadNames.Resource)] Guid? ResourceId,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6), Money] decimal UnitCost,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6), Money] decimal UnitPrice);

/// <summary>
/// A billing plan line: a fixed-price instalment or a milestone. Its date is the instalment's billing period end (the
/// supply date of its invoice) or the milestone's planned date (the completion date is the supply date).
/// </summary>
/// <param name="Code">1–20 characters: uppercase letters, digits, '.', '-' or '_'; unique within the plan.</param>
/// <param name="Description">The invoice line text; required.</param>
/// <param name="Amount">The net amount, base currency; more than 0.</param>
/// <param name="Date">The instalment's date or the milestone's planned date.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectBillingPlanLine(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Amount"), Label("et", "Summa"), Money] decimal Amount,
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly Date);

/// <summary>A resource's unit price on one project, overriding the resource's own price.</summary>
/// <param name="ResourceId">The resource.</param>
/// <param name="UnitPrice">The sales price of one hour on this project.</param>
public sealed record ProjectResourcePrice(
    [Label("en", "Resource"), Label("et", "Ressurss"), Reference(ProjectReadNames.Resource)] Guid ResourceId,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6), Money] decimal UnitPrice);

/// <summary>
/// Creates a project (spec services J11–J14): for one customer, billed by one method, with tasks, a budget, a billing
/// plan (fixed price and milestones only), project prices for resources and dimensions for its invoice and WIP lines.
/// A versioned record (<see cref="ProjectStreams.Project"/>).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ProjectCode">1–20 characters: uppercase letters, digits, '.', '-' or '_'; unique per company.</param>
/// <param name="Name">The project's name; required.</param>
/// <param name="CustomerId">The customer billed; must exist.</param>
/// <param name="BillingMethod">How the project is billed.</param>
/// <param name="ProductGroup">The product posting group of its invoice lines (decides the revenue account).</param>
/// <param name="TaxCategory">The tax category of its invoice lines.</param>
/// <param name="Tasks">The tasks; at least one.</param>
/// <param name="Budget">Budget lines; null for none.</param>
/// <param name="BillingPlan">The billing plan: required for fixed price and milestones, not allowed for time and materials.</param>
/// <param name="ResourcePrices">Unit prices of resources on this project; null for none.</param>
/// <param name="Dimensions">Dimension values copied onto the project's invoice and WIP lines; null for none.</param>
/// <param name="StartDate">The first day entries may be dated; null for no limit.</param>
/// <param name="EndDate">The last day entries may be dated; null for no limit; not before the start date.</param>
[ContractName("project.create")]
[Keywords("en", "new project")]
[Keywords("et", "uus projekt")]
[Label("en", "Create project")]
[Label("et", "Loo projekt")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateProject(
    Guid CommandId,
    [Label("en", "Project code"), Label("et", "Projekti kood")] string ProjectCode,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Billing method"), Label("et", "Arveldusviis")] BillingMethod BillingMethod,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string ProductGroup,
    [Label("en", "Tax category"), Label("et", "Maksukategooria"), Reference(FinanceReadNames.TaxCategory)] string TaxCategory,
    [Label("en", "Tasks"), Label("et", "Ülesanded")] IReadOnlyList<ProjectTask> Tasks,
    [Label("en", "Budget"), Label("et", "Eelarve")] IReadOnlyList<ProjectBudgetLine>? Budget = null,
    [Label("en", "Billing plan"), Label("et", "Arveldusplaan")] IReadOnlyList<ProjectBillingPlanLine>? BillingPlan = null,
    [Label("en", "Resource prices"), Label("et", "Ressursside hinnad")] IReadOnlyList<ProjectResourcePrice>? ResourcePrices = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly? StartDate = null,
    [Label("en", "End date"), Label("et", "Lõppkuupäev")] DateOnly? EndDate = null) : Command(CommandId);

/// <summary>
/// Changes a project (spec services J15–J17). A member left out (or null) keeps its value; a list given replaces the
/// stored one (an empty budget, resource price or dimension list clears it); the dates are cleared by an explicit null.
/// A task with entries cannot be removed, an invoiced plan line or a completed milestone cannot change. The customer,
/// billing method, product group and tax category stay as created. An update that changes nothing saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ProjectCode">The project.</param>
/// <param name="Name">The new name; null keeps it.</param>
/// <param name="Tasks">The new tasks; null keeps them.</param>
/// <param name="Budget">The new budget lines; null keeps them.</param>
/// <param name="BillingPlan">The new billing plan; null keeps it.</param>
/// <param name="ResourcePrices">The new resource prices; null keeps them.</param>
/// <param name="Dimensions">The new dimensions; null keeps them.</param>
/// <param name="StartDate">Left out keeps it; null clears it.</param>
/// <param name="EndDate">Left out keeps it; null clears it.</param>
/// <param name="ExpectedVersion">The version the caller looked at; null skips the check.</param>
[ContractName("project.update")]
[Label("en", "Change project")]
[Label("et", "Muuda projekti")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateProject(
    Guid CommandId,
    [Label("en", "Project"), Label("et", "Projekt"), Reference(ProjectReadNames.Project)] string ProjectCode,
    [Label("en", "Name"), Label("et", "Nimi")] string? Name = null,
    [Label("en", "Tasks"), Label("et", "Ülesanded")] IReadOnlyList<ProjectTask>? Tasks = null,
    [Label("en", "Budget"), Label("et", "Eelarve")] IReadOnlyList<ProjectBudgetLine>? Budget = null,
    [Label("en", "Billing plan"), Label("et", "Arveldusplaan")] IReadOnlyList<ProjectBillingPlanLine>? BillingPlan = null,
    [Label("en", "Resource prices"), Label("et", "Ressursside hinnad")] IReadOnlyList<ProjectResourcePrice>? ResourcePrices = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] Optional<DateOnly?>? StartDate = null,
    [Label("en", "End date"), Label("et", "Lõppkuupäev")] Optional<DateOnly?>? EndDate = null,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>A project (record <see cref="ProjectStreams.Project"/>).</summary>
/// <param name="ProjectCode">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="CustomerId">The customer billed.</param>
/// <param name="BillingMethod">The billing method.</param>
/// <param name="ProductGroup">The product posting group of its invoice lines.</param>
/// <param name="TaxCategory">The tax category of its invoice lines.</param>
/// <param name="Tasks">The tasks, in the order given.</param>
/// <param name="Budget">The budget lines, in the order given (empty for none).</param>
/// <param name="BillingPlan">The billing plan, in the order given (empty for none).</param>
/// <param name="ResourcePrices">The project's resource prices (empty for none).</param>
/// <param name="Dimensions">The dimension values of its invoice and WIP lines (empty for none).</param>
/// <param name="StartDate">The start date, or null.</param>
/// <param name="EndDate">The end date, or null.</param>
/// <param name="BudgetCost">Σ round(quantity × unit cost) of the budget lines, base currency.</param>
/// <param name="BudgetValue">Σ round(quantity × unit price) of the budget lines, base currency.</param>
/// <param name="Version">The record version, from 1.</param>
/// <param name="PersonOnInvoiceLines">The project's override of the company's person on invoice lines (spec invoice-line-person-names decision 3); null for the company setting. Set only by <c>project.set-invoice-line-person</c>.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectState(
    string ProjectCode,
    string Name,
    Guid CustomerId,
    BillingMethod BillingMethod,
    string ProductGroup,
    string TaxCategory,
    IReadOnlyList<ProjectTask> Tasks,
    IReadOnlyList<ProjectBudgetLine> Budget,
    IReadOnlyList<ProjectBillingPlanLine> BillingPlan,
    IReadOnlyList<ProjectResourcePrice> ResourcePrices,
    IReadOnlyList<DimensionValueRef> Dimensions,
    DateOnly? StartDate,
    DateOnly? EndDate,
    decimal BudgetCost,
    decimal BudgetValue,
    long Version,
    InvoiceLinePerson? PersonOnInvoiceLines = null);
