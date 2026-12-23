using System.Text.Json;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Spec §1 and X62–X63: the scheduler module offers the schedule commands on the surfaces (never
/// schedule.record-run) and serves the schedule list, the schedule record and its runs.
/// </summary>
public sealed class SchedulerSurfaceTests
{
    private static readonly Dictionary<string, string> NoFilters = [];

    private static ModuleCatalog WithScheduler() => ModuleCatalog.Build([new ToyModule(), new SchedulerModule()]);

    private static ReadScope Scope(SchedulingKit kit) => new(Tenant, Company, kit.Kernel, kit.Kernel, kit.Kernel.Explainer());

    private static async Task<IReadOnlyList<object>> QueryAsync(SchedulingKit kit, string name, IReadOnlyDictionary<string, string>? filters = null)
    {
        var query = Assert.Single(kit.Catalog.Queries, q => q.Name == name);
        var page = await query.Read(Scope(kit), new QueryRequest(filters ?? NoFilters, null, 100), TestContext.Current.CancellationToken);
        return page.Rows;
    }

    [Fact]
    public void The_schedule_commands_are_kernel_commands_in_every_catalog_but_on_the_surfaces_only_with_the_scheduler_module()
    {
        // [SCENARIO] The runner relies on the schedule records and run streams existing in any catalog; the
        // surfaces offer them where the distribution installs the scheduler module.
        var bare = ModuleCatalog.Build([new ToyModule()]);
        Assert.Contains("schedule.create", bare.KernelCommands.Values);
        Assert.DoesNotContain("schedule.create", bare.SurfacedKernelCommands.Values);

        var surfaced = WithScheduler().SurfacedKernelCommands.Values.ToHashSet(StringComparer.Ordinal);
        Assert.Superset(new HashSet<string>(["schedule.create", "schedule.update", "schedule.pause", "schedule.resume"], StringComparer.Ordinal), surfaced);
    }

    [Fact]
    public void Record_run_is_never_on_a_surface()
    {
        // [SCENARIO] Only the scheduler records runs; on REST or MCP anyone with the scope could forge a run history.
        var catalog = WithScheduler();

        Assert.Contains("schedule.record-run", catalog.KernelCommands.Values);
        Assert.DoesNotContain("schedule.record-run", catalog.SurfacedKernelCommands.Values);
        Assert.DoesNotContain("schedule.record-run", catalog.Commands.Values);
    }

    [Fact]
    public void The_scheduler_registers_the_list_the_record_with_its_runs_and_the_list_view()
    {
        var catalog = WithScheduler();

        var record = Assert.Single(catalog.RecordReads, r => r.Entity == ScheduleReadNames.Schedule);
        Assert.Equal((Schedules.Category, typeof(ScheduleView), true), (record.Category, record.ViewType, record.History));
        var runs = Assert.Single(record.Related);
        Assert.Equal((ScheduleReadNames.RunList, "schedule"), (runs.Query, runs.Filter));
        Assert.Equal(
            new (string, string?, string?)[] { ("schedule.pause", "enabled", "true"), ("schedule.resume", "enabled", "false") },
            record.Actions.Select(a => (a.Command, a.WhenField, a.WhenEquals)).ToArray());

        Assert.Equal(typeof(ScheduleListRow), Assert.Single(catalog.Queries, q => q.Name == ScheduleReadNames.List).RowType);
        Assert.Equal(["schedule"], Assert.Single(catalog.Queries, q => q.Name == ScheduleReadNames.RunList).Filters);

        var view = JsonElement.Parse(Assert.Single(catalog.Views, v => v.Contains("\"schedule.list\"", StringComparison.Ordinal)));
        Assert.Equal(("grid", ScheduleReadNames.List), (view.GetProperty("kind").GetString(), view.GetProperty("query").GetString()));
    }

    [Fact]
    public async Task X62_the_schedule_list_shows_each_schedule_with_its_last_run()
    {
        var kit = new SchedulingKit().WithStandardSchedule();
        kit.TickAt(Nov(9, 16, 0, 30));

        var row = Assert.IsType<ScheduleListRow>(Assert.Single(await QueryAsync(kit, ScheduleReadNames.List)));

        Assert.Equal(
            new ScheduleListRow(Code, Code, "Nightly deposit", "toy.deposit", "0 17 * * 1-5", "Europe/Berlin", true, Person.Id, Nov(9, 16), "succeeded"),
            row);
    }

    [Fact]
    public async Task X62_a_schedule_that_never_ran_has_no_last_run()
    {
        var kit = new SchedulingKit().WithStandardSchedule();

        var row = Assert.IsType<ScheduleListRow>(Assert.Single(await QueryAsync(kit, ScheduleReadNames.List)));

        Assert.Null(row.LastRunAt);
        Assert.Null(row.LastOutcome);
    }

    [Fact]
    public async Task X63_the_schedule_record_shows_its_steps_principal_and_last_errors()
    {
        var kit = new SchedulingKit().Given(NewSchedule([DepositStep("ZZ")]));
        kit.TickAt(Nov(9, 16, 0, 30));
        var definition = Assert.Single(kit.Catalog.RecordReads, r => r.Entity == ScheduleReadNames.Schedule);

        var snapshot = await definition.Read(Scope(kit), Code, TestContext.Current.CancellationToken);

        Assert.NotNull(snapshot);
        Assert.Equal(Schedules.Record(Company, Code), snapshot.Stream);
        var view = Assert.IsType<ScheduleView>(snapshot.Values);
        Assert.Equal((Code, "Nightly deposit", true, Person.Id, (string?)null), (view.Code, view.Name, view.Enabled, view.RunAs, view.RunAsOnBehalfOf));
        var step = Assert.Single(view.Steps);
        Assert.Equal("toy.deposit", step.Command);
        Assert.True(JsonElement.DeepEquals(Json("""{"accountNo":"ZZ","amount":10}"""), Json(step.Arguments!)));
        Assert.Equal((Nov(9, 16), "refused"), (view.LastRunAt, view.LastOutcome));
        Assert.Contains("toy.account-not-found", view.LastErrors, StringComparison.Ordinal);
        Assert.Null(await definition.Read(Scope(kit), "no-such-schedule", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task X63_the_runs_of_a_schedule_are_listed_newest_first()
    {
        var kit = new SchedulingKit().WithStandardSchedule();
        kit.TickAt(Nov(11, 17)); // Mon and Tue one Missed record (decision 16), Wed succeeded

        var rows = (await QueryAsync(kit, ScheduleReadNames.RunList, new Dictionary<string, string> { ["schedule"] = Code })).Cast<ScheduleRunRow>().ToArray();

        Assert.Equal(
            new[] { (Nov(11, 16), "succeeded"), (Nov(9, 16), "missed") },
            rows.Select(r => (r.Occurrence, r.Outcome)).ToArray());
        Assert.All(rows, r => Assert.Equal(Code, r.Schedule));
        Assert.Equal(Schedules.PlanId(Tenant, Company, Code, Nov(11, 16)), rows[0].PlanId);
        Assert.Empty(await QueryAsync(kit, ScheduleReadNames.RunList, new Dictionary<string, string> { ["schedule"] = "other" }));
    }

    [Fact]
    public async Task X65_with_more_than_5000_runs_the_run_list_still_starts_with_the_newest()
    {
        // [SCENARIO] X65, decision 22: a per-minute schedule has 5000 runs after four days; the first page must hold
        // the newest runs, newest first, not the newest of the first 5000.
        const int total = 5_050;
        var kit = new SchedulingKit().Given(NewSchedule(recurrence: new Recurrence("* * * * *", "UTC")));
        var first = Monday10.AddMinutes(1);
        var refusal = ScheduleRunError.Of(new TypedError("toy.account-not-found", "No account."));
        for (var i = 0; i < total; i++)
        {
            var result = kit.Kernel.Execute(
                new CommandContext(Tenant, Company, ScheduleRunner.SystemActor),
                CommandPlan.Of(new RecordScheduleRun(Guid.NewGuid(), Code, first.AddMinutes(i), ScheduleRunOutcome.Refused, null, [refusal])));
            Assert.True(result.Succeeded, "Test setup: every run record must commit.");
        }

        var rows = (await QueryAsync(kit, ScheduleReadNames.RunList, new Dictionary<string, string> { ["schedule"] = Code })).Cast<ScheduleRunRow>().ToArray();

        Assert.Equal(100, rows.Length);
        Assert.Equal(Enumerable.Range(0, 100).Select(i => first.AddMinutes(total - 1 - i)).ToArray(), rows.Select(r => r.Occurrence).ToArray());
    }
}
