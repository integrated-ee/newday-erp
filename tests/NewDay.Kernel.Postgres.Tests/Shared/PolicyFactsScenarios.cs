using static NewDay.Kernel.Postgres.Tests.FollowUpPolicyKit;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyFactsKit;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/policy-order-totals.md (#566) section 6, "The kernel hook (test module)", POT50–POT62 on both kernels,
/// with the kernel parts of sections 1–4 restated on G-PAY: saving <c>derived.</c> conditions (POT1–POT3), when facts are
/// derived and when not (decision 3, POT9, POT15, POT16), approvals storing and comparing facts (decision 8, POT30–POT37)
/// and simulate (POT57). Every run goes through <see cref="RunAsync"/>: simulated first, writing nothing, with the same
/// decision and steps as the execution.
/// </summary>
public abstract class PolicyFactsScenarios(IKernelFactory factory, PolicyClock clock)
{
    private async Task<IKernelUnderTest> StartAsync(bool facts = true, bool refusingReactor = false)
    {
        clock.Now = At;
        return await factory.StartFactsKernelAsync(facts, refusingReactor);
    }

    /// <summary>Ann saves the rules; returns the result (committed or not).</summary>
    private static Task<ExecutionResult> UpdatePolicyAsync(IKernelUnderTest kernel, params PolicyRule[] rules) =>
        kernel.Kernel.ExecuteAsync(Ann, CommandPlan.Of(new UpdatePolicy(Id(), rules)), Ct);

    /// <summary>POT50's first half: fee-big, fee on A 5.00, Bot's 96.00 payment waiting for approval.</summary>
    private static async Task<(Pay Pay, Guid ApprovalId)> PendingPaymentAsync(IKernelUnderTest kernel, decimal amount = 96m, string account = "A", decimal? fee = 5m)
    {
        if (fee is { } f)
        {
            await kernel.GivenAsync(Ann, SetFee(account, f));
        }

        var pay = PayA(amount, account);
        var result = await RunAsync(kernel, Bot, pay);
        Assert.True(result.Policy?.ApprovalId is not null && !result.Committed, $"Given: the payment must wait for approval, got {FullDecision(result.Policy)} {Canon.Json(result.Errors)}.");
        return (pay, result.Policy!.ApprovalId!.Value);
    }

    private static async Task AssertNothingPaidAsync(IKernelUnderTest kernel)
    {
        Assert.Empty(await kernel.EventsOfAsync<Paid>());
        Assert.Equal(0L, await kernel.LastSequenceAsync(Ctx.Company, PayTestModule.ReceiptSeries));
    }

    // --- 1. Saving rules (POT1–POT3 on G-PAY) ---------------------------------------------------------------------------

    [Fact]
    public async Task POT1_conditions_reading_declared_facts_are_saved()
    {
        // [SCENARIO] POT1 on G-PAY: derived.<fact> type-checks against the declared facts record, nullable facts included.
        await using var kernel = await StartAsync();

        var result = await UpdatePolicyAsync(
            kernel,
            FeeBig,
            Rule("tier-inv", ActorKind.Person, PayName, AutonomyLevel.ApprovalRequired, "derived.tier == null || derived.tier.startsWith('INV')"),
            Rule("both", ActorKind.Plugin, PayName, AutonomyLevel.SuggestOnly, "derived.total > 10.0 && payload.amount < 5.0"));

        Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
        var state = await kernel.StateAsync<PolicyState>(Policies.Record(Ctx.Company));
        Assert.NotNull(state);
        Assert.Equal(["fee-big", "tier-inv", "both"], state.Rules.Select(r => r.Code).ToArray());
    }

    [Theory]
    [InlineData(PayName, "derived.totl > 1.0")] // an unknown fact
    [InlineData(PayName, "derived.tier > 1.0")] // a string fact compared with a number
    [InlineData(PayName, "derived.total")] // a decimal fact where a bool is needed
    [InlineData(PayName, "derived.netTotal > 1.0")] // a fact another command declares, not this one
    [InlineData("memo-test.write", "derived.total > 1.0")] // derived on a command with no facts
    [InlineData("pay-test.batch", "derived.total > 1.0")] // derived on a command with no facts (its follow-up has some)
    public async Task POT2_a_condition_on_an_unknown_or_mistyped_fact_is_condition_invalid_and_nothing_is_saved(string command, string condition)
    {
        // [SCENARIO] POT2 on G-PAY
        await using var kernel = await StartAsync();
        var before = await kernel.WrittenAsync();

        var result = await UpdatePolicyAsync(kernel, Rule("bad", ActorKind.Agent, command, AutonomyLevel.ApprovalRequired, condition));

        Assert.False(result.Committed);
        var (error, _) = SingleError(result);
        Assert.Equal((PolicyErrorCodes.ConditionInvalid, "rules[0].condition"), (error.Code, error.Field));
        Assert.Equal(before, await kernel.WrittenAsync());
    }

    [Fact]
    public async Task POT2_a_derived_condition_on_a_kernel_without_the_facts_declaration_is_condition_invalid()
    {
        // [SCENARIO] POT2: "derived on a command with no facts" — the same command, without its declaration.
        await using var kernel = await StartAsync(facts: false);

        var result = await UpdatePolicyAsync(kernel, FeeBig);

        Assert.False(result.Committed);
        Assert.Equal((PolicyErrorCodes.ConditionInvalid, "rules[0].condition"), (SingleError(result).Error.Code, SingleError(result).Error.Field));
    }

    [Theory]
    [InlineData("pay-test.*")]
    [InlineData("*")]
    public async Task POT3_a_derived_condition_on_a_pattern_is_condition_needs_command(string pattern)
    {
        // [SCENARIO] POT3 on G-PAY (unchanged rule: a condition needs an exact command)
        await using var kernel = await StartAsync();

        var result = await UpdatePolicyAsync(kernel, Rule("pat", ActorKind.Agent, pattern, AutonomyLevel.ApprovalRequired, "derived.total > 1.0"));

        Assert.False(result.Committed);
        Assert.Equal((PolicyErrorCodes.ConditionNeedsCommand, "rules[0].condition"), (SingleError(result).Error.Code, SingleError(result).Error.Field));
    }

    // --- 6. The kernel hook (POT50–POT62) ----------------------------------------------------------------------------------

    [Fact]
    public async Task POT50_a_facts_rule_holds_a_payment_whose_total_with_the_fee_is_over_and_stores_the_facts()
    {
        // [SCENARIO] POT50, POT57 (simulate gives the same decision and steps, writes nothing)
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        await kernel.GivenAsync(Ann, SetFee("A", 5m));
        var first = PayA(96m);

        var held = await RunAsync(kernel, Bot, first);

        Assert.False(held.Committed);
        Assert.True(held.Succeeded, Canon.Json(held.Errors));
        var approvalId = ApprovalOf(first.CommandId);
        Assert.Equal(FullDecision(Expected(AutonomyLevel.ApprovalRequired, "fee-big", 1, false, approvalId, null, null)), FullDecision(held.Policy));
        Assert.Contains((PayFacts.Fee("A").ToString(), (long?)1), ReadsOf(Assert.Single(held.Steps)));
        await AssertNothingPaidAsync(kernel);

        var requested = await kernel.RequestedAsync();
        Assert.Equal(first.CommandId, Assert.Single(requested.Steps).Input.GetProperty("commandId").GetGuid());
        AssertPayFacts(Assert.Single(StoredFactsOf(requested)), first.CommandId, 101.00m, null);
        Assert.Equal(Canon.Json(FactsOf(requested)), Canon.Json(FactsOf(await kernel.ApprovalAsync(approvalId))));

        var second = PayA(95m);
        var paid = await RunAsync(kernel, Bot, second);

        Assert.True(paid.Committed, Canon.Json(paid.Errors));
        Assert.Null(paid.Policy);
        Assert.Contains((PayFacts.Fee("A").ToString(), (long?)1), ReadsOf(Assert.Single(paid.Steps)));
        Assert.Equal(Canon.Json(new Paid("A", 95m, "R-1", null)), Canon.Json(Assert.Single(await kernel.PaidAsync())));
    }

    [Fact]
    public async Task POT51_without_a_fee_record_the_fee_read_is_recorded_at_version_0()
    {
        // [SCENARIO] POT51
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);

        var result = await RunAsync(kernel, Bot, PayA(50m, "B"));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
        Assert.Contains((PayFacts.Fee("B").ToString(), (long?)0), ReadsOf(Assert.Single(result.Steps)));
    }

    [Fact]
    public async Task POT52_facts_see_what_an_earlier_step_of_the_plan_saved()
    {
        // [SCENARIO] POT52: plan [set-fee A 60.00, pay A 50.00]: 110.00 > 100.00
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        var fee = SetFee("A", 60m);
        var pay = PayA(50m);

        var result = await RunAsync(kernel, Bot, fee, pay);

        Assert.False(result.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, "fee-big"), (result.Policy?.Level, result.Policy?.Rule));
        AssertPayFacts(Assert.Single(StoredFactsOf(await kernel.RequestedAsync())), pay.CommandId, 110.00m, null);
        Assert.Null(await kernel.StateAsync<FeeState>(PayFacts.Fee("A")));
    }

    [Fact]
    public async Task POT53_a_derivation_that_throws_refuses_the_step_policy_facts_failed_and_writes_nothing()
    {
        // [SCENARIO] POT53, POT57
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        var before = await kernel.WrittenAsync();
        var pay = PayA(1m, PayFacts.Boom);

        var result = await RunAsync(kernel, Bot, pay);

        var (error, stepId) = SingleError(result);
        Assert.Equal((FactsFailed, FactsDerivableRule), (error.Code, error.Rule));
        Assert.Equal((PayName, PayFactsName), (Arg(error, "command"), Arg(error, "facts")));
        Assert.Equal(pay.CommandId, stepId);
        Assert.Null(result.Policy?.ApprovalId);
        Assert.Equal(before, await kernel.WrittenAsync());
    }

    [Fact]
    public async Task POT53_a_derivation_that_would_throw_is_not_run_when_no_facts_rule_wants_it()
    {
        // [SCENARIO] Decision 3 "Not wanted, not computed": BOOM pays fine without a facts rule.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("plain", ActorKind.Agent, PayName, AutonomyLevel.AutoRunSilent, "payload.amount > 0.0"));
        var pay = PayA(1m, PayFacts.Boom);

        var result = await RunAsync(kernel, Bot, pay);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(0, PayFacts.Derived(pay.CommandId));
    }

    [Fact]
    public async Task POT54_a_null_fact_used_in_a_function_denies_and_a_known_one_is_judged()
    {
        // [SCENARIO] POT54
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("tier-inv", ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired, "derived.tier.startsWith('INV')"));
        var before = await kernel.WrittenAsync();

        var unknown = await RunAsync(kernel, Bot, PayA(10m));

        var (error, _) = SingleError(unknown);
        Assert.Equal((PolicyErrorCodes.ConditionFailed, "tier-inv"), (error.Code, error.Rule));
        Assert.Equal(before, await kernel.WrittenAsync());

        var invoice = PayA(10m, reference: "INV-1");
        var held = await RunAsync(kernel, Bot, invoice);

        Assert.False(held.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, "tier-inv"), (held.Policy?.Level, held.Policy?.Rule));
        AssertPayFacts(Assert.Single(StoredFactsOf(await kernel.RequestedAsync())), invoice.CommandId, 10m, "INV");
    }

    [Fact]
    public async Task POT54_a_rule_that_tests_for_null_itself_sends_an_unknown_fact_to_approval()
    {
        // [SCENARIO] Decision 3: "derived.x == null || …" sends an unknown fact to approval.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("tier-any", ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired, "derived.tier == null || derived.tier.startsWith('INV')"));

        var nothing = await RunAsync(kernel, Bot, PayA(10m));
        var other = await RunAsync(kernel, Bot, PayA(10m, reference: "ORD-7"));

        Assert.Equal((AutonomyLevel.ApprovalRequired, "tier-any"), (nothing.Policy?.Level, nothing.Policy?.Rule));
        Assert.True(other.Committed, Canon.Json(other.Errors));
        Assert.Null(other.Policy);
    }

    [Fact]
    public async Task POT56_a_follow_up_payment_is_judged_on_its_facts_and_the_approval_stores_its_entry_with_the_derived_id()
    {
        // [SCENARIO] POT56 (the fee on A is POT50's 5.00, so A's 96.00 follow-up totals 101.00)
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        await kernel.GivenAsync(Ann, SetFee("A", 5m));
        var batch = Batch(E("A", 96m));

        var result = await RunAsync(kernel, Bot, batch);

        Assert.False(result.Committed);
        var approvalId = ApprovalOf(batch.CommandId);
        Assert.Equal(
            FullDecision(Expected(AutonomyLevel.ApprovalRequired, "fee-big", 1, false, approvalId, null, new PolicyFollowUp(PayName, PayId(batch, 0), "pay-test.batch"))),
            FullDecision(result.Policy));
        var requested = await kernel.RequestedAsync();
        AssertPayFacts(Assert.Single(StoredFactsOf(requested)), PayId(batch, 0), 101.00m, null);
        Assert.Contains((PayFacts.Fee("A").ToString(), (long?)1), ReadsOf(StepOf(result, PayId(batch, 0))));
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task POT56_a_batch_of_two_stores_facts_only_for_its_payments_in_step_order()
    {
        // [SCENARIO] Decision 8: one entry per judged command whose facts were derived, in step order (the batch has none).
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        var batch = Batch(E("B", 20m, "INV-9"), E("A", 150m));

        var result = await RunAsync(kernel, Bot, batch);

        Assert.False(result.Committed);
        var facts = StoredFactsOf(await kernel.RequestedAsync());
        Assert.Equal(2, facts.Length);
        AssertPayFacts(facts[0], PayId(batch, 0), 20m, "INV");
        AssertPayFacts(facts[1], PayId(batch, 1), 150m, null);
    }

    [Fact]
    public async Task POT59_a_derivation_that_throws_at_approval_refuses_the_payments_step_and_the_approval_stays_pending()
    {
        // [SCENARIO] POT59
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        var (pay, approvalId) = await PendingPaymentAsync(kernel);
        await kernel.GivenAsync(Ann, SetFee("A", -1m));

        var result = await kernel.ApproveAsync(Ben, approvalId);

        Assert.False(result.Committed);
        var (error, stepId) = SingleError(result);
        Assert.Equal((FactsFailed, FactsDerivableRule, PayName, PayFactsName), (error.Code, error.Rule, Arg(error, "command"), Arg(error, "facts")));
        Assert.Equal(pay.CommandId, stepId);
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(approvalId)).Status);
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task POT60_facts_are_bound_in_both_policy_passes_for_an_unvouched_document_claim()
    {
        // [SCENARIO] POT60
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        await kernel.GivenAsync(Ann, SetFee("A", 5m));
        var pay = PayA(96m);

        var result = await RunAsync(kernel, Bot.From("email"), pay);

        Assert.False(result.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, "fee-big"), (result.Policy?.Level, result.Policy?.Rule));
        AssertPayFacts(Assert.Single(StoredFactsOf(await kernel.RequestedAsync())), pay.CommandId, 101m, null);
    }

    /// <summary>
    /// POT60's two passes (provenance-and-activity-log: a rule naming <c>claimedSources</c> is evaluated with the claims and
    /// with none, the stricter wins). Each rule here can match in one pass only, and only on the facts, so the expected
    /// decision needs the facts bound in that pass: a binding in one pass only fails one of the two rows.
    /// </summary>
    [Theory]
    [InlineData("in-claims", "'email' in claimedSources")] // true only in the pass with the claims
    [InlineData("no-claims", "!('email' in claimedSources)")] // true only in the pass without the claims
    public async Task POT60_a_facts_rule_that_can_match_in_one_pass_only_holds_the_plan(string code, string claims)
    {
        // [SCENARIO] POT60 (strengthened, coordinator ruling on ambiguity 9)
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule(code, ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired, $"derived.total > 100.0 && {claims}"));
        await kernel.GivenAsync(Ann, SetFee("A", 5m));
        var pay = PayA(96m);

        var result = await RunAsync(kernel, Bot.From("email"), pay);

        Assert.False(result.Committed, Canon.Json(result.Errors));
        Assert.True(result.Succeeded, Canon.Json(result.Errors));
        Assert.Equal((AutonomyLevel.ApprovalRequired, code), (result.Policy?.Level, result.Policy?.Rule));
        AssertPayFacts(Assert.Single(StoredFactsOf(await kernel.RequestedAsync())), pay.CommandId, 101m, null);
    }

    [Theory]
    [InlineData("in-claims", "'email' in claimedSources")]
    [InlineData("no-claims", "!('email' in claimedSources)")]
    public async Task POT60_the_same_one_pass_rule_lets_a_payment_under_the_limit_commit(string code, string claims)
    {
        // [SCENARIO] POT60 control: total 55.00 matches in neither pass, so the rows above are decided by the facts.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule(code, ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired, $"derived.total > 100.0 && {claims}"));
        await kernel.GivenAsync(Ann, SetFee("A", 5m));

        var result = await RunAsync(kernel, Bot.From("email"), PayA(50m));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
    }

    [Fact]
    public async Task POT61_facts_are_derived_for_a_plugin_actor()
    {
        // [SCENARIO] POT61
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("plug-big", ActorKind.Plugin, PayName, AutonomyLevel.ApprovalRequired, "derived.total > 100.0"));
        await kernel.GivenAsync(Ann, SetFee("A", 5m));
        var pay = PayA(96m);

        var result = await RunAsync(kernel, Plug, pay);

        Assert.False(result.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, "plug-big"), (result.Policy?.Level, result.Policy?.Rule));
        AssertPayFacts(Assert.Single(StoredFactsOf(await kernel.RequestedAsync())), pay.CommandId, 101m, null);
    }

    [Fact]
    public async Task POT62_two_approvals_in_one_plan_are_compared_per_approval_and_the_second_is_refused()
    {
        // [SCENARIO] POT62
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        var (_, p1) = await PendingPaymentAsync(kernel, 96m, "A", 5m);
        var (_, p2) = await PendingPaymentAsync(kernel, 101m, "B", fee: null);
        await kernel.GivenAsync(Ann, SetFee("B", 2m));
        var approveP1 = new ApproveApproval(Id(), p1);
        var approveP2 = new ApproveApproval(Id(), p2);

        var result = await kernel.Kernel.ExecuteAsync(Ben, CommandPlan.Of(approveP1, approveP2), Ct);

        Assert.False(result.Committed);
        var (error, stepId) = SingleError(result);
        Assert.Equal((FactsChanged, "approvalId", FactsUnchangedRule), (error.Code, error.Field, error.Rule));
        Assert.Equal((PayName, "total"), (Arg(error, "command"), Arg(error, "fact")));
        Assert.Equal(approveP2.CommandId, stepId);
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(p1)).Status);
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(p2)).Status);
        await AssertNothingPaidAsync(kernel);
    }

    // --- When facts are derived (decision 3, POT9, POT15, POT16 on G-PAY) ---------------------------------------------------

    [Fact]
    public async Task POT15_without_a_policy_record_no_facts_are_derived_and_nothing_more_is_read()
    {
        // [SCENARIO] POT15 on G-PAY, [INVARIANT] POT-P2: the fee is read only by the facts.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(Ann, SetFee("A", 5m));
        var pay = PayA(500m);

        var result = await RunAsync(kernel, Bot, pay);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(0, PayFacts.Derived(pay.CommandId));
        Assert.DoesNotContain(Assert.Single(result.Steps).Reads, r => r.Stream.Category == PayFacts.FeeCategory);
    }

    [Fact]
    public async Task POT15_a_record_with_only_payload_rules_derives_no_facts()
    {
        // [SCENARIO] POT15 on G-PAY
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("payload", ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired, "payload.account == 'V2'"));
        await kernel.GivenAsync(Ann, SetFee("A", 5m));
        var pay = PayA(500m);

        var result = await RunAsync(kernel, Bot, pay);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
        Assert.Equal(0, PayFacts.Derived(pay.CommandId));
        Assert.DoesNotContain(Assert.Single(result.Steps).Reads, r => r.Stream.Category == PayFacts.FeeCategory);
    }

    [Theory]
    [InlineData(ActorKind.Person, null)] // POT16: no facts rule is for agents
    [InlineData(ActorKind.Plugin, null)]
    [InlineData(ActorKind.Agent, "agent-2")] // a facts rule for another agent
    public async Task POT16_a_facts_rule_for_another_actor_derives_no_facts(ActorKind kind, string? actorId)
    {
        // [SCENARIO] POT16 on G-PAY (Terms: "Wanted command")
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("other", kind, PayName, AutonomyLevel.ApprovalRequired, "derived.total > 100.0", actorId));
        await kernel.GivenAsync(Ann, SetFee("A", 5m));
        var pay = PayA(500m);

        var result = await RunAsync(kernel, Bot, pay);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
        Assert.Equal(0, PayFacts.Derived(pay.CommandId));
        Assert.DoesNotContain(Assert.Single(result.Steps).Reads, r => r.Stream.Category == PayFacts.FeeCategory);
    }

    [Fact]
    public async Task POT16_a_facts_rule_for_this_agent_by_id_derives_facts()
    {
        // [SCENARIO] Terms "Wanted command": actorId empty or the actor's id.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("mine", ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired, "derived.total > 100.0", "agent-1"));
        await kernel.GivenAsync(Ann, SetFee("A", 5m));

        var result = await RunAsync(kernel, Bot, PayA(96m));

        Assert.Equal((AutonomyLevel.ApprovalRequired, "mine"), (result.Policy?.Level, result.Policy?.Rule));
    }

    [Fact]
    public async Task POT9_a_refused_step_has_no_facts_and_a_facts_rule_is_not_a_candidate()
    {
        // [SCENARIO] POT9 on G-PAY, decision 3 "A command without facts": a payment of 0 is refused by its handler.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("fee-any", ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired, "derived.total >= 0.0"));
        var pay = PayA(0m);

        var refused = await RunAsync(kernel, Bot, pay);

        var (error, _) = SingleError(refused);
        Assert.Equal(PayTestModule.AmountNotPositive, error.Code);
        Assert.Null(refused.Policy);
        Assert.Equal(0, PayFacts.Derived(pay.CommandId));
    }

    [Theory]
    [InlineData("derived.total > 100.0")] // would hold on 96.00 + fee 5.00 = 101.00 if facts were derived
    [InlineData("derived.tier == null")] // compares a fact that would be null (no reference): holds on null facts
    [InlineData("derived.total > 100.0 || derived.tier == null")]
    public async Task POT9_a_step_refused_by_its_sync_reactor_has_no_facts_and_a_facts_rule_is_not_a_candidate(string condition)
    {
        // [SCENARIO] POT9 variant, POTE11 (decision 3): the handler decides the payment, its sync reactor refuses it with
        // a RuleRefusedException. The refused step has no facts, so the facts rule is not a candidate; the result shows the
        // reactor's own refusal, not a policy decision naming the rule.
        await using var kernel = await StartAsync(refusingReactor: true);
        await kernel.SetPolicyAsync(Rule("fee-refused", ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired, condition));
        await kernel.GivenAsync(Ann, SetFee(PayFacts.Refused, 5m));
        var pay = PayA(96m, PayFacts.Refused);

        var refused = await RunAsync(kernel, Bot, pay);

        Assert.False(refused.Committed);
        var (error, stepId) = SingleError(refused);
        Assert.Equal((PayFacts.ReactorRefusedCode, "account", PayFacts.ReactorRefusedRule), (error.Code, error.Field, error.Rule));
        Assert.Equal(pay.CommandId, stepId);
        Assert.NotEqual("fee-refused", refused.Policy?.Rule);
        Assert.Null(refused.Policy?.ApprovalId);
        Assert.Empty(await kernel.EventsOfAsync<ApprovalRequested>());
        await AssertNothingPaidAsync(kernel);
    }

    [Fact]
    public async Task POT9_control_the_same_payment_without_the_refusing_reactor_is_held_by_the_facts_rule()
    {
        // Control for the reactor variant: the same account, fee, amount and rule without the reactor are held, so the
        // variant's outcome is down to the reactor's refusal, not to the rule failing to match.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("fee-refused", ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired, "derived.total > 100.0 || derived.tier == null"));
        await kernel.GivenAsync(Ann, SetFee(PayFacts.Refused, 5m));

        var held = await RunAsync(kernel, Bot, PayA(96m, PayFacts.Refused));

        Assert.Equal((AutonomyLevel.ApprovalRequired, "fee-refused"), (held.Policy?.Level, held.Policy?.Rule));
    }

    // --- 4. Approving (decision 8, POT30–POT37 on G-PAY) ----------------------------------------------------------------------

    [Fact]
    public async Task POT30_an_approval_whose_facts_are_unchanged_commits_the_payment()
    {
        // [SCENARIO] POT30 on G-PAY
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        var (pay, approvalId) = await PendingPaymentAsync(kernel);

        var simulated = await kernel.Kernel.SimulateAsync(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)), Ct);
        var result = await kernel.ApproveAsync(Ben, approvalId);

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(Canon.Json(new Paid("A", 96m, "R-1", null)), Canon.Json(Assert.Single(await kernel.PaidAsync())));
        Assert.Equal(pay.CommandId, Assert.Single(await kernel.EventsOfAsync<Paid>()).CommandId);
        var decision = Assert.Single(Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [pay.CommandId], Ct)).PolicyDecisions);
        Assert.Equal(("fee-big", PolicyOutcome.RequireApproval, (Actor?)BenActor), (decision.Policy, decision.Outcome, decision.Approver));
    }

    [Fact]
    public async Task POT31_an_approval_whose_facts_changed_is_refused_facts_changed_and_simulate_says_so()
    {
        // [SCENARIO] POT31, POT36 on G-PAY: the fee changed while the payment waited; the decided command is the same.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        var (_, approvalId) = await PendingPaymentAsync(kernel);
        await kernel.GivenAsync(Ann, SetFee("A", 7m));
        var before = await kernel.WrittenAsync();

        var simulated = await kernel.Kernel.SimulateAsync(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)), Ct);
        Assert.Equal(before, await kernel.WrittenAsync());
        var result = await kernel.ApproveAsync(Ben, approvalId);

        Assert.Equal((FactsChanged, "total"), (SingleError(simulated).Error.Code, Arg(SingleError(simulated).Error, "fact")));
        await AssertFactsChangedAsync(kernel, result, approvalId, PayName, "total");
        Assert.Equal("approval.reject", SingleError(result).Error.Suggestion?.Command);
        await AssertNothingPaidAsync(kernel);
        Assert.Empty(await kernel.EventsOfAsync<ApprovalApproved>());
    }

    [Fact]
    public async Task POT31_the_first_differing_fact_in_declaration_order_is_named()
    {
        // [SCENARIO] Decision 8: "fact = the first differing member in declaration order". Changing the fee changes total
        // only; the tier is the same.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("tiered", ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired, "derived.tier == 'INV' && derived.total > 0.0"));
        await kernel.GivenAsync(Ann, SetFee("A", 1m));
        var pay = PayA(10m, reference: "INV-1");
        var held = await RunAsync(kernel, Bot, pay);
        var approvalId = held.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException(Canon.Json(held.Errors));
        await kernel.GivenAsync(Ann, SetFee("A", 2m));

        var result = await kernel.ApproveAsync(Ben, approvalId);

        await AssertFactsChangedAsync(kernel, result, approvalId, PayName, "total");
    }

    [Fact]
    public async Task POT33_an_unrelated_change_leaves_the_facts_equal_and_the_approval_commits()
    {
        // [SCENARIO] POT33 on G-PAY: B's fee changes, A's payment does not read it.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        var (_, approvalId) = await PendingPaymentAsync(kernel);
        await kernel.GivenAsync(Ann, SetFee("B", 50m));

        var result = await kernel.ApproveAsync(Ben, approvalId);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Single(await kernel.PaidAsync());
    }

    [Fact]
    public async Task POT33_a_fee_changed_and_changed_back_leaves_the_facts_equal()
    {
        // [SCENARIO] Decision 8 compares values, not versions.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        var (_, approvalId) = await PendingPaymentAsync(kernel);
        await kernel.GivenAsync(Ann, SetFee("A", 9m), SetFee("A", 5m));

        var result = await kernel.ApproveAsync(Ben, approvalId);

        Assert.True(result.Committed, Canon.Json(result.Errors));
    }

    [Fact]
    public async Task POT35_an_approval_caused_by_a_rule_without_derived_stores_empty_facts_and_compares_nothing()
    {
        // [SCENARIO] POT35 on G-PAY
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("all-pay", ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired));
        await kernel.GivenAsync(Ann, SetFee("A", 5m));
        var pay = PayA(96m);
        var held = await RunAsync(kernel, Bot, pay);
        var approvalId = held.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException(Canon.Json(held.Errors));

        var requested = await kernel.RequestedAsync();
        Assert.Empty(StoredFactsOf(requested));
        Assert.Equal(0, PayFacts.Derived(pay.CommandId));
        await kernel.GivenAsync(Ann, SetFee("A", 9m));

        var result = await kernel.ApproveAsync(Ben, approvalId);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Single(await kernel.PaidAsync());
    }

    [Fact]
    public async Task POT35_a_facts_rule_that_did_not_match_still_makes_the_command_wanted_and_its_facts_are_stored_and_compared()
    {
        // [SCENARIO] Decision 8: "An approval caused by a rule without derived stores [] unless a facts rule also made some
        // command wanted, and then compares only those."
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(Rule("all-note", ActorKind.Agent, "memo-test.write", AutonomyLevel.ApprovalRequired), FeeBig);
        await kernel.GivenAsync(Ann, SetFee("A", 5m));
        var memo = new WriteMemo(Id(), "m", "x");
        var pay = PayA(50m);
        var held = await RunAsync(kernel, Bot, memo, pay);
        var approvalId = held.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException(Canon.Json(held.Errors));

        Assert.Equal("all-note", held.Policy?.Rule);
        AssertPayFacts(Assert.Single(StoredFactsOf(await kernel.RequestedAsync())), pay.CommandId, 55m, null);
        await kernel.GivenAsync(Ann, SetFee("A", 6m));

        var result = await kernel.ApproveAsync(Ben, approvalId);

        await AssertFactsChangedAsync(kernel, result, approvalId, PayName, "total");
    }

    [Fact]
    public async Task POT37_a_retry_of_a_held_plan_returns_the_stored_decision_and_stores_nothing_again()
    {
        // [SCENARIO] POT37 on G-PAY: the retry comes after the fee changed.
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        await kernel.GivenAsync(Ann, SetFee("A", 5m));
        var pay = PayA(96m);
        var first = await RunAsync(kernel, Bot, pay);
        await kernel.GivenAsync(Ann, SetFee("A", 30m));

        var retry = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(pay), Ct);

        Assert.Equal(first.Policy?.ApprovalId, retry.Policy?.ApprovalId);
        Assert.False(retry.Committed);
        var requested = await kernel.RequestedAsync();
        AssertPayFacts(Assert.Single(StoredFactsOf(requested)), pay.CommandId, 101m, null);
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(first.Policy!.ApprovalId!.Value)).Status);
    }

    [Fact]
    public async Task POT_P5_replaying_the_log_rebuilds_the_approval_state_with_its_facts()
    {
        // [INVARIANT] POT-P5 (replay part)
        await using var kernel = await StartAsync();
        await kernel.SetPolicyAsync(FeeBig);
        var (_, approvalId) = await PendingPaymentAsync(kernel);

        var stream = Approvals.Stream(Ctx.Company, approvalId);
        var live = await kernel.StreamsAsync();
        var replayed = await kernel.ReplayAsync();

        Assert.Equal(Canon.Json(live[stream].State), Canon.Json(replayed[stream].State));
        var facts = FactsOf(Assert.IsType<ApprovalState>(replayed[stream].State));
        Assert.NotNull(facts);
        AssertPayFacts(Assert.Single(facts), Assert.Single((await kernel.RequestedAsync()).Steps).Input.GetProperty("commandId").GetGuid(), 101m, null);
    }
}

public sealed class InMemoryPolicyFactsScenarios() : PolicyFactsScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPolicyFactsScenarios(PostgresServer server) : PolicyFactsScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
