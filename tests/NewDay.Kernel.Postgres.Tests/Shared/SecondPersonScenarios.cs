using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;
using static NewDay.Kernel.Postgres.Tests.SecondPersonKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/second-person-setting.md (#1107) on both kernels: a company can say that it needs no second person. Test commands
/// stand in for the shipped ones: a party's bank account for the vendor of SP6, a payment for the invoice of SP9 and a memo for
/// <c>customer.create</c>. The vendor's four eyes (SP12 to SP16) are in <c>VendorSecondPersonTests</c>, the shipped journal (SP18) in
/// <c>SecondPersonJournalTests</c>, schedules (SP4, SP22) in <c>SecondPersonScheduleTests</c>, the races (SP25) in
/// <c>SecondPersonRaceTests</c>. Every plan is simulated before it is executed, and the two agree.
/// </summary>
public abstract class SecondPersonScenarios(IKernelFactory factory, PolicyClock clock)
{
    private async Task<IKernelUnderTest> StartAsync(params PolicyRule[] rules)
    {
        clock.Now = At;
        var kernel = await factory.StartAsync(Modules());
        await kernel.GivenAsync(ReceiptSeries(), JournalSeries());
        if (rules.Length > 0)
        {
            await kernel.SetPolicyAsync(rules);
        }

        return kernel;
    }

    /// <summary>The company with the second person turned off.</summary>
    private async Task<IKernelUnderTest> StartOffAsync(params PolicyRule[] rules)
    {
        var kernel = await StartAsync(rules);
        await kernel.Kernel.SetSecondPersonAsync(false);
        return kernel;
    }

    private static async Task<long> VersionAsync(IKernelUnderTest kernel) => (await kernel.LoadAsync(TheRecord)).Version;

    private static async Task<bool?> SavedAsync(IKernelUnderTest kernel) => (await kernel.StateAsync<SecondPersonState>(TheRecord))?.Required;

    /// <summary>Simulates, checks that nothing was written, executes, and compares the two.</summary>
    private static async Task<(ExecutionResult Simulated, ExecutionResult Executed)> RunAsync(IKernelUnderTest kernel, CommandContext who, params Command[] commands)
    {
        var plan = new CommandPlan(Id(), commands);
        var (before, version) = (await kernel.WrittenAsync(), await VersionAsync(kernel));
        var simulated = await kernel.Kernel.SimulateAsync(who, plan, Ct);
        Assert.Equal((before, version), (await kernel.WrittenAsync(), await VersionAsync(kernel)));
        var executed = await kernel.Kernel.ExecuteAsync(who, plan, Ct);
        Assert.Equal((executed.Succeeded, Canon.Json(executed.Errors)), (simulated.Succeeded, Canon.Json(simulated.Errors)));
        Assert.Equal(Canon.Steps(executed), Canon.Steps(simulated));
        return (simulated, executed);
    }

    /// <summary>The plan is refused with one error, simulated and executed alike, and nothing at all is written.</summary>
    private static async Task<TypedError> RefusedAsync(IKernelUnderTest kernel, CommandContext who, params Command[] commands)
    {
        var (before, version) = (await kernel.WrittenAsync(), await VersionAsync(kernel));
        var (_, executed) = await RunAsync(kernel, who, commands);
        Assert.False(executed.Committed);
        Assert.Null(executed.Policy?.ApprovalId);
        Assert.Equal((before, version), (await kernel.WrittenAsync(), await VersionAsync(kernel)));
        return Assert.Single(executed.Errors);
    }

    private static async Task<TypedError> CannotApproveAsync(IKernelUnderTest kernel, CommandContext who, Guid approval)
    {
        var error = await RefusedAsync(kernel, who, Approve(approval));
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(approval)).Status);
        return error;
    }

    private static async Task ApprovesAsync(IKernelUnderTest kernel, CommandContext who, Guid approval)
    {
        var (_, executed) = await RunAsync(kernel, who, Approve(approval));
        Assert.True(executed.Committed && executed.Succeeded, $"{who.Actor.Id} must be able to approve, but got {Canon.Json(executed.Errors)}");
        Assert.Equal(ApprovalStatus.Approved, (await kernel.ApprovalAsync(approval)).Status);
    }

    private static async Task<AuditRecord> AuditAsync(IKernelUnderTest kernel, Command command) =>
        Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [command.CommandId], Ct));

    /// <summary>The record names the asker, the person it acted for and the approver (decision 7), also when all are one person.</summary>
    private static async Task AssertAuditAsync(IKernelUnderTest kernel, Command command, Actor asker, Actor? onBehalfOf, Actor approver)
    {
        var audit = await AuditAsync(kernel, command);
        Assert.Equal((asker, onBehalfOf, (Actor?)approver), (audit.Actor, audit.OnBehalfOf, Assert.Single(audit.PolicyDecisions).Approver));
    }

    // --- The command (SP1 to SP5, SP22, SP23) --------------------------------------------------------------------------------------

    [Fact]
    public async Task SP1_a_person_turns_it_off_and_is_warned()
    {
        // [SCENARIO] SP1
        await using var kernel = await StartAsync();
        var command = new SetSecondPerson(Id(), false);

        var (simulated, executed) = await RunAsync(kernel, Ann, command);

        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        foreach (var result in new[] { simulated, executed })
        {
            var saved = Assert.Single(result.Records);
            Assert.Equal((TheRecord, 1L, Canon.Json(new SecondPersonState(false))), (saved.Record, saved.Version, Canon.Json(saved.State)));
            Assert.Empty(result.Events);
            var warning = Assert.Single(result.Warnings);
            Assert.Equal(PolicyErrorCodes.SecondPersonOff, warning.Code);
            Assert.True(warning.Args is null or { Count: 0 }, "The warning's texts name no argument.");
            Assert.Null(NewDay.Kernel.Testing.ShippedWarnings.Violation(warning, NewDay.Kernel.Testing.ShippedWarnings.All));
        }

        Assert.Equal((1L, (bool?)false), (await VersionAsync(kernel), await SavedAsync(kernel)));
        Assert.Equal("second-person/" + Ctx.Company, TheRecord.ToString());
        var audit = await AuditAsync(kernel, command);
        Assert.Equal((AnnActor, NewDay.Kernel.Testing.TestContexts.Reason), (audit.Actor, audit.Provenance.Reason));
        Assert.Equal(PolicyErrorCodes.SecondPersonOff, Assert.Single(audit.Warnings).Code);
    }

    [Fact]
    public async Task SP2_the_value_it_has_saves_nothing_and_does_not_warn()
    {
        // [SCENARIO] SP2
        await using var kernel = await StartAsync();
        async Task SetsAsync(bool required, long version, bool saves, bool warns)
        {
            var (_, result) = await RunAsync(kernel, Ann, new SetSecondPerson(Id(), required));
            Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
            Assert.Equal(saves ? [version] : Array.Empty<long>(), result.Records.Select(r => r.Version));
            Assert.Equal(warns ? [PolicyErrorCodes.SecondPersonOff] : Array.Empty<string>(), result.Warnings.Select(w => w.Code));
            Assert.Equal(version, await VersionAsync(kernel));
        }

        await SetsAsync(true, 0, saves: false, warns: false); // True with no record is the value it has.
        Assert.Null(await SavedAsync(kernel));
        await SetsAsync(false, 1, saves: true, warns: true);
        await SetsAsync(false, 1, saves: false, warns: false);
        await SetsAsync(true, 2, saves: true, warns: false);
        await SetsAsync(true, 2, saves: false, warns: false);
        Assert.True(await SavedAsync(kernel));
    }

    [Fact]
    public async Task A_retry_of_the_command_does_not_turn_it_off_again()
    {
        // [INVARIANT] Idempotent retries: the answer of the first try came late, and it was turned on again meanwhile.
        await using var kernel = await StartAsync();
        var off = CommandPlan.Of(new SetSecondPerson(Id(), false));
        Assert.True((await kernel.Kernel.ExecuteAsync(Ann, off, Ct)).Committed);
        await kernel.Kernel.SetSecondPersonAsync(true);

        var retry = await kernel.Kernel.ExecuteAsync(Ann, off, Ct);

        Assert.True(retry.Duplicate && retry.Committed, Canon.Json(retry.Errors));
        Assert.Equal((2L, (bool?)true), (await VersionAsync(kernel), await SavedAsync(kernel)));
    }

    [Theory]
    [InlineData("agent", false)]
    [InlineData("agent", true)]
    [InlineData("agent with a sign-in time", false)]
    [InlineData("plugin", false)]
    [InlineData("plugin", true)]
    [InlineData("system", false)]
    [InlineData("system", true)]
    public async Task SP3_only_a_person_changes_it(string who, bool required)
    {
        // [SCENARIO] SP3, both ways: the value sent is always the one that would change something.
        await using var kernel = await StartAsync();
        if (required)
        {
            await kernel.Kernel.SetSecondPersonAsync(false);
        }

        var context = who switch { "agent" => Bot, "plugin" => Plug, "system" => Sys, _ => Bot with { SignedInAt = At } };

        var error = await RefusedAsync(kernel, context, new SetSecondPerson(Id(), required));

        Assert.Equal((PolicyErrorCodes.PersonRequired, "person-required"), (error.Code, error.Rule));
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(20, true)]
    [InlineData(null, false)]
    public async Task SP3_it_needs_a_recent_sign_in(int? minutesAgo, bool required)
    {
        // [SCENARIO] SP3
        await using var kernel = await StartAsync();
        if (required)
        {
            await kernel.Kernel.SetSecondPersonAsync(false);
        }

        var error = await RefusedAsync(kernel, Ann with { SignedInAt = minutesAgo is { } m ? At.AddMinutes(-m) : null }, new SetSecondPerson(Id(), required));

        Assert.Equal(KernelErrorCodes.RecentSignInRequired, error.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SP3_it_needs_a_reason(bool required)
    {
        // [SCENARIO] SP3: refused; simulated, the same as a warning.
        await using var kernel = await StartAsync();
        if (required)
        {
            await kernel.Kernel.SetSecondPersonAsync(false);
        }

        var version = await VersionAsync(kernel);
        var plan = CommandPlan.Of(new SetSecondPerson(Id(), required));

        var simulated = await kernel.Kernel.SimulateAsync(FollowUpPolicyKit.AnnNoReason, plan, Ct);
        var executed = await kernel.Kernel.ExecuteAsync(FollowUpPolicyKit.AnnNoReason, plan, Ct);

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.Contains(simulated.Warnings, w => w.Code == KernelErrorCodes.ReasonRequired);
        Assert.False(executed.Committed);
        Assert.Equal(KernelErrorCodes.ReasonRequired, Assert.Single(executed.Errors).Code);
        Assert.Equal(version, await VersionAsync(kernel));
    }

    [Fact]
    public async Task SP3_a_sync_reactor_does_not_turn_it_off_in_a_persons_plan()
    {
        // [SCENARIO] SP3: Ann signed in a moment ago, so nothing but being a follow-up stands in its way.
        await using var kernel = await StartAsync();

        var error = await RefusedAsync(kernel, Ann, new TriggerSecondPersonOff(Id()));

        Assert.Equal(
            (FollowUpPolicyKit.GovernanceNotFollowUp, FollowUpPolicyKit.GovernanceNotFollowUpRule, "policy.set-second-person"),
            (error.Code, error.Rule, FollowUpPolicyKit.Arg(error, "command")));
    }

    [Theory]
    [InlineData(ActorKind.Person)]
    [InlineData(ActorKind.Agent)]
    public async Task SP4_no_policy_rule_names_it(ActorKind kind)
    {
        // [SCENARIO] SP4 (the schedule is in SecondPersonScheduleTests)
        await using var kernel = await StartAsync();

        var error = await RefusedAsync(kernel, Ann, new UpdatePolicy(Id(), [Rule("second", kind, "policy.set-second-person", AutonomyLevel.ApprovalRequired)]));

        Assert.Equal((PolicyErrorCodes.CommandExempt, "rules[0].command"), (error.Code, error.Field));
    }

    [Theory]
    [InlineData(AutonomyLevel.SuggestOnly)]
    [InlineData(AutonomyLevel.ApprovalRequired)]
    [InlineData(AutonomyLevel.AutoRunWithNotice)]
    public async Task SP5_no_policy_rule_holds_it(AutonomyLevel level)
    {
        // [SCENARIO] SP5
        await using var kernel = await StartAsync(Rule("people", ActorKind.Person, "*", level), Rule("agents", ActorKind.Agent, "*", level));

        foreach (var required in new[] { false, true })
        {
            var (_, result) = await RunAsync(kernel, Ann, new SetSecondPerson(Id(), required));

            Assert.True(result.Committed, Canon.Json(result.Errors));
            Assert.Null(result.Policy);
            Assert.Equal(required, await SavedAsync(kernel));
        }
    }

    [Theory]
    [InlineData("person")]
    [InlineData("agent")]
    public async Task SP22_the_generic_restore_does_not_set_it_back(string who)
    {
        // [SCENARIO] SP22, as PE12: a restore would skip the person-only and step-up checks. The schedule is in SecondPersonScheduleTests.
        await using var kernel = await StartOffAsync();
        await kernel.Kernel.SetSecondPersonAsync(true);

        var error = await RefusedAsync(kernel, who == "person" ? Ann : Bot, new RestoreRecordVersion(Id(), TheRecord.ToString(), 1));

        Assert.Equal((PolicyErrorCodes.RestoreThroughUpdate, "policy.set-second-person"), (error.Code, error.Suggestion?.Command));
        Assert.Equal((2L, (bool?)true), (await VersionAsync(kernel), await SavedAsync(kernel)));
    }

    [Fact]
    public async Task SP22_the_policy_record_keeps_its_own_suggestion()
    {
        // The other side of decision 3: the text fits both records, the suggestion names each one's own command.
        await using var kernel = await StartAsync(HoldMemos);

        var error = await RefusedAsync(kernel, Ann, new RestoreRecordVersion(Id(), Policies.Record(Ctx.Company).ToString(), 1));

        Assert.Equal((PolicyErrorCodes.RestoreThroughUpdate, "policy.update"), (error.Code, error.Suggestion?.Command));
    }

    [Theory]
    [InlineData("set, memo", false)]
    [InlineData("memo, set", false)]
    [InlineData("set, approve", false)]
    [InlineData("approve, set", false)]
    [InlineData("set, set", false)]
    [InlineData("policy, set", false)]
    [InlineData("set, memo", true)] // The plan would have to wait: it does not either.
    [InlineData("memo, set", true)]
    public async Task SP23_it_runs_alone(string steps, bool held)
    {
        // [SCENARIO] SP23, decision 3: it never lets a later step of its own plan through, and never waits inside a plan's approval.
        await using var kernel = await (held ? StartAsync(HoldMemos) : StartAsync());
        var waiting = await kernel.Kernel.AskAsync(BotFromEmail, BankChange());

        var (_, result) = await RunAsync(kernel, Ann, [.. steps.Split(", ").Select(step => (Command)(step switch
        {
            "set" => new SetSecondPerson(Id(), false),
            "approve" => Approve(waiting),
            "policy" => new UpdatePolicy(Id(), []),
            _ => Memo(),
        }))]);

        Assert.False(result.Committed);
        Assert.Equal([KernelErrorCodes.InvalidPlan], result.Errors.Select(e => e.Code).Distinct());
        Assert.Null(result.Policy?.ApprovalId);
        Assert.Null(await SavedAsync(kernel));
        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(waiting)).Status);
        Assert.Empty(await kernel.EventsOfAsync<MemoWritten>());
        Assert.Empty(await kernel.EventsOfAsync<BankChanged>());
    }

    // --- One's own and one's agent's requests (SP6 to SP11, SP17, SP24, SP26) ------------------------------------------------------

    [Fact]
    public async Task SP6_turning_it_off_frees_what_already_waits()
    {
        // [SCENARIO] SP6, with no policy record at all.
        await using var kernel = await StartAsync();
        var change = BankChange();
        var approval = await kernel.Kernel.AskAsync(BotFromEmail, change);
        IsSelfApproval(await CannotApproveAsync(kernel, Ann, approval));

        await kernel.Kernel.SetSecondPersonAsync(false);
        await ApprovesAsync(kernel, Ann, approval);

        Assert.Equal(new BankChanged("V", FollowUpPolicyKit.TestIban), Assert.Single(await kernel.EventsOfAsync<BankChanged>()).Event);
        Assert.Equal(new ApprovalApproved(approval, AnnActor), Assert.Single(await kernel.EventsOfAsync<ApprovalApproved>()).Event);
        await AssertAuditAsync(kernel, change, BotActor, AnnActor, AnnActor);
    }

    [Fact]
    public async Task SP7_turning_it_on_holds_at_once_what_was_asked_for_while_it_was_off()
    {
        // [SCENARIO] SP7
        await using var kernel = await StartOffAsync();
        var approval = await kernel.Kernel.AskAsync(BotFromEmail, BankChange());
        await kernel.Kernel.SetSecondPersonAsync(true);

        IsSelfApproval(await CannotApproveAsync(kernel, Ann, approval));

        await ApprovesAsync(kernel, Ben, approval);
    }

    [Fact]
    public async Task SP8_no_agent_approves()
    {
        // [SCENARIO] SP8: its own request, another agent's, and with a claimed sign-in time.
        await using var kernel = await StartOffAsync();
        var approval = await kernel.Kernel.AskAsync(BotFromEmail, BankChange());

        foreach (var agent in new[] { Bot, Bot with { SignedInAt = At }, Bot2 })
        {
            Assert.Equal(ApprovalErrorCodes.PersonRequired, (await CannotApproveAsync(kernel, agent, approval)).Code);
        }
    }

    [Fact]
    public async Task SP9_a_persons_own_request_waits_and_is_then_theirs_to_approve()
    {
        // [SCENARIO] SP9: what had to wait still waits; a second look, not a second person.
        await using var kernel = await StartOffAsync(Rule("pay", ActorKind.Person, "pay-test.pay", AutonomyLevel.ApprovalRequired));
        var pay = PayA(10m);

        var approval = await kernel.Kernel.AskAsync(Ann, pay);
        Assert.Empty(await kernel.PaidAsync());
        Assert.Equal(0L, await kernel.LastSequenceAsync(Ctx.Company, PayTestModule.ReceiptSeries));
        await ApprovesAsync(kernel, Ann, approval);

        Assert.Equal([new Paid("A", 10m, "R-1", null)], await kernel.PaidAsync());
        await AssertAuditAsync(kernel, pay, AnnActor, null, AnnActor);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SP10_approving_ones_own_needs_a_known_sign_in_however_long_ago(bool agents)
    {
        // [SCENARIO] SP10, decision 6: signed in now is IsSignedInPerson, not the 15 minutes.
        await using var kernel = await StartOffAsync(HoldMemos);
        var approval = agents ? await kernel.Kernel.AskAsync(BotFromEmail, BankChange()) : await kernel.Kernel.AskAsync(Ann, Memo());

        NeedsSignIn(await CannotApproveAsync(kernel, Ann with { SignedInAt = null }, approval));

        await ApprovesAsync(kernel, Ann with { SignedInAt = At.AddHours(-20) }, approval);
    }

    [Fact]
    public async Task SP26_for_anybody_elses_request_nothing_changes()
    {
        // [SCENARIO] SP26
        await using var kernel = await StartOffAsync();
        var change = BankChange();
        var approval = await kernel.Kernel.AskAsync(BotFromEmail, change);

        await ApprovesAsync(kernel, Ben with { SignedInAt = null }, approval);

        await AssertAuditAsync(kernel, change, BotActor, AnnActor, BenActor);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task SP11_ones_own_request_inside_other_peoples(int wrappers)
    {
        // [SCENARIO] SP11, decisions 5 and 6 at every level.
        await using var kernel = await StartOffAsync(HoldMemos);
        var change = BankChange();
        var inner = await kernel.Kernel.AskAsync(BotFromEmail, change);
        var outer = inner;
        for (var i = 1; i <= wrappers; i++)
        {
            outer = await kernel.Kernel.AskAsync(i == 1 ? Ben : Ann with { Actor = new Actor("wrapper-" + i, ActorKind.Person) }, Approve(outer), Memo("m" + i));
        }

        await kernel.Kernel.SetSecondPersonAsync(true);
        IsSelfApproval(await CannotApproveAsync(kernel, Ann, outer));
        await kernel.Kernel.SetSecondPersonAsync(false);
        NeedsSignIn(await CannotApproveAsync(kernel, Ann with { SignedInAt = null }, outer));
        await ApprovesAsync(kernel, Ann, outer);

        Assert.Equal(ApprovalStatus.Approved, (await kernel.ApprovalAsync(inner)).Status);
        Assert.Single(await kernel.EventsOfAsync<BankChanged>());
        Assert.Equal(wrappers, (await kernel.EventsOfAsync<MemoWritten>()).Count);
        Assert.Equal(new ApprovalApproved(inner, BenActor), (await kernel.EventsOfAsync<ApprovalApproved>())[^1].Event);
        await AssertAuditAsync(kernel, change, BotActor, AnnActor, AnnActor);
    }

    [Fact]
    public async Task SP24_a_plan_of_ones_own_that_waits_may_hold_the_approval_of_ones_agents_request()
    {
        // [SCENARIO] SP24
        await using var kernel = await StartOffAsync(HoldMemos);
        var (change, memo) = (BankChange(), Memo());
        var inner = await kernel.Kernel.AskAsync(BotFromEmail, change);

        NeedsSignIn(await RefusedAsync(kernel, Ann with { SignedInAt = null }, Approve(inner), Memo()));
        var outer = await kernel.Kernel.AskAsync(Ann, Approve(inner), memo);
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(inner)).Status);
        NeedsSignIn(await CannotApproveAsync(kernel, Ann with { SignedInAt = null }, outer));

        // Read when she acts (decision 5): on again, neither she nor, for the step that is hers, anybody else.
        await kernel.Kernel.SetSecondPersonAsync(true);
        IsSelfApproval(await CannotApproveAsync(kernel, Ann, outer));
        IsSelfApproval(await CannotApproveAsync(kernel, Ben, outer));
        await kernel.Kernel.SetSecondPersonAsync(false);

        await ApprovesAsync(kernel, Ann, outer);

        Assert.Equal(ApprovalStatus.Approved, (await kernel.ApprovalAsync(inner)).Status);
        await AssertAuditAsync(kernel, change, BotActor, AnnActor, AnnActor);
        await AssertAuditAsync(kernel, memo, AnnActor, null, AnnActor);
    }

    [Fact]
    public async Task SP24_another_person_is_not_told_that_the_plan_is_their_own_when_its_asker_may_no_longer_approve_in_it()
    {
        // Ben opens Ann's plan after a second person is needed again: it is not his, and no other person could approve it either.
        await using var kernel = await StartOffAsync(HoldMemos);
        var inner = await kernel.Kernel.AskAsync(BotFromEmail, BankChange());
        var outer = await kernel.Kernel.AskAsync(Ann, Approve(inner), Memo());
        await kernel.Kernel.SetSecondPersonAsync(true);
        var ordinary = await CannotApproveAsync(kernel, Ann, inner);
        IsSelfApproval(ordinary);

        // CannotApproveAsync holds the simulation to the same error, message and suggestion included.
        var error = await CannotApproveAsync(kernel, Ben, outer);

        IsSelfApproval(error);
        Assert.NotEqual(ordinary.Message, error.Message);
        Assert.Equal("approval.reject", error.Suggestion?.Command);
    }

    [Fact]
    public async Task SP24_another_person_approves_that_plan_without_a_known_sign_in()
    {
        // Decision 6: for anybody else's request nothing changes. Ann was signed in when she asked, and that was checked then.
        await using var kernel = await StartOffAsync(HoldMemos);
        var (change, memo) = (BankChange(), Memo());
        var inner = await kernel.Kernel.AskAsync(BotFromEmail, change);
        var outer = await kernel.Kernel.AskAsync(Ann, Approve(inner), memo);

        await ApprovesAsync(kernel, Ben with { SignedInAt = null }, outer);

        Assert.Equal(ApprovalStatus.Approved, (await kernel.ApprovalAsync(inner)).Status);
        await AssertAuditAsync(kernel, change, BotActor, AnnActor, BenActor);
        await AssertAuditAsync(kernel, memo, AnnActor, null, BenActor);
    }

    [Fact]
    public async Task SP17_each_company_follows_its_own_setting()
    {
        // [SCENARIO] SP17
        await using var kernel = await StartOffAsync();
        var second = OtherCompany().Company;
        CommandContext In(CommandContext context) => context with { Company = second };
        async Task<ApprovalStatus?> StatusAsync(Guid approval) => (await kernel.StateAsync<ApprovalState>(Approvals.Stream(second, approval)))?.Status;
        var (first, there) = (await kernel.Kernel.AskAsync(BotFromEmail, BankChange()), await kernel.Kernel.AskAsync(In(BotFromEmail), BankChange("W")));

        await ApprovesAsync(kernel, Ann, first);
        IsSelfApproval(Assert.Single((await kernel.Kernel.ExecuteAsync(In(Ann), CommandPlan.Of(Approve(there)), Ct)).Errors));
        Assert.Equal(ApprovalStatus.Pending, await StatusAsync(there));
        Assert.Null(await kernel.StateAsync<SecondPersonState>(SecondPerson.Record(second)));

        // The other way round.
        await kernel.Kernel.SetSecondPersonAsync(true);
        await kernel.Kernel.SetSecondPersonAsync(false, In(Ann));
        IsSelfApproval(await CannotApproveAsync(kernel, Ann, await kernel.Kernel.AskAsync(BotFromEmail, BankChange())));
        Assert.True((await kernel.Kernel.ExecuteAsync(In(Ann), CommandPlan.Of(Approve(there)), Ct)).Committed);
        Assert.Equal(ApprovalStatus.Approved, await StatusAsync(there));
    }

    [Fact]
    public async Task SP18_a_rule_for_people_does_not_keep_an_agents_journal_from_its_person()
    {
        // [SCENARIO] SP18, with the test command of the class manual-journal.
        await using var kernel = await StartOffAsync(Rule("two", ActorKind.Person, "manual-test.post", AutonomyLevel.ApprovalRequired));
        var journal = new PostManual(Id(), "accrual");
        var approval = await kernel.Kernel.AskAsync(Bot, journal);
        Assert.NotEqual(true, (await kernel.ApprovalAsync(approval)).OwnPersonMayApprove);

        await ApprovesAsync(kernel, Ann, approval);

        Assert.Equal(new ManualPosted("MJ-1", "accrual"), Assert.Single(await kernel.EventsOfAsync<ManualPosted>()).Event);
        await AssertAuditAsync(kernel, journal, BotActor, AnnActor, AnnActor);
    }

    // --- An archived company (SP27, decision 11) -----------------------------------------------------------------------------------

    private static readonly PolicyRule SecondUnarchives = Rule("second", ActorKind.Person, "company.unarchive", AutonomyLevel.ApprovalRequired);

    private static async Task<bool> ArchivedAsync(IKernelUnderTest kernel) =>
        (await kernel.StateAsync<CompanyArchiveState>(CompanyArchive.RecordOf(Ctx.Company)))?.Archived == true;

    private static async Task<string[]> ArchiveAsync(IKernelUnderTest kernel)
    {
        var (simulated, result) = await RunAsync(kernel, Ann, new ArchiveCompany(Id()));
        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(Canon.Json(result.Warnings), Canon.Json(simulated.Warnings));
        return [.. result.Warnings.Select(w => w.Code)];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SP27_one_person_archives_and_unarchives_the_company(bool required)
    {
        // [SCENARIO] SP27
        await using var kernel = await (required ? StartAsync(SecondUnarchives) : StartOffAsync(SecondUnarchives));

        Assert.Equal(required ? [CompanyArchiveErrorCodes.UnarchiveDependsOnPolicy] : Array.Empty<string>(), await ArchiveAsync(kernel));

        var approval = await kernel.Kernel.AskAsync(Ann, new UnarchiveCompany(Id()));
        if (required)
        {
            IsSelfApproval(await CannotApproveAsync(kernel, Ann, approval));
        }
        else
        {
            await ApprovesAsync(kernel, Ann, approval);
        }

        Assert.Equal(required, await ArchivedAsync(kernel));
    }

    [Fact]
    public async Task SP27_a_rule_that_lets_only_one_person_still_warns_when_it_is_off()
    {
        // Decision 11: the warning goes only for a rule that asks for approval.
        await using var kernel = await StartOffAsync(
            Rule("nobody", ActorKind.Person, "company.unarchive", AutonomyLevel.SuggestOnly),
            Rule("ben", ActorKind.Person, "company.unarchive", AutonomyLevel.AutoRunSilent, actorId: "ben"));

        Assert.Equal([CompanyArchiveErrorCodes.UnarchiveDependsOnPolicy], await ArchiveAsync(kernel));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_archived_company_keeps_the_setting_it_had(bool required)
    {
        // Decision 11
        await using var kernel = await (required ? StartAsync() : StartOffAsync());
        await kernel.GivenAsync(Ann, new ArchiveCompany(Id()));

        var error = await RefusedAsync(kernel, Ann, new SetSecondPerson(Id(), !required));

        Assert.Equal((CompanyArchiveErrorCodes.Archived, "policy.set-second-person"), (error.Code, error.Args?["command"]));
    }
}

public sealed class InMemorySecondPersonScenarios() : SecondPersonScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresSecondPersonScenarios(PostgresServer server) : SecondPersonScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
