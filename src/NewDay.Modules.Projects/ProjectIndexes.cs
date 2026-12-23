using NewDay.Kernel;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Projects;

/// <summary>
/// A project billing command decided what to invoice (stream <see cref="ProjectStreams.Billing"/>, keyed by the sales
/// step's command id). A sync reactor turns it into the <c>sales.post-invoice</c> step of the same plan; the projects
/// module's contributor to that step marks the entries or plan lines invoiced with the invoice's number. The lines are
/// the invoice lines exactly as the project module priced them (spec services open question 4).
/// </summary>
/// <param name="ProjectCode">The project.</param>
/// <param name="SalesCommandId">The command id of the <c>sales.post-invoice</c> step (derived from the billing command's id).</param>
/// <param name="CustomerId">The project's customer.</param>
/// <param name="PostingDate">The invoice's posting date.</param>
/// <param name="DocumentDate">The invoice date, or null for the posting date.</param>
/// <param name="SupplyDate">The supply date (the tax point): the billing period's end, the plan line's date or the completion date.</param>
/// <param name="DueDate">The due date, or null for the customer's payment terms.</param>
/// <param name="Lines">The invoice lines, in order.</param>
/// <param name="Net">The sum of the lines' values, base currency.</param>
/// <param name="EntryIds">The entries billed, in line order (empty for plan lines).</param>
/// <param name="PlanLineCodes">The plan lines billed, in line order (empty for entries).</param>
/// <param name="LineRefs">
/// What each entry line is, parallel to <paramref name="Lines"/> (spec invoice-line-person-names decision 6): one per line
/// on a time-and-expense request, empty on a billing-plan request, null on a request stored before #508.
/// </param>
[ContractName("project.billing-requested")]
[Label("et", "Projekti arveldamine taotletud")]
public sealed record ProjectBillingRequested(
    string ProjectCode,
    Guid SalesCommandId,
    Guid CustomerId,
    DateOnly PostingDate,
    DateOnly? DocumentDate,
    DateOnly SupplyDate,
    DateOnly? DueDate,
    IReadOnlyList<SalesLine> Lines,
    decimal Net,
    IReadOnlyList<Guid> EntryIds,
    IReadOnlyList<string> PlanLineCodes,
    IReadOnlyList<ProjectBillingLineRef>? LineRefs = null) : Event;

/// <summary>A billing request (stream <see cref="ProjectStreams.Billing"/>).</summary>
/// <param name="Request">What was requested.</param>
public sealed record ProjectBillingState(ProjectBillingRequested Request);

/// <summary>
/// One entry of a project's unbilled work (in <see cref="ProjectUnbilledEntries"/>): what billing and WIP need to pick it.
/// Its status, invoice number and invoice date are not kept: in the unbilled row they are always Approved, none and none.
/// </summary>
/// <param name="EntryId">The entry.</param>
/// <param name="Kind">Time or expense.</param>
/// <param name="TaskCode">The task.</param>
/// <param name="Date">The entry's date.</param>
/// <param name="Billable">Whether it is billable (always true in the unbilled row).</param>
/// <param name="Quantity">Hours, or 1 for an expense.</param>
/// <param name="Cost">Its cost.</param>
/// <param name="Value">Its value.</param>
public sealed record ProjectEntrySummary(
    Guid EntryId,
    ProjectEntryKind Kind,
    string TaskCode,
    DateOnly Date,
    bool Billable,
    decimal Quantity,
    decimal Cost,
    decimal Value);

/// <summary>
/// A project's unbilled work (synchronous projection <see cref="ProjectStreams.Unbilled"/>, spec services J69–J74, #286):
/// its approved, billable entries that no uncredited invoice bills. An entry joins when approved (if billable) or when
/// its invoice is credited, and leaves when invoiced or reversed, so the row stays as small as the work not yet billed.
/// Billing up to a date and WIP find their candidates here; decisions on one entry read the entry's own stream.
/// </summary>
/// <param name="ProjectCode">The project.</param>
/// <param name="Entries">The unbilled entries (approved, billable, on no uncredited invoice).</param>
public sealed record ProjectUnbilledEntries(string ProjectCode, IReadOnlyList<ProjectEntrySummary> Entries);

/// <summary>
/// A project task's use (synchronous projection <see cref="ProjectStreams.TaskUse"/>, spec services J16, #286): the
/// number of entries ever recorded on it, rejected and reversed ones included. A task with a row is in use and is not
/// removed. The row holds a count, not the entries, so it does not grow with the project's history.
/// </summary>
/// <param name="ProjectCode">The project.</param>
/// <param name="TaskCode">The task.</param>
/// <param name="Entries">How many entries were recorded on the task.</param>
public sealed record ProjectTaskUse(string ProjectCode, string TaskCode, int Entries);

/// <summary>A resource's time entries on one day (synchronous projection <see cref="ProjectStreams.ResourceDay"/>), across projects.</summary>
/// <param name="ResourceId">The resource.</param>
/// <param name="Date">The day.</param>
/// <param name="EntryIds">The time entries recorded for the day, in recording order (rejected ones too).</param>
public sealed record ResourceDayState(Guid ResourceId, DateOnly Date, IReadOnlyList<Guid> EntryIds);

/// <summary>A project invoice by number (synchronous projection <see cref="ProjectStreams.InvoiceLink"/>): what its credit memo makes uninvoiced again.</summary>
/// <param name="InvoiceNo">The sales invoice.</param>
/// <param name="ProjectCode">The project it billed.</param>
/// <param name="PostingDate">Its posting date.</param>
/// <param name="Net">Its net amount.</param>
/// <param name="EntryIds">The entries it billed.</param>
/// <param name="PlanLineCodes">The plan lines it billed.</param>
public sealed record ProjectInvoiceLink(string InvoiceNo, string ProjectCode, DateOnly PostingDate, decimal Net, IReadOnlyList<Guid> EntryIds, IReadOnlyList<string> PlanLineCodes);

/// <summary>
/// The accounts a project's posted WIP sits on (record <see cref="ProjectStreams.WipAccounts"/>): those of the project
/// posting setup at its last WIP posting. When the setup has moved since, the next posting reverses the posted WIP on
/// these accounts and posts the new WIP on the setup's accounts.
/// </summary>
/// <param name="ProjectCode">The project.</param>
/// <param name="WipAccount">The WIP account holding the project's posted WIP.</param>
/// <param name="WipRevenueAccount">The WIP revenue account its changes went to.</param>
/// <param name="Version">The record version, from 1.</param>
[Label("en", "Project WIP accounts"), Label("et", "Projekti lõpetamata tööde kontod")]
public sealed record ProjectWipAccountsState(string ProjectCode, string WipAccount, string WipRevenueAccount, long Version);
