using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Ledger.Tests.AgentJournalKit;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Spec docs/specs/agent-journals.md, AJ1 to AJ28 (#1105), with the shipped commands on the in-memory kernel: an agent's general
/// journal waits, and the person it acts for may approve it when nothing but the class manual-journal holds it. The store's part is in
/// <c>ManualJournalScenarios</c> (both kernels), the read's (AJ29) in <c>AgentJournalReadTests</c>, the card's (AJ30, AJ31) in web/.
/// Every plan here is simulated before it is executed, and the two agree.
/// </summary>
public sealed class AgentJournalTests
{
    private static string EventsJson(ExecutionResult result) => Json(result.Events.Select(e => e.Event).ToArray());

    /// <summary>What <see cref="JournalPosted"/> holds when a person posts <paramref name="journal"/> as the company's first.</summary>
    private static JournalPosted AsPostedByAPerson(PostJournal journal) =>
        Assert.Single(EventsOf<JournalPosted>(Commits(Start(), Ann, journal)));

    private static (InMemoryKernel Kernel, PostJournal Journal, Guid Approval) Aj1()
    {
        var (kernel, journal) = (Start(), J());
        return (kernel, journal, Waits(kernel, Bot, journal).Approval);
    }

    // --- An agent's journal waits ------------------------------------------------------------------------------------------------

    [Fact]
    public void AJ1_an_agents_journal_waits_and_nothing_is_posted()
    {
        // [SCENARIO] AJ1
        var (kernel, journal) = (Start(), J());

        var (approval, result) = Waits(kernel, Bot, journal);

        Assert.Equal((Policies.ConsequenceClassRule, true, (long?)null), (result.Policy!.Rule, result.Policy.ConsequenceClass, result.Policy.PolicyVersion));
        Assert.Equal([(Expenses, 500.00m), (Loans, -500.00m)], AccountsAndAmounts(Assert.Single(result.JournalEntries)));
        Assert.True(OwnPersonMayApprove(kernel, approval));
        var request = Request(kernel, approval);
        Assert.Equal((BotActor, (Actor?)AnnActor), (request.RequestedBy, request.OnBehalfOf));
        var step = Assert.Single(request.Steps);
        Assert.Equal(("journal.post", journal.CommandId), (step.Command, step.Input.GetProperty("commandId").GetGuid()));
        Assert.Empty(kernel.Journal);
        Assert.Equal(0L, kernel.LastSequence(Company, LedgerNumberSeries.Journal));
        Assert.DoesNotContain(kernel.Audit, a => a.CommandName == "journal.post");
    }

    [Fact]
    public void AJ2_simulating_gives_the_same_decision_and_lines_and_writes_nothing()
    {
        // [SCENARIO] AJ2
        var kernel = Start();
        var plan = CommandPlan.Of(J());
        var (log, audit) = (kernel.Log.Count, kernel.Audit.Count);

        var simulated = kernel.Simulate(Bot, plan);

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal((log, audit), (kernel.Log.Count, kernel.Audit.Count));
        Assert.Empty(Requests(kernel));
        Assert.Equal((AutonomyLevel.ApprovalRequired, Policies.ConsequenceClassRule), (simulated.Policy?.Level, simulated.Policy?.Rule));
        var executed = kernel.Execute(Bot, plan);
        Assert.Equal(Json(executed.Policy), Json(simulated.Policy));
        Assert.Equal([(Expenses, 500.00m), (Loans, -500.00m)], AccountsAndAmounts(Assert.Single(simulated.JournalEntries)));
        Assert.Equal(Json(executed.JournalEntries), Json(simulated.JournalEntries));
    }

    // --- Who approves -----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("ann")] // AJ3
    [InlineData("ben")] // AJ4
    public void AJ3_AJ4_the_person_it_acts_for_or_another_approves_and_the_journal_is_posted(string who)
    {
        // [SCENARIO] AJ3, AJ4: the same posting, and the audit names the agent, its person and the approver.
        var (kernel, journal, approval) = Aj1();
        var approver = who == "ann" ? Ann : Ben;

        var result = Approves(kernel, approver, approval);

        Assert.Equal(Json(new Event[] { new ApprovalApproved(approval, approver.Actor), AsPostedByAPerson(journal) }), EventsJson(result));
        var entry = Assert.Single(kernel.Journal).Entry;
        Assert.Equal(("GJ-1", Nov30), (entry.DocumentNo, entry.PostingDate));
        Assert.Equal([(Expenses, 500.00m), (Loans, -500.00m)], AccountsAndAmounts(entry));
        AssertAudit(kernel, journal, approver.Actor);
        Assert.Equal(Policies.ConsequenceClassRule, Assert.Single(AuditOf(kernel, journal).PolicyDecisions).Policy);
        ReplayAssert.RebuildsIdenticalState(kernel);
    }

    [Fact]
    public void AJ3_a_known_sign_in_is_enough_however_long_ago()
    {
        // Decision 4 is IsSignedInPerson, not the 15-minute window of a step-up command.
        var (kernel, _, approval) = Aj1();

        Approves(kernel, Ann with { SignedInAt = At.AddHours(-20) }, approval);

        Assert.Single(Posted(kernel));
    }

    [Fact]
    public void AJ5_the_agent_cannot_approve_its_own_request()
    {
        // [SCENARIO] AJ5: nor when it claims a sign-in time.
        var (kernel, _, approval) = Aj1();

        foreach (var agent in new[] { Bot, Bot with { SignedInAt = At }, LoneBot })
        {
            var error = CannotApprove(kernel, agent, approval);
            Assert.Equal((ApprovalErrorCodes.PersonRequired, "person-required"), (error.Code, error.Rule));
        }
    }

    [Fact]
    public void AJ6_the_person_without_a_known_sign_in_is_told_to_sign_in_again()
    {
        // [SCENARIO] AJ6
        var (kernel, _, approval) = Aj1();

        var error = CannotApprove(kernel, Ann with { SignedInAt = null }, approval);

        Assert.Equal((KernelErrorCodes.SignedInPersonRequired, "signed-in-person"), (error.Code, error.Rule));
        Approves(kernel, Ann, approval);
    }

    [Fact]
    public void AJ6_another_person_without_a_known_sign_in_approves_as_today()
    {
        // Decision 4: only the person the agent acts for must be signed in now; for anybody else nothing changes.
        var (kernel, journal, approval) = Aj1();
        Assert.True(OwnPersonMayApprove(kernel, approval));

        Approves(kernel, Ben with { SignedInAt = null }, approval);

        Assert.Equal("GJ-1", Assert.Single(Posted(kernel)).No);
        AssertAudit(kernel, journal, BenActor);
    }

    [Fact]
    public void AJ7_the_person_rejects_and_the_agents_retry_is_refused()
    {
        // [SCENARIO] AJ7
        var (kernel, journal) = (Start(), J());
        var plan = CommandPlan.Of(journal);
        var approval = Assert.NotNull(kernel.Execute(Bot, plan).Policy?.ApprovalId);

        Commits(kernel, Ann, new RejectApproval(Id(), approval, RejectionReason.Incorrect));
        var retry = kernel.Execute(Bot, plan);

        Assert.Equal(ApprovalStatus.Rejected, Status(kernel, approval));
        Assert.Equal((false, ApprovalErrorCodes.Rejected), (retry.Committed, Assert.Single(retry.Errors).Code));
        Assert.Single(Requests(kernel));
        Assert.Empty(kernel.Journal);
        Assert.Equal(0L, kernel.LastSequence(Company, LedgerNumberSeries.Journal));
    }

    [Fact]
    public void AJ8_a_retry_answers_the_same_request_and_after_the_approval_the_posted_journal()
    {
        // [SCENARIO] AJ8
        var kernel = Start();
        var plan = CommandPlan.Of(J());
        var approval = Assert.NotNull(kernel.Execute(Bot, plan).Policy?.ApprovalId);
        var log = kernel.Log.Count;

        var waiting = kernel.Execute(Bot, plan);

        Assert.Equal((false, (Guid?)approval, log), (waiting.Committed, waiting.Policy?.ApprovalId, kernel.Log.Count));

        Approves(kernel, Ann, approval);
        log = kernel.Log.Count;
        var posted = kernel.Execute(Bot, plan);

        Assert.True(posted is { Committed: true, Duplicate: true }, Json(posted.Errors));
        Assert.Equal("GJ-1", Assert.Single(EventsOf<JournalPosted>(posted)).No);
        Assert.Equal((log, 1L), (kernel.Log.Count, kernel.LastSequence(Company, LedgerNumberSeries.Journal)));
    }

    // --- The plan is decided in full first ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("unbalanced", LedgerErrors.Unbalanced)]
    [InlineData("control account", LedgerErrors.ControlAccount)]
    [InlineData("closed period", PeriodErrorCodes.Closed)]
    public void AJ9_a_journal_that_could_not_be_posted_never_waits(string what, string code)
    {
        // [SCENARIO] AJ9
        var kernel = Start();
        if (what == "closed period")
        {
            Commits(kernel, Ann, new ClosePeriod(Id(), Nov(1)));
        }

        var error = Refused(kernel, Bot, what switch
        {
            "unbalanced" => J() with { Lines = [L(Expenses, 500.00m), L(Loans, -499.99m)] },
            "control account" => J() with { Lines = [L(Receivables, 500.00m), L(Loans, -500.00m)] },
            _ => J(),
        });

        Assert.Equal(code, error.Code);
        Assert.Empty(Requests(kernel));
    }

    [Fact]
    public void AJ10_approving_decides_again_on_that_days_state()
    {
        // [SCENARIO] AJ10
        var (kernel, _, approval) = Aj1();
        Commits(kernel, Ben, new ClosePeriod(Id(), Nov(1)));

        Assert.Equal(PeriodErrorCodes.Closed, CannotApprove(kernel, Ann, approval).Code);

        Assert.Empty(kernel.Journal);
    }

    [Fact]
    public void AJ3_the_number_is_drawn_when_it_is_approved()
    {
        // Decision 2: Ben's own journal takes GJ-1 meanwhile; the series stays gapless.
        var (kernel, _, approval) = Aj1();
        Assert.Equal("GJ-1", Assert.Single(Commits(kernel, Ben, J("Ben's")).Numbers).Value);

        Assert.Equal("GJ-2", Assert.Single(Approves(kernel, Ann, approval).Numbers).Value);
        Assert.Equal(2L, kernel.LastSequence(Company, LedgerNumberSeries.Journal));
    }

    [Fact]
    public void AJ11_seven_journals_are_one_request_and_one_commit()
    {
        // [SCENARIO] AJ11
        var kernel = Start();
        PostJournal[] journals = [.. Enumerable.Range(1, 7).Select(i => J($"Accrual {i}", i * 10.01m))];

        var (approval, _) = Waits(kernel, Bot, journals);
        Assert.True(OwnPersonMayApprove(kernel, approval));
        Assert.Equal(7, Request(kernel, approval).Steps.Count);
        var result = Approves(kernel, Ann, approval);

        Assert.Equal(
            Enumerable.Range(1, 7).Select(i => ($"GJ-{i}", $"Accrual {i}", i * 10.01m)),
            EventsOf<JournalPosted>(result).Select(p => (p.No, p.Description, p.Lines[0].Amount)));
        Assert.Single(kernel.Audit.Where(a => a.CommandName == "journal.post").Select(a => a.PlanId).Distinct());
        Assert.All(journals, j => AssertAudit(kernel, j, AnnActor));
    }

    [Fact]
    public void AJ12_a_reversal_waits_too_and_then_every_account_nets_to_zero()
    {
        // [SCENARIO] AJ12
        var kernel = Start();
        Commits(kernel, Ben, J());
        var reverse = new ReverseJournal(Id(), "GJ-1", Nov30);

        var (approval, waiting) = Waits(kernel, Bot, reverse);

        Assert.Equal((Policies.ConsequenceClassRule, true), (waiting.Policy!.Rule, waiting.Policy.ConsequenceClass));
        Assert.True(OwnPersonMayApprove(kernel, approval));
        Assert.Equal(500.00m, Balance(kernel, Expenses));

        var result = Approves(kernel, Ann, approval);

        Assert.Equal(new JournalReversed("GJ-1", Nov30), Assert.Single(EventsOf<JournalReversed>(result)));
        Assert.Equal((0m, 0m), (Balance(kernel, Expenses), Balance(kernel, Loans)));
        AssertAudit(kernel, reverse, AnnActor);
    }

    [Fact]
    public void AJ12_a_plan_that_reverses_and_posts_again_is_still_of_journals_only()
    {
        // Decision 3: every submitted command is journal.post or journal.reverse.
        var kernel = Start();
        Commits(kernel, Ben, J());

        var (approval, _) = Waits(kernel, Bot, new ReverseJournal(Id(), "GJ-1", Nov30), J("Corrected", 450.00m));

        Assert.True(OwnPersonMayApprove(kernel, approval));
        Approves(kernel, Ann, approval);
        Assert.Equal((450.00m, -450.00m), (Balance(kernel, Expenses), Balance(kernel, Loans)));
    }

    // --- When another person is needed ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AJ13_a_plan_that_mixes_a_journal_with_anything_else_needs_another_person(bool journalFirst)
    {
        // [SCENARIO] AJ13
        var kernel = Start();
        Command[] plan = journalFirst ? [J(), NewCustomer()] : [NewCustomer(), J()];

        var (approval, _) = Waits(kernel, Bot, plan);

        Assert.False(OwnPersonMayApprove(kernel, approval));
        NeedsAnother(kernel, approval);
        Assert.Single(Posted(kernel));
    }

    [Theory]
    [InlineData("journal.post")]
    [InlineData("journal.*")]
    [InlineData("*")]
    public void AJ14_a_rule_that_holds_the_agents_journal_names_the_decision_and_needs_another_person(string pattern)
    {
        // [SCENARIO] AJ14
        var kernel = Start(Rule(ActorKind.Agent, pattern, AutonomyLevel.ApprovalRequired, code: "second-person"));

        var (approval, result) = Waits(kernel, Bot, J());

        Assert.Equal(("second-person", false), (result.Policy!.Rule, result.Policy.ConsequenceClass));
        Assert.False(OwnPersonMayApprove(kernel, approval));
        NeedsAnother(kernel, approval);
    }

    [Fact]
    public void AJ15_a_rule_on_one_journal_of_the_plan_counts_though_the_decision_names_the_first()
    {
        // [SCENARIO] AJ15
        var kernel = Start(Rule(ActorKind.Agent, "journal.post", AutonomyLevel.ApprovalRequired, "payload.description == \"Second\""));

        var (approval, result) = Waits(kernel, Bot, J("First"), J("Second"));

        Assert.Equal((Policies.ConsequenceClassRule, true), (result.Policy!.Rule, result.Policy.ConsequenceClass));
        Assert.False(OwnPersonMayApprove(kernel, approval));
        NeedsAnother(kernel, approval);

        // The control: without the journal the rule is about, she may.
        Assert.True(OwnPersonMayApprove(kernel, Waits(kernel, Bot, J("First"), J("Third")).Approval));
    }

    [Theory]
    [InlineData(AutonomyLevel.AutoRunSilent, false)]
    [InlineData(AutonomyLevel.AutoRunWithNotice, false)]
    [InlineData(AutonomyLevel.AutoRunSilent, true)]
    public void AJ16_no_rule_loosens_the_class_and_the_exact_rule_applies_not_the_wider_one(AutonomyLevel level, bool wider)
    {
        // [SCENARIO] AJ16
        PolicyRule[] rules = [Rule(ActorKind.Agent, "journal.post", level, code: "exact")];
        var kernel = Start(wider ? [.. rules, Rule(ActorKind.Agent, "journal.*", AutonomyLevel.ApprovalRequired, code: "wider")] : rules);

        var (approval, result) = Waits(kernel, Bot, J());

        Assert.Equal((Policies.ConsequenceClassRule, true, (Guid?)null), (result.Policy!.Rule, result.Policy.ConsequenceClass, result.Policy.NoticeId));
        Assert.True(OwnPersonMayApprove(kernel, approval));
        Approves(kernel, Ann, approval);
        AssertAudit(kernel, Assert.IsType<PostJournal>(result.Steps[0].Command), AnnActor);
    }

    [Fact]
    public void AJ17_suggest_only_stays_stricter()
    {
        // [SCENARIO] AJ17
        var kernel = Start(Rule(ActorKind.Agent, "journal.post", AutonomyLevel.SuggestOnly, code: "suggest"));

        var error = Refused(kernel, Bot, J());

        Assert.Equal((PolicyErrorCodes.SuggestOnly, "suggest"), (error.Code, error.Rule));
        Assert.Empty(Requests(kernel));
    }

    [Fact]
    public void AJ18_the_journal_of_an_agent_acting_for_nobody_waits_for_anybody()
    {
        // [SCENARIO] AJ18
        var kernel = Start();
        var journal = J();

        var (approval, _) = Waits(kernel, LoneBot, journal);

        Assert.False(OwnPersonMayApprove(kernel, approval));
        Approves(kernel, Ann, approval);
        var audit = AuditOf(kernel, journal);
        Assert.Equal((BotActor, (Actor?)null, (Actor?)AnnActor), (audit.Actor, audit.OnBehalfOf, Assert.Single(audit.PolicyDecisions).Approver));
    }

    [Fact]
    public void AJ19_a_persons_own_journal_is_posted_at_once_and_under_a_rule_needs_another_person()
    {
        // [SCENARIO] AJ19
        var free = Commits(Start(), Ann, J());
        Assert.Null(free.Policy);
        Assert.Equal("GJ-1", Assert.Single(free.Numbers).Value);

        var kernel = Start(Rule(ActorKind.Person, "journal.post", AutonomyLevel.ApprovalRequired));
        var (approval, _) = Waits(kernel, Ann, J());
        Assert.False(OwnPersonMayApprove(kernel, approval));
        NeedsAnother(kernel, approval);
    }

    [Theory]
    [InlineData(AutonomyLevel.ApprovalRequired, null, false)]
    [InlineData(AutonomyLevel.SuggestOnly, null, false)]
    [InlineData(AutonomyLevel.ApprovalRequired, "ann", false)]
    [InlineData(AutonomyLevel.ApprovalRequired, "ben", true)]
    public void AJ20_what_the_person_could_not_post_alone_they_do_not_approve_alone(AutonomyLevel level, string? actorId, bool may)
    {
        // [SCENARIO] AJ20
        var kernel = Start(Rule(ActorKind.Person, "journal.post", level, actorId: actorId));

        var (approval, result) = Waits(kernel, Bot, J());

        Assert.Equal((Policies.ConsequenceClassRule, true), (result.Policy!.Rule, result.Policy.ConsequenceClass));
        Assert.Equal(may, OwnPersonMayApprove(kernel, approval));
        if (may)
        {
            Approves(kernel, Ann, approval);
        }
        else
        {
            NeedsAnother(kernel, approval);
        }
    }

    [Theory]
    [InlineData("payload.description == \"Second\"", false)] // one of the two is held for her
    [InlineData("payload.description == \"Third\"", true)] // none is
    [InlineData("actor.id == 'ann'", false)] // matched as for her, not as for the agent
    [InlineData("actor.id == 'bot'", true)]
    [InlineData("payload.reverseOn.startsWith('2026')", false)] // fails on null: means no, and the agent's plan still waits
    public void AJ20_a_condition_of_a_rule_for_people_is_matched_for_the_person_on_every_command(string condition, bool may)
    {
        // Decision 3, the last condition.
        var kernel = Start(Rule(ActorKind.Person, "journal.post", AutonomyLevel.ApprovalRequired, condition));

        Assert.Equal(may, OwnPersonMayApprove(kernel, Waits(kernel, Bot, J("First"), J("Second")).Approval));
    }

    [Theory]
    [InlineData(ActorKind.Agent, "'file' in claimedSources", "claimed", false)] // the claim is named
    [InlineData(ActorKind.Agent, "'file' in claimedSources", "none", true)]
    [InlineData(ActorKind.Agent, "'file' in claimedSources", "vouched", true)] // a vouched source is no claim
    [InlineData(ActorKind.Agent, "!('file' in claimedSources)", "claimed", false)] // only the pass without the claims holds it: claiming cannot switch the rule off
    [InlineData(ActorKind.Agent, "'file' in sources", "claimed", true)] // a claim is not a source, so the rule is no candidate
    [InlineData(ActorKind.Agent, "!('file' in sources)", "claimed", false)] // nor does it switch off a rule on the vouched ones
    [InlineData(ActorKind.Agent, "'file' in sources", "vouched", false)]
    [InlineData(ActorKind.Agent, "!('file' in sources)", "vouched", true)]
    [InlineData(ActorKind.Person, "'file' in claimedSources", "claimed", false)]
    [InlineData(ActorKind.Person, "'file' in claimedSources", "none", true)]
    [InlineData(ActorKind.Person, "'file' in claimedSources", "vouched", true)]
    [InlineData(ActorKind.Person, "!('file' in claimedSources)", "claimed", false)]
    [InlineData(ActorKind.Person, "'file' in sources", "claimed", true)]
    [InlineData(ActorKind.Person, "!('file' in sources)", "claimed", false)]
    [InlineData(ActorKind.Person, "'file' in sources", "vouched", false)]
    [InlineData(ActorKind.Person, "!('file' in sources)", "vouched", true)]
    public void AJ14_AJ20_sources_count_when_vouched_and_claims_only_tighten(ActorKind kind, string condition, string file, bool may)
    {
        // Decision 3: with and without claimed sources, the stricter holding, for the agent's rule and, with the same sources, for the
        // person's. `sources` holds vouched kinds only, `claimedSources` the others (provenance-and-activity-log section 7, PV90, PV91, PV100).
        var kernel = Start(Rule(kind, "journal.post", AutonomyLevel.ApprovalRequired, condition));
        var bot = file == "none" ? Bot : Bot with { Provenance = new Provenance("From the lease", [new SourceReference("file", "file-1")]) { Vouched = file == "vouched" } };

        Assert.Equal(may, OwnPersonMayApprove(kernel, Waits(kernel, bot, J()).Approval));
    }

    [Theory]
    [InlineData("journal.*", AutonomyLevel.ApprovalRequired, false)]
    [InlineData("*", AutonomyLevel.ApprovalRequired, false)]
    [InlineData("journal.post", AutonomyLevel.AutoRunWithNotice, true)]
    [InlineData("journal.reverse", AutonomyLevel.ApprovalRequired, true)]
    public void AJ20_the_rule_for_people_that_applies_is_the_one_that_decides(string pattern, AutonomyLevel level, bool may)
    {
        var kernel = Start(Rule(ActorKind.Person, pattern, level));

        Assert.Equal(may, OwnPersonMayApprove(kernel, Waits(kernel, Bot, J()).Approval));
    }

    [Fact]
    public void AJ21_an_agents_vendor_with_a_bank_account_still_needs_another_person()
    {
        // [SCENARIO] AJ21
        var kernel = Start();
        var vendor = NewVendor() with { BankAccounts = [new VendorBankAccount("EE471000001020145685")] };

        var (approval, result) = Waits(kernel, Bot, vendor);

        Assert.True(result.Policy!.ConsequenceClass);
        Assert.False(OwnPersonMayApprove(kernel, approval));
        NeedsAnother(kernel, approval);
    }

    // --- Inside another request ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void AJ22_nobody_approves_their_agents_journal_through_another_persons_plan()
    {
        // [SCENARIO] AJ22 (policy-engine decision 16)
        var kernel = Start(Rule(ActorKind.Person, "customer.create", AutonomyLevel.ApprovalRequired));
        var (inner, _) = Waits(kernel, Bot, J());
        Assert.True(OwnPersonMayApprove(kernel, inner));
        var (outer, _) = Waits(kernel, Ben, new ApproveApproval(Id(), inner), NewCustomer());
        Assert.False(OwnPersonMayApprove(kernel, outer));

        IsSelfApproval(CannotApprove(kernel, Ann, outer));

        Assert.Equal(ApprovalStatus.Pending, Status(kernel, inner));
        Approves(kernel, Ann, inner);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AJ23_a_plan_of_that_person_that_would_itself_wait_is_refused_when_it_is_asked_for(bool approveFirst)
    {
        // [SCENARIO] AJ23
        var kernel = Start(Rule(ActorKind.Person, "customer.create", AutonomyLevel.ApprovalRequired));
        var (approval, _) = Waits(kernel, Bot, J());
        Assert.True(OwnPersonMayApprove(kernel, approval));
        var approve = new ApproveApproval(Id(), approval);

        IsSelfApproval(Refused(kernel, Ann, approveFirst ? [approve, NewCustomer()] : [NewCustomer(), approve]));

        Assert.Single(Requests(kernel));
        Assert.Equal(ApprovalStatus.Pending, Status(kernel, approval));
        Approves(kernel, Ann, approval);
    }

    [Fact]
    public void AJ23_a_plan_of_that_person_that_runs_at_once_may_hold_the_approval()
    {
        // Decision 5: the flag counts when the approval runs at once, also beside another command.
        var (kernel, journal, approval) = Aj1();

        Commits(kernel, Ann, new ApproveApproval(Id(), approval), NewCustomer());

        Assert.Equal(ApprovalStatus.Approved, Status(kernel, approval));
        AssertAudit(kernel, journal, AnnActor);
    }

    // --- Stored requests ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AJ24_a_request_stored_without_the_flag_keeps_the_rule_of_its_day()
    {
        // [SCENARIO] AJ24: the event of AJ1 as an older version stored it, without the member.
        var (kernel, _, approval) = Aj1();
        var stored = Assert.Single(Requests(kernel));
        Assert.True(stored.OwnPersonMayApprove);
        var json = Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(stored, KernelJson.Options));
        Assert.True(json.Remove("ownPersonMayApprove"), json.ToJsonString());
        var old = json.Deserialize<ApprovalRequested>(KernelJson.Options)!;
        Assert.Null(old.OwnPersonMayApprove);
        var id = Id();
        kernel.Seed(Approvals.Stream(Company, id), old with { ApprovalId = id, PlanId = Id() });

        IsSelfApproval(CannotApprove(kernel, Ann, id));

        Assert.Equal(ApprovalStatus.Pending, Status(kernel, approval));
    }

    [Fact]
    public void AJ28_a_rule_saved_while_the_journal_waits_does_not_hold_it_back()
    {
        // [SCENARIO] AJ28
        var (kernel, journal, approval) = Aj1();
        SetPolicy(kernel, Rule(ActorKind.Person, "journal.post", AutonomyLevel.ApprovalRequired));

        Approves(kernel, Ann, approval);

        AssertAudit(kernel, journal, AnnActor);
        Assert.False(OwnPersonMayApprove(kernel, Waits(kernel, Bot, J()).Approval)); // the next one is judged by it
    }

    // --- Recurring journals, schedules and follow-ups -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("journal.post-recurring")]
    [InlineData("journal.create-recurring")]
    [InlineData("journal.update-recurring")]
    public void AJ25_the_recurring_journals_stay_refused_and_nothing_waits(string command)
    {
        // [SCENARIO] AJ25: also under a rule that would hold them.
        foreach (var rules in new PolicyRule[][] { [], [Rule(ActorKind.Agent, "journal.*", AutonomyLevel.ApprovalRequired)] })
        {
            var kernel = Start(rules);
            Commits(kernel, Ann, RentTemplate());

            var error = Refused(kernel, Bot, command switch
            {
                "journal.post-recurring" => PostRent(Nov30),
                "journal.create-recurring" => RentTemplate(code: "PARKING"),
                _ => new UpdateRecurringJournal(Id(), "RENT", Lines: [L(Expenses, 5_000.00m), L(Bank, -5_000.00m)]),
            });

            Assert.Equal(LedgerErrors.PersonOnly, error.Code);
            Assert.Empty(Requests(kernel));
        }
    }

    [Theory]
    [InlineData("en", "Only a person can post a recurring journal or change its template.")]
    [InlineData("et", "Püsikannet saab postitada ja selle malli muuta ainult inimene.")]
    public void AJ25_the_refusal_speaks_of_recurring_journals_only(string language, string text)
    {
        // Decision 9
        var constant = typeof(LedgerErrors).GetField(nameof(LedgerErrors.PersonOnly))!;

        Assert.Equal(text, Assert.Single(constant.GetCustomAttributes<TextAttribute>(), t => t.Language == language).Text);
    }

    [Fact]
    public async Task AJ26_the_journal_of_an_agents_schedule_waits_and_needs_another_person()
    {
        // [SCENARIO] AJ26: the run's own record is part of the request, so it is not of journals only (decision 10).
        var clock = new FixedClock { Now = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero) };
        var kernel = Start([new SchedulerModule()], clock);
        var step = new ScheduledStep("journal.post", JsonElement.Parse("""{"postingDate":"2026-11-30","description":"Monthly accrual","lines":[{"account":"4100","amount":500.00},{"account":"2000","amount":-500.00}]}"""));
        Commits(kernel, Bot, new CreateSchedule(Id(), "accrual", "Monthly accrual", [step], new Recurrence("0 6 1 * *", "Europe/Tallinn"), Reason: "Monthly accrual"));
        clock.Now = At.AddDays(-1);

        var report = Assert.Single(await new ScheduleRunner(kernel, kernel.Catalog, kernel, kernel, new Everybody(), clock).RunDueAsync(TestContexts.Default.Tenant, Ct));

        Assert.True(report.Outcome == ScheduleRunOutcome.AwaitingApproval, $"{report.Outcome} {Json(report.Errors)}");
        Assert.Empty(kernel.Journal);
        var approval = Assert.Single(Requests(kernel)).ApprovalId;
        Assert.False(OwnPersonMayApprove(kernel, approval));
        clock.Now = At;
        NeedsAnother(kernel, approval);
        Assert.Equal("GJ-1", Assert.Single(Posted(kernel)).No);
        var audit = Assert.Single(kernel.Audit, a => a.CommandName == "journal.post");
        Assert.Equal((BotActor, (Actor?)AnnActor, (Actor?)BenActor), (audit.Actor, audit.OnBehalfOf, Assert.Single(audit.PolicyDecisions).Approver));
    }

    [Fact]
    public void AJ27_an_agents_command_that_a_reactor_follows_with_a_journal_waits_and_needs_another_person()
    {
        // [SCENARIO] AJ27, the agent's part
        var kernel = Start([new JournalTriggerModule()], new FixedClock());

        var (approval, result) = Waits(kernel, Bot, new TriggerJournal(Id()));

        Assert.Equal((Policies.ConsequenceClassRule, true, "journal.post"), (result.Policy!.Rule, result.Policy.ConsequenceClass, result.Policy.FollowUp?.Command));
        Assert.False(OwnPersonMayApprove(kernel, approval));
        NeedsAnother(kernel, approval);
        Assert.Equal(12.00m, Balance(kernel, Expenses));

        // A journal beside it changes nothing: a follow-up was added.
        Assert.False(OwnPersonMayApprove(kernel, Waits(kernel, Bot, J(), new TriggerJournal(Id())).Approval));
    }

    [Theory]
    [InlineData("the follow-up of a person's command")]
    [InlineData("a plugin's journal")]
    [InlineData("the system's journal")]
    public void AJ27_everybody_else_posts_at_once_as_today(string who)
    {
        // [SCENARIO] AJ27, the rest
        var kernel = Start([new JournalTriggerModule()], new FixedClock());

        var result = who switch
        {
            "the follow-up of a person's command" => Commits(kernel, Ann, new TriggerJournal(Id())),
            "a plugin's journal" => Commits(kernel, Plugin, J()),
            _ => Commits(kernel, TheSystem, J()),
        };

        Assert.Null(result.Policy);
        Assert.Equal("GJ-1", Assert.Single(Posted(kernel)).No);
        Assert.Empty(Requests(kernel));
    }

    private sealed class Everybody : ISchedulePrincipals
    {
        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
    }
}
