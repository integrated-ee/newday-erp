using System.Text.Json;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Projects;

/// <summary>
/// The projects module's read surface (spec services J64–J67): project, resource and entry records with their actions,
/// the lists the navigation opens ("Projects", "Resources", "Time and expenses"), the lookups the forms pick from, and
/// the list and form views. Reads only.
/// </summary>
internal static class ProjectReads
{
    /// <summary>The most projects, resources or entries a list reads per company (in-memory sort, ADR 0008 item 3).</summary>
    private const int MaxRows = 5000;

    internal static IModuleBuilder Register(IModuleBuilder builder)
    {
        builder
            .RecordRead(RecordReadDefinition.For<ProjectView>(ProjectReadNames.Project, ProjectStreams.ProjectCategory, ReadProjectAsync) with
            {
                TitleField = "name",
                History = true,
                Related =
                [
                    new RelatedList("entries", ProjectReadNames.EntryList, "projectCode", Labels("Time and expenses", "Aeg ja kulud"), ["date", "resourceName", "description", "quantity", "value", "status", "invoiceNo"]),
                ],
                Actions =
                [
                    new RecordAction(
                        "project.update",

                        // Every list and date, so Edit shows the project as it is: a form sends a grid whole, and a
                        // given list replaces the stored one (spec services J76, open question 17).
                        new Dictionary<string, string>
                        {
                            ["projectCode"] = "$self",
                            ["name"] = "name",
                            ["tasks"] = "tasks",
                            ["budget"] = "budget",
                            ["billingPlan"] = "billingPlan",
                            ["resourcePrices"] = "resourcePrices",
                            ["dimensions"] = "dimensions",
                            ["startDate"] = "startDate",
                            ["endDate"] = "endDate",
                            ["expectedVersion"] = "$version",
                        },
                        Labels("Edit", "Muuda")),
                    new RecordAction(
                        "project.set-invoice-line-person",
                        new Dictionary<string, string> { ["projectCode"] = "$self", ["expectedVersion"] = "$version" },
                        Labels("Person on invoice lines", "Isik arve ridadel")),
                    new RecordAction("project-entry.record-time", new Dictionary<string, string> { ["projectCode"] = "$self", ["date"] = "$today" }, Labels("Record time", "Registreeri aeg")),
                    new RecordAction("project-entry.record-expense", new Dictionary<string, string> { ["projectCode"] = "$self", ["date"] = "$today" }, Labels("Record expense", "Registreeri kulu")),
                    new RecordAction(
                        "project.invoice-time-and-expenses",
                        new Dictionary<string, string> { ["projectCode"] = "$self", ["postingDate"] = "$today", ["upTo"] = "$today" },
                        Labels("Invoice time and expenses", "Arvelda aeg ja kulud"),
                        WhenField: "billingMethod",
                        WhenEquals: Method(BillingMethod.TimeAndMaterials)),
                    new RecordAction(
                        "project.invoice-billing-plan",
                        new Dictionary<string, string> { ["projectCode"] = "$self", ["postingDate"] = "$today" },
                        Labels("Invoice billing plan lines", "Arvelda arveldusplaani read"),
                        WhenField: "hasBillingPlan",
                        WhenEquals: "true"),
                    new RecordAction(
                        "project.complete-milestone",
                        new Dictionary<string, string> { ["projectCode"] = "$self", ["completionDate"] = "$today" },
                        Labels("Complete milestone", "Märgi verstapost valmis"),
                        WhenField: "billingMethod",
                        WhenEquals: Method(BillingMethod.Milestones)),
                    new RecordAction("project.post-wip", new Dictionary<string, string> { ["projectCode"] = "$self", ["asOf"] = "$today" }, Labels("Post WIP", "Kirjenda lõpetamata töö")),
                ],
            })
            .RecordRead(RecordReadDefinition.For<ResourceView>(ProjectReadNames.Resource, ProjectStreams.ResourceCategory, ReadResourceAsync) with
            {
                GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
                TitleField = "name",
                History = true,
                Actions =
                [
                    new RecordAction(
                        "resource.update",
                        new Dictionary<string, string> { ["resourceId"] = "$self", ["name"] = "name", ["calendarCode"] = "calendarCode", ["roleCode"] = "roleCode", ["postingGroup"] = "postingGroup", ["expectedVersion"] = "$version" },
                        Labels("Edit", "Muuda")),
                    new RecordAction("resource.set-price", new Dictionary<string, string> { ["resourceId"] = "$self", ["validFrom"] = "$today" }, Labels("Set price", "Määra hind")),
                ],
            })
            .RecordRead(RecordReadDefinition.For<ProjectEntryView>(ProjectReadNames.Entry, ProjectStreams.EntryCategory, ReadEntryAsync) with
            {
                GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
                TitleField = "description",
                StatusField = "status",
                History = true,
                Attachments = true,
                Actions =
                [
                    new RecordAction(
                        "project-entry.approve",

                        // The web prefills a reference, not a list, from $self: the person picks the entries (follow-up).
                        new Dictionary<string, string>(),
                        Labels("Approve", "Kinnita"),
                        WhenField: "status",
                        WhenEquals: Status(ProjectEntryStatus.Submitted)),
                    new RecordAction(
                        "project-entry.reject",
                        new Dictionary<string, string> { ["entryId"] = "$self" },
                        Labels("Reject", "Lükka tagasi"),
                        WhenField: "status",
                        WhenEquals: Status(ProjectEntryStatus.Submitted)),
                    new RecordAction(
                        "project-entry.reverse",
                        new Dictionary<string, string> { ["entryId"] = "$self" },
                        Labels("Reverse", "Storneeri"),
                        WhenField: "status",
                        WhenEquals: Status(ProjectEntryStatus.Approved),
                        UnlessField: "invoiceNo"),
                ],
            })
            .RecordRead(RecordReadDefinition.For<ResourceRoleView>(ProjectReadNames.ResourceRole, ProjectStreams.ResourceRoleCategory, ReadRoleAsync) with
            {
                TitleField = "name",
                History = true,
                Actions =
                [
                    new RecordAction(
                        "resource-role.update",
                        new Dictionary<string, string> { ["code"] = "$self", ["name"] = "name", ["expectedVersion"] = "$version" },
                        Labels("Edit", "Muuda")),
                ],
            })
            .RecordRead(RecordReadDefinition.For<ProjectBillingSettingsView>(ProjectReadNames.BillingSettingsRecord, ProjectStreams.BillingSettingsCategory, ReadBillingSettingsAsync) with
            {
                // One record per company, keyed by the company alone: any id names it, set or not, as the read answers (#745).
                Locate = (scope, _, _) => Task.FromResult<StreamId?>(ProjectStreams.BillingSettings(scope.Company)),
                TitleField = "personOnInvoiceLines",
                History = true,
                Actions =
                [
                    new RecordAction(
                        "project.set-billing-settings",
                        new Dictionary<string, string> { ["personOnInvoiceLines"] = "personOnInvoiceLines" },
                        Labels("Set billing settings", "Määra arveldamise seaded")),
                ],
            })
            .Query(QueryDefinition.For<ProjectListRow>(ProjectReadNames.ProjectList, ProjectReadNames.Project, ProjectListAsync))
            .Query(QueryDefinition.For<ResourceRoleListRow>(ProjectReadNames.ResourceRoleList, ProjectReadNames.ResourceRole, RoleListAsync))
            .Query(QueryDefinition.For<ProjectBillingSettingsRow>(ProjectReadNames.BillingSettings, ProjectReadNames.BillingSettingsRecord, BillingSettingsListAsync))
            .Lookup(new LookupDefinition(ProjectReadNames.ResourceRole, RoleLookupAsync))
            .Query(QueryDefinition.For<ResourceListRow>(ProjectReadNames.ResourceList, ProjectReadNames.Resource, ResourceListAsync))
            .Query(QueryDefinition.For<ProjectEntryListRow>(ProjectReadNames.EntryList, ProjectReadNames.Entry, EntryListAsync))
            .Lookup(new LookupDefinition(ProjectReadNames.Project, ProjectLookupAsync))
            .Lookup(new LookupDefinition(ProjectReadNames.Resource, ResourceLookupAsync));
        foreach (var view in ProjectViews.All)
        {
            builder.View(view);
        }

        return builder;
    }

    /// <summary>A billing method as the record and list show it (the contracts' enum spelling).</summary>
    internal static string Method(BillingMethod method) => JsonNamingPolicy.KebabCaseLower.ConvertName(method.ToString());

    /// <summary>An entry status as the record and list show it.</summary>
    internal static string Status(ProjectEntryStatus status) => JsonNamingPolicy.KebabCaseLower.ConvertName(status.ToString());

    private static Dictionary<string, string> Labels(string en, string et) => new() { ["en"] = en, ["et"] = et };

    private static async Task<RecordSnapshot?> ReadProjectAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!FinanceCodes.IsValid(id))
        {
            return null;
        }

        var stream = ProjectStreams.Project(scope.Company, id);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: ProjectState project } row)
        {
            return null;
        }

        var position = (await scope.State.GetStateAsync(scope.Tenant, ProjectStreams.Position(scope.Company, id), cancellationToken).ConfigureAwait(false))?.State as ProjectPosition
            ?? new ProjectPosition(id, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
        var ledger = (await scope.State.GetStateAsync(scope.Tenant, ProjectStreams.Ledger(scope.Company, id), cancellationToken).ConfigureAwait(false))?.State as ProjectLedgerState;
        var customer = (await scope.State.GetStateAsync(scope.Tenant, SalesStreams.Customer(scope.Company, project.CustomerId), cancellationToken).ConfigureAwait(false))?.State as CustomerState;
        var progress = ledger?.PlanLines ?? [];
        var settings = await BillingSettingsAsync(scope, cancellationToken).ConfigureAwait(false);
        var resources = await ResourceNamesAsync(
            scope,
            project.Budget.Select(b => b.ResourceId).OfType<Guid>().Concat(project.ResourcePrices.Select(p => p.ResourceId)),
            cancellationToken).ConfigureAwait(false);
        return new RecordSnapshot(stream, row.Version, new ProjectView(
            project.ProjectCode,
            project.Name,
            new RecordRef(project.CustomerId.ToString("D"), customer?.Name ?? project.CustomerId.ToString("D")),
            Method(project.BillingMethod),
            project.BillingPlan.Count > 0 ? "true" : "false",
            project.ProductGroup,
            project.TaxCategory,
            project.StartDate,
            project.EndDate,
            project.BudgetCost,
            project.BudgetValue,
            position.ActualCost,
            position.SubmittedHours,
            position.ApprovedHours,
            position.UnbilledHours,
            position.UnbilledValue,
            position.InvoicedNet,
            position.PostedWip,
            ledger?.WipAsOf,
            [.. project.Tasks.Select(t => new ProjectTaskView(t.Code, t.Name, t.Billable))],
            [.. project.Budget.Select(b => new ProjectBudgetView(b.TaskCode, b.ResourceId is { } r ? ResourceRef(resources, r) : null, b.Description, b.Quantity, b.UnitCost, b.UnitPrice))],
            [.. project.BillingPlan.Select(l =>
            {
                var p = progress.FirstOrDefault(x => x.Code == l.Code);
                return new ProjectPlanLineView(l.Code, l.Description, l.Amount, l.Date, p?.CompletedOn, p?.InvoiceNo);
            })],
            [.. project.ResourcePrices.Select(p => new ProjectResourcePriceView(ResourceRef(resources, p.ResourceId), p.UnitPrice))],
            [.. project.Dimensions],
            [.. (ledger?.Invoices ?? []).Select(i => new ProjectInvoiceView(new RecordRef(i.InvoiceNo, i.InvoiceNo), i.PostingDate, i.Net, i.CreditMemoNo))],
            Person(InvoiceLinePersonHandlers.Effective(project, settings)),
            project.PersonOnInvoiceLines is null ? "company" : "project"));
    }

    /// <summary>The id of the billing settings record: one per company.</summary>
    internal const string BillingSettingsId = "company";

    /// <summary>A person-on-invoice-lines value as records and lists show it (the contracts' enum spelling).</summary>
    internal static string Person(InvoiceLinePerson value) => JsonNamingPolicy.KebabCaseLower.ConvertName(value.ToString());

    private static async Task<ProjectBillingSettingsState?> BillingSettingsAsync(ReadScope scope, CancellationToken cancellationToken) =>
        (await scope.State.GetStateAsync(scope.Tenant, ProjectStreams.BillingSettings(scope.Company), cancellationToken).ConfigureAwait(false))?.State as ProjectBillingSettingsState;

    private static async Task<RecordSnapshot?> ReadBillingSettingsAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        // One record per company: any id names it (the list links "company"; a stream key names the company id).
        var stream = ProjectStreams.BillingSettings(scope.Company);
        var row = await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false);
        var value = (row?.State as ProjectBillingSettingsState)?.PersonOnInvoiceLines ?? InvoiceLinePerson.Role;
        return new RecordSnapshot(stream, row?.Version ?? 0, new ProjectBillingSettingsView(BillingSettingsId, Person(value)));
    }

    private static async Task<QueryPage> BillingSettingsListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var value = (await BillingSettingsAsync(scope, cancellationToken).ConfigureAwait(false))?.PersonOnInvoiceLines ?? InvoiceLinePerson.Role;
        return ListPaging.Page(scope, [new ProjectBillingSettingsRow(BillingSettingsId, Person(value))], request);
    }

    private static async Task<RecordSnapshot?> ReadRoleAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!InvoiceLinePersonHandlers.IsRoleCode(id))
        {
            return null;
        }

        var stream = ProjectStreams.ResourceRole(scope.Company, id);
        return (await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is { State: ResourceRoleState role } row
            ? new RecordSnapshot(stream, row.Version, new ResourceRoleView(role.Code, role.Name))
            : null;
    }

    private static async Task<QueryPage> RoleListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var rows = (await AllAsync<ResourceRoleState>(scope, ProjectStreams.ResourceRoleCategory, cancellationToken).ConfigureAwait(false))
            .Select(r => new ResourceRoleListRow(r.Code, r.Code, r.Name));
        return ListPaging.Page(scope, rows, request, r => r.Code, new Dictionary<string, Func<ResourceRoleListRow, string?>>(StringComparer.Ordinal) { ["code"] = r => r.Code });
    }

    private static async Task<IReadOnlyList<LookupOption>> RoleLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        LookupDefinition.Match(
            (await AllAsync<ResourceRoleState>(scope, ProjectStreams.ResourceRoleCategory, cancellationToken).ConfigureAwait(false))
                .OrderBy(r => r.Code, StringComparer.Ordinal)
                .Select(r => new LookupOption(r.Code, r.Code, r.Name)),
            text,
            limit);

    /// <summary>The names of the given resources, read once each; a resource that cannot be read is left out.</summary>
    private static async Task<Dictionary<Guid, string>> ResourceNamesAsync(ReadScope scope, IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var names = new Dictionary<Guid, string>();
        foreach (var id in ids.Distinct())
        {
            if ((await scope.State.GetStateAsync(scope.Tenant, ProjectStreams.Resource(scope.Company, id), cancellationToken).ConfigureAwait(false))?.State is ResourceState resource)
            {
                names[id] = resource.Name;
            }
        }

        return names;
    }

    /// <summary>A resource as a reference labelled with its name (its id when the name is unknown).</summary>
    private static RecordRef ResourceRef(Dictionary<Guid, string> names, Guid id) =>
        new(id.ToString("D"), names.TryGetValue(id, out var name) ? name : id.ToString("D"));

    private static async Task<RecordSnapshot?> ReadResourceAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var resourceId))
        {
            return null;
        }

        var stream = ProjectStreams.Resource(scope.Company, resourceId);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: ResourceState resource } row)
        {
            return null;
        }

        var today = ProjectRules.PriceOn(resource, scope.Today);
        var capacity = await ResourceCapacity.ReadAsync(scope, resource, cancellationToken).ConfigureAwait(false);
        return new RecordSnapshot(stream, row.Version, new ResourceView(
            resource.ResourceId.ToString("D"),
            resource.Name,
            resource.CalendarCode,
            resource.UserId,
            resource.Blocked,
            today.UnitCost,
            today.UnitPrice,
            [.. resource.Prices.Select(p => new ResourcePriceView(p.ValidFrom, p.UnitCost, p.UnitPrice))],
            resource.RoleCode,
            resource.PostingGroup,
            capacity.Rows,
            capacity.HolidaySet,
            capacity.Problem));
    }

    private static async Task<RecordSnapshot?> ReadEntryAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var entryId))
        {
            return null;
        }

        var stream = ProjectStreams.Entry(scope.Company, entryId);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: ProjectEntryState e } row)
        {
            return null;
        }

        return new RecordSnapshot(stream, row.Version, new ProjectEntryView(
            e.EntryId.ToString("D"),
            Kind(e.Kind),
            new RecordRef(e.ProjectCode, e.ProjectCode),
            e.TaskCode,
            e.ResourceId is { } r ? new RecordRef(r.ToString("D"), e.ResourceName ?? r.ToString("D")) : null,
            e.Date,
            e.Description,
            e.Quantity,
            e.UnitCost,
            e.UnitPrice,
            e.Cost,
            e.Value,
            e.Billable,
            Status(e.Status),
            e.InvoiceNo is { } no ? new RecordRef(no, no) : null));
    }

    private static string Kind(ProjectEntryKind kind) => JsonNamingPolicy.KebabCaseLower.ConvertName(kind.ToString());

    private static async Task<IReadOnlyList<T>> AllAsync<T>(ReadScope scope, string category, CancellationToken cancellationToken) =>
        [.. (await scope.AllStatesWithinCapAsync(category, scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false)).Select(r => r.State).OfType<T>()];

    private static async Task<QueryPage> ProjectListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var rows = (await AllAsync<ProjectState>(scope, ProjectStreams.ProjectCategory, cancellationToken).ConfigureAwait(false))
            .Select(p => new ProjectListRow(p.ProjectCode, p.ProjectCode, p.Name, Method(p.BillingMethod), p.StartDate, p.EndDate, p.BudgetValue));
        return ListPaging.Page(scope, rows, request, r => r.Code, new Dictionary<string, Func<ProjectListRow, string?>>(StringComparer.Ordinal) { ["code"] = r => r.Code });
    }

    private static async Task<QueryPage> ResourceListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var rows = (await AllAsync<ResourceState>(scope, ProjectStreams.ResourceCategory, cancellationToken).ConfigureAwait(false))
            .Select(r => new ResourceListRow(r.ResourceId.ToString("D"), r.Name, r.CalendarCode, ProjectRules.PriceOn(r, scope.Today).UnitPrice, r.Blocked));

        // Names in the company's collation, as an index would order them (docs/specs/list-usability-2.md section 7, LV97).
        var collated = scope with { Collation = await scope.CollationAsync(cancellationToken).ConfigureAwait(false) };
        return ListPaging.Page(collated, rows, request);
    }

    private static async Task<QueryPage> EntryListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var rows = (await AllAsync<ProjectEntryState>(scope, ProjectStreams.EntryCategory, cancellationToken).ConfigureAwait(false))
            .Select(e => new ProjectEntryListRow(
                e.EntryId.ToString("D"),
                e.Date,
                e.ProjectCode,
                e.TaskCode,
                Kind(e.Kind),
                e.ResourceName ?? "",
                e.Description,
                e.Quantity,
                e.Value,
                e.Billable,
                Status(e.Status),
                e.InvoiceNo));

        // Newest first by default (date descending, then id); project codes in ordinal order (docs/specs/list-usability-2.md).
        return ListPaging.Page(scope, rows, request, sortKeys: new Dictionary<string, Func<ProjectEntryListRow, string?>>(StringComparer.Ordinal) { ["projectCode"] = r => r.ProjectCode });
    }

    private static async Task<IReadOnlyList<LookupOption>> ProjectLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        LookupDefinition.Match(
            (await AllAsync<ProjectState>(scope, ProjectStreams.ProjectCategory, cancellationToken).ConfigureAwait(false))
                .OrderBy(p => p.ProjectCode, StringComparer.Ordinal)
                .Select(p => new LookupOption(p.ProjectCode, p.ProjectCode, p.Name)),
            text,
            limit);

    private static async Task<IReadOnlyList<LookupOption>> ResourceLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        LookupDefinition.Match(
            (await AllAsync<ResourceState>(scope, ProjectStreams.ResourceCategory, cancellationToken).ConfigureAwait(false))
                .Where(r => !r.Blocked)
                .OrderBy(r => r.Name, StringComparer.Ordinal)
                .Select(r => new LookupOption(r.ResourceId.ToString("D"), r.Name, r.CalendarCode)),
            text,
            limit);
}
