using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Projects;

/// <summary>
/// Invoices a time-and-materials project (spec services J32–J40, J49–J52): the approved, billable, uninvoiced entries dated
/// on or before <paramref name="UpTo"/> (or exactly <paramref name="EntryIds"/>). Runs <c>sales.post-invoice</c> for the
/// project's customer as a follow-up step of the same plan, one line per entry, with the supply date
/// <paramref name="UpTo"/> (the billing period's end), and marks the entries invoiced in the same transaction.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ProjectCode">The project; billed by time and materials.</param>
/// <param name="PostingDate">The invoice's posting date.</param>
/// <param name="UpTo">The billing period's end: entries dated after it are not billed.</param>
/// <param name="EntryIds">Exactly these entries; null for all that qualify.</param>
/// <param name="DocumentDate">The invoice date; null for the posting date.</param>
/// <param name="DueDate">The due date; null for the customer's payment terms.</param>
[ContractName("project.invoice-time-and-expenses")]
[Label("en", "Invoice time and expenses")]
[Label("et", "Arvelda aeg ja kulud")]
public sealed record InvoiceProjectTimeAndExpenses(
    Guid CommandId,
    [Label("en", "Project"), Label("et", "Projekt"), Reference(ProjectReadNames.Project)] string ProjectCode,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Up to"), Label("et", "Kuni")] DateOnly UpTo,
    [Label("en", "Entries"), Label("et", "Kanded")] IReadOnlyList<Guid>? EntryIds = null,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly? DocumentDate = null,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly? DueDate = null) : Command(CommandId);

/// <summary>
/// Invoices billing plan lines of a fixed-price or milestone project (spec services J41–J48): each line once, a milestone
/// only once completed, lines of one tax point per invoice. Runs <c>sales.post-invoice</c> as a follow-up step, one line per
/// plan line, with the supply date = the line's date (fixed price) or completion date (milestone).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ProjectCode">The project; fixed price or milestones.</param>
/// <param name="PostingDate">The invoice's posting date.</param>
/// <param name="LineCodes">The plan lines; at least one, each once.</param>
/// <param name="DocumentDate">The invoice date; null for the posting date.</param>
/// <param name="DueDate">The due date; null for the customer's payment terms.</param>
[ContractName("project.invoice-billing-plan")]
[Label("en", "Invoice billing plan lines")]
[Label("et", "Arvelda arveldusplaani read")]
public sealed record InvoiceProjectBillingPlan(
    Guid CommandId,
    [Label("en", "Project"), Label("et", "Projekt"), Reference(ProjectReadNames.Project)] string ProjectCode,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Plan lines"), Label("et", "Plaani read")] IReadOnlyList<string> LineCodes,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly? DocumentDate = null,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly? DueDate = null) : Command(CommandId);

/// <summary>Records that a milestone of a milestone project was completed (spec services J45); its completion date is its invoice's tax point.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ProjectCode">The project; billed by milestones.</param>
/// <param name="LineCode">The milestone (billing plan line).</param>
/// <param name="CompletionDate">The day the milestone was completed.</param>
[ContractName("project.complete-milestone")]
[Label("en", "Complete milestone")]
[Label("et", "Märgi verstapost valmis")]
public sealed record CompleteProjectMilestone(
    Guid CommandId,
    [Label("en", "Project"), Label("et", "Projekt"), Reference(ProjectReadNames.Project)] string ProjectCode,
    [Label("en", "Milestone"), Label("et", "Verstapost")] string LineCode,
    [Label("en", "Completion date"), Label("et", "Valmimise kuupäev")] DateOnly CompletionDate) : Command(CommandId);

/// <summary>
/// Posts a project's work in progress as of a date (spec services J54–J60): the sales value of earned, unbilled work (see
/// the spec's model) minus the WIP posted so far, debit the WIP account (party <c>project:{code}</c>) and credit the WIP
/// revenue account of the project posting setup, with the project's dimensions. No change → accepted, nothing written.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ProjectCode">The project.</param>
/// <param name="AsOf">The date the WIP is valued at; not before the project's last WIP posting.</param>
/// <param name="PostingDate">The posting date; null for <paramref name="AsOf"/>.</param>
[ContractName("project.post-wip")]
[Label("en", "Post project WIP")]
[Label("et", "Kirjenda projekti lõpetamata tööd")]
public sealed record PostProjectWip(
    Guid CommandId,
    [Label("en", "Project"), Label("et", "Projekt"), Reference(ProjectReadNames.Project)] string ProjectCode,
    [Label("en", "As of"), Label("et", "Seisuga")] DateOnly AsOf,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly? PostingDate = null) : Command(CommandId);

/// <summary>
/// Sets the company's project posting setup (spec services J53): the balance-sheet account that carries project WIP and
/// the income account that takes its change. Both must exist, be open and allow direct posting, and differ.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="WipAccount">The WIP (accrued revenue) account.</param>
/// <param name="WipRevenueAccount">The account the WIP change is credited to.</param>
[ContractName("project.set-posting-setup")]
[RequiresReason]
[Label("en", "Set project posting setup")]
[Label("et", "Määra projektide konteerimisseadistus")]
public sealed record SetProjectPostingSetup(
    Guid CommandId,
    [Label("en", "WIP account"), Label("et", "Lõpetamata tööde konto"), Reference(FinanceReadNames.PostingAccount)] string WipAccount,
    [Label("en", "WIP revenue account"), Label("et", "Lõpetamata tööde tulukonto"), Reference(FinanceReadNames.PostingAccount)] string WipRevenueAccount) : Command(CommandId);

/// <summary>The company's project posting setup (record <see cref="ProjectStreams.Setup"/>).</summary>
/// <param name="WipAccount">The WIP account.</param>
/// <param name="WipRevenueAccount">The WIP revenue account.</param>
/// <param name="Version">The record version, from 1.</param>
[Label("en", "Project posting setup"), Label("et", "Projektide konteerimisseadistus")]
public sealed record ProjectPostingSetupState(string WipAccount, string WipRevenueAccount, long Version);

/// <summary>A milestone was completed (stream <see cref="ProjectStreams.Ledger"/>).</summary>
/// <param name="ProjectCode">The project.</param>
/// <param name="LineCode">The milestone.</param>
/// <param name="CompletionDate">The completion date.</param>
[ContractName("project.milestone-completed")]
[Label("et", "Projekti etapp lõpetatud")]
public sealed record ProjectMilestoneCompleted(string ProjectCode, string LineCode, DateOnly CompletionDate) : Event;

/// <summary>A sales invoice billed the project (stream <see cref="ProjectStreams.Ledger"/>), in the transaction that posted it.</summary>
/// <param name="ProjectCode">The project.</param>
/// <param name="InvoiceNo">The sales invoice.</param>
/// <param name="PostingDate">Its posting date.</param>
/// <param name="Net">Its net amount, base currency.</param>
/// <param name="EntryIds">The entries it billed, in invoice line order (empty for plan lines).</param>
/// <param name="PlanLineCodes">The plan lines it billed (empty for entries).</param>
[ContractName("project.invoiced")]
[Label("et", "Projekt arveldatud")]
public sealed record ProjectInvoiced(
    string ProjectCode,
    string InvoiceNo,
    DateOnly PostingDate,
    decimal Net,
    IReadOnlyList<Guid> EntryIds,
    IReadOnlyList<string> PlanLineCodes) : Event;

/// <summary>A project invoice was credited in full (stream <see cref="ProjectStreams.Ledger"/>): what it billed is uninvoiced again.</summary>
/// <param name="ProjectCode">The project.</param>
/// <param name="InvoiceNo">The credited invoice.</param>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="PostingDate">The credit memo's posting date.</param>
/// <param name="Net">The net credited, base currency.</param>
/// <param name="EntryIds">The entries uninvoiced.</param>
/// <param name="PlanLineCodes">The plan lines uninvoiced.</param>
[ContractName("project.invoice-credited")]
[Label("et", "Projekti arve krediteeritud")]
public sealed record ProjectInvoiceCredited(
    string ProjectCode,
    string InvoiceNo,
    string CreditMemoNo,
    DateOnly PostingDate,
    decimal Net,
    IReadOnlyList<Guid> EntryIds,
    IReadOnlyList<string> PlanLineCodes) : Event;

/// <summary>Project WIP was posted (stream <see cref="ProjectStreams.Ledger"/>).</summary>
/// <param name="ProjectCode">The project.</param>
/// <param name="AsOf">The valuation date.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Wip">The WIP as of <paramref name="AsOf"/>.</param>
/// <param name="Previous">The WIP posted before.</param>
/// <param name="Change">Wip − Previous: the amount posted to the WIP account (when the posting setup moved since the last posting, Previous is reversed on the old accounts and Wip posted on the new ones; <see cref="ProjectWipAccountsState"/>).</param>
[ContractName("project.wip-posted")]
[Label("en", "Project WIP posted")]
[Label("et", "Projekti lõpetamata töö konteeritud")]
public sealed record ProjectWipPosted(string ProjectCode, DateOnly AsOf, DateOnly PostingDate, decimal Wip, decimal Previous, decimal Change) : Event;

/// <summary>Progress of one billing plan line (in <see cref="ProjectLedgerState"/>).</summary>
/// <param name="Code">The plan line.</param>
/// <param name="CompletedOn">The milestone's completion date, or null.</param>
/// <param name="InvoiceNo">The uncredited invoice that billed it, or null.</param>
/// <param name="InvoicedOn">That invoice's posting date, or null.</param>
public sealed record PlanLineProgress(string Code, DateOnly? CompletedOn, string? InvoiceNo, DateOnly? InvoicedOn);

/// <summary>One invoice of a project (in <see cref="ProjectLedgerState"/>).</summary>
/// <param name="InvoiceNo">The invoice.</param>
/// <param name="PostingDate">Its posting date.</param>
/// <param name="Net">Its net amount.</param>
/// <param name="CreditMemoNo">The credit memo that credited it, or null.</param>
public sealed record ProjectInvoiceRef(string InvoiceNo, DateOnly PostingDate, decimal Net, string? CreditMemoNo);

/// <summary>A credit memo that credited one of a project's invoices (in <see cref="ProjectLedgerState"/>).</summary>
/// <param name="InvoiceNo">The credited invoice.</param>
/// <param name="CreditMemoNo">The credit memo.</param>
/// <param name="PostingDate">The credit memo's posting date: WIP as of an earlier date still counts the invoice (spec services open question 16).</param>
public sealed record ProjectInvoiceCredit(string InvoiceNo, string CreditMemoNo, DateOnly PostingDate);

/// <summary>A project's ledger (stream <see cref="ProjectStreams.Ledger"/>).</summary>
/// <param name="ProjectCode">The project.</param>
/// <param name="PlanLines">The plan lines that were ever completed or invoiced.</param>
/// <param name="Invoices">The project's invoices, in posting order.</param>
/// <param name="PostedWip">The WIP posted so far (the WIP account's balance for the project).</param>
/// <param name="WipAsOf">The as-of date of the last WIP posting, or null.</param>
/// <param name="Credits">The credit memos of its invoices, in posting order (always folded from the log; deploying #286 rebuilds the projections).</param>
public sealed record ProjectLedgerState(
    string ProjectCode,
    IReadOnlyList<PlanLineProgress> PlanLines,
    IReadOnlyList<ProjectInvoiceRef> Invoices,
    decimal PostedWip,
    DateOnly? WipAsOf,
    IReadOnlyList<ProjectInvoiceCredit> Credits);

/// <summary>
/// A project's figures (synchronous projection <see cref="ProjectStreams.Position"/>), what the projects workbench shows
/// beside the budget (spec services J31). Hours and amounts in the base currency.
/// </summary>
/// <param name="ProjectCode">The project.</param>
/// <param name="SubmittedHours">Hours waiting for approval.</param>
/// <param name="ApprovedHours">Approved, not reversed hours.</param>
/// <param name="ActualCost">Cost of approved, not reversed time and expenses.</param>
/// <param name="UnbilledHours">Approved, billable, uninvoiced hours.</param>
/// <param name="UnbilledValue">Value of approved, billable, uninvoiced time and expenses.</param>
/// <param name="InvoicedNet">Net of the project's invoices less its credit memos.</param>
/// <param name="PostedWip">The WIP posted so far.</param>
public sealed record ProjectPosition(
    string ProjectCode,
    decimal SubmittedHours,
    decimal ApprovedHours,
    decimal ActualCost,
    decimal UnbilledHours,
    decimal UnbilledValue,
    decimal InvoicedNet,
    decimal PostedWip);
