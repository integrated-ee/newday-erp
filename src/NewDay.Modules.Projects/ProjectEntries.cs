using NewDay.Kernel;

namespace NewDay.Modules.Projects;

/// <summary>Whether an entry records time or an expense.</summary>
public enum ProjectEntryKind
{
    /// <summary>Hours of a resource.</summary>
    Time,

    /// <summary>An expense amount.</summary>
    Expense,
}

/// <summary>Where an entry is in its approval.</summary>
public enum ProjectEntryStatus
{
    /// <summary>Recorded, waiting for a person to approve or reject it.</summary>
    Submitted,

    /// <summary>Approved by a person: actual cost, and billable value if billable.</summary>
    Approved,

    /// <summary>Rejected before approval.</summary>
    Rejected,

    /// <summary>Reversed after approval (the compensating command).</summary>
    Reversed,
}

/// <summary>
/// Records hours of a resource on a project task (spec services J18–J23), waiting for approval. Anyone with the scope may
/// record (an agent's entry is a proposal); only a person approves. Unit cost comes from the resource's price for the date,
/// unit price from the project's resource price or else the resource's; cost and value are rounded per entry, half away
/// from zero. Billable defaults to the task's flag; entries on fixed-price and milestone projects are never billable.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="EntryId">The new entry's id; not empty.</param>
/// <param name="ProjectCode">The project.</param>
/// <param name="TaskCode">The task of the project.</param>
/// <param name="ResourceId">The resource who worked; not blocked.</param>
/// <param name="Date">The day worked; within the project's dates.</param>
/// <param name="Hours">More than 0, at most 24, at most 2 decimals; with the resource's other entries at most 24 a day.</param>
/// <param name="Description">What was done; required. Shown on the invoice line.</param>
/// <param name="Billable">Null takes the task's flag.</param>
[ContractName("project-entry.record-time")]
[Label("en", "Record time")]
[Label("et", "Registreeri aeg")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record RecordProjectTime(
    Guid CommandId,
    [Label("en", "Entry"), Label("et", "Kanne"), NewId] Guid EntryId,
    [Label("en", "Project"), Label("et", "Projekt"), Reference(ProjectReadNames.Project)] string ProjectCode,
    [Label("en", "Task"), Label("et", "Ülesanne")] string TaskCode,
    [Label("en", "Resource"), Label("et", "Ressurss"), Reference(ProjectReadNames.Resource)] Guid ResourceId,
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly Date,
    [Label("en", "Hours"), Label("et", "Tunnid"), Scale(2)] decimal Hours,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Billable"), Label("et", "Arveldatav")] bool? Billable = null) : Command(CommandId);

/// <summary>
/// Records an expense on a project task (spec services J24–J25), waiting for approval. Its cost is the amount, its value
/// the billable amount (default the amount). Attach the receipt to the entry's stream with <c>attachment.add</c>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="EntryId">The new entry's id; not empty.</param>
/// <param name="ProjectCode">The project.</param>
/// <param name="TaskCode">The task of the project.</param>
/// <param name="Date">The expense's date; within the project's dates.</param>
/// <param name="Description">What it was; required. Shown on the invoice line.</param>
/// <param name="Amount">The cost without VAT, base currency; more than 0.</param>
/// <param name="BillableAmount">What the customer is charged; null for the amount.</param>
/// <param name="Billable">Null takes the task's flag.</param>
/// <param name="ResourceId">The resource who had the expense, or null.</param>
[ContractName("project-entry.record-expense")]
[Label("en", "Record expense")]
[Label("et", "Registreeri kulu")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record RecordProjectExpense(
    Guid CommandId,
    [Label("en", "Entry"), Label("et", "Kanne"), NewId] Guid EntryId,
    [Label("en", "Project"), Label("et", "Projekt"), Reference(ProjectReadNames.Project)] string ProjectCode,
    [Label("en", "Task"), Label("et", "Ülesanne")] string TaskCode,
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly Date,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Amount"), Label("et", "Summa"), Money] decimal Amount,
    [Label("en", "Billable amount"), Label("et", "Arveldatav summa"), Money] decimal? BillableAmount = null,
    [Label("en", "Billable"), Label("et", "Arveldatav")] bool? Billable = null,
    [Label("en", "Resource"), Label("et", "Ressurss"), Reference(ProjectReadNames.Resource)] Guid? ResourceId = null) : Command(CommandId);

/// <summary>Approves submitted entries (spec services J26–J28). Only a signed-in person; refused for agents, plugins and the system.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="EntryIds">The entries; at least one, each once, each submitted.</param>
[ContractName("project-entry.approve")]
[Label("en", "Approve entries")]
[Label("et", "Kinnita kanded")]
public sealed record ApproveProjectEntries(
    Guid CommandId,
    [Label("en", "Entries"), Label("et", "Kanded")] IReadOnlyList<Guid> EntryIds) : Command(CommandId);

/// <summary>Rejects a submitted entry (spec services J29).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="EntryId">The entry; submitted.</param>
/// <param name="Reason">Why, for the person who recorded it; optional.</param>
[ContractName("project-entry.reject")]
[Label("en", "Reject entry")]
[Label("et", "Lükka kanne tagasi")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record RejectProjectEntry(
    Guid CommandId,
    [Label("en", "Entry"), Label("et", "Kanne"), Reference(ProjectReadNames.Entry)] Guid EntryId,
    [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null) : Command(CommandId);

/// <summary>Reverses an approved, uninvoiced entry (spec services J30): the compensating command of the approval.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="EntryId">The entry; approved and not invoiced.</param>
[ContractName("project-entry.reverse")]
[RequiresReason]
[Label("en", "Reverse entry")]
[Label("et", "Storneeri kanne")]
public sealed record ReverseProjectEntry(
    Guid CommandId,
    [Label("en", "Entry"), Label("et", "Kanne"), Reference(ProjectReadNames.Entry)] Guid EntryId) : Command(CommandId);

/// <summary>Time was recorded (stream <see cref="ProjectStreams.Entry"/>); the entry waits for approval.</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="ProjectCode">The project.</param>
/// <param name="TaskCode">The task.</param>
/// <param name="ResourceId">The resource.</param>
/// <param name="ResourceName">The resource's name when recorded (the invoice line names it).</param>
/// <param name="Date">The day worked.</param>
/// <param name="Hours">The hours.</param>
/// <param name="Description">What was done.</param>
/// <param name="Billable">Whether it is billable.</param>
/// <param name="UnitCost">The unit cost used.</param>
/// <param name="UnitPrice">The unit price used.</param>
/// <param name="Cost">round(hours × unit cost).</param>
/// <param name="Value">round(hours × unit price).</param>
[ContractName("project-entry.time-recorded")]
[Label("et", "Projekti aeg registreeritud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectTimeRecorded(
    Guid EntryId,
    string ProjectCode,
    string TaskCode,
    Guid ResourceId,
    [PersonalData("resource", nameof(ResourceId))] string ResourceName,
    DateOnly Date,
    decimal Hours,
    string Description,
    bool Billable,
    decimal UnitCost,
    decimal UnitPrice,
    decimal Cost,
    decimal Value) : Event;

/// <summary>An expense was recorded (stream <see cref="ProjectStreams.Entry"/>); the entry waits for approval.</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="ProjectCode">The project.</param>
/// <param name="TaskCode">The task.</param>
/// <param name="ResourceId">The resource who had it, or null.</param>
/// <param name="Date">The expense's date.</param>
/// <param name="Description">What it was.</param>
/// <param name="Billable">Whether it is billable.</param>
/// <param name="Cost">The amount.</param>
/// <param name="Value">The billable amount.</param>
[ContractName("project-entry.expense-recorded")]
[Label("et", "Projekti kulu registreeritud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectExpenseRecorded(
    Guid EntryId,
    string ProjectCode,
    string TaskCode,
    Guid? ResourceId,
    DateOnly Date,
    string Description,
    bool Billable,
    decimal Cost,
    decimal Value) : Event;

/// <summary>A person approved the entry.</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="ProjectCode">The project.</param>
[ContractName("project-entry.approved")]
[Label("et", "Projekti kanne kinnitatud")]
public sealed record ProjectEntryApproved(Guid EntryId, string ProjectCode) : Event;

/// <summary>The entry was rejected.</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="ProjectCode">The project.</param>
/// <param name="Reason">The reason given, or null.</param>
[ContractName("project-entry.rejected")]
[Label("et", "Projekti kanne tagasi lükatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectEntryRejected(Guid EntryId, string ProjectCode, string? Reason) : Event;

/// <summary>The approved entry was reversed.</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="ProjectCode">The project.</param>
[ContractName("project-entry.reversed")]
[Label("et", "Projekti kanne tühistatud")]
public sealed record ProjectEntryReversed(Guid EntryId, string ProjectCode) : Event;

/// <summary>The entry was invoiced (in the transaction that posted the invoice).</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="ProjectCode">The project.</param>
/// <param name="InvoiceNo">The sales invoice.</param>
/// <param name="PostingDate">The invoice's posting date.</param>
[ContractName("project-entry.invoiced")]
[Label("et", "Projekti kanne arveldatud")]
public sealed record ProjectEntryInvoiced(Guid EntryId, string ProjectCode, string InvoiceNo, DateOnly PostingDate) : Event;

/// <summary>The entry's invoice was credited: the entry is uninvoiced again and can be billed again.</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="ProjectCode">The project.</param>
/// <param name="InvoiceNo">The credited invoice.</param>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="PostingDate">The credit memo's posting date.</param>
[ContractName("project-entry.invoice-credited")]
[Label("et", "Projekti kande arve krediteeritud")]
public sealed record ProjectEntryInvoiceCredited(Guid EntryId, string ProjectCode, string InvoiceNo, string CreditMemoNo, DateOnly PostingDate) : Event;

/// <summary>A time or expense entry (stream <see cref="ProjectStreams.Entry"/>).</summary>
/// <param name="EntryId">The id.</param>
/// <param name="Kind">Time or expense.</param>
/// <param name="ProjectCode">The project.</param>
/// <param name="TaskCode">The task.</param>
/// <param name="ResourceId">The resource, or null (an expense without one).</param>
/// <param name="ResourceName">The resource's name when recorded, or null; sealed with the resource's key, so it holds no text without a resource (spec personal-data PD57).</param>
/// <param name="Date">The entry's date.</param>
/// <param name="Quantity">Hours of a time entry; 1 for an expense.</param>
/// <param name="Description">The description.</param>
/// <param name="Billable">Whether it is billable.</param>
/// <param name="UnitCost">The unit cost (an expense: its cost).</param>
/// <param name="UnitPrice">The unit price (an expense: its value).</param>
/// <param name="Cost">The cost.</param>
/// <param name="Value">The value (what billing charges).</param>
/// <param name="Status">Where it is in its approval.</param>
/// <param name="InvoiceNo">The uncredited invoice that billed it, or null.</param>
/// <param name="InvoicedOn">That invoice's posting date, or null.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProjectEntryState(
    Guid EntryId,
    ProjectEntryKind Kind,
    string ProjectCode,
    string TaskCode,
    Guid? ResourceId,
    [PersonalData("resource", nameof(ResourceId))] string? ResourceName,
    DateOnly Date,
    decimal Quantity,
    string Description,
    bool Billable,
    decimal UnitCost,
    decimal UnitPrice,
    decimal Cost,
    decimal Value,
    ProjectEntryStatus Status,
    string? InvoiceNo,
    DateOnly? InvoicedOn);
