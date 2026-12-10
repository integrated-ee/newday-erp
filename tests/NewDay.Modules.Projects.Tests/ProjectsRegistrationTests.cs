using System.Reflection;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// The projects module's registration (spec services J61, J64–J67): exactly the slice's commands, en/et labels on every
/// command and field (design rule 5: schemas, MCP tools and UI metadata come from the records), pickers from the
/// contract references, finance's calendar commands, and the read surface and views the web app opens by name. No
/// Docker: only the catalog is built.
/// </summary>
public sealed class ProjectsRegistrationTests
{
    private static readonly string[] Languages = ["en", "et"];

    private static readonly string[] Contracts =
    [
        "project-entry.approve",
        "project-entry.record-expense",
        "project-entry.record-time",
        "project-entry.reject",
        "project-entry.reverse",
        "project.complete-milestone",
        "project.create",
        "project.invoice-billing-plan",
        "project.invoice-time-and-expenses",
        "project.post-wip",
        "project.set-billing-settings", // #508
        "project.set-invoice-line-person", // #508
        "project.set-posting-setup",
        "project.update",
        "resource-role.create", // #508
        "resource-role.update", // #508
        "resource.create",
        "resource.set-price",
        "resource.update",
    ];

    private static ModuleCatalog Catalog => ModuleCatalog.Build(AllModules());

    private static (Type Type, string Contract)[] ProjectCommands() =>
        [.. Catalog.Commands
            .Where(c => c.Key.Assembly == typeof(ProjectsModule).Assembly)
            .Select(c => (c.Key, c.Value))
            .OrderBy(c => c.Value, StringComparer.Ordinal)];

    private static (Type Type, string Contract)[] CalendarCommands() =>
        [.. ModuleCatalog.Build([new FinanceModule()]).Commands
            .Where(c => c.Value.StartsWith("calendar.", StringComparison.Ordinal))
            .Select(c => (c.Key, c.Value))
            .OrderBy(c => c.Value, StringComparer.Ordinal)];

    [Fact]
    public void J61_the_projects_module_handles_exactly_the_commands_of_the_slice() =>
        // [SCENARIO] A missing command is a missing feature, an extra one an unreviewed contract.
        Assert.Equal(Contracts, ProjectCommands().Select(c => c.Contract).ToArray());

    [Fact]
    public void J61_finance_handles_the_calendar_commands() =>
        Assert.Equal(["calendar.create", "calendar.update"], CalendarCommands().Select(c => c.Contract).ToArray());

    [Fact]
    public void J61_every_project_and_calendar_command_has_exactly_one_non_blank_title_per_language() =>
        Assert.Empty(ProjectCommands().Concat(CalendarCommands()).SelectMany(c => Problems(c.Contract, c.Type.GetCustomAttributes<LabelAttribute>(inherit: false))));

    [Fact]
    public void J61_every_field_of_those_commands_and_of_their_nested_records_has_exactly_one_non_blank_label_per_language() =>
        Assert.Empty(Fields().SelectMany(f => Problems($"{f.Owner.Name}.{f.Parameter.Name}", f.Parameter.GetCustomAttributes<LabelAttribute>())));

    [Fact]
    public void The_label_walk_covers_the_commands_their_fields_and_the_nested_records()
    {
        var fields = Fields().Select(f => $"{f.Owner.Name}.{JsonNamingPolicy.CamelCase.ConvertName(f.Parameter.Name!)}").ToArray();

        Assert.Contains("CreateProject.billingPlan", fields);
        Assert.Contains("ProjectTask.billable", fields);
        Assert.Contains("ProjectBudgetLine.unitCost", fields);
        Assert.Contains("ProjectBillingPlanLine.date", fields);
        Assert.Contains("ProjectResourcePrice.unitPrice", fields);
        Assert.Contains("RecordProjectTime.hours", fields);
        Assert.Contains("InvoiceProjectTimeAndExpenses.upTo", fields);
        Assert.Contains("CreateCalendar.holidaySet", fields);
        Assert.DoesNotContain(fields, f => f.EndsWith(".commandId", StringComparison.Ordinal));
    }

    [Fact]
    public void Pickers_come_from_the_contract_references()
    {
        // [SCENARIO] J65: a person cannot guess codes; the generated metadata must name the lookup of every code field.
        Assert.Equal(SalesReadNames.Customer, Reference(typeof(CreateProject), nameof(CreateProject.CustomerId)));
        Assert.Equal(FinanceReadNames.ProductGroup, Reference(typeof(CreateProject), nameof(CreateProject.ProductGroup)));
        Assert.Equal(FinanceReadNames.TaxCategory, Reference(typeof(CreateProject), nameof(CreateProject.TaxCategory)));
        Assert.Equal(FinanceReadNames.Calendar, Reference(typeof(CreateResource), nameof(CreateResource.CalendarCode)));
        Assert.Equal(ProjectReadNames.Project, Reference(typeof(RecordProjectTime), nameof(RecordProjectTime.ProjectCode)));
        Assert.Equal(ProjectReadNames.Resource, Reference(typeof(RecordProjectTime), nameof(RecordProjectTime.ResourceId)));
        Assert.Equal(ProjectReadNames.Project, Reference(typeof(InvoiceProjectTimeAndExpenses), nameof(InvoiceProjectTimeAndExpenses.ProjectCode)));
        Assert.Equal(FinanceReadNames.PostingAccount, Reference(typeof(SetProjectPostingSetup), nameof(SetProjectPostingSetup.WipAccount)));
        Assert.Null(Reference(typeof(CreateProject), nameof(CreateProject.ProjectCode))); // a new project's code is typed, not picked
        Assert.Null(Reference(typeof(CreateResource), nameof(CreateResource.ResourceId)));
    }

    [Fact]
    public void Project_events_are_registered_so_they_can_be_stored_and_replayed()
    {
        var events = Catalog.Events.Values.ToArray();

        foreach (var name in new[]
        {
            "project-entry.time-recorded", "project-entry.expense-recorded", "project-entry.approved", "project-entry.rejected",
            "project-entry.reversed", "project-entry.invoiced", "project-entry.invoice-credited", "project.milestone-completed",
            "project.invoiced", "project.invoice-credited", "project.wip-posted",
        })
        {
            Assert.Contains(name, events);
        }
    }

    [Fact]
    public void The_categories_have_the_kinds_the_spec_model_names()
    {
        // Master data and settings are versioned records; entries and the project ledger are event-sourced; the
        // position is a synchronous projection (design doc, "Event-sourcing boundary"; spec services "Model").
        var catalog = Catalog;

        Assert.True(catalog.IsRecord(ProjectStreams.ResourceCategory));
        Assert.True(catalog.IsRecord(ProjectStreams.ProjectCategory));
        Assert.True(catalog.IsRecord(ProjectStreams.SetupCategory));
        Assert.True(catalog.IsEventStream(ProjectStreams.EntryCategory));
        Assert.True(catalog.IsEventStream(ProjectStreams.LedgerCategory));
        Assert.True(catalog.IsSyncProjection(ProjectStreams.PositionCategory));
        Assert.True(ModuleCatalog.Build([new FinanceModule()]).IsRecord(FinanceStreams.CalendarCategory));
    }

    // --- read surface (J64–J67) ------------------------------------------------------------------------------

    [Fact]
    public void J65_J66_the_module_registers_project_resource_and_entry_records_on_their_categories()
    {
        var records = Catalog.RecordReads.ToDictionary(r => r.Entity, StringComparer.Ordinal);

        Assert.Equal(ProjectStreams.ProjectCategory, records[ProjectReadNames.Project].Category);
        Assert.Equal(ProjectStreams.ResourceCategory, records[ProjectReadNames.Resource].Category);
        Assert.Equal(ProjectStreams.EntryCategory, records[ProjectReadNames.Entry].Category);
        Assert.True(records[ProjectReadNames.Project].History, "The project record has a History tab (J65).");
        Assert.True(records[ProjectReadNames.Resource].History, "The resource record has a History tab (J66).");
    }

    [Fact]
    public void J65_the_project_record_offers_the_project_actions()
    {
        var actions = Catalog.RecordReads.Single(r => r.Entity == ProjectReadNames.Project).Actions.Select(a => a.Command).ToArray();

        foreach (var command in new[]
        {
            "project.update", "project-entry.record-time", "project-entry.record-expense", "project.invoice-time-and-expenses",
            "project.invoice-billing-plan", "project.complete-milestone", "project.post-wip",
            "project.set-invoice-line-person", // #508: action "Person on invoice lines"
        })
        {
            Assert.Contains(command, actions);
        }
    }

    [Fact]
    public void J67_an_entry_offers_approve_and_reject()
    {
        var actions = Catalog.RecordReads.Single(r => r.Entity == ProjectReadNames.Entry).Actions.Select(a => a.Command).ToArray();

        Assert.Contains("project-entry.approve", actions);
        Assert.Contains("project-entry.reject", actions);
        Assert.Contains("project-entry.reverse", actions);
    }

    [Fact]
    public void J64_the_lists_and_lookups_are_registered_per_company()
    {
        var queries = Catalog.Queries.ToDictionary(q => q.Name, StringComparer.Ordinal);
        foreach (var name in new[] { ProjectReadNames.ProjectList, ProjectReadNames.ResourceList, ProjectReadNames.EntryList, FinanceReadNames.CalendarList })
        {
            Assert.True(queries.ContainsKey(name), $"Query {name} must be registered.");
            Assert.Equal(ReadScopeKind.Company, queries[name].Scope);
        }

        // Amended by docs/specs/list-usability-2.md LV1 (#364): time and expenses also filter by kind and billable.
        Assert.Equal(["billable", "kind", "projectCode", "status"], queries[ProjectReadNames.EntryList].Filters.Order(StringComparer.Ordinal));

        var lookups = Catalog.Lookups.Select(l => l.Entity).ToArray();
        Assert.Contains(ProjectReadNames.Project, lookups);
        Assert.Contains(ProjectReadNames.Resource, lookups);
        Assert.Contains(FinanceReadNames.Calendar, lookups);
    }

    [Fact]
    public void J64_the_navigation_names_the_lists_in_both_languages()
    {
        var views = Catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

        AssertList(views, "project.list", ProjectReadNames.ProjectList, "Projects", "Projektid");
        AssertList(views, "resource.list", ProjectReadNames.ResourceList, "Resources", "Ressursid");
        AssertList(views, "project-entry.list", ProjectReadNames.EntryList, "Time and expenses", "Aeg ja kulud");
        AssertList(views, "calendar.list", FinanceReadNames.CalendarList, "Calendars", "Kalendrid");
    }

    private static void AssertList(Dictionary<string, JsonElement> views, string id, string query, string en, string et)
    {
        Assert.True(views.ContainsKey(id), $"View {id} must be registered.");
        Assert.Equal(("grid", query), (Str(views[id], "kind"), Str(views[id], "query")));
        Assert.Equal(en, views[id].GetProperty("title").GetProperty("en").GetString());
        Assert.Equal(et, views[id].GetProperty("title").GetProperty("et").GetString());
    }

    private static string? Reference(Type record, string parameter) =>
        record.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters()
            .Single(p => p.Name == parameter)
            .GetCustomAttribute<ReferenceAttribute>()?.Entity;

    private static string? Str(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static (Type Owner, ParameterInfo Parameter)[] Fields()
    {
        var fields = new List<(Type, ParameterInfo)>();
        var seen = new HashSet<Type>();
        foreach (var (type, _) in ProjectCommands().Concat(CalendarCommands()))
        {
            AddFields(type, fields, seen);
        }

        return [.. fields];
    }

    private static void AddFields(Type recordType, List<(Type, ParameterInfo)> fields, HashSet<Type> seen)
    {
        if (!seen.Add(recordType))
        {
            return;
        }

        foreach (var parameter in recordType.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters())
        {
            if (parameter.Name == nameof(Command.CommandId))
            {
                continue;
            }

            fields.Add((recordType, parameter));
            var type = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            {
                type = type.GetGenericArguments()[0];
            }

            if (type.IsClass && (type.Assembly == typeof(ProjectsModule).Assembly || type == typeof(CreateCalendar) || type == typeof(UpdateCalendar)))
            {
                AddFields(type, fields, seen);
            }
        }
    }

    private static IEnumerable<string> Problems(string what, IEnumerable<LabelAttribute> labels)
    {
        var list = labels.ToArray();
        foreach (var language in Languages)
        {
            var matching = list.Where(l => l.Language == language).ToArray();
            if (matching.Length != 1)
            {
                yield return FormattableString.Invariant($"{what}: {matching.Length} '{language}' labels, expected exactly one");
            }
            else if (string.IsNullOrWhiteSpace(matching[0].Text))
            {
                yield return $"{what}: the '{language}' label is blank";
            }
        }
    }
}
