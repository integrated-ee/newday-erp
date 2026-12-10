using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.FeatureToys;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/slice-4/feature-flags.md, sections 1-3 on the in-memory kernel: the tenant's feature set and ring
/// as versioned records changed by person-only commands, and the kernel refusing a flagged command for a tenant
/// without its feature. Every scenario also simulates and checks simulate equals execute (the Scenario DSL).
/// </summary>
public sealed class FeatureFlagTests
{
    /// <summary>The feature set record of the test tenant (feature-set/{tenant:D}).</summary>
    private static readonly StreamId TenantSet = FeatureFlags.RecordOf(TestContexts.Default.Tenant);

    /// <summary>The release ring record of the test tenant.</summary>
    private static readonly StreamId TenantRing = FeatureFlags.RingRecordOf(TestContexts.Default.Tenant);

    private static Guid Id() => Guid.NewGuid();

    private static Scenario Toys() => Scenario.For(new PreviewToyModule(), new BetaToyModule());

    private static CommandContext Plugin => TestContexts.Default with { Actor = new Actor("plugin-1", ActorKind.Plugin) };

    private static CommandContext SystemActor => TestContexts.Default with { Actor = new Actor("system", ActorKind.System) };

    private static IReadOnlyList<string> Enabled(object state) => Assert.IsType<FeatureSetState>(state).Enabled;

    private static IReadOnlyList<string>? EnabledNow(InMemoryKernel kernel) => kernel.State<FeatureSetState>(TenantSet)?.Enabled;

    private static int VersionsOf(InMemoryKernel kernel, StreamId record) => kernel.RecordVersions.Count(v => v.Record == record);

    // ---- 1. Switching features -------------------------------------------------------------------------------

    [Fact]
    public void FF1_a_person_enables_a_feature_and_the_tenant_record_gets_version_one()
    {
        var result = Toys().When(new EnableFeature(Id(), Preview));

        Assert.True(result.Executed.Succeeded, ResultTextOf(result.Executed));
        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal(TenantSet, saved.Record);
        Assert.Equal(1L, saved.Version);
        Assert.Equal([Preview], Enabled(saved.State));
        Assert.Empty(result.Executed.Events);
        Assert.Equal([Preview], EnabledNow(result.Kernel));
    }

    [Fact]
    public void FF1_the_tenant_records_are_keyed_by_the_tenant_and_have_no_company_in_their_key()
    {
        Assert.Equal("feature-set/00000000-0000-0000-0000-0000000000a1", TenantSet.ToString());
        Assert.Equal("release-ring/00000000-0000-0000-0000-0000000000a1", TenantRing.ToString());
    }

    [Fact]
    public void FF2_a_second_feature_is_added_in_ordinal_order_whatever_the_order_of_enabling()
    {
        var result = Toys()
            .GivenExecuted(new EnableFeature(Id(), Preview))
            .When(new EnableFeature(Id(), Beta));

        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal(2L, saved.Version);
        Assert.Equal([Beta, Preview], Enabled(saved.State));

        var reversed = Toys()
            .GivenExecuted(new EnableFeature(Id(), Beta))
            .When(new EnableFeature(Id(), Preview));
        Assert.Equal([Beta, Preview], Enabled(Assert.Single(reversed.Executed.Records).State));
    }

    [Fact]
    public void FF3_enabling_a_feature_that_is_on_is_accepted_and_saves_nothing()
    {
        var result = Toys()
            .GivenExecuted(new EnableFeature(Id(), Preview))
            .When(new EnableFeature(Id(), Preview));

        Assert.True(result.Executed.Succeeded, ResultTextOf(result.Executed));
        Assert.Empty(result.Executed.Records);
        Assert.Equal(1, VersionsOf(result.Kernel, TenantSet));
        Assert.Equal([Preview], EnabledNow(result.Kernel));
    }

    [Fact]
    public void FF4_disabling_removes_only_that_feature()
    {
        var result = Toys()
            .GivenExecuted(new EnableFeature(Id(), Preview), new EnableFeature(Id(), Beta))
            .When(new DisableFeature(Id(), Preview));

        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal(3L, saved.Version);
        Assert.Equal([Beta], Enabled(saved.State));
    }

    [Fact]
    public void FF5_disabling_a_feature_that_is_off_is_accepted_and_saves_nothing()
    {
        var nothing = Toys().When(new DisableFeature(Id(), Preview));
        Assert.True(nothing.Executed.Succeeded, ResultTextOf(nothing.Executed));
        Assert.Empty(nothing.Executed.Records);
        Assert.Equal(0, VersionsOf(nothing.Kernel, TenantSet));

        var other = Toys()
            .GivenExecuted(new EnableFeature(Id(), Beta))
            .When(new DisableFeature(Id(), Preview));
        Assert.True(other.Executed.Succeeded, ResultTextOf(other.Executed));
        Assert.Empty(other.Executed.Records);
        Assert.Equal([Beta], EnabledNow(other.Kernel));
    }

    [Theory]
    [InlineData("Toy-Preview")]
    [InlineData("toy preview")]
    [InlineData("")]
    [InlineData(".x")]
    [InlineData("x.")]
    [InlineData("1abc")]
    [InlineData("toy/preview")]
    public void FF6_a_malformed_name_is_refused_on_enable_and_disable(string name)
    {
        Toys().When(new EnableFeature(Id(), name)).ThenRefused(FeatureErrorCodes.InvalidName, field: "feature");
        Toys().When(new DisableFeature(Id(), name)).ThenRefused(FeatureErrorCodes.InvalidName, field: "feature");
    }

    [Fact]
    public void FF6_a_name_of_65_characters_is_refused_and_one_of_64_accepted()
    {
        var tooLong = "a" + new string('b', 64);
        Toys().When(new EnableFeature(Id(), tooLong)).ThenRefused(FeatureErrorCodes.InvalidName, field: "feature");

        var longest = "a" + new string('b', 63);
        var result = Toys().When(new EnableFeature(Id(), longest));
        Assert.True(result.Executed.Succeeded, ResultTextOf(result.Executed));
        Assert.Equal([longest], EnabledNow(result.Kernel));
    }

    [Fact]
    public void FF6_name_rules_are_the_attribute_rules()
    {
        Assert.True(FeatureFlags.IsValidName("projects.gantt"));
        Assert.True(FeatureFlags.IsValidName("toy-preview"));
        Assert.False(FeatureFlags.IsValidName("Projects.Gantt"));
        Assert.False(FeatureFlags.IsValidName(null));
        Assert.Throws<ArgumentException>(() => new FeatureAttribute("Not Valid"));
    }

    public static TheoryData<string> NonPersons() => ["agent", "plugin", "system"];

    private static CommandContext NonPerson(string kind) => kind switch
    {
        "agent" => TestContexts.AgentForUser,
        "plugin" => Plugin,
        _ => SystemActor,
    };

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void FF7_only_a_person_may_enable_a_feature(string kind)
    {
        var result = Toys().As(NonPerson(kind)).When(new EnableFeature(Id(), Preview))
            .ThenRefused(FeatureErrorCodes.NeedsPerson);

        var error = Assert.Single(result.Executed.Errors);
        Assert.Null(error.Field);
        Assert.Equal("person-required", error.Rule);
        Assert.Null(error.Suggestion);
        Assert.Null(EnabledNow(result.Kernel));
        Assert.Equal(0, VersionsOf(result.Kernel, TenantSet));
    }

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void FF7_only_a_person_may_disable_a_feature(string kind)
    {
        var kernel = new InMemoryKernel(new PreviewToyModule(), new BetaToyModule());
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(new EnableFeature(Id(), Preview))).Succeeded);

        var result = kernel.Execute(NonPerson(kind), CommandPlan.Of(new DisableFeature(Id(), Preview)));

        var error = Assert.Single(result.Errors);
        Assert.Equal(FeatureErrorCodes.NeedsPerson, error.Code);
        Assert.Equal("person-required", error.Rule);
        Assert.Equal([Preview], EnabledNow(kernel));
    }

    [Theory]
    [InlineData("feature-set/00000000-0000-0000-0000-0000000000a1")]
    [InlineData("release-ring/00000000-0000-0000-0000-0000000000a1")]
    public void FF8_the_generic_restore_is_refused_for_the_feature_set_and_the_ring(string record)
    {
        var result = Toys()
            .GivenExecuted(new EnableFeature(Id(), Preview), new SetReleaseRing(Id(), ReleaseRing.Early), new DisableFeature(Id(), Preview))
            .When(new RestoreRecordVersion(Id(), record, 1))
            .ThenRefused(FeatureErrorCodes.RestoreNotSupported, field: "record");

        Assert.Equal("feature.enable", Assert.Single(result.Executed.Errors).Suggestion?.Command);
        Assert.Empty(EnabledNow(result.Kernel)!);
    }

    [Fact]
    public void FF9_a_well_formed_name_no_module_declares_can_be_enabled()
    {
        var result = Toys().When(new EnableFeature(Id(), "some.future-thing"));

        Assert.True(result.Executed.Succeeded, ResultTextOf(result.Executed));
        Assert.Equal(["some.future-thing"], EnabledNow(result.Kernel));
    }

    [Fact]
    public void FF10_a_feature_enabled_from_one_company_is_enabled_for_every_company_of_the_tenant()
    {
        var kernel = new InMemoryKernel(new PreviewToyModule(), new BetaToyModule());
        var companyB = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")) };
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(new EnableFeature(Id(), Preview))).Succeeded);

        var result = kernel.Execute(companyB, CommandPlan.Of(new PreviewNote(Id(), "n1", "from B")));

        Assert.True(result.Succeeded, ResultTextOf(result));
        Assert.Equal(new PreviewNoteState("from B", false, 1), kernel.State<PreviewNoteState>(Note("n1")));
    }

    // ---- 2. Release ring -------------------------------------------------------------------------------------

    [Fact]
    public void FF12_a_person_sets_the_ring_and_the_tenant_record_keeps_it()
    {
        var result = Toys().When(new SetReleaseRing(Id(), ReleaseRing.Early));

        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal(TenantRing, saved.Record);
        Assert.Equal(1L, saved.Version);
        Assert.Equal(new ReleaseRingState(ReleaseRing.Early), saved.State);
        Assert.Empty(result.Executed.Events);
    }

    [Fact]
    public void FF12_handlers_read_general_before_any_ring_is_set_and_the_ring_after()
    {
        var kernel = new InMemoryKernel(new PreviewToyModule(), new RingProbeModule());
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(new ProbeRing(Id()))).Succeeded);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(new SetReleaseRing(Id(), ReleaseRing.Canary))).Succeeded);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(new ProbeRing(Id()))).Succeeded);

        var seen = kernel.Log.Select(e => e.Event).OfType<RingProbed>().Select(p => p.Ring).ToArray();
        Assert.Equal([ReleaseRing.General, ReleaseRing.Canary], seen);
        var audit = kernel.Audit.Last(a => a.CommandName == "ring-probe.probe");
        Assert.Contains(audit.Reads, r => r.Kind == AuditReadKind.Value && r.Stream == TenantRing);
    }

    [Fact]
    public void FF12a_setting_the_ring_it_has_saves_nothing()
    {
        var result = Toys()
            .GivenExecuted(new SetReleaseRing(Id(), ReleaseRing.Early))
            .When(new SetReleaseRing(Id(), ReleaseRing.Early));

        Assert.True(result.Executed.Succeeded, ResultTextOf(result.Executed));
        Assert.Empty(result.Executed.Records);
        Assert.Equal(1, VersionsOf(result.Kernel, TenantRing));
    }

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void FF12b_only_a_person_may_set_the_ring(string kind)
    {
        var result = Toys().As(NonPerson(kind)).When(new SetReleaseRing(Id(), ReleaseRing.Canary))
            .ThenRefused(FeatureErrorCodes.RingNeedsPerson);

        var error = Assert.Single(result.Executed.Errors);
        Assert.Null(error.Field);
        Assert.Equal("person-required", error.Rule);
        Assert.Null(result.Kernel.State<ReleaseRingState>(TenantRing));
    }

    // ---- 3. Gating commands ----------------------------------------------------------------------------------

    [Fact]
    public void FF13_a_flagged_command_is_refused_for_a_tenant_without_its_feature()
    {
        var result = Toys().When(new PreviewNote(Id(), "n1", "hello"))
            .ThenRefused(FeatureErrorCodes.NotEnabled);

        var error = Assert.Single(result.Executed.Errors);
        Assert.Null(error.Field);
        Assert.Equal("feature-enabled", error.Rule);
        Assert.Equal(Preview, error.Args?["feature"]);
        Assert.Equal("preview.note", error.Args?["command"]);
        Assert.Equal("feature.enable", error.Suggestion?.Command);
        Assert.Empty(result.Kernel.Log);
        Assert.Empty(result.Kernel.Audit);
        Assert.Null(result.Kernel.State<PreviewNoteState>(Note("n1")));
    }

    [Fact]
    public void FF14_a_flagged_command_runs_when_its_feature_is_enabled_and_its_audit_names_the_flag_read()
    {
        var result = Toys()
            .GivenExecuted(new EnableFeature(Id(), Preview))
            .When(new PreviewNote(Id(), "n1", "hello"))
            .ThenEventsIn(Note("n1"), new PreviewNoted("hello", false))
            .ThenState(Note("n1"), new PreviewNoteState("hello", false, 1));

        var audit = result.Kernel.Audit.Single(a => a.CommandName == "preview.note");
        Assert.Contains(audit.Reads, r => r.Kind == AuditReadKind.Value && r.Stream == TenantSet);
    }

    [Fact]
    public void FF15_a_flagged_command_is_refused_again_after_its_feature_is_disabled() =>
        Toys()
            .GivenExecuted(new EnableFeature(Id(), Preview), new PreviewNote(Id(), "n1", "first"), new DisableFeature(Id(), Preview))
            .When(new PreviewNote(Id(), "n1", "second"))
            .ThenRefused(FeatureErrorCodes.NotEnabled)
            .ThenState(Note("n1"), new PreviewNoteState("first", false, 1));

    [Fact]
    public void FF16_every_command_of_a_flagged_module_is_refused_naming_the_module_feature()
    {
        var result = Toys().When(new BetaPing(Id(), "ping"))
            .ThenRefused(FeatureErrorCodes.NotEnabled);

        var error = Assert.Single(result.Executed.Errors);
        Assert.Equal(Beta, error.Args?["feature"]);
        Assert.Equal("beta.ping", error.Args?["command"]);
    }

    [Fact]
    public void FF16_a_flagged_module_runs_when_its_feature_is_enabled() =>
        Toys()
            .GivenExecuted(new EnableFeature(Id(), Beta))
            .When(new BetaPing(Id(), "ping"))
            .ThenEvents(new BetaPinged("ping"))
            .ThenState(Pings, new BetaPingState("ping", 1));

    [Fact]
    public void FF17_one_feature_never_opens_another()
    {
        var result = Toys()
            .GivenExecuted(new EnableFeature(Id(), Preview))
            .When(new BetaPing(Id(), "ping"))
            .ThenRefused(FeatureErrorCodes.NotEnabled);

        Assert.Equal(Beta, Assert.Single(result.Executed.Errors).Args?["feature"]);
    }

    [Fact]
    public void FF18_an_unflagged_command_of_a_module_with_flagged_ones_runs_without_any_feature() =>
        Toys()
            .When(new PlainNote(Id(), "n1", "plain"))
            .ThenEvents(new PreviewNoted("plain", false));

    [Fact]
    public void FF19_a_handler_reads_a_flag_through_the_read_context()
    {
        var result = Toys()
            .GivenExecuted(new EnableFeature(Id(), RichNotes))
            .When(new PlainNote(Id(), "n1", "rich"))
            .ThenEvents(new PreviewNoted("rich", true));

        var audit = result.Kernel.Audit.Single(a => a.CommandName == "preview.plain-note");
        Assert.Contains(audit.Reads, r => r.Kind == AuditReadKind.Value && r.Stream == TenantSet);
    }

    [Fact]
    public void FF20_a_plan_that_enables_the_feature_first_may_run_the_flagged_command_in_a_later_step()
    {
        var result = Toys().When(new EnableFeature(Id(), Preview), new PreviewNote(Id(), "n1", "same plan"));

        Assert.True(result.Executed.Succeeded, ResultTextOf(result.Executed));
        Assert.True(result.Executed.Committed);
        Assert.Equal([Preview], EnabledNow(result.Kernel));
        Assert.Equal(new PreviewNoteState("same plan", false, 1), result.Kernel.State<PreviewNoteState>(Note("n1")));
    }

    [Fact]
    public void FF20_a_plan_that_disables_the_feature_first_refuses_the_flagged_command_in_a_later_step()
    {
        var result = Toys()
            .GivenExecuted(new EnableFeature(Id(), Preview))
            .When(new DisableFeature(Id(), Preview), new PreviewNote(Id(), "n1", "too late"))
            .ThenRefused(FeatureErrorCodes.NotEnabled);

        Assert.Equal([Preview], EnabledNow(result.Kernel));
    }

    [Fact]
    public void FF21_a_flagged_step_refuses_the_whole_plan()
    {
        var result = Toys()
            .When(new PlainNote(Id(), "n1", "would be fine"), new PreviewNote(Id(), "n2", "flagged"))
            .ThenRefused(FeatureErrorCodes.NotEnabled);

        Assert.False(result.Executed.Committed);
        Assert.Empty(result.Kernel.Log);
        Assert.Null(result.Kernel.State<PreviewNoteState>(Note("n1")));
    }

    [Fact]
    public void FF13_the_system_actor_is_refused_too()
    {
        // Schedules and reactors run as the system; the gate does not depend on the actor.
        Toys().As(SystemActor).When(new BetaPing(Id(), "scheduled"))
            .ThenRefused(FeatureErrorCodes.NotEnabled);
    }

    // ---- Catalog ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_catalog_answers_the_feature_of_each_command()
    {
        var catalog = ModuleCatalog.Build([new PreviewToyModule(), new BetaToyModule(), new SameFeatureModule()]);

        Assert.Equal(Preview, catalog.FeatureOf(typeof(PreviewNote)));
        Assert.Null(catalog.FeatureOf(typeof(PlainNote)));
        Assert.Equal(Beta, catalog.FeatureOf(typeof(BetaPing)));
        Assert.Equal("toy-same", catalog.FeatureOf(typeof(SameDo)));
        Assert.Null(catalog.FeatureOf(typeof(EnableFeature)));
        Assert.Null(catalog.FeatureOf(typeof(RestoreRecordVersion)));
        Assert.Null(catalog.FeatureOf(typeof(string)));
    }

    [Fact]
    public void FF23_a_command_of_a_flagged_module_cannot_declare_another_feature()
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new ConflictModule()]));

        Assert.Contains("conflict.do", failure.Message, StringComparison.Ordinal);
        Assert.Contains("toy-outer", failure.Message, StringComparison.Ordinal);
        Assert.Contains("toy-inner", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FF24_a_flagged_module_cannot_validate_another_modules_command()
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new PreviewToyModule(), new HookingModule(validate: true)]));

        Assert.Contains("hooking", failure.Message, StringComparison.Ordinal);
        Assert.Contains("toy-hooks", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FF24_a_flagged_module_cannot_react_to_another_modules_event()
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new PreviewToyModule(), new HookingModule(validate: false)]));

        Assert.Contains("hooking", failure.Message, StringComparison.Ordinal);
        Assert.Contains("toy-hooks", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FF24_an_unflagged_module_may_still_hook_a_flagged_command()
    {
        var catalog = ModuleCatalog.Build([new PreviewToyModule(), new UnflaggedHookModule()]);

        Assert.Equal(Preview, catalog.FeatureOf(typeof(PreviewNote)));
    }

    private static string ResultTextOf(ExecutionResult result) =>
        string.Join("; ", result.Errors.Select(e => $"{e.Code} ({e.Field}): {e.Message}"));

    // ---- Modules of the catalog and ring scenarios -------------------------------------------------------------

    [ContractName("ring-probe.probe")]
    private sealed record ProbeRing(Guid CommandId) : Command(CommandId);

    [ContractName("ring-probe.probed")]
    private sealed record RingProbed(ReleaseRing Ring) : Event;

    private sealed record RingProbeState(int Count);

    private sealed class RingProbeModule : IModule
    {
        public string Name => "ring-probe";

        public void Register(IModuleBuilder builder) => builder
            .Event<RingProbed>()
            .Projection<RingProbeState>("ring-probe", (s, e) => e is RingProbed ? new RingProbeState((s?.Count ?? 0) + 1) : s)
            .Handle<ProbeRing>((c, reads) => Decision.Emit(StreamId.For("ring-probe", "probes"), new RingProbed(FeatureFlags.Ring(reads))));
    }

    [ContractName("conflict.do")]
    [Feature("toy-inner")]
    private sealed record ConflictDo(Guid CommandId) : Command(CommandId);

    [Feature("toy-outer")]
    private sealed class ConflictModule : IModule
    {
        public string Name => "conflict";

        public void Register(IModuleBuilder builder) => builder.Handle<ConflictDo>((c, reads) => Decision.None);
    }

    [ContractName("same.do")]
    [Feature("toy-same")]
    private sealed record SameDo(Guid CommandId) : Command(CommandId);

    [Feature("toy-same")]
    private sealed class SameFeatureModule : IModule
    {
        public string Name => "same";

        public void Register(IModuleBuilder builder) => builder.Handle<SameDo>((c, reads) => Decision.None);
    }

    [ContractName("hooking.do")]
    private sealed record HookingDo(Guid CommandId) : Command(CommandId);

    [Feature("toy-hooks")]
    private sealed class HookingModule(bool validate) : IModule
    {
        public string Name => "hooking";

        public void Register(IModuleBuilder builder)
        {
            builder.Handle<HookingDo>((c, reads) => Decision.None);
            if (validate)
            {
                builder.Validate<PlainNote>(new NoValidation());
            }
            else
            {
                builder.React<PreviewNoted>(new NoReaction());
            }
        }
    }

    private sealed class UnflaggedHookModule : IModule
    {
        public string Name => "unflagged-hook";

        public void Register(IModuleBuilder builder) => builder.Validate<PreviewNote>(new NoValidation());
    }

    private sealed class NoValidation : ICommandValidator<PlainNote>, ICommandValidator<PreviewNote>
    {
        public IEnumerable<TypedError> Validate(PlainNote command, IReadContext reads) => [];

        public IEnumerable<TypedError> Validate(PreviewNote command, IReadContext reads) => [];
    }

    private sealed class NoReaction : ISyncReactor<PreviewNoted>
    {
        public IEnumerable<Command> React(PreviewNoted @event, IReadContext reads) => [];
    }
}
