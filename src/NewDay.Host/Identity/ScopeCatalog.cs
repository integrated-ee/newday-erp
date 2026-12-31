using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Host.Identity;

/// <summary>The OAuth scopes of Slice 1, in the form <c>&lt;area&gt;.&lt;read|write|post|admin&gt;</c>.</summary>
public static class NewDayScopes
{
    /// <summary>Tenant and company setup: companies, country packs, chart of accounts, periods, tax and numbering.</summary>
    public const string SetupAdmin = "setup.admin";

    /// <summary>Customer master data.</summary>
    public const string CustomerWrite = "customer.write";

    /// <summary>Posting sales documents and managing quotes.</summary>
    public const string SalesPost = "sales.post";

    /// <summary>Recording, applying, unapplying and reversing payments.</summary>
    public const string PaymentPost = "payment.post";

    /// <summary>Vendor master data, including requests to change a vendor's bank accounts.</summary>
    public const string VendorWrite = "vendor.write";

    /// <summary>Posting purchase documents.</summary>
    public const string PurchasePost = "purchase.post";

    /// <summary>Contacts, interactions, opportunities and the sales pipeline (CRM).</summary>
    public const string CrmWrite = "crm.write";

    /// <summary>
    /// Sales manager: every salesperson's follow-ups and customers (spec sales-assistant decision 4): sales accounts,
    /// recording the follow-up list and the read-side operation <c>follow-up.manage-all</c>.
    /// </summary>
    public const string CrmManage = "crm.manage";

    /// <summary>Memberships, roles and permission sets.</summary>
    public const string IdentityAdmin = "identity.admin";

    /// <summary>Resources: the people who record time, their calendars and prices (spec services J62).</summary>
    public const string ResourceWrite = "resource.write";

    /// <summary>Projects, their tasks, budgets and billing plans, and milestone completions (spec services J62).</summary>
    public const string ProjectWrite = "project.write";

    /// <summary>Invoicing projects and posting their work in progress (spec services J62).</summary>
    public const string ProjectPost = "project.post";

    /// <summary>Recording, rejecting and reversing time and expenses (spec services J62).</summary>
    public const string TimeWrite = "time.write";

    /// <summary>Approving time and expenses; only a person approves (spec services J27, J62).</summary>
    public const string TimeApprove = "time.approve";

    /// <summary>Recurring contracts: creating and changing them and indexing their prices (spec contracts C38); billing them needs <see cref="SalesPost"/>.</summary>
    public const string ContractWrite = "contract.write";

    /// <summary>Document templates, template selection per customer and the company's document profile (spec documents D45).</summary>
    public const string DocumentsAdmin = "documents.admin";

    /// <summary>Attachments and asking for a document to be rendered again (spec documents D45).</summary>
    public const string DocumentsWrite = "documents.write";

    /// <summary>Report definitions (spec reporting R80); reading reports needs <see cref="ReportingRead"/>.</summary>
    public const string ReportingAdmin = "reporting.admin";

    /// <summary>
    /// Recording that an annual report was filed (spec annual-report, increment C): its own scope, so mapping the report
    /// (<see cref="ReportingAdmin"/>) does not grant it. The command also refuses anyone but a person.
    /// </summary>
    public const string AnnualReportFile = "annual-report.file";

    /// <summary>
    /// Running, previewing and explaining reports, the G/L detail and aged reports (spec reporting R80). Its one pattern,
    /// <c>reporting.read</c>, names no command: permission sets grant it like a command pattern.
    /// </summary>
    public const string ReportingRead = "reporting.read";

    /// <summary>Sending posted invoices and credit memos as e-invoices (spec e-invoicing N78).</summary>
    public const string EInvoiceSend = "e-invoice.send";

    /// <summary>Working on received e-invoices: assigning a vendor, proposing, discarding and reopening (spec e-invoicing N78).</summary>
    public const string EInvoiceInbound = "e-invoice.inbound";

    /// <summary>Uploading files to the company inbox and handling its items (spec slice-4/inbound-channels IN37).</summary>
    public const string InboxWrite = "inbox.write";

    /// <summary>Filing and amending tax returns (spec slice-3/tax-returns K62).</summary>
    public const string VatFile = "vat.file";

    /// <summary>Items, locations and bins, and the inventory posting setup (spec inventory).</summary>
    public const string InventorySetup = "inventory.setup";

    /// <summary>Posting and reversing stock receipts and issues (spec inventory).</summary>
    public const string StockPost = "stock.post";

    /// <summary>Adjusting stock costs by batch, the close step for pending cost (spec costing, #141).</summary>
    public const string CostAdjust = "cost.adjust";

    /// <summary>Work centers, overhead rules, BOMs, routings and the manufacturing posting setup (spec manufacturing, scopes and web).</summary>
    public const string ManufacturingSetup = "manufacturing.setup";

    /// <summary>The item planning parameters and the purchase sourcing of the material plan (spec planning, "Module").</summary>
    public const string PlanningSetup = "planning.setup";

    /// <summary>Saving and discarding proposal sets of the material plan (spec planning P3).</summary>
    public const string PlanningPropose = "planning.propose";

    /// <summary>Accepting a proposal set, which creates its draft orders; people only (spec planning P3).</summary>
    public const string PlanningApprove = "planning.approve";

    /// <summary>Creating, changing, releasing and cancelling production orders and reserving their material (spec manufacturing, scopes and web).</summary>
    public const string ProductionOrder = "production.order";

    /// <summary>Posting consumption, time, progress and output on production orders, and reversing them (spec manufacturing, scopes and web).</summary>
    public const string ProductionPost = "production.post";

    /// <summary>Closing and reopening production orders (spec manufacturing, scopes and web).</summary>
    public const string ProductionClose = "production.close";

    /// <summary>Creating cost versions, setting and rolling up standard costs (spec manufacturing, scopes and web).</summary>
    public const string StandardCostManage = "standard-cost.manage";

    /// <summary>Activating a standard cost, which revalues stock (spec manufacturing, scopes and web).</summary>
    public const string StandardCostActivate = "standard-cost.activate";

    /// <summary>Creating, changing, issuing, cancelling, closing and reopening purchase orders (spec orders §12).</summary>
    public const string PurchaseOrder = "purchase.order";

    /// <summary>Posting and reversing purchase receipts (spec orders §12).</summary>
    public const string PurchaseReceive = "purchase.receive";

    /// <summary>Creating, changing, releasing, cancelling, closing and reopening sales orders (spec orders §12, O2).</summary>
    public const string SalesOrder = "sales.order";

    /// <summary>Posting and reversing sales shipments (spec orders §12, O2).</summary>
    public const string SalesShip = "sales.ship";

    /// <summary>General journals, reversing and recurring journals, and exchange-rate revaluation (spec month-end G51).</summary>
    public const string LedgerPost = "ledger.post";

    /// <summary>Sending posted documents by email (spec email E46): its own scope, since mail leaves the company.</summary>
    public const string EmailSend = "email.send";

    /// <summary>Approving and rejecting what waits for a person, and dismissing notices; every person role has it (spec policy-engine decision 13).</summary>
    public const string ApprovalDecide = "approval.decide";
}

/// <summary>
/// Route operations every member of a company may use, whatever the token's scopes and the role's command patterns
/// (specs docs/specs/home-key-figures.md open question 1, docs/specs/system-modules.md §3; ADR 0031): reads a person
/// with any role needs, as every member reads <c>GET /queue</c>. The identity policy permits them to a caller who may
/// read the company at all (a membership with a role there; an agent acting for such a person) and lists them in
/// <c>GET /me/commands</c>. No command may carry one of these names (SM31).
/// </summary>
public static class MemberOperations
{
    /// <summary>The home page's key figures, <c>GET /home/key-figures</c>; its financial sections still need <see cref="NewDayScopes.ReportingRead"/>.</summary>
    public const string HomeRead = "home.read";

    /// <summary>The installed modules, country packs and extension points, <c>GET /system/modules</c> (<see cref="SystemModule"/>).</summary>
    public const string SystemRead = "system.read";

    /// <summary>
    /// A document's render status and an attachment's stored bytes, <c>GET /documents/{documentType}/{number}</c> and
    /// <c>GET /attachments/{id}/content</c> (spec docs/specs/mcp-parity.md decision 6): reads of the company's own files.
    /// </summary>
    public const string DocumentsRead = "documents.read";

    /// <summary>Every member operation.</summary>
    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal) { HomeRead, SystemRead, DocumentsRead };
}

/// <summary>A scope and the commands it covers.</summary>
/// <param name="Name">The scope name, e.g. <c>sales.post</c>.</param>
/// <param name="Description">What the scope allows, in English, for consent pages and metadata.</param>
/// <param name="Commands">Command patterns (see <see cref="CommandPattern"/>), e.g. <c>sales.*</c>.</param>
/// <param name="Labels">
/// What the scope allows in words a person understands, by language (e.g. <c>en</c> → Company setup), for refusals
/// that name a missing permission (spec <c>docs/specs/explain-palette-et.md</c> decision 11); null for none.
/// </param>
public sealed record ScopeDefinition(string Name, string Description, IReadOnlyList<string> Commands, IReadOnlyDictionary<string, string>? Labels = null);

/// <summary>
/// Maps every command to exactly one scope. Patterns are exact contract names, a module wildcard such as
/// <c>sales.*</c>, or <c>*</c>; the most specific match wins. A command no pattern covers has no scope
/// and is refused, so a new module's commands stay closed until a scope covers them.
/// </summary>
public sealed partial class ScopeCatalog
{
    private readonly (string Pattern, string Scope)[] _patterns;
    private readonly string[] _tenantLevel;

    /// <summary>Creates a catalog.</summary>
    /// <param name="scopes">The scopes; names unique, patterns valid and each claimed by one scope only.</param>
    /// <param name="tenantLevelCommands">Patterns of commands that act on the tenant, not on one company (they need a tenant-wide role).</param>
    /// <exception cref="ArgumentException">A name or pattern is invalid or claimed twice.</exception>
    public ScopeCatalog(IEnumerable<ScopeDefinition> scopes, IEnumerable<string>? tenantLevelCommands = null)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        var list = scopes.ToArray();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var patterns = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var scope in list)
        {
            if (scope?.Name is not { } name || !ScopeName().IsMatch(name))
            {
                throw new ArgumentException($"Scope name '{scope?.Name}' must look like 'area.verb'.", nameof(scopes));
            }

            if (!names.Add(name))
            {
                throw new ArgumentException($"Scope '{scope.Name}' is declared twice.", nameof(scopes));
            }

            foreach (var pattern in scope.Commands ?? [])
            {
                if (!CommandPattern.IsValid(pattern))
                {
                    throw new ArgumentException($"Scope '{scope.Name}' has an invalid command pattern '{pattern}'.", nameof(scopes));
                }

                if (!patterns.TryAdd(pattern, scope.Name))
                {
                    throw new ArgumentException($"Command pattern '{pattern}' is claimed by both '{patterns[pattern]}' and '{scope.Name}'.", nameof(scopes));
                }
            }
        }

        _tenantLevel = (tenantLevelCommands ?? []).ToArray();
        if (_tenantLevel.FirstOrDefault(p => !CommandPattern.IsValid(p)) is { } bad)
        {
            throw new ArgumentException($"Invalid tenant-level command pattern '{bad}'.", nameof(tenantLevelCommands));
        }

        Scopes = list;
        Labels = list
            .Where(s => s.Labels is { Count: > 0 })
            .ToDictionary(s => s.Name, s => s.Labels!, StringComparer.Ordinal);
        _patterns = patterns.Select(p => (p.Key, p.Value)).ToArray();
    }

    /// <summary>The scopes of Slice 1.</summary>
    public static ScopeCatalog Default { get; } = new(
        [
            // countrypack.apply-additions and countrypack.record-additions-refusal have no scope on purpose (internal
            // commands, spec auto-pack-updates AP6): only the pack update worker runs them.
            new(NewDayScopes.SetupAdmin, "Set up companies, country packs, accounts, periods, tax, number series, schedules and the policy",
                ["company.*", "countrypack.apply", "countrypack.acknowledge-update", "account.*", "dimension.*", "period.*", "year-end.close", "year-end.reopen", "year-end.hard-close", "finance.*", "tax.*", "currency.*", "posting.*", "posting-group.*", "number-series.*", "payment-terms.*", "payment-setup.*", "ledger-setup.*", "schedule.*", "calendar.*", "project.set-posting-setup", "project.set-billing-settings", "bank-account.*", "e-invoice.set-up", "e-invoice.connect-channel", "e-invoice.disconnect-channel", "feature.*", "release-ring.*", "policy.update", "policy.set-second-person", "schema.*", "rule-binding.*", "extensions.*", "follow-up.set-settings"],
                Label("Company setup", "Ettevõtte seadistus")),
            new(NewDayScopes.CustomerWrite, "Create and change customers", ["customer.*"], Label("Customers", "Kliendid")),
            new(NewDayScopes.SalesPost, "Post sales invoices and credit memos, manage quotes, and bill recurring contracts",
                ["sales.*", "contract.run-billing", "contract.bill-period"],
                Label("Sales documents", "Müügidokumendid")),
            new(NewDayScopes.PaymentPost, "Record, apply, unapply and reverse payments, import bank statements, match bank entries and make payment files",
                ["payment.*", "settlement.*", "bank-statement.*", "bank-entry.*", "payment-file.*", "bank-import.confirm", "bank-import.reject"], Label("Payments", "Maksed")),
            new(NewDayScopes.LedgerPost, "Post and reverse general, reversing and recurring journals, and revalue foreign-currency items",
                ["journal.*", "revaluation.*"],
                Label("General journals and revaluation", "Pearaamatu kanded ja ümberhindlus")),
            new(NewDayScopes.InventorySetup, "Create and change items, locations and bins, and set up inventory posting",
                ["item.*", "location.*", "inventory.*", "order.set-posting-setup", "lot.correct-attributes"],
                Label("Items and inventory setup", "Kaubad ja laoarvestuse seadistus")),
            new(NewDayScopes.StockPost, "Post and reverse stock receipts and issues", ["stock.*"], Label("Stock documents", "Laodokumendid")),
            new(NewDayScopes.CostAdjust, "Adjust the cost of stock and production orders and settle their variances and fixed overhead",
                ["cost.adjust", "production.adjust-cost", "production.settle-variances", "production.settle-fixed-overhead", "cost.settle-cycle"], Label("Cost adjustment", "Kulu korrigeerimine")),
            new(NewDayScopes.ManufacturingSetup, "Create and change work centers, overhead rules, BOMs and routings, and set up manufacturing posting",
                ["work-center.*", "overhead-rule.*", "bom.*", "routing.*", "manufacturing.*"],
                Label("Manufacturing setup", "Tootmise seadistus")),
            new(NewDayScopes.PlanningSetup, "Set the item planning parameters, the purchase sourcing and the cutting patterns of the material plan",
                ["planning.set-item-parameters", "planning.set-sourcing", "planning.set-cut-pattern"],
                Label("Planning setup", "Planeerimise seadistus")),
            new(NewDayScopes.PlanningPropose, "Save and discard proposal sets of the material plan",
                ["planning.save-proposals", "planning.discard-proposals"],
                Label("Planning proposals", "Planeerimise ettepanekud")),
            new(NewDayScopes.PlanningApprove, "Accept proposal sets, which creates their draft orders (people only)", ["planning.accept-proposals"],
                Label("Accept planning proposals", "Planeerimise ettepanekute kinnitamine")),
            new(NewDayScopes.ProductionOrder, "Create, change, release and cancel production orders and reserve their material",
                ["production.create-order", "production.change-order", "production.release-order", "production.cancel-order", "production.reserve", "production.release-reservation"],
                Label("Production orders", "Tootmistellimused")),
            new(NewDayScopes.ProductionPost, "Post consumption, time, progress and output on production orders, and reverse them",
                ["production.post-consumption", "production.post-time", "production.report-progress", "production.post-output", "production.reverse-posting"],
                Label("Production postings", "Tootmise kanded")),
            new(NewDayScopes.ProductionClose, "Close and reopen production orders", ["production.close-order", "production.reopen-order"],
                Label("Close production orders", "Tootmistellimuste sulgemine")),
            new(NewDayScopes.StandardCostManage, "Create cost versions, and set and roll up standard costs",
                ["standard-cost.create-version", "standard-cost.set", "standard-cost.roll-up"],
                Label("Standard costs", "Standardkulud")),
            new(NewDayScopes.StandardCostActivate, "Activate standard costs, which revalues the stock of the item", ["standard-cost.activate"],
                Label("Activate standard costs", "Standardkulude aktiveerimine")),
            new(NewDayScopes.VendorWrite, "Create and change vendors and ask for changes of their bank accounts", ["vendor.*"], Label("Vendors", "Hankijad")),
            new(NewDayScopes.PurchasePost, "Post purchase invoices and credit memos", ["purchase.*"], Label("Purchase documents", "Ostudokumendid")),
            new(NewDayScopes.PurchaseOrder, "Create, change, issue, cancel, close and reopen purchase orders",
                ["purchase.create-order", "purchase.change-order", "purchase.issue-order", "purchase.cancel-order", "purchase.close-order", "purchase.reopen-order"],
                Label("Purchase orders", "Ostutellimused")),
            new(NewDayScopes.PurchaseReceive, "Post and reverse purchase receipts and returns to vendors", ["purchase.post-receipt", "purchase.reverse-receipt", "purchase.post-return-shipment", "purchase.reverse-return-shipment"], Label("Purchase receipts", "Kauba vastuvõtud")),
            new(NewDayScopes.SalesOrder, "Create, change, release, cancel, close and reopen sales orders",
                ["sales.create-order", "sales.change-order", "sales.release-order", "sales.cancel-order", "sales.close-order", "sales.reopen-order"],
                Label("Sales orders", "Müügitellimused")),
            new(NewDayScopes.SalesShip, "Post and reverse sales shipments and customer returns", ["sales.post-shipment", "sales.reverse-shipment", "sales.post-return-receipt", "sales.reverse-return-receipt"], Label("Shipments", "Lähetused")),
            new(NewDayScopes.CrmWrite, "Manage contacts, interactions and opportunities, and act on one's own follow-ups",
                ["contact.*", "crm.*", "follow-up.complete", "follow-up.snooze", "follow-up.dismiss", "follow-up.reopen", "follow-up.preview"],
                Label("Contacts and opportunities", "Kontaktid ja müügivõimalused")),
            new(NewDayScopes.CrmManage, "Sales manager: every salesperson's follow-ups and customers",
                ["sales-account.*", "follow-up.record", "follow-up.manage-all"],
                Label("Sales manager", "Müügijuht")),
            new(NewDayScopes.ResourceWrite, "Create and change resources, their prices and roles", ["resource.*", "resource-role.*"], Label("Resources", "Ressursid")),
            new(NewDayScopes.ProjectWrite, "Create and change projects and complete milestones", ["project.*"], Label("Projects", "Projektid")),
            new(NewDayScopes.ProjectPost, "Invoice projects and post their work in progress",
                ["project.invoice-time-and-expenses", "project.invoice-billing-plan", "project.post-wip"],
                Label("Project invoicing and WIP", "Projektide arveldamine ja lõpetamata töö")),
            new(NewDayScopes.ContractWrite, "Create and change recurring contracts and index their prices", ["contract.create", "contract.update", "contract.index-prices"], Label("Contracts", "Lepingud")),
            new(NewDayScopes.TimeWrite, "Record, reject and reverse time and expenses", ["project-entry.*"], Label("Time and expenses", "Aeg ja kulud")),
            new(NewDayScopes.TimeApprove, "Approve time and expenses (people only)", ["project-entry.approve"], Label("Approve time and expenses", "Aja ja kulude kinnitamine")),
            new(NewDayScopes.IdentityAdmin, "Manage memberships, roles and permission sets; erase and export personal data", ["identity.*", "person-data.*"], Label("Users and permissions", "Kasutajad ja õigused")),
            new(NewDayScopes.DocumentsAdmin, "Manage document templates, customers' document settings, and the company's document profile and logo",
                ["documents.define-template", "documents.activate-template-version", "documents.set-template-for-party", "documents.set-company-profile",
                    "documents.upload-logo", "documents.clear-company-logo"],
                Label("Document templates and settings", "Dokumendimallid ja -seaded")),

            // documents.record-rendering and documents.record-render-failure have no scope on purpose: only the
            // render worker, calling the kernel directly, records a PDF or a render failure (spec D45). The same for
            // email.record-sent, email.record-failure and email.record-delivery-status (internal commands, spec
            // slice-4/internal-commands): only the email worker (or a provider adapter) records what happened to a
            // message (spec docs/specs/slice-4/email.md E38). documents.set-company-logo has none either: only the route
            // POST /documents/logo, which authorizes documents.upload-logo, runs it (spec invoice-logo-and-address B, #503).
            new(NewDayScopes.DocumentsWrite, "Add and remove attachments, ask for a document to be rendered again, and allow a blocked email address again",
                ["documents.request-render", "documents.preview", "attachment.*", "email.clear-address-flag"],
                Label("Attachments and document files", "Manused ja dokumendifailid")),

            // e-invoice.record-* and e-invoice.receive have no scope on purpose: only the e-invoicing workers, calling
            // the kernel directly, record what a channel did (spec e-invoicing N30, N78).
            new(NewDayScopes.EInvoiceSend, "Send posted invoices and credit memos as e-invoices", ["e-invoice.send"],
                Label("Sending e-invoices", "Elektrooniliste arvete saatmine")),
            new(NewDayScopes.EInvoiceInbound, "Assign vendors to received e-invoices, propose their posting, and set them aside or take them back",
                ["e-invoice.assign-vendor", "e-invoice.propose-purchase-invoice", "e-invoice.discard-inbound", "e-invoice.reopen-inbound", "e-invoice.accept-duplicate"],
                Label("Received e-invoices", "Saabunud elektroonilised arved")),

            // inbox.receive has no scope on purpose: only the channel workers and the upload route (which authorizes
            // files.upload like a command) run it (spec slice-4/inbound-channels IN37).
            new(NewDayScopes.InboxWrite, "Upload files to the company inbox and handle its items",
                ["files.upload", "inbox.complete", "inbox.dismiss", "inbox.reopen"],
                Label("Inbox", "Sisendkaust")),

            // vat.record-filing-result has no scope on purpose: only the filing worker, calling the kernel directly as the
            // system, records a channel's answer (spec slice-3/tax-returns K62).
            new(NewDayScopes.VatFile, "File and amend tax returns and set the first period filed", ["vat.file-return", "vat.amend-return", "vat.set-first-period"], Label("Tax returns", "Maksudeklaratsioonid")),
            new(NewDayScopes.EmailSend, "Send posted documents by email", ["email.send"], Label("Send email", "E-kirjade saatmine")),
            // Exact names, not reporting.*: a wildcard would overlap reporting.read and grant the admin scope to every set that may read reports.
            new(NewDayScopes.ReportingAdmin, "Define the company's reports", ["reporting.define-report", "annual-report.set-mapping", "annual-report.set-comparatives"], Label("Report definitions", "Aruannete määramine")),
            new(NewDayScopes.AnnualReportFile, "Record that an annual report was filed (people only)", ["annual-report.record-filing"], Label("Annual reports", "Majandusaasta aruanded")),
            new(NewDayScopes.ReportingRead, "Run reports, explain their numbers and read the G/L detail and aged reports", [NewDayScopes.ReportingRead], Label("Reports", "Aruanded")),


            // approval.request has no scope on purpose: only the kernel issues it when a policy requires approval (spec policy-engine decision 5).
            new(NewDayScopes.ApprovalDecide, "Approve or reject what waits for a person, and dismiss notices (people only)",
                ["approval.approve", "approval.reject", "notice.dismiss"],
                Label("Approvals", "Kinnitused")),
        ],
        // person-data.*, extensions.install and extensions.uninstall are tenant-level (#51, #35); extensions.set-ui-extension
        // and extensions.remove-ui-extension (#553) are company-scoped so each company manages its own UI layout.
        ["company.create", "identity.*", "feature.*", "release-ring.*", "person-data.*", "extensions.install", "extensions.uninstall"]);

    /// <summary>The scopes, in declaration order.</summary>
    public IReadOnlyList<ScopeDefinition> Scopes { get; }

    private static readonly string[] ReservedPartnerScopePrefixes =
    [
        "identity.", "approval.", "notice.", "policy.", "period.", "feature.", "release-ring.",
        "person-data.", "extensions.", "record.", "schedule.", "schema.", "number-series.", "company.",
    ];

    /// <summary>
    /// Returns a new <see cref="ScopeCatalog"/> extending this catalog with partner-declared scopes (#552),
    /// validating scope name uniqueness, command pattern exclusivity and preventing partner scopes from overlapping
    /// or shadowing any existing core/platform scope pattern or reserved command prefix.
    /// </summary>
    /// <param name="additionalScopes">Scopes declared by installed partner modules.</param>
    /// <param name="additionalTenantLevelCommands">Optional tenant-level command patterns.</param>
    public ScopeCatalog WithScopes(IEnumerable<ScopeDefinition> additionalScopes, IEnumerable<string>? additionalTenantLevelCommands = null)
    {
        ArgumentNullException.ThrowIfNull(additionalScopes);
        var added = additionalScopes.ToList();
        foreach (var scope in added)
        {
            if (scope is null)
            {
                throw new ArgumentException("Scope definition cannot be null.", nameof(additionalScopes));
            }

            foreach (var pattern in scope.Commands)
            {
                if (string.IsNullOrWhiteSpace(pattern) || pattern == CommandPattern.All)
                {
                    throw new ArgumentException($"Additional scope '{scope.Name}' cannot claim wildcard pattern '{pattern}'.", nameof(additionalScopes));
                }

                if (ReservedPartnerScopePrefixes.Any(p => pattern.StartsWith(p, StringComparison.Ordinal)))
                {
                    throw new ArgumentException($"Additional scope '{scope.Name}' cannot claim reserved platform command pattern '{pattern}'.", nameof(additionalScopes));
                }

                foreach (var (existingPattern, _) in _patterns)
                {
                    if (CommandPattern.Covers(existingPattern, pattern) || CommandPattern.Covers(pattern, existingPattern))
                    {
                        throw new ArgumentException($"Additional scope '{scope.Name}' pattern '{pattern}' overlaps existing scope pattern '{existingPattern}'.", nameof(additionalScopes));
                    }
                }
            }
        }

        return new ScopeCatalog(
            Scopes.Concat(added),
            additionalTenantLevelCommands is null ? _tenantLevel : _tenantLevel.Concat(additionalTenantLevelCommands));
    }

    /// <summary>The labels of the scopes that have them, by scope name and language.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Labels { get; }

    /// <summary>The scope that covers a command: the most specific matching pattern's scope, or null.</summary>
    /// <param name="contractName">The command's contract name.</param>
    public string? ScopeFor(string contractName)
    {
        if (string.IsNullOrEmpty(contractName))
        {
            return null;
        }

        string? best = null;
        var bestRank = -1;
        foreach (var (pattern, scope) in _patterns)
        {
            if (CommandPattern.Matches(pattern, contractName) && CommandPattern.Specificity(pattern) > bestRank)
            {
                best = scope;
                bestRank = CommandPattern.Specificity(pattern);
            }
        }

        return best;
    }

    /// <summary>The command patterns a scope covers (empty for an unknown scope).</summary>
    /// <param name="scope">The scope name.</param>
    public IReadOnlyList<string> CommandsOf(string scope) =>
        Scopes.FirstOrDefault(s => string.Equals(s.Name, scope, StringComparison.Ordinal))?.Commands ?? [];

    /// <summary>
    /// True for the commands that manage access and personal data, and for the records of their families: what the scope
    /// <see cref="NewDayScopes.IdentityAdmin"/> covers (<c>identity.*</c>, <c>person-data.*</c>). The one place that says which
    /// commands are guarded, taken from the scope, so a command put under it is guarded with it. A stream category has the
    /// form of a contract name (<c>identity.membership</c>), so the same patterns answer for it. The history of such a
    /// record, and an approval or a schedule that carries such a command, is read only with that scope (spec
    /// docs/specs/slice-2/identity.md, I61).
    /// </summary>
    /// <param name="name">A command's contract name or a stream's category.</param>
    public bool IsGuarded(string name) => CommandsOf(NewDayScopes.IdentityAdmin).Any(p => CommandPattern.Matches(p, name));

    /// <summary>
    /// True for an error code of the families of those commands. A code starts with its commands' family, but for the errors about
    /// personal data: they are <c>personal-data.*</c>, the commands <c>person-data.*</c>.
    /// </summary>
    /// <param name="code">The error's code.</param>
    public bool IsGuardedError(string code)
    {
        const string errors = "personal-data.";
        return IsGuarded(code.StartsWith(errors, StringComparison.Ordinal) ? "person-data." + code[errors.Length..] : code);
    }

    /// <summary>True when the command acts on the tenant rather than on one company.</summary>
    /// <param name="contractName">The command's contract name.</param>
    public bool IsTenantLevel(string contractName) => _tenantLevel.Any(p => CommandPattern.Matches(p, contractName));

    /// <summary>
    /// Whether every command <paramref name="pattern"/> can match is tenant-level (e.g. <c>identity.*</c>), so only a
    /// role granted for every company can run any of them, and only such a role lets a token hold a scope made of it.
    /// </summary>
    /// <param name="pattern">A command pattern of a scope.</param>
    public bool IsTenantLevelPattern(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        return _tenantLevel.Any(t =>
            t == CommandPattern.All
            || string.Equals(t, pattern, StringComparison.Ordinal)
            || (t.EndsWith(".*", StringComparison.Ordinal) && pattern != CommandPattern.All && pattern.StartsWith(t[..^1], StringComparison.Ordinal)));
    }

    [GeneratedRegex("^[a-z][a-z0-9-]*(\\.[a-z][a-z0-9-]*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex ScopeName();

    private static Dictionary<string, string> Label(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };
}

/// <summary>
/// Command patterns used by scopes and permission sets: <c>*</c> (every command), a module wildcard such
/// as <c>sales.*</c> (every command whose name starts with <c>sales.</c>), or an exact contract name.
/// Comparison is ordinal.
/// </summary>
public static partial class CommandPattern
{
    /// <summary>The pattern that matches every command.</summary>
    public const string All = "*";

    /// <summary>True when <paramref name="pattern"/> is well formed.</summary>
    /// <param name="pattern">The candidate.</param>
    public static bool IsValid(string? pattern) =>
        pattern is not null && (pattern == All || Wildcard().IsMatch(pattern) || ContractNameAttribute.IsValid(pattern));

    /// <summary>True when the contract name matches the pattern.</summary>
    /// <param name="pattern">A valid pattern.</param>
    /// <param name="contractName">A contract name.</param>
    public static bool Matches(string pattern, string contractName)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        if (string.IsNullOrEmpty(contractName))
        {
            return false;
        }

        if (pattern == All)
        {
            return true;
        }

        return IsWildcard(pattern)
            ? contractName.StartsWith(pattern[..^1], StringComparison.Ordinal) && contractName.Length > pattern.Length - 1
            : string.Equals(pattern, contractName, StringComparison.Ordinal);
    }

    /// <summary>True when some contract name matches both patterns.</summary>
    /// <param name="a">A valid pattern.</param>
    /// <param name="b">Another valid pattern.</param>
    public static bool Overlaps(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a == All || b == All)
        {
            return true;
        }

        return (IsWildcard(a), IsWildcard(b)) switch
        {
            (true, true) => a[..^1].StartsWith(b[..^1], StringComparison.Ordinal) || b[..^1].StartsWith(a[..^1], StringComparison.Ordinal),
            (true, false) => Matches(a, b),
            (false, true) => Matches(b, a),
            _ => string.Equals(a, b, StringComparison.Ordinal),
        };
    }

    /// <summary>Whether every command <paramref name="granted"/> can match is matched by <paramref name="held"/> (pattern inclusion, for the grant ceiling).</summary>
    /// <param name="held">A pattern the grantor holds.</param>
    /// <param name="granted">A pattern of the role being granted.</param>
    public static bool Covers(string held, string granted)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(granted);
        if (held == All)
        {
            return true;
        }

        if (granted == All)
        {
            return false;
        }

        return IsWildcard(held)
            ? granted.StartsWith(held[..^1], StringComparison.Ordinal) && granted.Length > held.Length - 1
            : !IsWildcard(granted) && string.Equals(held, granted, StringComparison.Ordinal);
    }

    /// <summary>How specific a pattern is: exact names beat longer wildcards, which beat shorter ones and <c>*</c>.</summary>
    /// <param name="pattern">A valid pattern.</param>
    internal static int Specificity(string pattern) =>
        pattern == All ? 0 : IsWildcard(pattern) ? pattern.Length : int.MaxValue;

    private static bool IsWildcard(string pattern) => pattern.Length > 2 && pattern.EndsWith(".*", StringComparison.Ordinal);

    [GeneratedRegex("^[a-z][a-z0-9-]*(\\.[a-z][a-z0-9-]*)*\\.\\*$", RegexOptions.CultureInvariant)]
    private static partial Regex Wildcard();
}
