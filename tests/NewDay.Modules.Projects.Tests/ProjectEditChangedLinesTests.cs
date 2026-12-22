using System.Globalization;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Issue #360 items 2 and 3, the server half of an Edit that sends every list as stored (spec services §11, J75–J80, #352:
/// "Edit shows the project as it is"; J15: "nothing changed → nothing saved"; J12 names the checks of a budget line, a
/// resource price and a dimension). No spec row covers these yet; the scenarios, quoted for the PR:
/// <list type="bullet">
/// <item><b>PL1 (#360 item 2).</b> Given WEB-1 whose stored budget line 3 (DEV, resource R9, "Design review") and resource
/// price 2 (R9) name a resource that no longer exists, and whose dimension PROJECT = OLD names a value that no longer
/// exists. When Edit renames it to "Acme web shop 2026" and sends every list as stored (also with amounts written at
/// another scale, 40 for 40.00). Then the rename is accepted, version + 1, every list unchanged: "check only lines that
/// changed against the stored ones", so a stale reference the person never touched does not refuse the Edit.</item>
/// <item><b>PL2.</b> The same Edit without the rename saves nothing (J15), instead of being refused.</item>
/// <item><b>PL3.</b> A line that changed is checked as before: the R9 budget line with another quantity →
/// <c>resource.not-found</c> on <c>budget[2].resourceId</c>; a new budget line for an unknown R8 → <c>resource.not-found</c>
/// on <c>budget[3].resourceId</c> and nothing on the untouched <c>budget[2]</c>; R9's price changed →
/// <c>resource.not-found</c> on <c>resourcePrices[1].resourceId</c>, while R1's price changed with R9's untouched is
/// accepted; the dimension changed to PROJECT = NOPE → <c>dimension.value-not-found</c> on <c>dimensions…</c>, while a
/// dimension DEPT = SALES added next to the untouched PROJECT = OLD is accepted.</item>
/// <item><b>PL4 (#360 item 3).</b> Given WEB-1 with a PM budget line whose description is empty (""). Then its record shows
/// the description as "" (so the form can keep it); Edit sending it back as "" saves nothing, and a rename keeps it "".</item>
/// </list>
/// <para>
/// No command can make a stored reference stale today (resources and dimension values cannot be erased; the issue: "once
/// resources or dimension values can be blocked or erased"), so PL1–PL3 seed the stale project with
/// <see cref="InMemoryKernel.SeedRecord"/>, as if R9 and OLD had been erased since. Only the reading of "changed" that a
/// position and a value comparison agree on is used: lines are changed in place or added at the end, never reordered.
/// Each Edit is read back from its JSON, as the API reads a request, so no list is the stored instance.
/// </para>
/// </summary>
public sealed class ProjectEditChangedLinesTests
{
    private const string ProjectDimension = "PROJECT";
    private const string DeptDimension = "DEPT";
    private const string NewName = "Acme web shop 2026";

    /// <summary>A resource that no longer exists (never created here).</summary>
    private static readonly Guid R9 = new("00000000-0000-4000-8000-0000000000a9");

    /// <summary>Another unknown resource, for a new line.</summary>
    private static readonly Guid R8 = new("00000000-0000-4000-8000-0000000000a8");

    /// <summary>WEB-1's stored budget line 3: DEV, R9 "Design review", 4 × cost 40.00, price 90.00 (cost 160.00, value 360.00).</summary>
    private static ProjectBudgetLine StaleLine() => new(Dev, R9, "Design review", 4m, 40.00m, 90.00m);

    private static Command[] DimensionSetup() =>
    [
        new CreateDimension(Id(), ProjectDimension, "Project"),
        new CreateDimensionValue(Id(), ProjectDimension, "WEB", "Web shop"),
        new CreateDimension(Id(), DeptDimension, "Department"),
        new CreateDimensionValue(Id(), DeptDimension, "SALES", "Sales"),
    ];

    /// <summary>
    /// WEB-1 (R1's project price 85.00, dimension PROJECT = WEB), then seeded as stored before R9 and PROJECT = OLD were
    /// erased: budget [ANALYSIS R1, DEV R2, DEV R9], resource prices [R1 85.00, R9 85.00], dimensions [PROJECT = OLD].
    /// </summary>
    private static InMemoryKernel StaleKernel()
    {
        var kernel = NewKernel([.. DimensionSetup(), NewWeb1(resourcePrices: [new ProjectResourcePrice(R1, 85.00m)], dimensions: [new DimensionValueRef(ProjectDimension, "WEB")])]);
        var created = Project(kernel)!;
        kernel.SeedRecord(
            ProjectStreams.Project(Company, Web1),
            created with
            {
                Budget = [.. created.Budget, StaleLine()],
                ResourcePrices = [.. created.ResourcePrices, new ProjectResourcePrice(R9, 85.00m)],
                Dimensions = [new DimensionValueRef(ProjectDimension, "OLD")],
                BudgetCost = created.BudgetCost + 160.00m,
                BudgetValue = created.BudgetValue + 360.00m,
                Version = created.Version + 1,
            });
        var stale = Project(kernel)!;
        Assert.Equal(3, stale.Budget.Count);
        Assert.Equal(R9, stale.Budget[2].ResourceId);
        Assert.Equal([R1, R9], stale.ResourcePrices.Select(p => p.ResourceId).ToArray());
        Assert.Equal(created.Version + 1, stale.Version);
        return kernel;
    }

    // --- PL1–PL2: lines the person did not touch are not checked again ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PL1_a_rename_sending_every_list_as_stored_is_not_refused_for_references_it_did_not_touch(bool rescaled)
    {
        // [SCENARIO] PL1, #360 item 2: "an unchanged Edit would be refused because of a stale reference the person never
        // touched".
        var kernel = StaleKernel();
        var before = Project(kernel)!;

        var result = Try(kernel, Edit(kernel, e => (rescaled ? Rescaled(e) : e) with { Name = NewName }));

        Assert.True(result.Committed && result.Succeeded, "A rename must not be refused for lines it did not change; got " + Json(result.Errors));
        var after = Project(kernel)!;
        Assert.Equal((NewName, before.Version + 1), (after.Name, after.Version));
        Assert.Equal(Lists(before), Lists(after));
    }

    [Fact]
    public void PL2_the_edit_submitted_unchanged_saves_nothing_instead_of_being_refused()
    {
        // [SCENARIO] PL2 (J15 "nothing changed → nothing saved", J77 for the Edit form).
        var kernel = StaleKernel();
        var state = Json(Project(kernel));
        var data = DataSnapshot(kernel);

        var result = Try(kernel, Edit(kernel));

        Assert.True(result.Committed && result.Succeeded, "The project as it is must be accepted; got " + Json(result.Errors));
        Assert.Empty(result.Events);
        Assert.Empty(result.Records);
        Assert.Equal(data, DataSnapshot(kernel));
        Assert.Equal(state, Json(Project(kernel)));
    }

    // --- PL3: a line that changed is checked as before -----------------------------------------------------------------

    [Fact]
    public void PL3_the_r9_budget_line_changed_is_checked_and_refused_on_its_resource()
    {
        var kernel = StaleKernel();

        var result = Try(kernel, Edit(kernel, e => e with { Budget = [e.Budget![0], e.Budget[1], e.Budget[2] with { Quantity = 6m }] }));

        AssertError(result, ProjectErrors.ResourceNotFound, "budget[2].resourceId");
        Assert.Equal(4m, Project(kernel)!.Budget[2].Quantity);
    }

    [Fact]
    public void PL3_a_new_line_for_an_unknown_resource_is_refused_and_the_untouched_stale_line_is_not()
    {
        // [SCENARIO] PL3: the refusal names the line the person added, not the one they never touched.
        var kernel = StaleKernel();
        var added = new ProjectBudgetLine(Pm, R8, "Steering meetings", 6m, 30.00m, 0m);

        var result = Try(kernel, Edit(kernel, e => e with { Budget = [.. e.Budget!, added] }));

        AssertError(result, ProjectErrors.ResourceNotFound, "budget[3].resourceId");
        Assert.DoesNotContain(result.Errors, e => e.Field is not null && e.Field.StartsWith("budget[2]", StringComparison.Ordinal));
    }

    [Fact]
    public void PL3_r9s_price_changed_is_refused_on_its_resource()
    {
        var kernel = StaleKernel();

        var result = Try(kernel, Edit(kernel, e => e with { ResourcePrices = [e.ResourcePrices![0], e.ResourcePrices[1] with { UnitPrice = 95.00m }] }));

        AssertError(result, ProjectErrors.ResourceNotFound, "resourcePrices[1].resourceId");
    }

    [Fact]
    public void PL3_r1s_price_changed_with_r9s_untouched_is_accepted()
    {
        var kernel = StaleKernel();

        var result = Try(kernel, Edit(kernel, e => e with { ResourcePrices = [e.ResourcePrices![0] with { UnitPrice = 90.00m }, e.ResourcePrices[1]] }));

        Assert.True(result.Committed && result.Succeeded, "Only R1's price changed; R9's was not touched. Got " + Json(result.Errors));
        Assert.Equal([(R1, 90.00m), (R9, 85.00m)], Project(kernel)!.ResourcePrices.Select(p => (p.ResourceId, p.UnitPrice)).ToArray());
    }

    [Fact]
    public void PL3_the_dimension_changed_to_an_unknown_value_is_refused()
    {
        var kernel = StaleKernel();

        var result = Try(kernel, Edit(kernel, e => e with { Dimensions = [new DimensionValueRef(ProjectDimension, "NOPE")] }));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == FinanceErrors.DimensionValueNotFound && e.Field is not null && e.Field.StartsWith("dimensions", StringComparison.Ordinal));
    }

    [Fact]
    public void PL3_a_dimension_added_next_to_the_untouched_stale_one_is_accepted()
    {
        var kernel = StaleKernel();

        var result = Try(kernel, Edit(kernel, e => e with { Dimensions = [.. e.Dimensions!, new DimensionValueRef(DeptDimension, "SALES")] }));

        Assert.True(result.Committed && result.Succeeded, "DEPT = SALES exists; PROJECT = OLD was not touched. Got " + Json(result.Errors));
        Assert.Equal(
            [(DeptDimension, "SALES"), (ProjectDimension, "OLD")],
            Project(kernel)!.Dimensions.Select(d => (d.Dimension, d.Value)).OrderBy(d => d.Dimension, StringComparer.Ordinal).ToArray());
    }

    // --- PL4: a stored empty description -----------------------------------------------------------------------------

    [Fact]
    public async Task PL4_a_budget_line_stored_with_an_empty_description_reads_as_empty_goes_back_unchanged_and_survives_a_rename()
    {
        // [SCENARIO] PL4, #360 item 3, the server half: the record gives "" (not null, not left out), so the form can send it
        // back; sent back, it is the stored line and nothing changes; a rename keeps it.
        var kernel = NewKernel(NewWeb1() with { Budget = [.. Web1Budget(), new ProjectBudgetLine(Pm, null, "", 10m, 30.00m, 0m)] });
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());
        var snapshot = await Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == ProjectReadNames.Project).Read(scope, Web1, Ct);
        Assert.NotNull(snapshot);
        var budget = JsonElement.Parse(KernelJson.Serialize(snapshot.Values)).GetProperty("budget").EnumerateArray().ToArray();
        Assert.Equal(3, budget.Length);
        Assert.True(budget[2].TryGetProperty("description", out var description), "The record's PM budget line must carry its description.");
        Assert.Equal(JsonValueKind.String, description.ValueKind);
        Assert.Equal("", description.GetString());

        var data = DataSnapshot(kernel);
        var unchanged = Try(kernel, Edit(kernel));
        Assert.True(unchanged.Committed && unchanged.Succeeded, Json(unchanged.Errors));
        Assert.Empty(unchanged.Events);
        Assert.Equal(data, DataSnapshot(kernel));

        var renamed = Try(kernel, Edit(kernel, e => e with { Name = NewName }));
        Assert.True(renamed.Committed && renamed.Succeeded, Json(renamed.Errors));
        Assert.Equal(["Analysis", "Development", ""], Project(kernel)!.Budget.Select(l => l.Description).ToArray());
    }

    // --- helpers -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// What the Edit form sends for WEB-1 as stored (J76/J77): every list and both dates as they are and the version on
    /// screen, with <paramref name="change"/> applied; then read back from its JSON as the API reads the request.
    /// </summary>
    private static UpdateProject Edit(InMemoryKernel kernel, Func<UpdateProject, UpdateProject>? change = null)
    {
        var s = Project(kernel)!;
        var edit = new UpdateProject(Id(), Web1, s.Name, s.Tasks, s.Budget, s.BillingPlan, s.ResourcePrices, s.Dimensions, Optional.Of(s.StartDate), Optional.Of(s.EndDate), s.Version);
        var sent = change is null ? edit : change(edit);
        return JsonSerializer.Deserialize<UpdateProject>(KernelJson.Serialize(sent), KernelJson.Options)
            ?? throw new Xunit.Sdk.XunitException("The Edit did not read back as project.update.");
    }

    /// <summary>The same values at another scale (49.9 for 49.90): unchanged in value (J78).</summary>
    private static UpdateProject Rescaled(UpdateProject edit) => edit with
    {
        Budget = [.. edit.Budget!.Select(l => l with { Quantity = Trim(l.Quantity), UnitCost = Trim(l.UnitCost), UnitPrice = Trim(l.UnitPrice) })],
        ResourcePrices = [.. edit.ResourcePrices!.Select(p => p with { UnitPrice = Trim(p.UnitPrice) })],
    };

    private static decimal Trim(decimal value) => decimal.Parse(value.ToString("G29", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static string Lists(ProjectState state) =>
        Json(new { state.Tasks, state.Budget, state.BillingPlan, state.ResourcePrices, state.Dimensions, state.StartDate, state.EndDate, state.BudgetCost, state.BudgetValue });

    /// <summary>Simulates, then executes; both must give the same errors and events, and the simulation writes nothing.</summary>
    private static ExecutionResult Try(InMemoryKernel kernel, Command command)
    {
        var before = DataSnapshot(kernel);
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(before, DataSnapshot(kernel));
        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
        Assert.Equal(Json(simulated.Events.Select(e => e.Event).ToArray()), Json(executed.Events.Select(e => e.Event).ToArray()));
        return executed;
    }
}
