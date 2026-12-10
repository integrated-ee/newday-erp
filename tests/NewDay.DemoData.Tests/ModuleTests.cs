using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The module plug-in API (docs/specs/demo-data.md 4.2; the shape is SCENARIOS.md's choices 1–4): DD21 with a test
/// scenario version, DD70 (an add-on changes no other module's plans), DD71 (module set errors) and DD72 (the actor
/// table binds modules too). On <c>memory</c>, against the shared small run.
/// </summary>
[Collection(SmallRunGroup.Name)]
public sealed class ModuleTests(SmallRunFixture fixture)
{
    private RecordedRun Baseline => fixture.Run.AssertComplete();

    private static Func<DemoRunSettings, DemoRunSettings> With(params object[] entries) => s =>
    {
        var catalog = DemoCatalog.Default;
        foreach (var entry in entries)
        {
            catalog = entry switch
            {
                IDemoModule m => catalog.With(m),
                IDemoScenario sc => catalog.With(sc),
                _ => throw new ArgumentException("Not a module or scenario.", nameof(entries)),
            };
        }

        return s with { Catalog = catalog };
    };

    [Fact]
    public void The_default_catalog_has_projects_company_2_and_its_nine_building_blocks()
    {
        // 4.2 as amended by invoice-line-person-names (#508): projects-company@2 = company, parties, people@2 (roles), crm,
        // projects@2 (the name override), contracts, bank, payroll, month-end.
        var scenario = DemoCatalog.Default.Scenario("projects-company@2");
        Assert.Equal(("projects-company", 2), (scenario.Code, scenario.Version));
        Assert.Equal(
            new[] { "bank@1", "company@1", "contracts@1", "crm@1", "month-end@1", "parties@1", "payroll@1", "people@2", "projects@2" },
            scenario.Modules.Order(StringComparer.Ordinal).ToArray());
        Assert.All(scenario.Modules, m => Assert.Contains(DemoCatalog.Default.Modules, x => $"{x.Code}@{x.Version}" == m));
        Assert.All(Baseline.Plans, p => Assert.Contains(p.Module, scenario.Modules));
    }

    [Fact]
    public async Task DD21_the_same_company_with_another_scenario_version_is_refused_naming_scenario()
    {
        // [SCENARIO] DD21, third case: projects-company@3 is a test version registered in the catalog (#508 shipped @2).
        var target = new MemoryTarget();
        var created = await Demo.RunAsync(Demo.SmallRun(), target, TodayTests.CancelAfterFirstPlan(out var cancel), cancellationToken: cancel.Token);
        Assert.NotEmpty(created.Committed);
        var before = Counts.Of(target.Kernel);

        var run = await Demo.RunAsync(
            Demo.SmallRun() with { Scenario = "projects-company@3" },
            target,
            configure: With(TestScenario.LikeProjectsCompany("projects-company", 3)));

        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        var error = run.Report.Error!;
        Assert.Equal("demo.options-changed", error.Code);
        var named = error.Args!.Where(a => a.Key.StartsWith("scenario", StringComparison.Ordinal)).Select(a => a.Value).ToArray();
        Assert.Contains(named, v => v.Contains("projects-company@2", StringComparison.Ordinal));
        Assert.Contains(named, v => v.Contains("projects-company@3", StringComparison.Ordinal));
        Assert.DoesNotContain(error.Args!.Keys, k => k.StartsWith("seed", StringComparison.Ordinal) || k.StartsWith("today", StringComparison.Ordinal));
        Assert.Empty(run.Executions);
        Assert.Equal(before, Counts.Of(target.Kernel));
    }

    [Fact]
    public async Task DD70_an_add_on_writes_its_values_in_its_own_lane_and_source_and_changes_no_other_module_s_commands()
    {
        // [SCENARIO] DD70: toy-coffee@1 after projects@2 (#508).
        var toy = new ToyCoffeeModule();
        var run = (await Demo.RunAsync(Demo.SmallRun() with { Modules = ["toy-coffee@1"] }, configure: With(toy))).AssertComplete();

        // Its values exist: one per customer the world knew at setup (exactly the customers setup created), one per month.
        var values = run.Events("dimension.value-created").Where(e => e.Str("dimensionCode") == ToyCoffeeModule.Dimension).Select(e => e.Str("code")).ToArray();
        var setupCustomers = run.Plans.Where(p => p.Stage == DemoStage.Setup).SelectMany(p => p.Plan.Commands)
            .Where(c => Demo.ContractName(c) == "customer.create").Select(c => Demo.Json(c).Id("customerId")).ToHashSet();
        Assert.NotEmpty(setupCustomers);
        Assert.Equal(setupCustomers.Order(), toy.CustomersAtSetup.Select(c => c.Id).Order());
        Assert.Equal(Enumerable.Range(1, setupCustomers.Count).Select(ToyCoffeeModule.CustomerValue), values.Where(v => v.StartsWith('C')).Order(StringComparer.Ordinal));
        Assert.Equal(["M202609", "M202610", "M202611", "M202612"], values.Where(v => v.StartsWith('M')).Order(StringComparer.Ordinal));
        Assert.Single(run.Events("dimension.created"), e => e.Str("code") == ToyCoffeeModule.Dimension);

        // Its plans carry its own lane and source.
        var toyPlans = run.Plans.Where(p => p.Module == "toy-coffee@1").ToArray();
        Assert.Equal(5, toyPlans.Length);
        Assert.All(toyPlans, p =>
        {
            Assert.Equal("toy-coffee", p.Lane);
            var source = Assert.Single(p.Provenance.Sources);
            Assert.Equal("demo", source.Kind);
            Assert.Contains("toy-coffee", source.Id, StringComparison.Ordinal);
        });
        Assert.All(run.Plans.Where(p => p.Module != "toy-coffee@1"), p => Assert.NotEqual("toy-coffee", p.Lane));
        Assert.DoesNotContain(run.Plans.Where(p => p.Module != "toy-coffee@1").SelectMany(p => p.Plan.Commands), c => Demo.ContractName(c).StartsWith("dimension.", StringComparison.Ordinal) && Demo.Json(c).GetRawText().Contains(ToyCoffeeModule.Dimension, StringComparison.Ordinal));

        // The commands of every other module are identical with and without it, module by module (plan ids, actors,
        // provenance and canonical commands, in engine order).
        static string Fingerprint(IEnumerable<DemoPlan> plans) => Demo.Canonical(plans.Select(p => new
        {
            p.Key,
            p.Plan.PlanId,
            p.Actor,
            reason = p.Provenance.Reason,
            sources = p.Provenance.Sources.Select(s => s.Id).ToArray(),
            commands = p.Plan.Commands.Select(c => new { name = Demo.ContractName(c), json = Demo.Canonical(c) }).ToArray(),
        }).ToArray());
        var modules = Baseline.Plans.Select(p => p.Module).Distinct().ToArray();
        Assert.True(modules.Length >= 5, "The baseline's plans name fewer than five modules.");
        foreach (var module in modules)
        {
            Assert.Equal(Fingerprint(Baseline.Plans.Where(p => p.Module == module)), Fingerprint(run.Plans.Where(p => p.Module == module)));
        }

        Assert.Equal(Baseline.Report.Fingerprints!.Ledger, run.Report.Fingerprints!.Ledger);
    }

    [Fact]
    public async Task DD71_an_add_on_with_an_unknown_dependency_is_refused_and_nothing_is_sent()
    {
        var target = new MemoryTarget();
        var before = Counts.Of(target.Kernel);
        var run = await Demo.RunAsync(Demo.SmallRun() with { Modules = ["toy-x@1"] }, target, configure: With(new EmptyModule("toy-x", 1, "nope@1")));

        var error = Refused(run, target, before, "demo.unknown-dependency");
        Assert.Contains("toy-x", error.Field, StringComparison.Ordinal);
        Assert.Equal("nope@1", error.Args?["dependency"]);
    }

    [Fact]
    public async Task DD71_two_add_ons_depending_on_each_other_are_refused_and_nothing_is_sent()
    {
        var target = new MemoryTarget();
        var before = Counts.Of(target.Kernel);
        var run = await Demo.RunAsync(
            Demo.SmallRun() with { Modules = ["toy-a@1", "toy-b@1"] },
            target,
            configure: With(new EmptyModule("toy-a", 1, "toy-b@1"), new EmptyModule("toy-b", 1, "toy-a@1")));

        var error = Refused(run, target, before, "demo.dependency-cycle");
        Assert.True(error.Field is not null && (error.Field.Contains("toy-a", StringComparison.Ordinal) || error.Field.Contains("toy-b", StringComparison.Ordinal)), error.Field);
    }

    [Theory]
    [InlineData("projects@3")]
    [InlineData("toy-coffee@1,toy-coffee@2")]
    public async Task DD71_two_modules_with_one_code_are_refused_and_nothing_is_sent(string modules)
    {
        // An add-on with a scenario module's code (projects@3 next to projects@2, #508), or two versions of one add-on.
        var target = new MemoryTarget();
        var before = Counts.Of(target.Kernel);
        var run = await Demo.RunAsync(
            Demo.SmallRun() with { Modules = modules.Split(',') },
            target,
            configure: With(new EmptyModule("projects", 3), new ToyCoffeeModule(), new EmptyModule("toy-coffee", 2, "projects@2")));

        var error = Refused(run, target, before, "demo.duplicate-module");
        Assert.Contains(modules.Split('@')[0], error.Field, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DD72_a_module_that_sends_journal_post_as_the_agent_is_stopped_before_sending_it()
    {
        // [SCENARIO] DD72.
        var module = new AgentJournalModule();
        var run = await Demo.RunAsync(Demo.SmallRun() with { Modules = ["agent-journal@1"] }, configure: With(module));

        AssertActorNotAllowed(run, module.PlannedCommand);
    }

    [Fact]
    public async Task DD72_a_module_cannot_give_a_listed_command_to_another_actor()
    {
        // Choice 3: a module's own actor entries may only add commands the table of 1.4 does not list.
        var module = new AgentJournalWithOwnTable();
        var run = await Demo.RunAsync(Demo.SmallRun() with { Modules = ["agent-journal@1"] }, configure: With(module));

        AssertActorNotAllowed(run, module.PlannedCommand);
    }

    private static void AssertActorNotAllowed(RecordedRun run, Guid? planned)
    {
        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        Assert.Equal("demo.actor-not-allowed", run.Report.Error?.Code);
        Assert.Equal("journal.post", run.Report.Error?.Field);
        Assert.NotNull(planned);
        Assert.DoesNotContain(run.Sends, s => s.Plan.Plan.Commands.Any(c => c.CommandId == planned));
        Assert.DoesNotContain(run.Kernel.Audit, a => a.CommandName == "journal.post" && a.Actor.Kind == ActorKind.Agent);
        Assert.DoesNotContain(run.Sends, s => s.Plan.BusinessDate > AgentJournalModule.Day);
    }

    private static TypedError Refused(RecordedRun run, MemoryTarget target, Counts before, string code)
    {
        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        var error = Assert.IsType<TypedError>(run.Report.Error);
        Assert.Equal(code, error.Code);
        Assert.Empty(run.Sends);
        Assert.Equal(before, Counts.Of(target.Kernel));
        return error;
    }

    [Fact]
    public void Setup_sets_the_first_VAT_period_of_KMD_and_VD_at_Start_s_month_right_after_company_create()
    {
        // Spec 3.1 (vat-returns-history decision 15): the owner sets KMD and VD at Start's month (1 Sep 2026 for the small
        // run) in the plans right after company.create, before any other setup.
        var setup = Baseline.Plans.Where(p => p.Stage == DemoStage.Setup).ToArray();
        Assert.Equal("company.create", Demo.ContractName(Assert.Single(setup[0].Plan.Commands)));
        var first = Baseline.Log.CommandsNamed("vat.set-first-period");
        Assert.Equal([("KMD", Demo.Start), ("VD", Demo.Start)], first.Select(c => (c.Str("returnCode"), c.Date("firstPeriod"))).Order().ToArray());
        var plan = Assert.Single(setup, p => p.Plan.Commands.Any(c => Demo.ContractName(c) == "vat.set-first-period"));
        Assert.Equal(setup[1], plan);
        Assert.Equal(DemoActorRole.Owner, plan.Actor);
        var names = plan.Plan.Commands.Select(Demo.ContractName).ToArray();
        Assert.Equal(["vat.set-first-period", "vat.set-first-period"], names.TakeWhile(n => n == "vat.set-first-period").ToArray());
    }

    /// <summary>DD72's module, claiming journal.post for the agent in its own table.</summary>
    private sealed class AgentJournalWithOwnTable : IDemoModule
    {
        private readonly AgentJournalModule _inner = new();

        public string Code => _inner.Code;

        public int Version => _inner.Version;

        public IReadOnlyList<string> DependsOn => _inner.DependsOn;

        public IReadOnlyList<string> Lanes => _inner.Lanes;

        public IReadOnlyDictionary<string, DemoActorRole> Actors { get; } = new Dictionary<string, DemoActorRole> { ["journal.post"] = DemoActorRole.Agent };

        public Guid? PlannedCommand => _inner.PlannedCommand;

        public void Setup(DemoModuleContext context) => _inner.Setup(context);

        public void PlanDay(DemoModuleContext context, DateOnly day) => _inner.PlanDay(context, day);
    }
}

/// <summary>DD77 over <c>api</c>: a stale sign-in stops the run before the plan that needs a fresh one; the same command resumes.</summary>
public sealed class SignInRequiredTests(DemoPostgres postgres) : IClassFixture<DemoPostgres>
{
    [Fact]
    public async Task DD77_a_late_callback_with_a_20_minute_old_sign_in_stops_before_the_plan_and_resumes_after_a_fresh_one()
    {
        // [SCENARIO] DD77: a test scenario version adds a vendor callback (vendor.set-callback-phone, recent sign-in) in its
        // second month. Fresh tokens at setup; once September is under way the engine's clock is 20 minutes later.
        await using var api = await ApiHost.StartAsync(postgres);
        var module = new LateCallbackModule();
        var catalog = DemoCatalog.Default.With(module).With(TestScenario.LikeProjectsCompany("projects-company", 4, "late-callback@1")); // #508 shipped @2; DD21 uses @3
        var options = ApiHost.SmallRun() with { Scenario = "projects-company@4" };
        var clock = new MovableClock(DateTimeOffset.UtcNow);
        var tokens = await api.TokensAsync();
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);
        DemoPlanInterceptor later = (plan, mode, next, ct) =>
        {
            if (plan.Stage != DemoStage.Setup && plan.BusinessDate >= new DateOnly(2026, 9, 15))
            {
                clock.Set(clock.Start.AddMinutes(20));
            }

            return next(plan, mode, ct);
        };

        var first = await TargetRun.RunAsync(options, target, Demo.Settings(environment: tokens) with { SystemClock = clock, Catalog = catalog }, later);

        Assert.Equal(DemoRunStatus.Failed, first.Report.Status);
        var error = first.Report.Error!;
        Assert.Equal("demo.sign-in-required", error.Code);
        Assert.Contains("callback", error.Args?["planKey"] ?? "", StringComparison.Ordinal);
        var actor = error.Args?["actor"] ?? "";
        Assert.True(actor.Contains("accountant", StringComparison.OrdinalIgnoreCase) || actor.Contains(DevTenant.AccountantPersonId.ToString("D"), StringComparison.OrdinalIgnoreCase), actor);
        Assert.NotNull(module.PlannedCommand);
        Assert.DoesNotContain(first.Sends, s => s.Plan.Plan.Commands.Any(c => c.CommandId == module.PlannedCommand));
        Assert.Contains(first.Committed, s => s.Plan.BusinessDate >= new DateOnly(2026, 9, 15));

        // A fresh sign-in, the same command: earlier plans come back as duplicates and the run completes.
        tokens["NEWDAY_ACCOUNTANT_TOKEN"] = await api.AccountantTokenAsync();
        using var target2 = ApiHost.Target(proxy);
        var second = (await TargetRun.RunAsync(options, target2, Demo.Settings(environment: tokens) with { SystemClock = new MovableClock(DateTimeOffset.UtcNow), Catalog = catalog })).AssertComplete();

        var committedBefore = first.Committed.Select(s => s.Plan.Plan.PlanId).ToHashSet();
        Assert.All(second.Executions.Where(s => committedBefore.Contains(s.Plan.Plan.PlanId)), s => Assert.True(s.Result.Duplicate));
        Assert.Equal(committedBefore.Count, second.Report.PlansDuplicate);
        Assert.Single(second.Committed, s => !s.Result.Duplicate && s.Plan.Plan.Commands.Any(c => c.CommandId == module.PlannedCommand));
    }

    /// <summary>A system clock the test moves forward.</summary>
    private sealed class MovableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public DateTimeOffset Start { get; } = start;

        public void Set(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
