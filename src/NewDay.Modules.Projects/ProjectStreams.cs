using NewDay.Kernel;

namespace NewDay.Modules.Projects;

/// <summary>
/// The records and streams of the projects module. Every key starts with the company id, because the kernel's streams
/// are per tenant and resources, projects and entries are per company.
/// </summary>
public static class ProjectStreams
{
    /// <summary>Record category of resources (versioned master data).</summary>
    public const string ResourceCategory = "projects.resource";

    /// <summary>Record category of projects (versioned master data).</summary>
    public const string ProjectCategory = "projects.project";

    /// <summary>Record category of the company's project posting setup (a versioned setting).</summary>
    public const string SetupCategory = "projects.setup";

    /// <summary>Category of time and expense entry streams (event-sourced; state <see cref="ProjectEntryState"/>).</summary>
    public const string EntryCategory = "projects.entry";

    /// <summary>Category of project ledger streams (event-sourced; state <see cref="ProjectLedgerState"/>).</summary>
    public const string LedgerCategory = "projects.ledger";

    /// <summary>Category of the synchronous projection of a project's figures (state <see cref="ProjectPosition"/>).</summary>
    public const string PositionCategory = "projects.position";

    /// <summary>
    /// Category of billing requests (event-sourced; state <see cref="ProjectBillingState"/>): what a project billing
    /// command decided to invoice, keyed by the id of the <c>sales.post-invoice</c> step that posts it.
    /// </summary>
    public const string BillingCategory = "projects.billing";

    /// <summary>
    /// Category of the synchronous projection of a project's unbilled work (state <see cref="ProjectUnbilledEntries"/>):
    /// its approved, billable, uninvoiced entries, what billing up to a date and WIP read (spec services J69–J74, #286).
    /// </summary>
    public const string UnbilledCategory = "projects.unbilled";

    /// <summary>
    /// Category of the synchronous projection of a project task's use (state <see cref="ProjectTaskUse"/>): how many
    /// entries were recorded on it, so a task with entries is not removed (spec services J16, #286).
    /// </summary>
    public const string TaskUseCategory = "projects.task-use";

    /// <summary>Category of the synchronous projection of a resource's entries on one day (state <see cref="ResourceDayState"/>).</summary>
    public const string ResourceDayCategory = "projects.resource-day";

    /// <summary>Category of the synchronous projection of project invoices by number (state <see cref="ProjectInvoiceLink"/>).</summary>
    public const string InvoiceLinkCategory = "projects.invoice";

    /// <summary>
    /// Record category of the accounts a project's posted WIP sits on (versioned; state <see cref="ProjectWipAccountsState"/>),
    /// so a WIP posting after the project posting setup moved reverses the WIP on the old accounts.
    /// </summary>
    public const string WipAccountsCategory = "projects.wip-accounts";

    /// <summary>
    /// Record directory of a company's projects (ADR 0022; state <see cref="RecordKeys"/>, key <c>{company}</c>): the keys of
    /// its project records, so the close blocker goes through every project (spec period-close PC30–PC35).
    /// </summary>
    public const string DirectoryCategory = "projects.directory";

    /// <summary>The company's billing settings (spec invoice-line-person-names decision 2): <c>projects.billing-settings/{company}</c>.</summary>
    public const string BillingSettingsCategory = "projects.billing-settings";

    /// <summary>A resource role (decision 5): <c>projects.resource-role/{company}:{code}</c>.</summary>
    public const string ResourceRoleCategory = "projects.resource-role";

    /// <summary>The record directory of the resource roles (ADR 0022): <c>projects.resource-role-directory/{company}</c>.</summary>
    public const string ResourceRoleDirectoryCategory = "projects.resource-role-directory";

    /// <summary>The company's billing settings record.</summary>
    /// <param name="company">The company.</param>
    public static StreamId BillingSettings(CompanyId company) => StreamId.For(BillingSettingsCategory, company.Value.ToString("D"));

    /// <summary>A resource role record.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The role code.</param>
    public static StreamId ResourceRole(CompanyId company, string code) => StreamId.For(ResourceRoleCategory, Key(company, code));

    /// <summary>The directory row of a company's projects.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Directory(CompanyId company) => StreamId.For(DirectoryCategory, company.Value.ToString("D"));

    /// <summary>The party kind of a project on its WIP journal lines.</summary>
    public const string ProjectPartyKind = "project";

    /// <summary>A resource's record.</summary>
    /// <param name="company">The company.</param>
    /// <param name="resourceId">The resource.</param>
    public static StreamId Resource(CompanyId company, Guid resourceId) => StreamId.For(ResourceCategory, Key(company, resourceId.ToString("D")));

    /// <summary>A project's record.</summary>
    /// <param name="company">The company.</param>
    /// <param name="projectCode">The project code.</param>
    public static StreamId Project(CompanyId company, string projectCode) => StreamId.For(ProjectCategory, Key(company, projectCode));

    /// <summary>The company's project posting setup.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Setup(CompanyId company) => StreamId.For(SetupCategory, company.Value.ToString("D"));

    /// <summary>A time or expense entry's stream; also the record receipts are attached to.</summary>
    /// <param name="company">The company.</param>
    /// <param name="entryId">The entry.</param>
    public static StreamId Entry(CompanyId company, Guid entryId) => StreamId.For(EntryCategory, Key(company, entryId.ToString("D")));

    /// <summary>A project's ledger: milestone completions, invoices, credit memos and WIP postings.</summary>
    /// <param name="company">The company.</param>
    /// <param name="projectCode">The project code.</param>
    public static StreamId Ledger(CompanyId company, string projectCode) => StreamId.For(LedgerCategory, Key(company, projectCode));

    /// <summary>A project's figures (synchronous projection).</summary>
    /// <param name="company">The company.</param>
    /// <param name="projectCode">The project code.</param>
    public static StreamId Position(CompanyId company, string projectCode) => StreamId.For(PositionCategory, Key(company, projectCode));

    /// <summary>The party a project's WIP journal lines name: kind <c>project</c>, the project code.</summary>
    /// <param name="projectCode">The project code.</param>
    public static PartyRef Party(string projectCode) => new(ProjectPartyKind, projectCode);

    /// <summary>The billing request posted by the <c>sales.post-invoice</c> step <paramref name="salesCommandId"/>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="salesCommandId">The command id of the sales step.</param>
    public static StreamId Billing(CompanyId company, Guid salesCommandId) => StreamId.For(BillingCategory, Key(company, salesCommandId.ToString("D")));

    /// <summary>A project's approved, billable, uninvoiced entries (synchronous projection, #286).</summary>
    /// <param name="company">The company.</param>
    /// <param name="projectCode">The project code.</param>
    public static StreamId Unbilled(CompanyId company, string projectCode) => StreamId.For(UnbilledCategory, Key(company, projectCode));

    /// <summary>A project task's use (synchronous projection, #286).</summary>
    /// <param name="company">The company.</param>
    /// <param name="projectCode">The project code.</param>
    /// <param name="taskCode">The task code.</param>
    public static StreamId TaskUse(CompanyId company, string projectCode, string taskCode) =>
        StreamId.For(TaskUseCategory, TaskUseKey(company.Value.ToString("D"), projectCode, taskCode));

    /// <summary>A resource's time entries on one day (synchronous projection).</summary>
    /// <param name="company">The company.</param>
    /// <param name="resourceId">The resource.</param>
    /// <param name="date">The day.</param>
    public static StreamId ResourceDay(CompanyId company, Guid resourceId, DateOnly date) =>
        StreamId.For(ResourceDayCategory, Key(company, resourceId.ToString("D") + ":" + date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>A project invoice by its number (synchronous projection), escaped like the sales invoice's stream key.</summary>
    /// <param name="company">The company.</param>
    /// <param name="invoiceNo">The sales invoice number.</param>
    public static StreamId InvoiceLink(CompanyId company, string invoiceNo) => StreamId.For(InvoiceLinkCategory, Key(company, Uri.EscapeDataString(invoiceNo)));

    /// <summary>The accounts a project's posted WIP sits on.</summary>
    /// <param name="company">The company.</param>
    /// <param name="projectCode">The project code.</param>
    public static StreamId WipAccounts(CompanyId company, string projectCode) => StreamId.For(WipAccountsCategory, Key(company, projectCode));

    /// <summary>The company part of a projects stream key (<c>{company}:…</c>).</summary>
    /// <param name="stream">A stream of this module whose key starts with the company id.</param>
    internal static string CompanyPart(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? stream.Key : stream.Key[..colon];
    }

    /// <summary>The key of a task's use row: company, project and task (codes have no colon).</summary>
    internal static string TaskUseKey(string company, string projectCode, string taskCode) => company + ":" + projectCode + ":" + taskCode;

    private static string Key(CompanyId company, string part) => company.Value.ToString("D") + ":" + part;
}
