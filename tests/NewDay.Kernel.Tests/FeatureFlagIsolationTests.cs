using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Scheduling;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.FeatureToys;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/slice-4/feature-flags.md after review (2 Dec): tenant-keyed records in a database shared by every
/// tenant (FF39), every way in to the gate (FF40 reactor follow-ups, FF41 scheduled runs), the ring's typed refusal
/// (FF12c) and the catalog rules for flagged modules (FF24a-FF24h, FF42). In-memory kernel; no Docker.
/// </summary>
public sealed class FeatureFlagIsolationTests
{
    private static readonly CommandContext TenantA = TestContexts.Default;

    private static readonly CommandContext TenantB = TestContexts.Default with
    {
        Tenant = new TenantId(new Guid("00000000-0000-0000-0000-0000000000b2")),
        Actor = new Actor("admin-b", ActorKind.Person),
    };

    private static Guid Id() => Guid.NewGuid();

    private static InMemoryKernel Kernel(params IModule[] more) => new([new PreviewToyModule(), new BetaToyModule(), .. more]);

    private static void Run(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var result = kernel.Execute(context, CommandPlan.Of(command));
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => $"{e.Code} ({e.Field})")));
    }

    private static IReadOnlyList<string>? EnabledOf(InMemoryKernel kernel, CommandContext context) =>
        kernel.State<FeatureSetState>(FeatureFlags.RecordOf(context.Tenant))?.Enabled;

    // ---- FF39 tenants share one database --------------------------------------------------------------------

    [Fact]
    public void FF39_a_feature_enabled_for_tenant_A_is_not_enabled_for_tenant_B()
    {
        var kernel = Kernel();
        Run(kernel, TenantA, new EnableFeature(Id(), Preview));

        var ofB = kernel.Execute(TenantB, CommandPlan.Of(new PreviewNote(Id(), "b1", "tenant B")));
        var ofA = kernel.Execute(TenantA, CommandPlan.Of(new PreviewNote(Id(), "a1", "tenant A")));

        Assert.Equal(FeatureErrorCodes.NotEnabled, Assert.Single(ofB.Errors).Code);
        Assert.True(ofA.Succeeded, string.Join("; ", ofA.Errors.Select(e => e.Code)));
        Assert.Equal([Preview], EnabledOf(kernel, TenantA));
        Assert.Null(EnabledOf(kernel, TenantB));
        Assert.DoesNotContain(kernel.RecordVersions, v => v.Record == FeatureFlags.RecordOf(TenantB.Tenant));
    }

    [Fact]
    public void FF39_each_tenant_saves_its_own_record_versions()
    {
        var kernel = Kernel();
        var a = kernel.Execute(TenantA, CommandPlan.Of(new EnableFeature(Id(), Preview)));
        var b = kernel.Execute(TenantB, CommandPlan.Of(new EnableFeature(Id(), Beta)));

        Assert.Equal(new[] { (FeatureFlags.RecordOf(TenantA.Tenant), 1L) }, a.Records.Select(r => (r.Record, r.Version)));
        Assert.Equal(new[] { (FeatureFlags.RecordOf(TenantB.Tenant), 1L) }, b.Records.Select(r => (r.Record, r.Version)));
        Assert.Equal([Preview], EnabledOf(kernel, TenantA));
        Assert.Equal([Beta], EnabledOf(kernel, TenantB));
    }

    [Fact]
    public void FF39_tenant_A_admin_cannot_turn_off_a_feature_of_tenant_B()
    {
        var kernel = Kernel();
        Run(kernel, TenantB, new EnableFeature(Id(), Beta));

        var result = kernel.Execute(TenantA, CommandPlan.Of(new DisableFeature(Id(), Beta)));

        Assert.True(result.Succeeded);
        Assert.Empty(result.Records);
        Assert.Equal([Beta], EnabledOf(kernel, TenantB));
        Assert.True(kernel.Execute(TenantB, CommandPlan.Of(new BetaPing(Id(), "still on"))).Succeeded);
    }

    [Fact]
    public void FF39_tenant_A_admin_cannot_set_back_tenant_B_records()
    {
        var kernel = Kernel();
        Run(kernel, TenantB, new EnableFeature(Id(), Beta));
        Run(kernel, TenantB, new DisableFeature(Id(), Beta));

        foreach (var record in new[] { FeatureFlags.RecordOf(TenantB.Tenant), FeatureFlags.RingRecordOf(TenantB.Tenant) })
        {
            var result = kernel.Execute(TenantA, CommandPlan.Of(new RestoreRecordVersion(Id(), record.ToString(), 1)));
            Assert.Equal(FeatureErrorCodes.RestoreNotSupported, Assert.Single(result.Errors).Code);
        }

        Assert.Empty(EnabledOf(kernel, TenantB)!);
    }

    [Fact]
    public void FF39_the_ring_of_one_tenant_is_not_the_ring_of_another()
    {
        var kernel = Kernel();
        Run(kernel, TenantA, new SetReleaseRing(Id(), ReleaseRing.Canary));

        Assert.Equal(new ReleaseRingState(ReleaseRing.Canary), kernel.State<ReleaseRingState>(FeatureFlags.RingRecordOf(TenantA.Tenant)));
        Assert.Null(kernel.State<ReleaseRingState>(FeatureFlags.RingRecordOf(TenantB.Tenant)));
    }

    // ---- FF12c ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(99)]
    public void FF12c_an_undefined_ring_is_refused_typed_on_the_ring_field(int value)
    {
        var result = Scenario.For(new PreviewToyModule())
            .When(new SetReleaseRing(Id(), (ReleaseRing)value))
            .ThenRefused(FeatureErrorCodes.InvalidRing, field: "ring");

        Assert.Equal("ring-defined", Assert.Single(result.Executed.Errors).Rule);
        Assert.Null(result.Kernel.State<ReleaseRingState>(FeatureFlags.RingRecordOf(TestContexts.Default.Tenant)));
    }

    // ---- FF40 a sync reactor's follow-up ----------------------------------------------------------------------

    [Fact]
    public void FF40_a_follow_up_command_of_a_sync_reactor_is_gated_and_refuses_the_whole_plan()
    {
        var result = Scenario.For(new PreviewToyModule(), new BetaToyModule(), new EchoModule())
            .When(new PlainNote(Id(), "n1", "echo me"))
            .ThenRefused(FeatureErrorCodes.NotEnabled);

        Assert.Equal(Beta, result.Executed.Errors.Single(e => e.Code == FeatureErrorCodes.NotEnabled).Args?["feature"]);
        Assert.Empty(result.Kernel.Log);
        Assert.Null(result.Kernel.State<PreviewNoteState>(Note("n1")));
    }

    [Fact]
    public void FF40_with_the_feature_on_the_follow_up_runs_in_the_same_plan() =>
        Scenario.For(new PreviewToyModule(), new BetaToyModule(), new EchoModule())
            .GivenExecuted(new EnableFeature(Id(), Beta))
            .When(new PlainNote(Id(), "n1", "echo me"))
            .ThenEvents(new PreviewNoted("echo me", false), new BetaPinged("echo me"))
            .ThenState(Pings, new BetaPingState("echo me", 1));

    // ---- FF41 a scheduled run ---------------------------------------------------------------------------------

    [Fact]
    public void FF41_a_scheduled_flagged_command_is_refused_for_a_tenant_without_the_feature()
    {
        var (kernel, runner, clock) = Scheduler();
        Run(kernel, TestContexts.Default, PingSchedule());

        var report = Assert.Single(Tick(runner, clock));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == FeatureErrorCodes.NotEnabled);
        Assert.DoesNotContain(kernel.Log, e => e.Event is BetaPinged);
        var run = kernel.Log.Select(e => e.Event).OfType<ScheduleRunRecorded>().Single();
        Assert.Equal(ScheduleRunOutcome.Refused, run.Outcome);
    }

    [Fact]
    public void FF41_a_scheduled_flagged_command_runs_once_the_feature_is_on()
    {
        var (kernel, runner, clock) = Scheduler();
        Run(kernel, TestContexts.Default, PingSchedule());
        Run(kernel, TestContexts.Default, new EnableFeature(Id(), Beta));

        var report = Assert.Single(Tick(runner, clock));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Equal(new BetaPingState("tick", 1), kernel.State<BetaPingState>(Pings));
    }

    private static (InMemoryKernel Kernel, ScheduleRunner Runner, ManualClock Clock) Scheduler()
    {
        var clock = new ManualClock(SchedulingKit.Monday10);
        var catalog = ModuleCatalog.Build([new PreviewToyModule(), new BetaToyModule(), new SchedulerModule()]);
        var kernel = new InMemoryKernel(catalog, clock);
        return (kernel, new ScheduleRunner(kernel, catalog, kernel, kernel, new AllowingPrincipals(), clock, null), clock);
    }

    private static CreateSchedule PingSchedule() =>
        new(Id(), "nightly-ping", "Nightly ping", [new ScheduledStep("beta.ping", JsonElement.Parse("""{"text":"tick"}"""))], SchedulingKit.WeekdaysAt17Berlin);

    private static IReadOnlyList<ScheduleRunReport> Tick(ScheduleRunner runner, ManualClock clock)
    {
        clock.Now = SchedulingKit.Nov(9, 16, 0, 30);
        return runner.RunDueAsync(TestContexts.Default.Tenant, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
    }

    // ---- FF24 catalog rules for flagged modules ----------------------------------------------------------------

    public static TheoryData<string> ForeignHooks() =>
    [
        "provider", "chained-provider", "sync-projection", "sync-projection-multi", "sync-projection-by-keys",
        "read-model", "list-index", "account-names",
    ];

    [Theory]
    [MemberData(nameof(ForeignHooks))]
    public void FF24_a_flagged_module_cannot_register_hooks_over_other_modules(string hook)
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new PreviewToyModule(), new FlaggedHookModule(hook)]));

        Assert.Contains("flagged-hook", failure.Message, StringComparison.Ordinal);
        Assert.Contains("toy-hooks", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(ForeignHooks))]
    public void FF24_the_same_registrations_are_fine_for_an_unflagged_module(string hook)
    {
        var catalog = ModuleCatalog.Build([new PreviewToyModule(), new UnflaggedHookModule(hook)]);

        Assert.Null(catalog.FeatureOf(typeof(FlaggedDo)));
    }

    [Fact]
    public void FF24_a_flagged_module_may_project_and_index_its_own_events_and_streams()
    {
        var catalog = ModuleCatalog.Build([new PreviewToyModule(), new SelfContainedFlaggedModule()]);

        Assert.Equal("toy-own", catalog.FeatureOf(typeof(OwnDo)));
    }

    [Fact]
    public void FF42_no_kernel_command_carries_a_feature()
    {
        // The catalog refuses [Feature] on a command the kernel handles (a kernel command must never be switched off,
        // feature.enable least of all); kernel commands cannot be injected from a test, so this guards the shipped ones.
        var catalog = ModuleCatalog.Build([new FeatureFlagsModule(), new SchedulerModule()]);

        Assert.NotEmpty(catalog.KernelCommands);
        Assert.All(catalog.KernelCommands.Keys, t => Assert.Null(FeatureAttribute.Of(t)));
        Assert.All(catalog.KernelCommands.Keys, t => Assert.Null(catalog.FeatureOf(t)));
    }

    // ---- Modules ---------------------------------------------------------------------------------------------

    /// <summary>Unflagged: answers every preview note with a beta ping (a flagged command) in the same plan.</summary>
    private sealed class EchoModule : IModule
    {
        public string Name => "echo";

        public void Register(IModuleBuilder builder) => builder.React<PreviewNoted>(new Echo());

        private sealed class Echo : ISyncReactor<PreviewNoted>
        {
            public IEnumerable<Command> React(PreviewNoted @event, IReadContext reads) =>
                [new BetaPing(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("echo:" + @event.Text)).AsSpan(0, 16)), @event.Text)];
        }
    }

    [ContractName("flagged-hook.do")]
    private sealed record FlaggedDo(Guid CommandId) : Command(CommandId);

    private sealed record HookRow(int Count);

    private static readonly ProviderSlot<string, int> ExclusiveSlot = ProviderSlot.Exclusive<string, int>("toy.exclusive-slot");

    private static readonly ProviderSlot<string, int> ChainedSlot = ProviderSlot.Chained<string, int>("toy.chained-slot", _ => 0);

    private static void RegisterHook(IModuleBuilder builder, string hook)
    {
        builder.Handle<FlaggedDo>((c, reads) => Decision.None);
        _ = hook switch
        {
            "provider" => builder.Provide(ExclusiveSlot, (IProvider<string, int>)new OneProvider()),
            "chained-provider" => builder.Provide(ChainedSlot, (IChainedProvider<string, int>)new OneProvider()),
            "sync-projection" => builder.SyncProjection<PreviewNoted, HookRow>("hooks.rows", e => "all", (row, e) => new HookRow((row?.Count ?? 0) + 1)),
            "sync-projection-multi" => builder.SyncProjection<HookRow>("hooks.multi", [typeof(PreviewNoted)], (s, e) => "all", (row, input) => new HookRow((row?.Count ?? 0) + 1)),
            "sync-projection-by-keys" => builder.SyncProjectionByKeys<PreviewNoted, HookRow>("hooks.keys", (s, e) => ["all"], (key, row, e) => new HookRow((row?.Count ?? 0) + 1)),
            "read-model" => builder.ReadModel<HookRow>("hooks.model", 1, (recorded, rows) => { }),
            "list-index" => builder.ListIndex<PreviewNoteState>("hooks.notes", "preview.note", (stream, state) => []),
            "account-names" => builder.AccountNames<PreviewNoteState>("preview.note", (company, account) => account, state => state.Text),
            _ => throw new ArgumentOutOfRangeException(nameof(hook), hook, null),
        };
    }

    [Feature("toy-hooks")]
    private sealed class FlaggedHookModule(string hook) : IModule
    {
        public string Name => "flagged-hook";

        public void Register(IModuleBuilder builder) => RegisterHook(builder, hook);
    }

    private sealed class UnflaggedHookModule(string hook) : IModule
    {
        public string Name => "flagged-hook";

        public void Register(IModuleBuilder builder) => RegisterHook(builder, hook);
    }

    private sealed class OneProvider : IProvider<string, int>, IChainedProvider<string, int>
    {
        public int Provide(string request, IReadContext reads) => 1;

        public int Provide(string request, int previous, IReadContext reads) => previous + 1;
    }

    [ContractName("own.do")]
    private sealed record OwnDo(Guid CommandId, string Key) : Command(CommandId);

    [ContractName("own.done")]
    private sealed record OwnDone(string Key) : Event;

    private sealed record OwnState(string Key);

    [Feature("toy-own")]
    private sealed class SelfContainedFlaggedModule : IModule
    {
        public string Name => "own";

        public void Register(IModuleBuilder builder) => builder
            .Event<OwnDone>()
            .Projection<OwnState>("own.thing", (s, e) => e is OwnDone d ? new OwnState(d.Key) : s)
            .Handle<OwnDo>((c, reads) => Decision.Emit(StreamId.For("own.thing", c.Key), new OwnDone(c.Key)))
            .SyncProjection<OwnDone, HookRow>("own.rows", e => "all", (row, e) => new HookRow((row?.Count ?? 0) + 1))
            .ListIndex<OwnState>("own.list", "own.thing", (stream, state) => []);
    }
}
