using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.ArchiveToys;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md (#699), sections 1 and 2 on the in-memory kernel: the archive record of a company,
/// changed by <c>company.archive</c> and the person-only <c>company.unarchive</c>, and the gate that refuses every
/// command of people, agents and plugins in an archived company. Scenarios run through the Scenario DSL also simulate and
/// check that simulate equals execute (design rule 3). CA8 (finance's company check) is in the finance tests,
/// CA19 (a decision rerun) in the PostgreSQL kernel tests, CA23/CA24 with the personal-data toy module there too.
/// </summary>
public sealed class CompanyArchiveTests
{
    /// <summary>The text the gate's suggestion gives (spec Model, "The error").</summary>
    private const string UnarchiveHint = "A person with the company setup role can unarchive the company.";

    private static Guid Id() => Guid.NewGuid();

    private static Scenario Toys() => Scenario.For(new ArchiveToyModule());

    private static InMemoryKernel NewKernel(params IModule[] more) => new([new ArchiveToyModule(), .. more]);

    private static StreamId RecordOfA => CompanyArchive.RecordOf(A);

    private static StoredRecordVersion[] VersionsOf(InMemoryKernel kernel, CompanyId company) =>
        [.. kernel.RecordVersions.Where(v => v.Record == CompanyArchive.RecordOf(company)).OrderBy(v => v.Version)];

    private static bool? ArchivedNow(InMemoryKernel kernel, CompanyId company) => kernel.State<CompanyArchiveState>(CompanyArchive.RecordOf(company))?.Archived;

    private static string Text(ExecutionResult result) => string.Join("; ", result.Errors.Select(e => $"{e.Code} ({e.Field}, {e.Rule})"));

    private static void Run(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var result = kernel.Execute(context, CommandPlan.Of(commands));
        Assert.True(result.Committed && result.Succeeded, Text(result));
    }

    private static InMemoryKernel ArchivedA(params IModule[] more)
    {
        var kernel = NewKernel(more);
        Run(kernel, PersonIn(A), new ArchiveCompany(Id()));
        Assert.True(ArchivedNow(kernel, A), "Test setup: A must be archived.");
        return kernel;
    }

    private static void AssertArchivedError(TypedError error, string command)
    {
        Assert.Equal(CompanyArchiveErrorCodes.Archived, error.Code);
        Assert.Null(error.Field);
        Assert.Equal("company-not-archived", error.Rule);
        Assert.NotNull(error.Args);
        Assert.Equal(command, error.Args["command"]);
        Assert.NotNull(error.Suggestion);
        Assert.Equal("company.unarchive", error.Suggestion.Command);
        Assert.Equal(UnarchiveHint, error.Suggestion.Reason);
    }

    // ---- Model -----------------------------------------------------------------------------------------------------

    [Fact]
    public void Model_the_archive_record_is_keyed_by_the_company_in_the_kernel_category()
    {
        Assert.Equal("company-archive", CompanyArchive.Category);
        Assert.Equal("company-archive/00000000-0000-0000-0000-0000000000c1", CompanyArchive.RecordOf(A).ToString());
        Assert.Equal("company-archive/00000000-0000-0000-0000-0000000000c2", CompanyArchive.RecordOf(B).ToString());
    }

    [Fact]
    public void Model_the_commands_have_their_contract_names_and_require_a_reason()
    {
        Assert.Equal("company.archive", ContractNameAttribute.Of(typeof(ArchiveCompany)));
        Assert.Equal("company.unarchive", ContractNameAttribute.Of(typeof(UnarchiveCompany)));
        Assert.NotNull(Attribute.GetCustomAttribute(typeof(ArchiveCompany), typeof(RequiresReasonAttribute)));
        Assert.NotNull(Attribute.GetCustomAttribute(typeof(UnarchiveCompany), typeof(RequiresReasonAttribute)));
        Assert.Equal(["CommandId"], typeof(ArchiveCompany).GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").ToArray());
        Assert.Equal(["CommandId"], typeof(UnarchiveCompany).GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").ToArray());
    }

    [Fact]
    public void Model_the_kernel_handles_both_commands_without_any_module_installed()
    {
        var catalog = ModuleCatalog.Build([new ArchiveToyModule()]);

        Assert.Contains(typeof(ArchiveCompany), catalog.KernelCommands.Keys);
        Assert.Contains(typeof(UnarchiveCompany), catalog.KernelCommands.Keys);
        Assert.Equal(typeof(CompanyArchiveState), catalog.Records[CompanyArchive.Category]);
    }

    [Fact]
    public void Model_a_handler_reads_the_archive_through_the_read_context_as_a_value_read()
    {
        var kernel = NewKernel();
        Run(kernel, PersonIn(A), new ProbeArchive(Id(), B.Value));
        Run(kernel, PersonIn(B), new ArchiveCompany(Id()));
        Run(kernel, PersonIn(A), new ProbeArchive(Id(), B.Value));

        var seen = kernel.Log.Select(e => e.Event).OfType<ArchiveProbed>().Select(p => (p.Company, p.Archived)).ToArray();
        Assert.Equal([(B.Value, false), (B.Value, true)], seen);
        var audit = kernel.Audit.Last(a => a.CommandName == "toy.probe-archive");
        Assert.Contains(audit.Reads, r => r.Kind == AuditReadKind.Value && r.Stream == CompanyArchive.RecordOf(B));
    }

    [Fact]
    public void Model_the_gate_reads_the_archive_record_as_a_value_read_and_the_audit_lists_it()
    {
        var result = Toys().When(new ToyNote(Id(), "hello"));

        Assert.True(result.Executed.Succeeded, Text(result.Executed));
        var audit = result.Kernel.Audit.Single(a => a.CommandName == "toy.note");
        Assert.Contains(audit.Reads, r => r.Kind == AuditReadKind.Value && r.Stream == RecordOfA);
    }

    // ---- 1. Archiving and unarchiving -------------------------------------------------------------------------------

    [Fact]
    public void CA1_a_person_archives_the_company_and_its_record_gets_version_one_with_no_events()
    {
        var result = Toys()
            .As(PersonIn(A) with { Provenance = new Provenance("Trial copy") })
            .When(new ArchiveCompany(Id()));

        Assert.True(result.Executed.Succeeded, Text(result.Executed));
        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal(RecordOfA, saved.Record);
        Assert.Equal(1L, saved.Version);
        Assert.Equal(new CompanyArchiveState(true), saved.State);
        Assert.Empty(result.Executed.Events);
        Assert.Empty(result.Kernel.Log);
        Assert.True(ArchivedNow(result.Kernel, A));
        Assert.Null(ArchivedNow(result.Kernel, B));
    }

    [Fact]
    public void CA1_the_change_log_names_the_person_and_the_reason()
    {
        var archive = new ArchiveCompany(Id());
        var result = Toys()
            .As(PersonIn(A) with { Provenance = new Provenance("Trial copy") })
            .When(archive);

        var version = Assert.Single(VersionsOf(result.Kernel, A));
        Assert.Equal((1L, archive.CommandId), (version.Version, version.CommandId));
        Assert.Equal(new CompanyArchiveState(true), version.State);
        var audit = Assert.Single(result.Kernel.Audit, a => a.CommandId == version.CommandId);
        Assert.Equal("company.archive", audit.CommandName);
        Assert.Equal(TestContexts.Default.Actor, audit.Actor);
        Assert.Equal(A, audit.Company);
        Assert.Equal("Trial copy", audit.Provenance.Reason);
    }

    [Fact]
    public void CA2_a_person_unarchives_and_the_record_gets_version_two_with_no_events()
    {
        var result = Toys().As(PersonIn(A))
            .GivenExecuted(new ArchiveCompany(Id()))
            .When(new UnarchiveCompany(Id()));

        Assert.True(result.Executed.Succeeded, Text(result.Executed));
        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal((RecordOfA, 2L), (saved.Record, saved.Version));
        Assert.Equal(new CompanyArchiveState(false), saved.State);
        Assert.Empty(result.Executed.Events);
        Assert.False(ArchivedNow(result.Kernel, A));
        Assert.Equal([true, false], VersionsOf(result.Kernel, A).Select(v => ((CompanyArchiveState)v.State).Archived));
    }

    [Fact]
    public void CA3_archiving_an_archived_company_is_accepted_and_saves_nothing()
    {
        var result = Toys()
            .GivenExecuted(new ArchiveCompany(Id()))
            .When(new ArchiveCompany(Id()));

        Assert.True(result.Executed.Succeeded, Text(result.Executed));
        Assert.True(result.Executed.Committed);
        Assert.Empty(result.Executed.Records);
        Assert.Single(VersionsOf(result.Kernel, A));
        Assert.True(ArchivedNow(result.Kernel, A));
    }

    [Fact]
    public void CA4_unarchiving_a_company_never_archived_is_accepted_and_saves_nothing()
    {
        var result = Toys().As(PersonIn(A)).When(new UnarchiveCompany(Id()));

        Assert.True(result.Executed.Succeeded, Text(result.Executed));
        Assert.Empty(result.Executed.Records);
        Assert.Empty(VersionsOf(result.Kernel, A));
        Assert.Null(ArchivedNow(result.Kernel, A));
    }

    [Fact]
    public void CA4_unarchiving_an_unarchived_company_is_accepted_and_saves_nothing()
    {
        var result = Toys().As(PersonIn(A))
            .GivenExecuted(new ArchiveCompany(Id()), new UnarchiveCompany(Id()))
            .When(new UnarchiveCompany(Id()));

        Assert.True(result.Executed.Succeeded, Text(result.Executed));
        Assert.Empty(result.Executed.Records);
        Assert.Equal([1L, 2L], VersionsOf(result.Kernel, A).Select(v => v.Version));
        Assert.False(ArchivedNow(result.Kernel, A));
    }

    [Fact]
    public void CA5_the_same_command_again_is_a_duplicate_and_the_log_has_one_change()
    {
        var kernel = NewKernel();
        var archive = new ArchiveCompany(Id());

        var first = kernel.Execute(PersonIn(A), CommandPlan.Of(archive));
        var again = kernel.Execute(PersonIn(A), CommandPlan.Of(archive));

        Assert.True(first.Committed, Text(first));
        Assert.False(first.Duplicate);
        Assert.True(again.Duplicate, "A retry with the same command id must be answered as a duplicate.");
        var version = Assert.Single(VersionsOf(kernel, A));
        Assert.Equal((1L, archive.CommandId), (version.Version, version.CommandId));
        Assert.Single(kernel.Audit, a => a.CommandId == archive.CommandId);
    }

    public static TheoryData<string, string> MissingReasons() => new()
    {
        { "person", "requires-reason" },
        { "plugin", "requires-reason" },
        { "agent", "agent-reason" },
    };

    [Theory]
    [MemberData(nameof(MissingReasons))]
    public void CA6_archiving_without_a_reason_is_refused_and_the_simulation_warns(string kind, string rule)
    {
        var kernel = NewKernel();
        var context = TestContexts.WithoutReason(Of(kind, A));

        var simulated = kernel.Simulate(context, CommandPlan.Of(new ArchiveCompany(Id())));
        var executed = kernel.Execute(context, CommandPlan.Of(new ArchiveCompany(Id())));

        Assert.False(executed.Committed);
        var error = Assert.Single(executed.Errors);
        Assert.Equal((KernelErrorCodes.ReasonRequired, "provenance.reason", rule), (error.Code, error.Field, error.Rule));
        Assert.Contains(simulated.Warnings, w => w.Code == KernelErrorCodes.ReasonRequired);
        Assert.Empty(VersionsOf(kernel, A));
        Assert.Null(ArchivedNow(kernel, A));
        Assert.Empty(kernel.Audit);
    }

    [Fact]
    public void CA6_unarchiving_without_a_reason_is_refused_and_the_company_stays_archived()
    {
        var kernel = ArchivedA();

        var executed = kernel.Execute(TestContexts.WithoutReason(PersonIn(A)), CommandPlan.Of(new UnarchiveCompany(Id())));

        Assert.False(executed.Committed);
        var error = Assert.Single(executed.Errors);
        Assert.Equal((KernelErrorCodes.ReasonRequired, "provenance.reason", "requires-reason"), (error.Code, error.Field, error.Rule));
        Assert.True(ArchivedNow(kernel, A));
        Assert.Single(VersionsOf(kernel, A));
    }

    [Fact]
    public void CA7_archiving_in_process_with_no_company_is_refused_company_required_and_only_that()
    {
        var noCompany = PersonIn(new CompanyId(Guid.Empty));

        var result = Toys().As(noCompany).When(new ArchiveCompany(Id()))
            .ThenRefused(AccessErrorCodes.CompanyRequired, field: "companyId");

        var error = Assert.Single(result.Executed.Errors);
        Assert.Equal("company-required", error.Rule);
        Assert.Empty(result.Kernel.RecordVersions);
        Assert.Empty(result.Kernel.Audit);
    }

    [Fact]
    public void CA7_unarchiving_in_process_with_no_company_is_refused_company_required_and_only_that()
    {
        var noCompany = PersonIn(new CompanyId(Guid.Empty));

        var result = Toys().As(noCompany).When(new UnarchiveCompany(Id()))
            .ThenRefused(AccessErrorCodes.CompanyRequired, field: "companyId");

        Assert.Equal("company-required", Assert.Single(result.Executed.Errors).Rule);
        Assert.Empty(result.Kernel.RecordVersions);
    }

    public static TheoryData<string> NonPersons() => ["agent", "agent-for-admin", "plugin", "system"];

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void CA9_only_a_person_may_unarchive(string kind)
    {
        var kernel = ArchivedA();

        var simulated = kernel.Simulate(Of(kind, A), CommandPlan.Of(new UnarchiveCompany(Id())));
        var result = kernel.Execute(Of(kind, A), CommandPlan.Of(new UnarchiveCompany(Id())));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal(CompanyArchiveErrorCodes.UnarchiveNeedsPerson, error.Code);
        Assert.Null(error.Field);
        Assert.Equal("person-required", error.Rule);
        Assert.Equal(CompanyArchiveErrorCodes.UnarchiveNeedsPerson, Assert.Single(simulated.Errors).Code);
        Assert.True(ArchivedNow(kernel, A));
        Assert.Single(VersionsOf(kernel, A));
    }

    public static TheoryData<string> Archivers() => ["person", "agent", "plugin"];

    [Theory]
    [MemberData(nameof(Archivers))]
    public void CA9_a_person_agent_or_plugin_with_a_reason_may_archive(string kind)
    {
        // Decision 8: archiving is safe to leave to an agent; only unarchiving is a person's.
        var result = Toys().As(Of(kind, A)).When(new ArchiveCompany(Id()));

        Assert.True(result.Executed.Succeeded, Text(result.Executed));
        Assert.True(ArchivedNow(result.Kernel, A));
    }

    [Fact]
    public void CA10_archiving_one_company_changes_nothing_for_another()
    {
        var result = Toys()
            .GivenExecutedAs(PersonIn(A), new ArchiveCompany(Id()))
            .As(PersonIn(B))
            .When(new ToyNote(Id(), "in B"))
            .ThenEventsIn(Notes(B), new ToyNoted("in B"))
            .ThenState(Notes(B), new ToyNoteState("in B", 1));

        Assert.True(ArchivedNow(result.Kernel, A));
        Assert.Null(ArchivedNow(result.Kernel, B));
        Assert.Empty(VersionsOf(result.Kernel, B));
    }

    [Theory]
    [InlineData("person")]
    [InlineData("agent")]
    public void CA12_the_generic_restore_of_the_archive_record_is_refused(string kind)
    {
        var kernel = NewKernel();
        Run(kernel, PersonIn(A), new ArchiveCompany(Id()));
        Run(kernel, PersonIn(A), new UnarchiveCompany(Id()));

        var result = kernel.Execute(Of(kind, A), CommandPlan.Of(new RestoreRecordVersion(Id(), RecordOfA.ToString(), 1)));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((CompanyArchiveErrorCodes.RestoreNotSupported, "record"), (error.Code, error.Field));
        Assert.Equal("company.archive", error.Suggestion?.Command);
        Assert.Equal([1L, 2L], VersionsOf(kernel, A).Select(v => v.Version));
        Assert.False(ArchivedNow(kernel, A));
    }

    // ---- 2. The gate -----------------------------------------------------------------------------------------------

    public static TheoryData<string> GatedActors() => ["person", "agent", "plugin"];

    [Theory]
    [MemberData(nameof(GatedActors))]
    public void CA13_a_command_in_an_archived_company_is_refused(string kind)
    {
        var result = Toys()
            .GivenExecutedAs(PersonIn(A), new ArchiveCompany(Id()))
            .As(Of(kind, A))
            .When(new ToyNote(Id(), "too late"))
            .ThenRefused(CompanyArchiveErrorCodes.Archived);

        AssertArchivedError(Assert.Single(result.Executed.Errors), "toy.note");
        Assert.False(result.Executed.Committed);
        Assert.DoesNotContain(result.Kernel.Log, e => e.Event is ToyNoted);
        Assert.DoesNotContain(result.Kernel.Audit, a => a.CommandName == "toy.note");
        Assert.Null(result.Kernel.State<ToyNoteState>(Notes(A)));
    }

    [Fact]
    public void CA14_the_simulation_of_a_command_in_an_archived_company_has_the_same_error_and_writes_nothing()
    {
        var kernel = ArchivedA();
        var log = kernel.Log.Count;
        var audit = kernel.Audit.Count;
        var versions = kernel.RecordVersions.Count;

        var simulated = kernel.Simulate(PersonIn(A), CommandPlan.Of(new ToyNote(Id(), "preview")));

        Assert.False(simulated.Succeeded);
        Assert.False(simulated.Committed);
        AssertArchivedError(Assert.Single(simulated.Errors), "toy.note");
        Assert.Equal((log, audit, versions), (kernel.Log.Count, kernel.Audit.Count, kernel.RecordVersions.Count));
    }

    [Fact]
    public void CA15_the_gate_runs_before_the_commands_defaulters_and_validators()
    {
        var spy = new ArchiveHookSpy();
        var result = Scenario.For(new ArchiveToyModule(), new ArchiveToyHooksModule(spy))
            .GivenExecuted(new ArchiveCompany(Id()))
            .When(new ToyNote(Id(), "hooked"))
            .ThenRefused(CompanyArchiveErrorCodes.Archived);

        AssertArchivedError(Assert.Single(result.Executed.Errors), "toy.note");
        Assert.DoesNotContain(result.Executed.Errors, e => e.Code == ArchiveToyHooksModule.RefusedCode);
        Assert.Equal((0, 0), (spy.Defaulted, spy.Validated));
    }

    [Fact]
    public void CA15_control_the_hooks_refuse_the_note_in_a_company_that_is_not_archived()
    {
        // Without this the CA15 test above could pass because the hooks never run at all.
        var spy = new ArchiveHookSpy();
        var kernel = new InMemoryKernel(new ArchiveToyModule(), new ArchiveToyHooksModule(spy));

        var result = kernel.Execute(PersonIn(B), CommandPlan.Of(new ToyNote(Id(), "hooked")));

        Assert.False(result.Committed);
        Assert.Equal(ArchiveToyHooksModule.RefusedCode, Assert.Single(result.Errors).Code);
        Assert.Equal((1, 1), (spy.Defaulted, spy.Validated));
    }

    [Fact]
    public void CA16_a_plan_of_two_steps_in_an_archived_company_is_refused_on_its_first_step_and_nothing_commits()
    {
        var result = Toys()
            .GivenExecuted(new ArchiveCompany(Id()))
            .When(new ToyNote(Id(), "first"), new ToyNote(Id(), "second"))
            .ThenRefused(CompanyArchiveErrorCodes.Archived);

        Assert.False(result.Executed.Committed);
        var first = result.Executed.Steps[0];
        AssertArchivedError(Assert.Single(first.Errors), "toy.note");
        Assert.All(result.Executed.Errors, e => Assert.Equal(CompanyArchiveErrorCodes.Archived, e.Code));
        Assert.DoesNotContain(result.Kernel.Log, e => e.Event is ToyNoted);
    }

    [Fact]
    public void CA17_a_plan_that_unarchives_first_may_run_a_command_in_a_later_step()
    {
        var result = Toys().As(PersonIn(A))
            .GivenExecuted(new ArchiveCompany(Id()))
            .When(new UnarchiveCompany(Id()), new ToyNote(Id(), "back in business"));

        Assert.True(result.Executed.Succeeded, Text(result.Executed));
        Assert.True(result.Executed.Committed);
        Assert.False(ArchivedNow(result.Kernel, A));
        Assert.Equal([1L, 2L], VersionsOf(result.Kernel, A).Select(v => v.Version));
        Assert.Equal(new ToyNoteState("back in business", 1), result.Kernel.State<ToyNoteState>(Notes(A)));
    }

    [Fact]
    public void CA18_a_plan_that_archives_first_refuses_a_command_in_a_later_step_and_the_whole_plan_with_it()
    {
        var result = Toys()
            .When(new ArchiveCompany(Id()), new ToyNote(Id(), "after the archive"))
            .ThenRefused(CompanyArchiveErrorCodes.Archived);

        Assert.False(result.Executed.Committed);
        AssertArchivedError(result.Executed.Errors.Single(e => e.Code == CompanyArchiveErrorCodes.Archived), "toy.note");
        Assert.Null(ArchivedNow(result.Kernel, A));
        Assert.Empty(result.Kernel.RecordVersions);
        Assert.DoesNotContain(result.Kernel.Log, e => e.Event is ToyNoted);
    }

    public static TheoryData<string> KernelCommandsInA() => ["period.close", "schedule.create", "record.restore-version", "approval.approve"];

    private static Command KernelCommand(string name) => name switch
    {
        "period.close" => new ClosePeriod(Id(), new DateOnly(2026, 11, 1)),
        "schedule.create" => new CreateSchedule(Id(), "nightly", "Nightly", [new ScheduledStep("toy.note", System.Text.Json.JsonDocument.Parse("""{"text":"tick"}""").RootElement.Clone())], new Recurrence("0 17 * * *", "Europe/Tallinn")),
        "record.restore-version" => new RestoreRecordVersion(Id(), "schedule/" + A + ":nightly", 1),
        "approval.approve" => new ApproveApproval(Id(), Guid.NewGuid()),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    [Theory]
    [MemberData(nameof(KernelCommandsInA))]
    public void CA20_kernel_commands_are_gated_like_module_commands(string command)
    {
        var kernel = new InMemoryKernel(new ArchiveToyModule(), new SchedulerModule());
        Run(kernel, PersonIn(A), new OpenPeriod(Id(), new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)));
        Run(kernel, PersonIn(A), new ArchiveCompany(Id()));
        var person = TestContexts.SignedIn(DateTimeOffset.UtcNow, PersonIn(A));

        var result = kernel.Execute(person, CommandPlan.Of(KernelCommand(command)));

        Assert.False(result.Committed);
        AssertArchivedError(Assert.Single(result.Errors), command);
    }

    [Fact]
    public void CA21_the_plan_level_reason_check_comes_before_the_gate()
    {
        var kernel = ArchivedA();

        var result = kernel.Execute(TestContexts.WithoutReason(AgentIn(A)), CommandPlan.Of(new ToyNote(Id(), "no reason")));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((KernelErrorCodes.ReasonRequired, "agent-reason"), (error.Code, error.Rule));
    }

    [Fact]
    public void CA21_simulated_the_plan_carries_the_reason_warning_and_is_refused_company_archived()
    {
        var kernel = ArchivedA();
        var versions = kernel.RecordVersions.Count;
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.WithoutReason(AgentIn(A)), CommandPlan.Of(new ToyNote(Id(), "no reason")));

        Assert.False(simulated.Committed);
        Assert.Contains(simulated.Warnings, w => w.Code == KernelErrorCodes.ReasonRequired);
        var error = Assert.Single(simulated.Errors);
        Assert.Equal((CompanyArchiveErrorCodes.Archived, "company-not-archived"), (error.Code, error.Rule));
        Assert.Equal((versions, log), (kernel.RecordVersions.Count, kernel.Log.Count));
    }

    [Fact]
    public void CA22_a_tenant_level_command_whose_context_names_no_company_is_accepted()
    {
        // The gateway runs a tenant-level command with no company in its context (decision 5); in process that is an
        // empty company id. feature.enable is the kernel's own tenant-level command.
        var kernel = ArchivedA();

        var result = kernel.Execute(PersonIn(new CompanyId(Guid.Empty)), CommandPlan.Of(new EnableFeature(Id(), "toy-preview")));

        Assert.True(result.Committed, Text(result));
        Assert.Equal(["toy-preview"], kernel.State<FeatureSetState>(FeatureFlags.RecordOf(TestContexts.Default.Tenant))?.Enabled);
    }

    [Fact]
    public void CA25_the_system_actor_is_not_gated()
    {
        // Decision 3: a worker that follows events finishes in an archived company what was committed before.
        var result = Toys()
            .GivenExecutedAs(PersonIn(A), new ArchiveCompany(Id()))
            .As(SystemIn(A))
            .When(new ToyNote(Id(), "follow-up"))
            .ThenEventsIn(Notes(A), new ToyNoted("follow-up"));

        Assert.True(ArchivedNow(result.Kernel, A));
    }

    [Fact]
    public void CA25_a_reactor_follow_up_of_an_event_committed_before_the_archive_is_accepted_as_the_system()
    {
        // The event arrives after the archive; its asynchronous follow-up is submitted as the system actor.
        var kernel = NewKernel();
        Run(kernel, PersonIn(A), new ToyNote(Id(), "before"));
        Run(kernel, PersonIn(A), new ArchiveCompany(Id()));

        var followUp = kernel.Execute(SystemIn(A), CommandPlan.Of(new ToyNote(Id(), "answer to before")));

        Assert.True(followUp.Committed, Text(followUp));
        Assert.Equal(new ToyNoteState("answer to before", 2), kernel.State<ToyNoteState>(Notes(A)));
    }

    [Fact]
    public void CA26_a_module_command_may_not_be_exempt_from_the_archive()
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new ExemptToyModule()]));

        Assert.Contains("toy.exempt-note", failure.Message, StringComparison.Ordinal);
        Assert.Single(failure.Problems);
    }

    [Fact]
    public void CA26_the_kernel_commands_exempt_from_the_archive_are_exactly_the_four()
    {
        var catalog = ModuleCatalog.Build([new ArchiveToyModule()]);

        var exempt = catalog.KernelCommands
            .Where(c => Attribute.IsDefined(c.Key, typeof(AllowedInArchivedCompanyAttribute)))
            .Select(c => c.Value)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["company.archive", "company.unarchive", "person-data.erase", "person-data.export"], exempt);
    }
}
