using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services §11 (J75–J80, #352): <i>Edit</i> shows the project as it is. The record carries every list and date
/// <c>project.update</c> takes, in the command's line shapes; its Edit action prefills them; the form submitted unchanged
/// saves nothing (and is not refused by the task-in-use or plan-line locks); a line added is added to what exists; the
/// update form has the create form's section headings.
/// <para>
/// The "form" here is <see cref="AsTheEditFormSendsIt"/>: it does what the web app does with a record action (copy each
/// prefill source by name, keep only the command's line fields, send a reference as its id, a blank as null), so these
/// tests prove the server half of Villem's WEB-1 screen without a browser.
/// </para>
/// </summary>
public sealed class ProjectEditTests
{
    private const string ProjectDimension = "PROJECT";
    private const string WebValue = "WEB";
    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    /// <summary>Dimension PROJECT with value WEB (spec §11 givens).</summary>
    private static Command[] DimensionSetup() =>
    [
        new CreateDimension(Id(), ProjectDimension, "Project"),
        new CreateDimensionValue(Id(), ProjectDimension, WebValue, "Web shop"),
    ];

    /// <summary>The PM budget line without a resource (spec §11 givens).</summary>
    private static ProjectBudgetLine StatusMeetings() => new(Pm, null, "Status meetings", 10m, 30.00m, 0.00m);

    /// <summary>WEB-1 of §11: dates 1 Nov–31 Dec 2026, resource price R1 85.00, dimension PROJECT = WEB, a third budget line without a resource.</summary>
    private static CreateProject FullWeb1() =>
        NewWeb1(
            resourcePrices: [new ProjectResourcePrice(R1, 85.00m)],
            dimensions: [new DimensionValueRef(ProjectDimension, WebValue)],
            startDate: Nov1,
            endDate: Dec31) with
        {
            Budget = [.. Web1Budget(), StatusMeetings()],
        };

    private static InMemoryKernel Web1Kernel(params Command[] more) => NewKernel([.. DimensionSetup(), FullWeb1(), .. more]);

    private static RecordReadDefinition ProjectRecord(InMemoryKernel kernel) =>
        Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == ProjectReadNames.Project);

    private static async Task<RecordSnapshot> ReadAsync(InMemoryKernel kernel, string code = Web1)
    {
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());
        var snapshot = await ProjectRecord(kernel).Read(scope, code, Ct);
        Assert.NotNull(snapshot);
        return snapshot;
    }

    private static JsonElement Values(RecordSnapshot snapshot) => JsonElement.Parse(KernelJson.Serialize(snapshot.Values));

    // --- J75: the record carries the lists in the command's shapes ------------------------------------------------------

    [Fact]
    public async Task J75_the_record_carries_the_tasks_and_both_dates()
    {
        var values = Values(await ReadAsync(Web1Kernel()));

        Assert.Equal("2026-11-01", values.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-31", values.GetProperty("endDate").GetString());
        var tasks = values.GetProperty("tasks").EnumerateArray().ToArray();
        Assert.Equal(
            [("ANALYSIS", "Analysis", true), ("DEV", "Development", true), ("PM", "Project management", false)],
            tasks.Select(t => (t.GetProperty("code").GetString(), t.GetProperty("name").GetString(), t.GetProperty("billable").GetBoolean())).ToArray());
    }

    [Fact]
    public async Task J75_a_budget_line_carries_its_resource_as_a_reference_with_the_resources_name()
    {
        // [SCENARIO] J75: the line's resource is shown by name in the form and sent as R1's id; the PM line has none.
        var budget = Values(await ReadAsync(Web1Kernel())).GetProperty("budget").EnumerateArray().ToArray();

        Assert.Equal(3, budget.Length);
        AssertResource(Member(budget[0], "resourceId"), R1, R1Name);
        AssertResource(Member(budget[1], "resourceId"), R2, R2Name);
        Assert.Equal(JsonValueKind.Null, Member(budget[2], "resourceId").ValueKind);
        Assert.Equal(
            [("ANALYSIS", "Analysis", 20m, 30.00m, 80.00m), ("DEV", "Development", 80m, 25.50m, 65.00m), ("PM", "Status meetings", 10m, 30.00m, 0.00m)],
            budget.Select(b => (
                b.GetProperty("taskCode").GetString(),
                b.GetProperty("description").GetString(),
                b.GetProperty("quantity").GetDecimal(),
                b.GetProperty("unitCost").GetDecimal(),
                b.GetProperty("unitPrice").GetDecimal())).ToArray());
    }

    [Fact]
    public async Task J75_the_record_carries_the_resource_prices_and_the_dimensions()
    {
        var values = Values(await ReadAsync(Web1Kernel()));

        var price = Assert.Single(Member(values, "resourcePrices").EnumerateArray());
        AssertResource(Member(price, "resourceId"), R1, R1Name);
        Assert.Equal(85.00m, price.GetProperty("unitPrice").GetDecimal());
        var dimension = Assert.Single(Member(values, "dimensions").EnumerateArray());
        Assert.Equal((ProjectDimension, WebValue), (dimension.GetProperty("dimension").GetString(), dimension.GetProperty("value").GetString()));
    }

    [Fact]
    public async Task J75_an_empty_list_is_an_empty_array_never_left_out()
    {
        // A list left out of the record prefills nothing; the form then sends an empty grid, which replaces (and for
        // tasks is refused). WEB-1 has no billing plan: the record says so with [].
        var values = Values(await ReadAsync(Web1Kernel()));

        Assert.Equal(JsonValueKind.Array, values.GetProperty("billingPlan").ValueKind);
        Assert.Empty(values.GetProperty("billingPlan").EnumerateArray());
    }

    private static JsonElement Member(JsonElement owner, string name)
    {
        Assert.True(owner.TryGetProperty(name, out var value), $"The project record must carry '{name}' (as project.update names it); it has {string.Join(", ", owner.EnumerateObject().Select(p => p.Name))}.");
        return value;
    }

    private static void AssertResource(JsonElement reference, Guid id, string name)
    {
        Assert.True(reference.ValueKind == JsonValueKind.Object, $"A resource on a record line is a reference {{ id, label }}, got {reference}.");
        Assert.Equal(id, Guid.Parse(reference.GetProperty("id").GetString()!));
        Assert.Equal(name, reference.GetProperty("label").GetString());
    }

    // --- J76 + J78: the Edit form submitted unchanged saves nothing -----------------------------------------------------

    [Fact]
    public async Task J76_J78_the_edit_prefill_sent_unchanged_is_accepted_and_saves_nothing()
    {
        // [SCENARIO] J78 through the record: what Villem's form sends when he opens Edit and submits without a change.
        var kernel = Web1Kernel();
        var update = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel));

        AssertCarriesEverything(update);
        AssertSavesNothing(kernel, update);
    }

    [Fact]
    public async Task J78_edit_unchanged_on_a_fixed_price_project_with_an_invoiced_line_is_not_locked()
    {
        // [SCENARIO] J78/J17: the lock is on changing F1, not on sending it as it is.
        var kernel = NewKernel(NewFix1(), InvoicePlan(Fix1, Nov30, "F1"));
        var update = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel, Fix1), Fix1);

        Assert.Equal(["F1", "F2"], (update.BillingPlan ?? []).Select(l => l.Code).ToArray());
        AssertSavesNothing(kernel, update, Fix1);
    }

    [Fact]
    public async Task J78_edit_unchanged_on_a_milestone_project_with_a_completed_milestone_is_not_locked()
    {
        var kernel = NewKernel(NewMs1(), Complete("M1", Nov12));
        var update = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel, Ms1), Ms1);

        Assert.Equal(["M1", "M2"], (update.BillingPlan ?? []).Select(l => l.Code).ToArray());
        AssertSavesNothing(kernel, update, Ms1);
    }

    [Fact]
    public async Task J78_edit_unchanged_with_entries_on_a_task_is_not_task_in_use()
    {
        // [SCENARIO] J78/J16: ANALYSIS has E1; sending it back unchanged removes nothing.
        var kernel = Web1Kernel(RecordE1());
        var update = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel));

        Assert.Contains(update.Tasks ?? [], t => t.Code == Analysis);
        AssertSavesNothing(kernel, update);
    }

    // --- J78 on the handler alone: every list and date as stored ----------------------------------------------------------

    [Fact]
    public void J78_update_with_every_list_and_date_as_stored_saves_nothing()
    {
        // New list and line instances with the same values: "nothing changed" is decided by value, not by reference.
        var kernel = Web1Kernel();

        AssertSavesNothing(kernel, AsStored(Project(kernel)!));
    }

    [Fact]
    public void J78_update_as_stored_with_an_invoiced_plan_line_and_a_completed_milestone_saves_nothing()
    {
        var fix = NewKernel(NewFix1(), InvoicePlan(Fix1, Nov30, "F1"));
        AssertSavesNothing(fix, AsStored(Project(fix, Fix1)!), Fix1);

        var ms = NewKernel(NewMs1(), Complete("M1", Nov12));
        AssertSavesNothing(ms, AsStored(Project(ms, Ms1)!), Ms1);
    }

    [Fact]
    public void J78_update_as_stored_with_entries_on_every_task_saves_nothing()
    {
        var kernel = Web1Kernel(RecordE1(), RecordE2(), RecordE4());

        AssertSavesNothing(kernel, AsStored(Project(kernel)!));
    }

    [Fact]
    public void J78_amounts_equal_in_value_at_another_scale_are_unchanged()
    {
        // [SCENARIO] J78: 30 is 30.00. An agent (or a form showing "30") sending the stored amounts without trailing zeros
        // changes nothing; a new version for it would be a change nobody made.
        var kernel = Web1Kernel();
        var stored = AsStored(Project(kernel)!);
        var rescaled = stored with
        {
            Budget = [.. stored.Budget!.Select(b => b with { Quantity = Trim(b.Quantity), UnitCost = Trim(b.UnitCost), UnitPrice = Trim(b.UnitPrice) })],
            ResourcePrices = [.. stored.ResourcePrices!.Select(p => p with { UnitPrice = Trim(p.UnitPrice) })],
        };
        Assert.Equal("30", rescaled.Budget![0].UnitCost.ToString(System.Globalization.CultureInfo.InvariantCulture));

        AssertSavesNothing(kernel, rescaled);
    }

    // --- J79: Add line adds to what exists ----------------------------------------------------------------------------

    [Fact]
    public async Task J79_edit_with_one_budget_line_added_keeps_the_others_and_adds_it_last()
    {
        // [SCENARIO] J79: Villem's case: open Edit, Add line under Budget, submit.
        var kernel = Web1Kernel();
        var before = Project(kernel)!;
        var edit = AsTheEditFormSendsIt(kernel, await ReadAsync(kernel));
        var review = new ProjectBudgetLine(Dev, R1, "Code review", 5m, 30.00m, 80.00m);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(edit with { Budget = [.. edit.Budget ?? [], review] }));

        Assert.True(result.Committed && result.Succeeded, KernelJson.Canonical(result.Errors));
        Assert.Equal(2L, Assert.Single(result.Records).Version);
        var after = Project(kernel)!;
        ProjectBudgetLine[] expected = [.. Web1Budget(), StatusMeetings(), review];
        Assert.Equal(Json(expected), Json(after.Budget));
        Assert.Equal((3090.00m, 7200.00m), (after.BudgetCost, after.BudgetValue));
        Assert.Equal(
            Json(new { before.Name, before.Tasks, before.BillingPlan, before.ResourcePrices, before.Dimensions, before.StartDate, before.EndDate }),
            Json(new { after.Name, after.Tasks, after.BillingPlan, after.ResourcePrices, after.Dimensions, after.StartDate, after.EndDate }));
    }

    // --- J80: the update form has the create form's headings ----------------------------------------------------------

    [Fact]
    public void J80_project_update_has_a_form_view_with_the_create_forms_section_titles()
    {
        // [SCENARIO] J80: "New project" shows Tasks, Budget, Billing plan and Prices and dimensions above its grids;
        // "Change project" showed bare grids because it had no view. Same rule: a designed form view, same sections.
        var views = NewKernel().Catalog.Views.Select(v => JsonElement.Parse(v)).ToArray();
        var create = Assert.Single(views, v => Str(v, "kind") == "form" && Str(v, "command") == "project.create");
        var update = Assert.Single(views, v => Str(v, "kind") == "form" && Str(v, "command") == "project.update");

        var titled = Sections(create).Where(s => s.TryGetProperty("title", out _)).ToArray();
        Assert.Equal(4, titled.Length);
        foreach (var section in titled)
        {
            var title = section.GetProperty("title");
            var match = Sections(update).SingleOrDefault(s => s.TryGetProperty("title", out var t) && t.GetProperty("en").GetString() == title.GetProperty("en").GetString());
            Assert.True(match.ValueKind == JsonValueKind.Object, $"Change project must have the section \"{title.GetProperty("en").GetString()}\".");
            Assert.Equal(title.GetProperty("et").GetString(), match.GetProperty("title").GetProperty("et").GetString());
            Assert.Equal(Fields(section), Fields(match));
        }

        Assert.Equal(
            ["Tasks", "Budget", "Billing plan", "Prices and dimensions"],
            Sections(update).Where(s => s.TryGetProperty("title", out _)).Select(s => s.GetProperty("title").GetProperty("en").GetString()).ToArray());
        Assert.Equal(["projectCode", "name", "startDate", "endDate"], Fields(Sections(update)[0]));
    }

    [Fact]
    public void J80_the_update_view_names_only_fields_of_project_update_and_not_the_expected_version()
    {
        // The web app drops a view that names a field the contract does not have; expectedVersion is sent, not shown.
        var update = Assert.Single(NewKernel().Catalog.Views.Select(v => JsonElement.Parse(v)), v => Str(v, "kind") == "form" && Str(v, "command") == "project.update");
        var named = Sections(update).SelectMany(Fields).ToArray();
        var members = Members(typeof(UpdateProject));

        Assert.All(named, f => Assert.Contains(f, members));
        Assert.Equal(named.Length, named.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("expectedVersion", named);
        foreach (var field in new[] { "projectCode", "name", "tasks", "budget", "billingPlan", "resourcePrices", "dimensions", "startDate", "endDate" })
        {
            Assert.Contains(field, named);
        }
    }

    private static JsonElement[] Sections(JsonElement view) =>
        view.TryGetProperty("sections", out var sections) ? [.. sections.EnumerateArray()] : [];

    private static string[] Fields(JsonElement section) => [.. section.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("field").GetString()!)];

    private static string? Str(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // --- helpers --------------------------------------------------------------------------------------------------------

    /// <summary>Every list and both dates of the stored project, as new instances; the current version.</summary>
    private static UpdateProject AsStored(ProjectState s) =>
        new(
            Id(),
            s.ProjectCode,
            s.Name,
            [.. s.Tasks.Select(t => t with { })],
            [.. s.Budget.Select(b => b with { })],
            [.. s.BillingPlan.Select(l => l with { })],
            [.. s.ResourcePrices.Select(p => p with { })],
            [.. s.Dimensions.Select(d => d with { })],
            new Optional<DateOnly?>(s.StartDate),
            new Optional<DateOnly?>(s.EndDate),
            s.Version);

    private static decimal Trim(decimal value) =>
        decimal.Parse(value.ToString("G29", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The command <i>Edit</i> builds against the current version must name every list and both dates, or "unchanged" proves nothing.</summary>
    private static void AssertCarriesEverything(UpdateProject update)
    {
        Assert.True(update.Tasks is { Count: > 0 }, "Edit must send the project's tasks (an empty grid is refused: project.tasks-required).");
        Assert.True(update.Budget is not null, "Edit must send the budget lines.");
        Assert.True(update.BillingPlan is not null, "Edit must send the billing plan.");
        Assert.True(update.ResourcePrices is not null, "Edit must send the resource prices.");
        Assert.True(update.Dimensions is not null, "Edit must send the dimensions.");
        Assert.True(update.StartDate is not null && update.EndDate is not null, "Edit must send both dates.");
        Assert.True(update.ExpectedVersion is not null, "Edit must send the version on screen.");
        Assert.Equal(3, update.Budget!.Count);
        Assert.Equal(((Guid?)R1, (Guid?)null), (update.Budget[0].ResourceId, update.Budget[2].ResourceId));
        Assert.Equal(R1, Assert.Single(update.ResourcePrices!).ResourceId);
        Assert.Equal(new DimensionValueRef(ProjectDimension, WebValue), Assert.Single(update.Dimensions!));
        Assert.Equal(((DateOnly?)Nov1, (DateOnly?)Dec31), (update.StartDate!.Value, update.EndDate!.Value));
    }

    /// <summary>Simulated and executed: accepted, no events, no record version, no data written, the state unchanged.</summary>
    private static void AssertSavesNothing(InMemoryKernel kernel, UpdateProject update, string code = Web1)
    {
        var state = Json(Project(kernel, code));
        var data = DataSnapshot(kernel);

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(update));
        Assert.True(simulated.Succeeded, "The simulation must accept the project as it is; got " + KernelJson.Canonical(simulated.Errors));
        Assert.Empty(simulated.Events);
        Assert.Empty(simulated.Records);

        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(update));
        Assert.True(executed.Committed && executed.Succeeded, "The project as it is must be accepted; got " + KernelJson.Canonical(executed.Errors));
        Assert.Empty(executed.Events);
        Assert.Empty(executed.Records);
        Assert.Equal(data, DataSnapshot(kernel));
        Assert.Equal(state, Json(Project(kernel, code)));
    }

    /// <summary>
    /// What the web app sends for the record's Edit action (records/recordModel.ts <c>prefillFor</c>, api/serialize.ts):
    /// <c>$self</c> is the record's id, <c>$version</c> its version, a field name copies the record's value (left out when
    /// the record has none); a copied line keeps only the command's line fields (a field the record line lacks is sent as
    /// null, as a blank cell is); a reference <c>{ id, label }</c> is sent as its id.
    /// </summary>
    private static UpdateProject AsTheEditFormSendsIt(InMemoryKernel kernel, RecordSnapshot snapshot, string id = Web1)
    {
        var edit = Assert.Single(ProjectRecord(kernel).Actions, a => a.Command == "project.update");
        var values = JsonNode.Parse(KernelJson.Serialize(snapshot.Values))!.AsObject();
        var command = new JsonObject { ["commandId"] = Id().ToString("D") };
        foreach (var (target, source) in edit.Prefill)
        {
            if (source == "$self")
            {
                command[target] = id;
            }
            else if (source == "$version")
            {
                command[target] = snapshot.Version;
            }
            else if (source.StartsWith('$') || source.StartsWith('='))
            {
                throw new Xunit.Sdk.XunitException($"Edit prefills '{target}' from '{source}', which an edit of the record as it is should not need.");
            }
            else if (values.TryGetPropertyValue(source, out var value) && value is not null)
            {
                command[target] = AsSent(value, LineMembers(target));
            }
        }

        return JsonSerializer.Deserialize<UpdateProject>(command.ToJsonString(), KernelJson.Options)
            ?? throw new Xunit.Sdk.XunitException("The Edit payload did not read as project.update.");
    }

    private static JsonNode? AsSent(JsonNode value, string[]? lineMembers) => value switch
    {
        JsonObject reference when reference.ContainsKey("id") && reference.ContainsKey("label") => reference["id"]?.DeepClone(),
        JsonArray lines when lineMembers is not null => new JsonArray([.. lines.Select(l => (JsonNode?)Line(Assert.IsType<JsonObject>(l), lineMembers))]),
        _ => value.DeepClone(),
    };

    private static JsonObject Line(JsonObject line, string[] members)
    {
        var sent = new JsonObject();
        foreach (var member in members)
        {
            sent[member] = line.TryGetPropertyValue(member, out var value) && value is not null ? AsSent(value, null) : null;
        }

        return sent;
    }

    /// <summary>The JSON member names of the line type of <c>project.update</c>'s list <paramref name="member"/>; null when it is not a list.</summary>
    private static string[]? LineMembers(string member)
    {
        var parameter = Constructor(typeof(UpdateProject)).GetParameters().SingleOrDefault(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name!) == member);
        var type = parameter?.ParameterType;
        if (type is null || !type.IsGenericType || type.GetGenericTypeDefinition() != typeof(IReadOnlyList<>))
        {
            return null;
        }

        return Members(type.GetGenericArguments()[0]);
    }

    private static string[] Members(Type record) =>
        [.. Constructor(record).GetParameters().Where(p => p.Name != nameof(Command.CommandId)).Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name!))];

    private static ConstructorInfo Constructor(Type record) => record.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
}
