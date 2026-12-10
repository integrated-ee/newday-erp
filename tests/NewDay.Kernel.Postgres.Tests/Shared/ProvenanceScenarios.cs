using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/provenance-and-activity-log.md sections 2-4 (#368) on both kernels: an agent's command without a reason
/// is refused on execute and warned on simulate, before any hook runs; a command marked <see cref="RequiresReasonAttribute"/>
/// needs a reason from persons, agents and services but not from the system; a command's own reason member counts and
/// reaches the audit; retries of committed commands are duplicates whatever their provenance; and the audit record keeps
/// the provenance exactly as given.
/// </summary>
public abstract class ProvenanceScenarios(IKernelFactory factory, PolicyClock clock)
{
    private static readonly Actor Agent = new("agent-1", ActorKind.Agent);

    private static readonly Actor Ann = new("ann", ActorKind.Person);

    /// <summary>The default context without the shared test reason: these scenarios are about a missing reason.</summary>
    private static CommandContext NoReason => TestContexts.WithoutReason();

    /// <summary>The agent acting for Ann, without provenance.</summary>
    private static CommandContext AgentCtx => NoReason with { Actor = Agent, OnBehalfOf = Ann };

    /// <summary>A person (the default test user), without provenance.</summary>
    private static CommandContext PersonCtx => NoReason;

    private static CommandContext ServiceCtx => NoReason with { Actor = new Actor("plugin-1", ActorKind.Plugin) };

    private static CommandContext SystemCtx => NoReason with { Actor = new Actor("system", ActorKind.System) };

    private static CommandContext Because(CommandContext context, string reason, params SourceReference[] sources) =>
        context with { Provenance = new Provenance(reason, sources) };

    private static Guid Id() => Guid.NewGuid();

    private async Task<IKernelUnderTest> ToyAsync()
    {
        clock.Now = PolicyKit.At;
        var kernel = await factory.StartAsync(new ToyModule());
        await kernel.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A1", "Account A1"));
        return kernel;
    }

    private async Task<IKernelUnderTest> ReasonAsync()
    {
        clock.Now = PolicyKit.At;
        return await factory.StartAsync(new ReasonTestModule());
    }

    private static TypedError SingleError(ExecutionResult result)
    {
        Assert.False(result.Committed, "The command must not commit.");
        return Assert.Single(result.Errors);
    }

    private static void AssertReasonRequired(TypedError error, string rule, string command, string field = "provenance.reason")
    {
        Assert.Equal(KernelErrorCodes.ReasonRequired, error.Code);
        Assert.Equal(field, error.Field);
        Assert.Equal(rule, error.Rule);
        Assert.NotNull(error.Suggestion);
        Assert.Equal(command, error.Suggestion.Command);
    }

    // ---- Section 2: agents ----------------------------------------------------------------------------

    [Fact]
    public async Task PV20_an_agent_executing_without_a_reason_is_refused_and_nothing_is_written()
    {
        // [SCENARIO] PV20: the agent rule is the kernel's, so it holds for every surface. Nothing may be written: no
        // event, no entry, no audit record.
        await using var kernel = await ToyAsync();
        var before = await Canon.StateAsync(kernel);
        var deposit = new Deposit(Id(), "A1", 100.00m);

        var result = await kernel.ExecuteAsync(AgentCtx, deposit);

        var step = Assert.Single(result.Steps);
        AssertReasonRequired(Assert.Single(step.Errors), "agent-reason", "toy.deposit");
        Assert.False(result.Committed);
        Assert.Empty(step.Events);
        Assert.Empty(step.JournalEntries);
        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Empty(await kernel.History.FindAuditAsync(Ctx.Tenant, [deposit.CommandId], Ct));
    }

    [Fact]
    public async Task PV21_an_agents_simulation_without_a_reason_runs_as_with_one_and_warns()
    {
        // [SCENARIO] PV21: decision 1 - simulate works without a reason, and the preview says one is needed.
        await using var kernel = await ToyAsync();
        var invoice = new IssueInvoice(Id(), "A1", 120.00m);

        var without = await kernel.Kernel.SimulateAsync(AgentCtx, CommandPlan.Of(invoice), Ct);
        var with = await kernel.Kernel.SimulateAsync(Because(AgentCtx, "Invoice the October work"), CommandPlan.Of(invoice), Ct);

        Assert.True(without.Succeeded, Canon.Json(without.Errors));
        Assert.Equal(Canon.Steps(with), Canon.Steps(without));
        Assert.Equal("SI-1", Assert.Single(without.Numbers).Value);
        var warning = Assert.Single(without.Steps[0].Warnings);
        Assert.Equal((KernelErrorCodes.ReasonRequired, "provenance.reason", "agent-reason"), (warning.Code, warning.Field, warning.Rule));
        Assert.DoesNotContain(with.Warnings, w => w.Code == KernelErrorCodes.ReasonRequired);
        Assert.Equal(0L, await kernel.LastSequenceAsync(Ctx.Company, ToyModule.InvoiceSeries));
    }

    [Fact]
    public async Task PV22_an_agent_with_a_reason_commits_and_the_audit_keeps_reason_and_sources_unvouched()
    {
        // [SCENARIO] PV22.
        await using var kernel = await ToyAsync();
        var deposit = new Deposit(Id(), "A1", 100.00m);
        var entry = new SourceReference("bank-entry", "E1");

        var result = await kernel.ExecuteAsync(Because(AgentCtx, "Customer paid by bank, statement 42", entry), deposit);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.DoesNotContain(result.Warnings, w => w.Code == KernelErrorCodes.ReasonRequired);
        var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [deposit.CommandId], Ct));
        Assert.Equal("Customer paid by bank, statement 42", audit.Provenance.Reason);
        Assert.Equal([entry], audit.Provenance.Sources);
        Assert.False(audit.Provenance.Vouched);
        Assert.Equal((Agent, (Actor?)Ann), (audit.Actor, audit.OnBehalfOf));
    }

    [Fact]
    public async Task PV23_an_agents_plan_without_a_reason_is_refused_on_its_first_step_and_draws_no_number()
    {
        // [SCENARIO] PV23: the check runs before any hook of the plan, so the invoice never draws SI-1.
        await using var kernel = await ToyAsync();
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(AgentCtx, new OpenAccount(Id(), "B1", "B"), new Deposit(Id(), "B1", 10m), new IssueInvoice(Id(), "B1", 10m));

        var step = Assert.Single(result.Steps);
        AssertReasonRequired(Assert.Single(step.Errors), "agent-reason", "toy.open-account");
        Assert.False(result.Committed);
        Assert.Empty(result.Numbers);
        Assert.Equal(0L, await kernel.LastSequenceAsync(Ctx.Company, ToyModule.InvoiceSeries));
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Theory]
    [InlineData(ActorKind.Person)]
    [InlineData(ActorKind.Plugin)]
    [InlineData(ActorKind.System)]
    public async Task PV24_persons_services_and_the_system_run_unmarked_commands_without_a_reason(ActorKind kind)
    {
        // [SCENARIO] PV24: decision 2 - for anyone but an agent a reason is optional on unmarked commands.
        await using var kernel = await ToyAsync();
        var context = kind switch { ActorKind.Person => PersonCtx, ActorKind.Plugin => ServiceCtx, _ => SystemCtx };
        var deposit = new Deposit(Id(), "A1", 25.00m);

        var result = await kernel.ExecuteAsync(context, deposit);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.DoesNotContain(result.Warnings, w => w.Code == KernelErrorCodes.ReasonRequired);
        var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [deposit.CommandId], Ct));
        Assert.Null(audit.Provenance.Reason);
        Assert.Empty(audit.Provenance.Sources);
    }

    [Fact]
    public async Task PV23b_a_blank_reason_is_no_reason()
    {
        // [SCENARIO] PV20 edge: whitespace is not a reason (the Provenance constructor turns it into null).
        await using var kernel = await ToyAsync();

        var result = await kernel.ExecuteAsync(Because(AgentCtx, "  \t "), new Deposit(Id(), "A1", 1m));

        AssertReasonRequired(SingleError(result), "agent-reason", "toy.deposit");
    }

    [Theory]
    [InlineData("​")]
    [InlineData("​⁠﻿ 	")]
    [InlineData("‌‍")]
    public async Task PV98_a_reason_of_only_invisible_characters_is_no_reason(string reason)
    {
        // [SCENARIO] PV98 (review; test author's choice): zero-width characters do not make a reason.
        await using var kernel = await ToyAsync();

        var result = await kernel.ExecuteAsync(Because(AgentCtx, reason), new Deposit(Id(), "A1", 1m));

        AssertReasonRequired(SingleError(result), "agent-reason", "toy.deposit");
    }

    [Fact]
    public async Task PV25_a_retry_of_a_committed_agent_command_is_a_duplicate_whatever_its_provenance()
    {
        // [SCENARIO] PV25: idempotent retries. The provenance is not part of the command's payload, so a retry with
        // another reason, or none, returns the stored result and the audit keeps the first reason only.
        await using var kernel = await ToyAsync();
        var deposit = new Deposit(Id(), "A1", 100.00m);
        var first = await kernel.ExecuteAsync(Because(AgentCtx, "First reason"), deposit);
        Assert.True(first.Committed, Canon.Json(first.Errors));
        var after = await Canon.StateAsync(kernel);

        var withoutReason = await kernel.ExecuteAsync(AgentCtx, deposit);
        var otherReason = await kernel.ExecuteAsync(Because(AgentCtx, "Second reason"), deposit);

        Assert.True(withoutReason.Duplicate && withoutReason.Committed, Canon.Json(withoutReason.Errors));
        Assert.True(otherReason.Duplicate && otherReason.Committed, Canon.Json(otherReason.Errors));
        Assert.Equal(Canon.Steps(first), Canon.Steps(withoutReason));
        Assert.Equal(after, await Canon.StateAsync(kernel));
        Assert.Equal("First reason", Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [deposit.CommandId], Ct)).Provenance.Reason);
    }

    [Fact]
    public async Task PV26_an_agent_without_a_reason_creates_no_approval_request_even_where_policy_requires_approval()
    {
        // [SCENARIO] PV26: the reason check comes before the policy engine, so a plan without a reason never waits
        // for a person. With a reason, approval is required as in policy-engine PE19.
        clock.Now = PolicyKit.At;
        await using var kernel = await factory.StartPolicyKernelAsync();
        var policy = await kernel.Kernel.ExecuteAsync(
            Because(PolicyKit.Ann, "Agents' payments need approval"),
            CommandPlan.Of(new UpdatePolicy(Id(), [Rule("approve", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired)])),
            Ct);
        Assert.True(policy.Committed, Canon.Json(policy.Errors));

        var refused = await kernel.Kernel.ExecuteAsync(Bot with { Provenance = null }, CommandPlan.Of(PayA(10m)), Ct);

        AssertReasonRequired(SingleError(refused), "agent-reason", "pay-test.pay");
        Assert.Null(refused.Policy);
        Assert.Empty(await kernel.EventsOfAsync<ApprovalRequested>());

        var withReason = await kernel.Kernel.ExecuteAsync(Bot.From("event", "pay rent"), CommandPlan.Of(PayA(10m)), Ct);
        Assert.False(withReason.Committed);
        Assert.Equal(AutonomyLevel.ApprovalRequired, withReason.Policy?.Level);
        Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>());
    }

    // ---- Section 3: [RequiresReason] --------------------------------------------------------------------

    [Fact]
    public void PV42_a_reason_member_that_does_not_exist_or_is_not_text_fails_the_catalog()
    {
        // [SCENARIO] PV42: a misspelt member would silently make the reason impossible to give in the command.
        var missing = Assert.ThrowsAny<Exception>(() => ModuleCatalog.Build([new MissingReasonMemberModule()]));
        Assert.Contains("reason-bad.missing-member", missing.Message, StringComparison.Ordinal);
        Assert.Contains("Missing", missing.Message, StringComparison.Ordinal);

        var notText = Assert.ThrowsAny<Exception>(() => ModuleCatalog.Build([new IntReasonMemberModule()]));
        Assert.Contains("reason-bad.int-member", notText.Message, StringComparison.Ordinal);
        Assert.Contains("Count", notText.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PV43_a_person_running_a_marked_command_without_a_reason_is_refused_on_execute_and_warned_on_simulate()
    {
        // [SCENARIO] PV43: a correction without a reason is refused; its simulation shows what it would do, plus the warning.
        await using var kernel = await ReasonAsync();
        var correct = new CorrectThing(Id(), "k1");
        var before = await Canon.StateAsync(kernel);

        var simulated = await kernel.Kernel.SimulateAsync(PersonCtx, CommandPlan.Of(correct), Ct);
        var simulatedWithReason = await kernel.Kernel.SimulateAsync(Because(PersonCtx, "Wrong amount"), CommandPlan.Of(correct), Ct);
        var executed = await kernel.ExecuteAsync(PersonCtx, correct);

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.Equal(Canon.Steps(simulatedWithReason), Canon.Steps(simulated));
        var warning = Assert.Single(simulated.Warnings);
        Assert.Equal((KernelErrorCodes.ReasonRequired, "provenance.reason", "requires-reason"), (warning.Code, warning.Field, warning.Rule));
        AssertReasonRequired(SingleError(executed), "requires-reason", "reason-test.correct");
        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Null(await kernel.StateAsync<ThingDone>(ReasonTestModule.Thing("k1")));
    }

    [Fact]
    public async Task PV44_with_a_reason_the_person_commits_a_service_is_refused_without_one_and_the_system_is_not_checked()
    {
        // [SCENARIO] PV44: persons, agents and services give reasons for corrections; in-process system code does not
        // (decision 3, open question 4).
        await using var kernel = await ReasonAsync();
        var byPerson = new CorrectThing(Id(), "p");
        var bySystem = new CorrectThing(Id(), "s");

        var person = await kernel.ExecuteAsync(Because(PersonCtx, "Wrong amount, see ticket 12"), byPerson);
        var service = await kernel.ExecuteAsync(ServiceCtx, new CorrectThing(Id(), "x"));
        var system = await kernel.ExecuteAsync(SystemCtx, bySystem);

        Assert.True(person.Committed, Canon.Json(person.Errors));
        Assert.Equal("Wrong amount, see ticket 12", Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [byPerson.CommandId], Ct)).Provenance.Reason);
        AssertReasonRequired(SingleError(service), "requires-reason", "reason-test.correct");
        Assert.True(system.Committed, Canon.Json(system.Errors));
        Assert.Null(Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [bySystem.CommandId], Ct)).Provenance.Reason);
    }

    [Fact]
    public async Task PV45_an_agent_on_a_marked_command_gets_one_error()
    {
        // [SCENARIO] PV45: the two rules never stack up into two errors for one missing reason.
        await using var kernel = await ReasonAsync();

        var result = await kernel.ExecuteAsync(AgentCtx, new CorrectThing(Id(), "k"));

        AssertReasonRequired(SingleError(result), "agent-reason", "reason-test.correct");
    }

    [Fact]
    public async Task PV46_the_commands_own_reason_member_counts_and_reaches_the_audit()
    {
        // [SCENARIO] PV46: a credit memo asks for its reason once; the member satisfies the requirement and the audit's
        // provenance carries it (trimmed) when the context gave none; the context's reason wins when both are given.
        await using var kernel = await ReasonAsync();
        var memberOnly = new CreditThing(Id(), "m", "  Damaged goods  ");
        var both = new CreditThing(Id(), "b", "Damaged goods");

        var first = await kernel.ExecuteAsync(PersonCtx, memberOnly);
        var blank = await kernel.ExecuteAsync(PersonCtx, new CreditThing(Id(), "x", "   "));
        var second = await kernel.ExecuteAsync(Because(PersonCtx, "Customer complaint 7"), both);

        Assert.True(first.Committed, Canon.Json(first.Errors));
        Assert.Equal("Damaged goods", Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [memberOnly.CommandId], Ct)).Provenance.Reason);
        Assert.Equal("  Damaged goods  ", ((CreditThing)Assert.Single(first.Steps).Command).Reason);
        AssertReasonRequired(SingleError(blank), "requires-reason", "reason-test.credit", field: "reason");
        Assert.True(second.Committed, Canon.Json(second.Errors));
        var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [both.CommandId], Ct));
        Assert.Equal("Customer complaint 7", audit.Provenance.Reason);
        Assert.Equal("Damaged goods", ((CreditThing)audit.Command).Reason);
    }

    [Fact]
    public async Task PV47_in_a_plan_the_marked_step_is_refused_after_the_earlier_step_ran_and_nothing_commits()
    {
        // [SCENARIO] PV47.
        await using var kernel = await ReasonAsync();
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(PersonCtx, new NoteThing(Id(), "n"), new CorrectThing(Id(), "c"));

        Assert.False(result.Committed);
        Assert.Equal(2, result.Steps.Count);
        Assert.True(result.Steps[0].Succeeded, Canon.Json(result.Steps[0].Errors));
        AssertReasonRequired(Assert.Single(result.Steps[1].Errors), "requires-reason", "reason-test.correct");
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task PV48_a_sync_reactors_marked_follow_up_is_not_checked_and_is_audited_with_the_plans_provenance()
    {
        // [SCENARIO] PV48 (open question 5): module code decided the follow-up, so the person's trigger commits.
        await using var kernel = await ReasonAsync();
        var trigger = new TriggerCorrection(Id(), "t");

        var result = await kernel.ExecuteAsync(PersonCtx, trigger);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(2, result.Steps.Count);
        Assert.IsType<CorrectThing>(result.Steps[1].Command);
        var followUp = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [result.Steps[1].Command.CommandId], Ct));
        Assert.Null(followUp.Provenance.Reason);
        Assert.Equal(1, followUp.Step);
    }

    [Fact]
    public async Task PV48a_a_marked_follow_up_of_a_trigger_with_a_reason_member_is_audited_with_the_members_reason()
    {
        // Year-end-close YE50 / erratum YEE26 "The follow-up's reason" (#71, review of #547 m6), on test-only commands: the
        // trigger is [RequiresReason(Member = Reason)] and gives its reason only in the member; the sync reactor's marked
        // follow-up is audited with that reason, not with the plan's provenance (None).
        await using var kernel = await ReasonAsync();
        var trigger = new CreditAndCorrect(Id(), "t", "Late supplier invoice");

        var result = await kernel.ExecuteAsync(PersonCtx, trigger);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(2, result.Steps.Count);
        Assert.IsType<CorrectThing>(result.Steps[1].Command);
        var root = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [trigger.CommandId], Ct));
        var followUp = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [result.Steps[1].Command.CommandId], Ct));
        Assert.Equal("Late supplier invoice", root.Provenance.Reason);
        Assert.Equal("Late supplier invoice", followUp.Provenance.Reason);
        Assert.Equal(1, followUp.Step);
    }

    [Fact]
    public async Task PV48b_with_a_context_reason_and_a_member_reason_the_trigger_and_its_follow_up_are_audited_with_the_context_reason()
    {
        // PV46 (the context's reason wins when both are given) carried to the follow-up (#547 m6): both audits say "A";
        // the trigger keeps its member "B".
        await using var kernel = await ReasonAsync();
        var trigger = new CreditAndCorrect(Id(), "b", "B");

        var result = await kernel.ExecuteAsync(Because(PersonCtx, "A"), trigger);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(2, result.Steps.Count);
        var root = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [trigger.CommandId], Ct));
        var followUp = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [result.Steps[1].Command.CommandId], Ct));
        Assert.Equal(("A", "A"), (root.Provenance.Reason, followUp.Provenance.Reason));
        Assert.Equal("B", ((CreditAndCorrect)root.Command).Reason);
    }

    [Fact]
    public async Task PV49_a_retry_of_a_committed_marked_command_without_a_reason_is_a_duplicate()
    {
        // [SCENARIO] PV49.
        await using var kernel = await ReasonAsync();
        var correct = new CorrectThing(Id(), "k");
        Assert.True((await kernel.ExecuteAsync(Because(PersonCtx, "Wrong amount"), correct)).Committed);

        var retry = await kernel.ExecuteAsync(PersonCtx, correct);

        Assert.True(retry.Duplicate && retry.Committed, Canon.Json(retry.Errors));
    }

    // ---- Section 4: the audit record (pinned) -------------------------------------------------------------

    [Fact]
    public async Task PV60_the_audit_record_keeps_the_provenance_exactly_as_given_and_simulations_and_refusals_keep_none()
    {
        // [SCENARIO] PV60: an in-process worker's provenance (hash, label, vouched) is stored as it is.
        await using var kernel = await ToyAsync();
        var file = new SourceReference("file", "blob-1", "sha256:abc", "statement.xml");
        var mail = new SourceReference("email", "<m1@bank.example>");
        var provenance = new Provenance("Bank statement upload", [file, mail]) { Vouched = true };
        var deposit = new Deposit(Id(), "A1", 5m);
        var simulated = new Deposit(Id(), "A1", 6m);
        var refused = new Deposit(Id(), "NOPE", 7m);

        Assert.True((await kernel.ExecuteAsync(SystemCtx with { Provenance = provenance }, deposit)).Committed);
        await kernel.Kernel.SimulateAsync(SystemCtx with { Provenance = provenance }, CommandPlan.Of(simulated), Ct);
        Assert.False((await kernel.ExecuteAsync(SystemCtx with { Provenance = provenance }, refused)).Committed);

        var audits = await kernel.History.FindAuditAsync(Ctx.Tenant, [deposit.CommandId, simulated.CommandId, refused.CommandId], Ct);
        var audit = Assert.Single(audits);
        Assert.Equal(deposit.CommandId, audit.CommandId);
        Assert.Equal("Bank statement upload", audit.Provenance.Reason);
        Assert.Equal([file, mail], audit.Provenance.Sources);
        Assert.True(audit.Provenance.Vouched);
    }
}

public sealed class InMemoryProvenanceScenarios() : ProvenanceScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresProvenanceScenarios(PostgresServer server) : ProvenanceScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
