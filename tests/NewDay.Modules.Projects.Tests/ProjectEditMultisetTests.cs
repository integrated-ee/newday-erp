using System.Globalization;
using System.Text.Json;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Issue #360 item 2, review M1 of PR #836: <c>project.update</c> checks only the lines that changed, and a sent line is
/// unchanged when it equals in value a stored line that no earlier sent line has matched (each stored line matches at most
/// one sent line; ADR 0061). PL1–PL4 (<see cref="ProjectEditChangedLinesTests"/>) change lines in place or add them at the
/// end, where a comparison by position and one by value agree. These scenarios are where they differ, and where the rules
/// over a whole list still hold for lines that did not change:
/// <list type="bullet">
/// <item><b>PL5.</b> Given WEB-1 stored with budget [ANALYSIS R1, DEV R2, DEV R9 "Design review"], R9 erased since. When
/// Edit sends the budget as stored plus a copy of the R9 line. Then it is refused <c>resource.not-found</c> on
/// <c>budget[3].resourceId</c>, and nothing names <c>budget[2]</c>: the stored R9 line matches one sent line, so the copy
/// is a new line and is checked.</item>
/// <item><b>PL6.</b> When Edit sends the budget reordered, the R9 line first, and renames the ANALYSIS line. Then it is
/// accepted (version + 1, the budget in the order sent, the totals unchanged): the R9 line is the stored one, moved.</item>
/// <item><b>PL7.</b> When Edit removes budget[0] (ANALYSIS R1). Then it is accepted (version + 1, budget [DEV R2, DEV R9],
/// the totals without the ANALYSIS line): the R9 line, now budget[1], is still the stored one.</item>
/// <item><b>PL8.</b> Given dimensions [PROJECT = OLD] stored, OLD erased since. When Edit sends [PROJECT = WEB,
/// PROJECT = OLD] or [PROJECT = OLD, PROJECT = OLD]. Then both are refused <c>dimension.set-duplicate-dimension</c> on
/// <c>dimensions[1]</c> and nothing else: "a dimension once" is a rule over the whole set, checked also when the entry it
/// names is the stored one (the first case), while the stored OLD itself is not checked again (the second).</item>
/// <item><b>PL9 (property).</b> For a random stored budget, some lines naming resources that no longer exist, and a sent
/// budget derived from it by moving, removing, copying, changing and rewriting lines at another scale: the Edit is refused
/// exactly when some line naming a missing resource is sent more often than it is stored (a copy, or a changed line), with
/// <c>resource.not-found</c> on exactly those lines beyond the stored count, in the order sent; otherwise it is accepted
/// and the budget is the one sent (nothing saved when it is the stored one). Simulate equals execute.</item>
/// <item><b>PL10 (property).</b> The same for the dimensions, values of which no longer exist: refused exactly when a
/// dimension is sent twice (<c>dimension.set-duplicate-dimension</c> on each later entry, whether it changed or not) or a
/// missing value is sent more often than it is stored (<c>dimension.value-not-found</c> on the first entry of its
/// dimension beyond the stored count).</item>
/// </list>
/// <para>
/// No command can make a stored reference stale today, so the stale project is seeded with
/// <see cref="InMemoryKernel.SeedRecord"/>, as in PL1–PL3. Each Edit is read back from its JSON, as the API reads a request,
/// so no list is the stored instance. The property oracles count equal lines member by member (40 = 40.00); they do not
/// call the handler's matching.
/// </para>
/// </summary>
public sealed class ProjectEditMultisetTests
{
    private const string ProjectDimension = "PROJECT";
    private const string DeptDimension = "DEPT";
    private const string AreaDimension = "AREA";

    /// <summary>A resource that no longer exists (never created here).</summary>
    private static readonly Guid R9 = new("00000000-0000-4000-8000-0000000000a9");

    /// <summary>Another resource that no longer exists.</summary>
    private static readonly Guid R7 = new("00000000-0000-4000-8000-0000000000a7");

    /// <summary>The resources a generated budget line may name: R1, R2, none, and the missing R9 and R7.</summary>
    private static readonly Guid?[] ResourcePool = [R1, R2, null, R9, R7];

    private static readonly string[] TaskPool = [Analysis, Dev, Pm];

    /// <summary>
    /// The dimension values a generated set may hold. PROJECT = OLD, PROJECT = GONE, DEPT = X and AREA = PAST do not exist
    /// (seeded as if erased since); the others do.
    /// </summary>
    private static readonly DimensionValueRef[] DimensionPool =
    [
        new(ProjectDimension, "WEB"),
        new(ProjectDimension, "APP"),
        new(ProjectDimension, "OLD"),
        new(ProjectDimension, "GONE"),
        new(DeptDimension, "SALES"),
        new(DeptDimension, "OPS"),
        new(DeptDimension, "X"),
        new(AreaDimension, "NORTH"),
        new(AreaDimension, "PAST"),
    ];

    private static readonly HashSet<(string, string)> MissingValues =
    [
        (ProjectDimension, "OLD"),
        (ProjectDimension, "GONE"),
        (DeptDimension, "X"),
        (AreaDimension, "PAST"),
    ];

    /// <summary>WEB-1's stored budget line 3: DEV, R9 "Design review", 4 × cost 40.00, price 90.00 (cost 160.00, value 360.00).</summary>
    private static ProjectBudgetLine StaleLine() => new(Dev, R9, "Design review", 4m, 40.00m, 90.00m);

    private static Command[] DimensionSetup() =>
    [
        new CreateDimension(Id(), ProjectDimension, "Project"),
        new CreateDimensionValue(Id(), ProjectDimension, "WEB", "Web shop"),
        new CreateDimensionValue(Id(), ProjectDimension, "APP", "Mobile app"),
        new CreateDimension(Id(), DeptDimension, "Department"),
        new CreateDimensionValue(Id(), DeptDimension, "SALES", "Sales"),
        new CreateDimensionValue(Id(), DeptDimension, "OPS", "Operations"),
        new CreateDimension(Id(), AreaDimension, "Area"),
        new CreateDimensionValue(Id(), AreaDimension, "NORTH", "North"),
    ];

    /// <summary>WEB-1 created valid (R1's price 85.00, PROJECT = WEB), before anything is seeded over it.</summary>
    private static InMemoryKernel BaseKernel() =>
        NewKernel([.. DimensionSetup(), NewWeb1(resourcePrices: [new ProjectResourcePrice(R1, 85.00m)], dimensions: [new DimensionValueRef(ProjectDimension, "WEB")])]);

    /// <summary>
    /// Seeds WEB-1 as stored before R9 and the missing values were erased: the given budget, resource prices
    /// [R1 85.00, R9 85.00] and dimensions, with the budget's totals; a new version.
    /// </summary>
    private static ProjectState Seed(InMemoryKernel kernel, IReadOnlyList<ProjectBudgetLine> budget, IReadOnlyList<DimensionValueRef> dimensions)
    {
        var current = Project(kernel)!;
        kernel.SeedRecord(
            ProjectStreams.Project(Company, Web1),
            current with
            {
                Budget = [.. budget],
                ResourcePrices = [new ProjectResourcePrice(R1, 85.00m), new ProjectResourcePrice(R9, 85.00m)],
                Dimensions = [.. dimensions],
                BudgetCost = budget.Sum(l => decimal.Round(l.Quantity * l.UnitCost, 2, MidpointRounding.AwayFromZero)),
                BudgetValue = budget.Sum(l => decimal.Round(l.Quantity * l.UnitPrice, 2, MidpointRounding.AwayFromZero)),
                Version = current.Version + 1,
            });
        var stored = Project(kernel)!;
        Assert.Equal(budget.Count, stored.Budget.Count);
        Assert.Equal(current.Version + 1, stored.Version);
        return stored;
    }

    /// <summary>The stale WEB-1 of PL1–PL3: budget [ANALYSIS R1, DEV R2, DEV R9], prices [R1, R9], dimensions [PROJECT = OLD].</summary>
    private static InMemoryKernel StaleKernel()
    {
        var kernel = BaseKernel();
        Seed(kernel, [.. Web1Budget(), StaleLine()], [new DimensionValueRef(ProjectDimension, "OLD")]);
        return kernel;
    }

    // --- PL5–PL7: the budget matched by value, not by position ------------------------------------------------------------

    [Fact]
    public void PL5_a_copy_of_the_stale_line_is_a_new_line_and_is_checked()
    {
        // [SCENARIO] PL5: each stored line matches at most one sent line; the second R9 line has none left to match.
        var kernel = StaleKernel();
        var before = Json(Project(kernel));

        var result = Try(kernel, Edit(kernel, e => e with { Budget = [.. e.Budget!, StaleLine()] }));

        Assert.False(result.Committed, "A copy of a line naming a resource that no longer exists is a new line; it must be checked.");
        Assert.Equal([(ProjectErrors.ResourceNotFound, (string?)"budget[3].resourceId")], result.Errors.Select(e => (e.Code, e.Field)).ToArray());
        Assert.Equal(before, Json(Project(kernel)));
    }

    [Fact]
    public void PL6_the_stale_line_moved_first_with_another_line_renamed_is_accepted()
    {
        // [SCENARIO] PL6: by position, budget[0] would be "changed" (R9 where ANALYSIS R1 was) and refused.
        var kernel = StaleKernel();
        var before = Project(kernel)!;

        var result = Try(kernel, Edit(kernel, e => e with { Budget = [e.Budget![2], e.Budget[0] with { Description = "Requirements analysis" }, e.Budget[1]] }));

        Assert.True(result.Committed && result.Succeeded, "The R9 line is the stored one, moved; only the ANALYSIS line changed. Got " + Json(result.Errors));
        var after = Project(kernel)!;
        Assert.Equal(before.Version + 1, after.Version);
        Assert.Equal(
            Json(new[] { StaleLine(), Web1Budget()[0] with { Description = "Requirements analysis" }, Web1Budget()[1] }),
            Json(after.Budget));
        Assert.Equal((before.BudgetCost, before.BudgetValue), (after.BudgetCost, after.BudgetValue));
    }

    [Fact]
    public void PL7_the_first_line_removed_leaves_the_stale_line_unchecked_and_is_accepted()
    {
        // [SCENARIO] PL7: by position, the R9 line (now budget[1]) would be compared with the stored DEV R2 line and refused.
        var kernel = StaleKernel();
        var before = Project(kernel)!;
        Assert.Equal((2800.00m, 7160.00m), (before.BudgetCost, before.BudgetValue));

        var result = Try(kernel, Edit(kernel, e => e with { Budget = [e.Budget![1], e.Budget[2]] }));

        Assert.True(result.Committed && result.Succeeded, "Removing a line before the R9 line does not change the R9 line. Got " + Json(result.Errors));
        var after = Project(kernel)!;
        Assert.Equal(before.Version + 1, after.Version);
        Assert.Equal(Json(new[] { Web1Budget()[1], StaleLine() }), Json(after.Budget));
        Assert.Equal((2200.00m, 5560.00m), (after.BudgetCost, after.BudgetValue));
    }

    // --- PL8: a dimension once, whichever entry changed --------------------------------------------------------------------

    [Theory]
    [InlineData("WEB")]
    [InlineData("OLD")]
    public void PL8_a_dimension_sent_twice_is_refused_on_the_later_entry_also_when_that_entry_is_the_stored_one(string first)
    {
        // [SCENARIO] PL8: [PROJECT = WEB, PROJECT = OLD] (the later entry is the stored one, unchanged) and
        // [PROJECT = OLD, PROJECT = OLD] (the first is the stored one; the stale OLD there is not checked again).
        var kernel = StaleKernel();
        var before = Json(Project(kernel));

        var result = Try(kernel, Edit(kernel, e => e with { Dimensions = [new DimensionValueRef(ProjectDimension, first), new DimensionValueRef(ProjectDimension, "OLD")] }));

        Assert.False(result.Committed, $"PROJECT is given twice ([PROJECT = {first}, PROJECT = OLD]); a set takes a dimension once.");
        Assert.Equal([(FinanceErrors.DimensionSetDuplicateDimension, (string?)"dimensions[1]")], result.Errors.Select(e => (e.Code, e.Field)).ToArray());
        Assert.Equal(before, Json(Project(kernel)));
    }

    // --- PL9–PL10: properties --------------------------------------------------------------------------------------------

    /// <summary>One step from the stored list towards the one sent.</summary>
    private enum StepKind
    {
        /// <summary>Moves the entry at <c>At</c> to <c>To</c>.</summary>
        Move,

        /// <summary>Removes the entry at <c>At</c>.</summary>
        Remove,

        /// <summary>Inserts a copy of the entry at <c>At</c> at <c>To</c>.</summary>
        Copy,

        /// <summary>Changes a member of the entry at <c>At</c> (which one and to what: <c>Pick</c>).</summary>
        Change,

        /// <summary>Writes the amounts of the entry at <c>At</c> at another scale (40.00 as 40): no change in value.</summary>
        Rescale,
    }

    private sealed record Step(StepKind Kind, int At, int To, int Pick)
    {
        public override string ToString() => FormattableString.Invariant($"{Kind}({At},{To},{Pick})");
    }

    private static readonly Gen<Step> StepGen =
        Gen.Select(Gen.Enum<StepKind>(), Gen.Int[0, 11], Gen.Int[0, 11], Gen.Int[0, 59], (kind, at, to, pick) => new Step(kind, at, to, pick));

    private sealed record BudgetSample(ProjectBudgetLine[] Stored, Step[] Steps)
    {
        public override string ToString() => $"stored [{string.Join("; ", Stored.Select(Show))}], steps [{string.Join(", ", Steps.Select(s => s.ToString()))}]";
    }

    private sealed record DimensionSample(DimensionValueRef[] Stored, Step[] Steps)
    {
        public override string ToString() => $"stored [{string.Join(", ", Stored.Select(Show))}], steps [{string.Join(", ", Steps.Select(s => s.ToString()))}]";
    }

    /// <summary>A budget line of small pools, so stored lines repeat and generated changes often meet stored values.</summary>
    private static readonly Gen<ProjectBudgetLine> LineGen =
        Gen.Select(
            Gen.OneOf(TaskPool),
            Gen.OneOf(ResourcePool),
            Gen.OneOf("Design review", "Development", ""),
            Gen.OneOf(1m, 4m, 6.5m, 20m),
            Gen.OneOf(0m, 30.00m, 40.00m),
            Gen.OneOf(0m, 90.00m, 65.5m),
            (task, resource, description, quantity, cost, price) => new ProjectBudgetLine(task, resource, description, quantity, cost, price));

    private static readonly Gen<BudgetSample> BudgetSampleGen =
        Gen.Select(LineGen.Array[1, 5], StepGen.Array[0, 6], (stored, steps) => new BudgetSample(stored, steps));

    /// <summary>A stored set: at most one value per dimension (the first pick of each), in the order picked.</summary>
    private static readonly Gen<DimensionSample> DimensionSampleGen =
        Gen.Select(Gen.Int[0, DimensionPool.Length - 1].Array[1, 5], StepGen.Array[0, 6], (picks, steps) =>
            new DimensionSample([.. picks.Select(p => DimensionPool[p]).DistinctBy(d => d.Dimension, StringComparer.Ordinal)], steps));

    [Fact]
    public void PL9_a_budget_is_refused_exactly_when_a_line_naming_a_missing_resource_is_sent_more_often_than_it_is_stored()
    {
        // [PROPERTY] PL9 (#360 item 2): only lines that changed are checked; a moved, kept or rescaled stored line is not,
        // and a copy or a changed line is.
        var kernel = BaseKernel();
        BudgetSampleGen.Sample(
            sample =>
            {
                var stored = Seed(kernel, sample.Stored, [new DimensionValueRef(ProjectDimension, "OLD")]);
                var sent = Derive(stored.Budget, sample.Steps, ChangeLine, RescaleLine);
                var data = DataSnapshot(kernel);

                var result = Try(kernel, Edit(kernel, e => e with { Budget = sent }));

                var expected = sent
                    .Select((line, i) => (line, i))
                    .Where(x => Missing(x.line) && Beyond(sent, x.i, stored.Budget, SameLine))
                    .Select(x => (ProjectErrors.ResourceNotFound, (string?)FormattableString.Invariant($"budget[{x.i}].resourceId")))
                    .ToArray();
                AssertOutcome(kernel, stored, result, expected, data, after => SameList(after.Budget, sent, SameLine), SameList(stored.Budget, sent, SameLine));
            },
            iter: 250,
            threads: 1,
            print: s => s.ToString());
    }

    [Fact]
    public void PL10_dimensions_are_refused_exactly_when_a_dimension_is_sent_twice_or_a_missing_value_more_often_than_stored()
    {
        // [PROPERTY] PL10 (#360 item 2): "a dimension once" holds for the whole set; a missing value is checked only when sent
        // more often than stored. Resolve names the first entry of a dimension by its value and every later one as a duplicate.
        var kernel = BaseKernel();
        DimensionSampleGen.Sample(
            sample =>
            {
                var stored = Seed(kernel, [.. Web1Budget(), StaleLine()], sample.Stored);
                var sent = Derive(stored.Dimensions, sample.Steps, ChangeDimension, d => d with { });
                var data = DataSnapshot(kernel);

                var result = Try(kernel, Edit(kernel, e => e with { Dimensions = sent }));

                var seen = new HashSet<string>(StringComparer.Ordinal);
                var expected = new List<(string, string?)>();
                for (var i = 0; i < sent.Count; i++)
                {
                    var field = FormattableString.Invariant($"dimensions[{i}]");
                    if (!seen.Add(sent[i].Dimension))
                    {
                        expected.Add((FinanceErrors.DimensionSetDuplicateDimension, field));
                    }
                    else if (MissingValues.Contains((sent[i].Dimension, sent[i].Value)) && Beyond(sent, i, stored.Dimensions, SameDimension))
                    {
                        expected.Add((FinanceErrors.DimensionValueNotFound, field));
                    }
                }

                AssertOutcome(kernel, stored, result, [.. expected], data, after => SameList(after.Dimensions, sent, SameDimension), SameList(stored.Dimensions, sent, SameDimension));
            },
            iter: 250,
            threads: 1,
            print: s => s.ToString());
    }

    /// <summary>
    /// Refused with exactly <paramref name="expected"/> (code and field) and nothing written; or, with nothing expected,
    /// accepted with the list as sent: nothing saved when it is the stored one (J15), else version + 1.
    /// </summary>
    private static void AssertOutcome(
        InMemoryKernel kernel,
        ProjectState stored,
        ExecutionResult result,
        (string Code, string? Field)[] expected,
        string data,
        Func<ProjectState, bool> holdsSent,
        bool unchanged)
    {
        Assert.Equal(Json(ByField(expected)), Json(ByField(result.Errors.Select(e => (e.Code, e.Field)))));
        if (expected.Length > 0)
        {
            Assert.False(result.Committed);
            Assert.Equal(data, DataSnapshot(kernel));
            Assert.Equal(Json(stored), Json(Project(kernel)));
            return;
        }

        Assert.True(result.Committed && result.Succeeded, "Expected the Edit to be accepted; got " + Json(result.Errors));
        var after = Project(kernel)!;
        Assert.True(holdsSent(after), "The project must hold the list as sent.");
        if (unchanged)
        {
            Assert.Empty(result.Events);
            Assert.Equal(data, DataSnapshot(kernel));
            Assert.Equal(stored.Version, after.Version);
        }
        else
        {
            Assert.Equal(stored.Version + 1, after.Version);
        }
    }

    private static (string Code, string? Field)[] ByField(IEnumerable<(string Code, string? Field)> errors) =>
        [.. errors.OrderBy(e => e.Field, StringComparer.Ordinal).ThenBy(e => e.Code, StringComparer.Ordinal)];

    /// <summary>The list an Edit sends: the stored list with <paramref name="steps"/> applied in order (a step on an empty list does nothing).</summary>
    private static List<T> Derive<T>(IReadOnlyList<T> stored, IEnumerable<Step> steps, Func<T, int, T> change, Func<T, T> rescale)
    {
        var list = stored.ToList();
        foreach (var step in steps)
        {
            if (list.Count == 0)
            {
                continue;
            }

            var at = step.At % list.Count;
            switch (step.Kind)
            {
                case StepKind.Move:
                    var moved = list[at];
                    list.RemoveAt(at);
                    list.Insert(step.To % (list.Count + 1), moved);
                    break;
                case StepKind.Remove:
                    list.RemoveAt(at);
                    break;
                case StepKind.Copy:
                    list.Insert(step.To % (list.Count + 1), list[at]);
                    break;
                case StepKind.Change:
                    list[at] = change(list[at], step.Pick);
                    break;
                default:
                    list[at] = rescale(list[at]);
                    break;
            }
        }

        return list;
    }

    /// <summary>Another value in one member: quantity, description, unit price, resource or task.</summary>
    private static ProjectBudgetLine ChangeLine(ProjectBudgetLine line, int pick) => (pick % 5) switch
    {
        0 => line with { Quantity = line.Quantity + 1m },
        1 => line with { Description = line.Description + " (changed)" },
        2 => line with { UnitPrice = line.UnitPrice + 5.00m },
        3 => line with { ResourceId = ResourcePool[(Array.IndexOf(ResourcePool, line.ResourceId) + 1 + (pick / 5 % (ResourcePool.Length - 1))) % ResourcePool.Length] },
        _ => line with { TaskCode = TaskPool[(Array.IndexOf(TaskPool, line.TaskCode) + 1) % TaskPool.Length] },
    };

    /// <summary>The same line with its amounts written at another scale (40.00 as 40, 4 as 4.00).</summary>
    private static ProjectBudgetLine RescaleLine(ProjectBudgetLine line) =>
        line with { Quantity = OtherScale(line.Quantity), UnitCost = OtherScale(line.UnitCost), UnitPrice = OtherScale(line.UnitPrice) };

    private static decimal OtherScale(decimal value) =>
        value.Scale > 0 ? decimal.Parse(value.ToString("G29", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) : value + 0.00m;

    /// <summary>Another entry of the pool (possibly of another dimension, which may make a dimension appear twice).</summary>
    private static DimensionValueRef ChangeDimension(DimensionValueRef entry, int pick)
    {
        var next = DimensionPool[pick % DimensionPool.Length];
        return SameDimension(next, entry) ? DimensionPool[(pick + 1) % DimensionPool.Length] : next;
    }

    private static bool Missing(ProjectBudgetLine line) => line.ResourceId == R9 || line.ResourceId == R7;

    /// <summary>Equal in value, member by member: 40 = 40.00.</summary>
    private static bool SameLine(ProjectBudgetLine a, ProjectBudgetLine b) =>
        a.TaskCode == b.TaskCode && a.ResourceId == b.ResourceId && a.Description == b.Description
        && a.Quantity == b.Quantity && a.UnitCost == b.UnitCost && a.UnitPrice == b.UnitPrice;

    private static bool SameDimension(DimensionValueRef a, DimensionValueRef b) => a.Dimension == b.Dimension && a.Value == b.Value;

    private static bool SameList<T>(IReadOnlyList<T> a, IReadOnlyList<T> b, Func<T, T, bool> same) => a.Count == b.Count && a.Zip(b).All(p => same(p.First, p.Second));

    /// <summary>
    /// Whether <paramref name="sent"/>[<paramref name="i"/>] is an entry beyond what is stored: more entries equal to it in
    /// <c>sent[0..i]</c> than stored entries equal to it. Each stored entry stands for one sent entry, the first ones sent.
    /// </summary>
    private static bool Beyond<T>(IReadOnlyList<T> sent, int i, IReadOnlyList<T> stored, Func<T, T, bool> same) =>
        sent.Take(i + 1).Count(x => same(x, sent[i])) > stored.Count(x => same(x, sent[i]));

    private static string Show(ProjectBudgetLine l) => FormattableString.Invariant(
        $"{l.TaskCode} {(l.ResourceId == R1 ? "R1" : l.ResourceId == R2 ? "R2" : l.ResourceId == R9 ? "R9" : l.ResourceId == R7 ? "R7" : "-")} '{l.Description}' {l.Quantity}x{l.UnitCost}/{l.UnitPrice}");

    private static string Show(DimensionValueRef d) => d.Dimension + "=" + d.Value;

    // --- helpers ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What the Edit form sends for WEB-1 as stored (J76/J77): every list and both dates as they are and the version on
    /// screen, with <paramref name="change"/> applied; then read back from its JSON as the API reads the request.
    /// </summary>
    private static UpdateProject Edit(InMemoryKernel kernel, Func<UpdateProject, UpdateProject> change)
    {
        var s = Project(kernel)!;
        var edit = new UpdateProject(Id(), Web1, s.Name, s.Tasks, s.Budget, s.BillingPlan, s.ResourcePrices, s.Dimensions, Optional.Of(s.StartDate), Optional.Of(s.EndDate), s.Version);
        return JsonSerializer.Deserialize<UpdateProject>(KernelJson.Serialize(change(edit)), KernelJson.Options)
            ?? throw new Xunit.Sdk.XunitException("The Edit did not read back as project.update.");
    }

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
