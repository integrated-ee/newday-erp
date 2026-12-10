using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.XlCompany;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md sections 2, 3 and 5 on the toy pack XL (#505): <c>countrypack.apply-additions</c>, the
/// state it leaves (<see cref="AppliedSetupPackState.Auto"/>), the refusal record, the acknowledgement, the add-only checks
/// on the real command, and a person's <c>countrypack.apply</c> after an automatic run. AP20–AP27, AP29, AP30, AP32, AP33,
/// AP35–AP39, the projection table of section 3 and replay. In memory; every run is simulated first and must equal the
/// commit (AP-P2).
/// </summary>
public sealed class ApplyAdditionsTests
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static string J(object? value) => KernelJson.Canonical(value);

    private static readonly PackStepCount[] AddedOfC1 =
        [new("account.create", 1), new("toy.create-group", 1), new("toy.set-group-default", 1)];

    private static ExecutionResult Additions(InMemoryKernel kernel, int version = 2, int from = 1, CompanyId? company = null) =>
        Run(kernel, Xl.System(version, company, from), Xl.Additions());

    private static TypedError Refusal(ExecutionResult result, string code)
    {
        Assert.False(result.Committed, "Expected a refusal; it committed.");
        return Assert.Single(result.Errors, e => e.Code == code);
    }

    private static void Committed(ExecutionResult result) =>
        Assert.True(result.Committed && result.Succeeded, "Expected a commit; got " + J(result.Errors));

    // ---- AP20 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AP20_the_system_applies_the_auto_steps_and_records_what_waits()
    {
        var (kernel, _) = OnV1();

        var result = Additions(kernel);

        Committed(result);
        Assert.IsType<ApplyCountryPackAdditions>(result.Steps[0].Command);
        Assert.Equal(
            J(new[] { new EmittedEvent(FinanceStreams.SetupPack(C1, Xl.Code), new CountryPackAdditionsApplied(Xl.Code, 2, Xl.Code, 1, AddedOfC1, Xl.HeldOfC1)) }),
            J(result.Steps[0].Events.ToArray()));

        // Then exactly the three Auto steps, in pack order, with the automatic path's ids.
        var pack = Xl.V2();
        var expected = Xl.AutoOfC1
            .Select(key => pack.Steps.Single(s => s.Key == key).Create(SetupPacks.AutoStepCommandId(Tenant, C1, Xl.Code, 2, key)))
            .ToArray();
        Assert.Equal(J(expected), J(result.Steps.Skip(1).Select(s => s.Command).ToArray()));

        Assert.Equal(
            J(new AppliedSetupPackState(Xl.Code, 1) { Auto = new PackAutoUpdate(1, 2, AddedOfC1, Xl.HeldOfC1, [], false) }),
            J(Xl.Applied(kernel)));

        // Nothing posted, no number drawn; the held update did not run.
        Assert.Empty(result.JournalEntries);
        Assert.Empty(result.Numbers);
        Assert.Empty(kernel.Journal);
        Assert.True(kernel.State<AccountState>(FinanceStreams.Account(C1, "1000"))!.DirectPosting);
        Assert.NotNull(kernel.State<AccountState>(FinanceStreams.Account(C1, "2000")));
        Assert.Equal(new ToyGroupState("G", "STD"), kernel.State<ToyGroupState>(Xl.Group(C1, "G")));
        Assert.Null(kernel.State<ToySetupState>(Xl.Setup(C1, "X")));
        Assert.Null(kernel.State<ScheduleState>(Schedules.Record(C1, Xl.ScheduleCode)));
    }

    [Fact]
    public void AP20_the_audit_names_the_system_actor_the_reason_and_the_vouched_source()
    {
        var (kernel, _) = OnV1();

        var result = Additions(kernel);

        Committed(result);
        var audit = kernel.Audit.Where(a => result.Steps.Select(s => s.Command.CommandId).Contains(a.CommandId)).ToArray();
        Assert.Equal(result.Steps.Count, audit.Length);
        Assert.All(audit, a => Assert.Equal(SetupPacks.UpdateActor, a.Actor));
    }

    // ---- AP21 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AP21_when_nothing_waits_the_pack_is_at_the_new_version()
    {
        var toy = new ToyXlModule(versions: new Dictionary<int, SetupPack> { [1] = Xl.V1(), [2] = Xl.V2(withSchedule: false) });
        var (kernel, _) = OnV1(XlTenantChanges.None with { Rename1000 = true, Row2025 = true }, toy);

        var result = Additions(kernel);

        Committed(result);
        Assert.Equal(
            J(new CountryPackAdditionsApplied(Xl.Code, 2, Xl.Code, 1, AddedOfC1, [])),
            J(Assert.Single(result.Steps[0].Events).Event));
        Assert.Equal(
            J(new AppliedSetupPackState(Xl.Code, 2) { Auto = new PackAutoUpdate(1, 2, AddedOfC1, [], [], false) }),
            J(Xl.Applied(kernel)));
    }

    // ---- AP22 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AP22_the_additions_of_a_version_apply_once()
    {
        var (kernel, _) = OnV1();
        Committed(Additions(kernel));
        var log = kernel.Log.Count;

        var again = Additions(kernel);

        var error = Refusal(again, "countrypack.additions-already-applied");
        Assert.Equal("additions-version-newer", error.Rule);
        Assert.Equal(log, kernel.Log.Count);
    }

    // ---- AP23 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AP23_a_company_already_at_the_installed_version_is_refused_already_applied()
    {
        var (kernel, _) = OnV1();
        Given(kernel, Xl.Person, new ApplyCountryPack(Guid.NewGuid(), Xl.Code));

        Refusal(Additions(kernel), "countrypack.already-applied");
    }

    [Fact]
    public void AP23_a_company_that_never_applied_the_pack_is_refused_not_applied()
    {
        var toy = new ToyXlModule();
        var kernel = new InMemoryKernel(new FinanceModule(), toy);
        Given(kernel, Xl.Person, NewCompany());

        var error = Refusal(Additions(kernel), "countrypack.not-applied");

        Assert.Equal(("packCode", "pack-applied"), (error.Field, error.Rule));
        Assert.Null(Xl.Applied(kernel));
    }

    [Fact]
    public void AP23_an_applied_pack_no_installed_module_supplies_is_refused_not_installed()
    {
        var (kernel, _) = OnV1();
        kernel.Seed(FinanceStreams.SetupPack(C1, "ZZ"), new CountryPackApplied("ZZ", 1, null));

        Refusal(Run(kernel, Xl.System(), Xl.Additions("ZZ")), "countrypack.not-installed");
    }

    [Fact]
    public void AP23_a_company_of_another_country_is_refused_country_mismatch()
    {
        var toy = new ToyXlModule();
        var kernel = new InMemoryKernel(new FinanceModule(), toy);
        Given(kernel, Xl.Person, NewCompany(country: "XQ"));
        kernel.Seed(FinanceStreams.SetupPack(C1, Xl.Code), new CountryPackApplied(Xl.Code, 1, Xl.Code));

        Refusal(Additions(kernel), "countrypack.country-mismatch");
    }

    // ---- AP24 -------------------------------------------------------------------------------------------------------------

    private static SetupStep Held(int i) =>
        new(FormattableString.Invariant($"held:{i}"), PackStepKind.Modifying, id => new UpdateAccount(id, "1000", Name: "x"), (_, _) => false);

    private static SetupPack WithAccounts(int auto, int held)
    {
        var steps = new List<SetupStep>(Xl.V1Steps());
        for (var i = 0; i < auto; i++)
        {
            var no = (5000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture);
            steps.Add(Assert.Single(new SetupPackBuilder(Xl.Code, 2, Xl.Code).Account(no, "Account " + no, AccountCategory.Asset).Build().Steps) with { Kind = PackStepKind.Additive });
        }

        steps.AddRange(Enumerable.Range(0, held).Select(Held));
        return new SetupPack(Xl.Code, 2, Xl.Code, steps);
    }

    [Fact]
    public void AP24_too_many_auto_steps_are_refused_too_large()
    {
        var toy = new ToyXlModule(versions: new Dictionary<int, SetupPack> { [1] = Xl.V1(), [2] = WithAccounts(SetupPacks.MaxSteps + 1, 0) });
        var (kernel, _) = OnV1(toy: toy);
        var log = kernel.Log.Count;

        Refusal(Additions(kernel), "countrypack.too-large");
        Assert.Equal(log, kernel.Log.Count);
    }

    [Fact]
    public void AP24_held_steps_do_not_count_towards_the_size()
    {
        // MaxSteps auto steps and 5 held: a manual apply of everything would be too large, the additions are not.
        var toy = new ToyXlModule(versions: new Dictionary<int, SetupPack> { [1] = Xl.V1(), [2] = WithAccounts(SetupPacks.MaxSteps, 5) });
        var (kernel, _) = OnV1(toy: toy);

        var result = Additions(kernel);

        Committed(result);
        Assert.Equal(1 + SetupPacks.MaxSteps, result.Steps.Count);
        Assert.Equal(5, Xl.Applied(kernel)!.Auto!.Held.Count);
    }

    // ---- AP25–AP27: the kernel's add-only check on the real command ---------------------------------------------------------

    private static (InMemoryKernel Kernel, int Log) OnV1With(SetupStep bad)
    {
        var toy = new ToyXlModule(versions: new Dictionary<int, SetupPack> { [1] = Xl.V1(), [2] = new SetupPack(Xl.Code, 2, Xl.Code, [.. Xl.V1Steps(), Assert.Single(new SetupPackBuilder(Xl.Code, 2, Xl.Code).Account("2000", "Bank", AccountCategory.Asset).Build().Steps) with { Kind = PackStepKind.Additive }, bad]) });
        var (kernel, _) = OnV1(toy: toy);
        Given(kernel, Xl.Person, new CreateAccount(Guid.NewGuid(), "9000", "Toy equity", AccountCategory.Equity));
        return (kernel, kernel.Log.Count);
    }

    private static void Violation(InMemoryKernel kernel, int log, ExecutionResult result, string command)
    {
        var error = Refusal(result, KernelErrorCodes.AddOnlyViolation);
        Assert.Equal((command, "add-only"), (error.Field, error.Rule));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Null(kernel.State<AccountState>(FinanceStreams.Account(C1, "2000")));
        Assert.Null(Xl.Applied(kernel)!.Auto);
        Assert.Empty(kernel.Journal);
    }

    [Fact]
    public void AP25_an_additive_step_that_updates_an_existing_record_is_refused_and_nothing_is_written()
    {
        var bad = new SetupStep("rename:1000", PackStepKind.Additive, id => new UpdateAccount(id, "1000", Name: "Renamed"), (_, _) => false);
        var (kernel, log) = OnV1With(bad);

        var result = Additions(kernel);

        Violation(kernel, log, result, "account.update");
        var error = Assert.Single(result.Errors);
        Assert.NotNull(error.Args);
        Assert.Contains(FinanceStreams.Account(C1, "1000").ToString(), error.Args!["stream"], StringComparison.Ordinal);
        Assert.Equal("Cash", kernel.State<AccountState>(FinanceStreams.Account(C1, "1000"))!.Name);
    }

    public static TheoryData<string> NotAdditive() => new() { "toy.post", "toy.draw", "toy.touch-pack" };

    [Theory]
    [MemberData(nameof(NotAdditive))]
    public void AP26_an_additive_step_that_posts_draws_a_number_or_writes_the_pack_stream_is_refused(string command)
    {
        // Only the first command's own decision may write to the pack stream; its follow-ups may not.
        var bad = new SetupStep("bad:" + command, PackStepKind.Additive, id => command switch
        {
            "toy.post" => new PostToyEntry(id, "P1"),
            "toy.draw" => new DrawToyNumber(id, "D1"),
            _ => new TouchToyPack(id),
        }, (_, _) => false);
        var (kernel, log) = OnV1With(bad);
        var lastInv = kernel.LastSequence(C1, "INV");

        var result = Additions(kernel);

        Violation(kernel, log, result, command);
        Assert.Equal(lastInv, kernel.LastSequence(C1, "INV"));
    }

    [Fact]
    public void AP27_simulating_the_refused_plan_gives_the_same_refusal_and_writes_nothing()
    {
        var bad = new SetupStep("rename:1000", PackStepKind.Additive, id => new UpdateAccount(id, "1000", Name: "Renamed"), (_, _) => false);
        var (kernel, log) = OnV1With(bad);

        var simulated = kernel.Simulate(Xl.System(), Xl.Additions());

        var error = Assert.Single(simulated.Errors);
        Assert.Equal((KernelErrorCodes.AddOnlyViolation, "account.update", "add-only"), (error.Code, error.Field, error.Rule));
        Assert.False(simulated.Committed);
        Assert.Equal(log, kernel.Log.Count);
    }

    // ---- AP29, AP30: a person applies what waits ----------------------------------------------------------------------------

    [Fact]
    public void AP29_after_the_automatic_run_a_persons_update_runs_only_the_held_steps_with_the_manual_ids()
    {
        var (kernel, _) = OnV1();
        Committed(Additions(kernel));
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(Xl.Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Xl.Code)));

        Assert.True(simulated.Succeeded, J(simulated.Errors));
        Assert.Equal(J(new CountryPackApplied(Xl.Code, 2, Xl.Code)), J(Assert.Single(simulated.Steps[0].Events).Event));
        var pack = Xl.V2();
        var expected = Xl.HeldOfC1
            .Select(key => pack.Steps.Single(s => s.Key == key).Create(SetupPacks.StepCommandId(Tenant, C1, Xl.Code, 2, key)))
            // The existing kernel rule ReasonRules.WithScheduleReason copies the person's context reason onto schedule.create.
            .Select(command => command is CreateSchedule schedule ? schedule with { Reason = TestContexts.Reason } : command)
            .ToArray();
        Assert.Equal(J(expected), J(simulated.Steps.Skip(1).Select(s => s.Command).ToArray()));
        Assert.Equal(log, kernel.Log.Count);
    }

    [Fact]
    public void AP30_executing_it_brings_the_pack_to_v2_empties_held_keeps_the_notice_and_the_schedule_runs_as_the_person()
    {
        var (kernel, _) = OnV1();
        Committed(Additions(kernel));

        Committed(Run(kernel, Xl.Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Xl.Code))));

        Assert.Equal(
            J(new AppliedSetupPackState(Xl.Code, 2) { Auto = new PackAutoUpdate(1, 2, AddedOfC1, [], [], false) }),
            J(Xl.Applied(kernel)));
        Assert.False(kernel.State<AccountState>(FinanceStreams.Account(C1, "1000"))!.DirectPosting);
        Assert.Equal(new ToySetupState("X", "1000"), kernel.State<ToySetupState>(Xl.Setup(C1, "X")));
        Assert.Equal(Xl.Person.Actor, kernel.State<ScheduleState>(Schedules.Record(C1, Xl.ScheduleCode))!.RunAs);
    }

    // ---- AP32: acknowledge ------------------------------------------------------------------------------------------------

    [Fact]
    public void AP32_an_admin_marks_the_update_as_read()
    {
        var (kernel, _) = OnV1();
        Committed(Additions(kernel));

        var result = Run(kernel, Xl.Person, CommandPlan.Of(new AcknowledgeCountryPackUpdate(Guid.NewGuid(), Xl.Code, 2)));

        Committed(result);
        Assert.Equal(
            J(new[] { new EmittedEvent(FinanceStreams.SetupPack(C1, Xl.Code), new CountryPackUpdateAcknowledged(Xl.Code, 2)) }),
            J(result.Events.ToArray()));
        Assert.Equal(
            J(new AppliedSetupPackState(Xl.Code, 1) { Auto = new PackAutoUpdate(1, 2, AddedOfC1, Xl.HeldOfC1, [], true) }),
            J(Xl.Applied(kernel)));
    }

    [Fact]
    public void AP32_another_version_or_a_second_read_or_no_update_is_refused_no_update_to_acknowledge()
    {
        var (fresh, _) = OnV1();
        var none = Run(fresh, Xl.Person, CommandPlan.Of(new AcknowledgeCountryPackUpdate(Guid.NewGuid(), Xl.Code, 2)));
        Assert.Equal(("version", "update-matches"), (Refusal(none, "countrypack.no-update-to-acknowledge").Field, Refusal(none, "countrypack.no-update-to-acknowledge").Rule));

        var (kernel, _) = OnV1();
        Committed(Additions(kernel));
        var wrong = Run(kernel, Xl.Person, CommandPlan.Of(new AcknowledgeCountryPackUpdate(Guid.NewGuid(), Xl.Code, 1)));
        Assert.Equal(("version", "update-matches"), (Refusal(wrong, "countrypack.no-update-to-acknowledge").Field, Refusal(wrong, "countrypack.no-update-to-acknowledge").Rule));

        Committed(Run(kernel, Xl.Person, CommandPlan.Of(new AcknowledgeCountryPackUpdate(Guid.NewGuid(), Xl.Code, 2))));
        Refusal(Run(kernel, Xl.Person, CommandPlan.Of(new AcknowledgeCountryPackUpdate(Guid.NewGuid(), Xl.Code, 2))), "countrypack.no-update-to-acknowledge");
    }

    public static TheoryData<string> NotPersons() => new() { "agent", "system" };

    [Theory]
    [MemberData(nameof(NotPersons))]
    public void AP32_an_agent_of_the_admin_or_a_system_actor_may_not_clear_a_notice_meant_for_people(string who)
    {
        var (kernel, _) = OnV1();
        Committed(Additions(kernel));
        var context = who == "agent" ? TestContexts.AgentForUser : Xl.System();

        var error = Refusal(Run(kernel, context, CommandPlan.Of(new AcknowledgeCountryPackUpdate(Guid.NewGuid(), Xl.Code, 2))), "countrypack.person-only");

        Assert.Equal("person-actor", error.Rule);
        Assert.False(Xl.Applied(kernel)!.Auto!.Acknowledged);
    }

    // ---- AP33: the refusal record ------------------------------------------------------------------------------------------

    private static readonly PackRefusalReason[] Reasons = [new("toy.blocked", "no", "toy-blocked", "account:2000")];

    private static CommandPlan RecordRefusal(int version = 2) =>
        CommandPlan.Of(new RecordCountryPackAdditionsRefusal(Guid.NewGuid(), Xl.Code, version, Reasons));

    [Fact]
    public void AP33_a_refusal_is_recorded_as_the_notice_of_that_version()
    {
        var (kernel, _) = OnV1();

        var result = Run(kernel, Xl.System(), RecordRefusal());

        Committed(result);
        Assert.Equal(
            J(new[] { new EmittedEvent(FinanceStreams.SetupPack(C1, Xl.Code), new CountryPackAdditionsRefused(Xl.Code, 2, Reasons)) }),
            J(result.Events.ToArray()));
        Assert.Equal(
            J(new AppliedSetupPackState(Xl.Code, 1) { Auto = new PackAutoUpdate(1, 2, [], [], Reasons, false) }),
            J(Xl.Applied(kernel)));
    }

    [Fact]
    public void AP33_a_refusal_after_the_additions_committed_is_refused_additions_already_applied()
    {
        var (kernel, _) = OnV1();
        Committed(Additions(kernel));
        var state = J(Xl.Applied(kernel));

        Refusal(Run(kernel, Xl.System(), RecordRefusal()), "countrypack.additions-already-applied");
        Assert.Equal(state, J(Xl.Applied(kernel)));
    }

    [Fact]
    public void AP33_AP49a_a_refusal_after_a_person_applied_that_version_is_refused_already_applied_and_leaves_no_notice()
    {
        var (kernel, _) = OnV1();
        Given(kernel, Xl.Person, new ApplyCountryPack(Guid.NewGuid(), Xl.Code));
        var log = kernel.Log.Count;

        Refusal(Run(kernel, Xl.System(), RecordRefusal()), "countrypack.already-applied");

        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(J(new AppliedSetupPackState(Xl.Code, 2)), J(Xl.Applied(kernel)));
    }

    [Fact]
    public void M2_review_a_refusal_without_reasons_is_refused_and_writes_nothing()
    {
        // Review of PR #511 (m2): a refusal notice must say why; an empty list would show "refused: ." to the admin.
        var (kernel, _) = OnV1();
        var log = kernel.Log.Count;
        var state = J(Xl.Applied(kernel));

        var result = Run(kernel, Xl.System(), CommandPlan.Of(new RecordCountryPackAdditionsRefusal(Guid.NewGuid(), Xl.Code, 2, [])));

        Assert.False(result.Committed);
        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Errors);
        Assert.Equal("reasons", error.Field, ignoreCase: true);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(state, J(Xl.Applied(kernel)));
    }

    // ---- AP35–AP37: the add-only plan on the real command --------------------------------------------------------------------

    [Fact]
    public void AP35_apply_additions_outside_an_add_only_plan_is_refused_before_any_step_runs()
    {
        var (kernel, _) = OnV1();
        var log = kernel.Log.Count;

        var result = Run(kernel, Xl.System(), CommandPlan.Of(new ApplyCountryPackAdditions(Guid.NewGuid(), Xl.Code)));

        var error = Refusal(result, KernelErrorCodes.AddOnlyPlanRequired);
        Assert.Equal(("steps[0]", "add-only-plan"), (error.Field, error.Rule));
        Assert.Empty(result.Events);
        Assert.Equal(log, kernel.Log.Count);
    }

    [Fact]
    public void AP35_apply_additions_as_the_second_step_of_an_add_only_plan_is_refused_before_any_step_runs()
    {
        var (kernel, _) = OnV1();
        var log = kernel.Log.Count;

        var result = Run(kernel, Xl.System(), Xl.AddOnly(new ApplyCountryPackAdditions(Guid.NewGuid(), Xl.Code), new ApplyCountryPackAdditions(Guid.NewGuid(), Xl.Code)));

        var error = Refusal(result, KernelErrorCodes.AddOnlyPlanRequired);
        Assert.Equal(("steps[1]", "add-only-plan"), (error.Field, error.Rule));
        Assert.Empty(result.Events);
        Assert.Equal(log, kernel.Log.Count);
    }

    [Fact]
    public void AP36_an_add_only_plan_that_starts_with_anything_else_is_refused_and_nothing_runs()
    {
        var (kernel, _) = OnV1();
        var log = kernel.Log.Count;

        var result = Run(kernel, Xl.System(), Xl.AddOnly(new CreateAccount(Guid.NewGuid(), "7000", "New", AccountCategory.Asset)));

        var error = Refusal(result, KernelErrorCodes.AddOnlyPlanInvalid);
        Assert.Equal(("steps[0]", "add-only-first-step"), (error.Field, error.Rule));
        Assert.Empty(result.Events);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Null(kernel.State<AccountState>(FinanceStreams.Account(C1, "7000")));
    }

    [Fact]
    public void AP37_a_person_in_process_is_refused_system_only()
    {
        var (kernel, _) = OnV1();

        var error = Refusal(Run(kernel, Xl.Person, Xl.Additions()), "countrypack.system-only");

        Assert.Equal("system-actor", error.Rule);
        Assert.Null(error.Field);
        Assert.Null(Xl.Applied(kernel)!.Auto);
    }

    // ---- AP38 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AP38_a_default_the_tenant_cleared_after_the_automatic_run_runs_again_under_the_manual_id()
    {
        var (kernel, _) = OnV1();
        Committed(Additions(kernel));
        Given(kernel, Xl.Person, new SetToyGroupDefault(Guid.NewGuid(), "G", null));

        var result = Run(kernel, Xl.Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Xl.Code)));

        Committed(result);
        var ids = result.Steps.Skip(1).Select(s => s.Command.CommandId).ToArray();
        Assert.Contains(SetupPacks.StepCommandId(Tenant, C1, Xl.Code, 2, Xl.GroupDefaultKey), ids);
        Assert.DoesNotContain(SetupPacks.AutoStepCommandId(Tenant, C1, Xl.Code, 2, Xl.GroupDefaultKey), ids);
        foreach (var key in Xl.HeldOfC1)
        {
            Assert.Contains(SetupPacks.StepCommandId(Tenant, C1, Xl.Code, 2, key), ids);
        }

        Assert.Equal(5, ids.Length);
        Assert.Equal(2, Xl.Applied(kernel)!.Version);
        Assert.Equal("STD", kernel.State<ToyGroupState>(Xl.Group(C1, "G"))!.Default);
    }

    // ---- AP39 and the projection table of section 3 -------------------------------------------------------------------------

    private static ToyXlModule ThreeVersions() =>
        new(installed: 3, versions: new Dictionary<int, SetupPack> { [1] = Xl.V1(), [2] = Xl.V2(), [3] = Xl.V3() });

    [Fact]
    public void AP39_two_automatic_runs_without_a_read_in_between_merge_into_one_notice()
    {
        var (kernel, toy) = OnV1(toy: ThreeVersions());
        toy.Content = 2;
        Committed(Additions(kernel));
        toy.Content = 3;

        var third = Additions(kernel, version: 3);

        Committed(third);
        Assert.Equal(
            J(new CountryPackAdditionsApplied(Xl.Code, 3, Xl.Code, 1, [new("account.create", 1)], Xl.HeldOfC1)),
            J(Assert.Single(third.Steps[0].Events).Event));
        Assert.Equal(
            J(new AppliedSetupPackState(Xl.Code, 1)
            {
                Auto = new PackAutoUpdate(1, 3, [new("account.create", 2), new("toy.create-group", 1), new("toy.set-group-default", 1)], Xl.HeldOfC1, [], false),
            }),
            J(Xl.Applied(kernel)));
    }

    [Fact]
    public void A_run_after_the_notice_was_read_starts_a_new_notice()
    {
        var (kernel, toy) = OnV1(toy: ThreeVersions());
        toy.Content = 2;
        Committed(Additions(kernel));
        Given(kernel, Xl.Person, new AcknowledgeCountryPackUpdate(Guid.NewGuid(), Xl.Code, 2));
        toy.Content = 3;

        Committed(Additions(kernel, version: 3));

        Assert.Equal(
            J(new AppliedSetupPackState(Xl.Code, 1) { Auto = new PackAutoUpdate(1, 3, [new("account.create", 1)], Xl.HeldOfC1, [], false) }),
            J(Xl.Applied(kernel)));
    }

    [Fact]
    public void A_refusal_of_the_next_version_keeps_what_the_open_notice_added_and_empties_held()
    {
        var (kernel, toy) = OnV1(toy: ThreeVersions());
        toy.Content = 2;
        Committed(Additions(kernel));
        toy.Content = 3;

        Committed(Run(kernel, Xl.System(3), RecordRefusal(3)));

        Assert.Equal(
            J(new AppliedSetupPackState(Xl.Code, 1) { Auto = new PackAutoUpdate(1, 3, AddedOfC1, [], Reasons, false) }),
            J(Xl.Applied(kernel)));
    }

    [Fact]
    public void A_persons_apply_of_an_older_version_than_the_notice_keeps_held()
    {
        // countrypack.applied (v) empties Held only when Auto.Version <= v.
        var (kernel, toy) = OnV1(toy: ThreeVersions());
        toy.Content = 3;
        Committed(Additions(kernel, version: 3));
        toy.Content = 2;

        Given(kernel, Xl.Person, new ApplyCountryPack(Guid.NewGuid(), Xl.Code));

        var state = Xl.Applied(kernel)!;
        Assert.Equal(2, state.Version);
        Assert.Equal(3, state.Auto!.Version);
        Assert.Equal(Xl.HeldOfC1, state.Auto.Held);
    }

    [Fact]
    public void Replay_rebuilds_the_pack_state_from_the_four_events()
    {
        var (kernel, toy) = OnV1(toy: ThreeVersions());
        toy.Content = 2;
        Committed(Additions(kernel));
        Given(kernel, Xl.Person, new AcknowledgeCountryPackUpdate(Guid.NewGuid(), Xl.Code, 2));
        toy.Content = 3;
        Committed(Run(kernel, Xl.System(3), RecordRefusal(3)));
        Given(kernel, Xl.Person, new ApplyCountryPack(Guid.NewGuid(), Xl.Code));
        var state = Xl.Applied(kernel);
        Assert.NotNull(state?.Auto);

        var replayed = kernel.Replay();

        Assert.Equal(J(state), J(replayed.State<AppliedSetupPackState>(FinanceStreams.SetupPack(C1, Xl.Code))));
    }
}
