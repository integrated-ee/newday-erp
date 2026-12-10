using static NewDay.Kernel.Postgres.Tests.FollowUpPolicyKit;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyFactsKit;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/policy-order-totals.md (#566) on PostgreSQL: POT55 (the facts' reads are in the step's read set, so a
/// fee changed between the phases makes the plan decide again on the new fee) and POT58 (a pending approval whose stored
/// facts can no longer be derived after a restart with other modules fails closed, review M4).
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PolicyFactsPostgresTests(PostgresServer server) : IAsyncDisposable
{
    private readonly Interference _interference = new();
    private readonly PolicyClock _clock = new();
    private readonly List<PostgresKernel> _kernels = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var kernel in _kernels)
        {
            await kernel.DisposeAsync();
        }
    }

    private async Task<PostgresKernel> CreateAsync(string connectionString, IModule[] modules, bool hooks = false)
    {
        var kernel = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = _clock, Hooks = hooks ? _interference.Hooks : null }, Ct);
        _kernels.Add(kernel);
        return kernel;
    }

    private static async Task CommitAsync(IKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, Canon.Json(result.Errors));
        }
    }

    [Fact]
    public async Task POT55_a_fee_changed_between_the_phases_makes_the_plan_decide_again_and_it_commits_at_the_new_total()
    {
        // [SCENARIO] POT55
        _clock.Now = At;
        var connectionString = await server.CreateDatabaseAsync();
        var kernel = await CreateAsync(connectionString, FactsModules(), hooks: true);
        var other = await CreateAsync(connectionString, FactsModules());
        await CommitAsync(kernel, Ctx, ReceiptSeries());
        await CommitAsync(kernel, Ann, new UpdatePolicy(Id(), [FeeBig]), SetFee("A", 5m));
        var pay = PayA(96m);
        _interference.Target = pay.CommandId;
        _interference.Action = _ => CommitAsync(other, Ann, SetFee("A", 1m));

        var result = await kernel.ExecuteAsync(Bot, CommandPlan.Of(pay), Ct);

        Assert.NotEmpty(_interference.Attempts);
        Assert.Equal(1m, (await other.StateAsync<FeeState>(PayFacts.Fee("A"), Ct))?.Fee);
        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Null(result.Policy);
        var log = await kernel.ReadLogAsync(Ct);
        Assert.DoesNotContain(log, e => e.Event is ApprovalRequested);
        Assert.Equal(Canon.Json(new Paid("A", 96m, "R-1", null)), Canon.Json(Assert.Single(log, e => e.Event is Paid).Event));
    }

    [Fact]
    public async Task POT55_a_fee_raised_between_the_phases_holds_the_plan_with_the_new_total()
    {
        // [SCENARIO] POT55, the other direction: 96.00 + 1.00 at phase 1, + 5.00 after the change.
        _clock.Now = At;
        var connectionString = await server.CreateDatabaseAsync();
        var kernel = await CreateAsync(connectionString, FactsModules(), hooks: true);
        var other = await CreateAsync(connectionString, FactsModules());
        await CommitAsync(kernel, Ctx, ReceiptSeries());
        await CommitAsync(kernel, Ann, new UpdatePolicy(Id(), [FeeBig]), SetFee("A", 1m));
        var pay = PayA(96m);
        _interference.Target = pay.CommandId;
        _interference.Action = _ => CommitAsync(other, Ann, SetFee("A", 5m));

        var result = await kernel.ExecuteAsync(Bot, CommandPlan.Of(pay), Ct);

        Assert.NotEmpty(_interference.Attempts);
        Assert.False(result.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, "fee-big"), (result.Policy?.Level, result.Policy?.Rule));
        var log = await kernel.ReadLogAsync(Ct);
        var requested = (ApprovalRequested)Assert.Single(log, e => e.Event is ApprovalRequested).Event;
        AssertPayFacts(Assert.Single(StoredFactsOf(requested)), pay.CommandId, 101m, null);
        Assert.DoesNotContain(log, e => e.Event is Paid);
    }

    [Theory]
    [InlineData(false, "pay-test.facts")] // the declaration was removed: fact = the record's contract name
    [InlineData(true, "fee")] // the record gained a member: fact = the first extra member
    public async Task POT58_after_a_restart_whose_facts_declaration_differs_the_approval_is_refused_facts_changed(bool upgraded, string fact)
    {
        // [SCENARIO] POT58 (review M4)
        _clock.Now = At;
        var connectionString = await server.CreateDatabaseAsync();
        var before = await CreateAsync(connectionString, FactsModules());
        await CommitAsync(before, Ctx, ReceiptSeries());
        await CommitAsync(before, Ann, new UpdatePolicy(Id(), [FeeBig]), SetFee("A", 5m));
        var proposed = await before.ExecuteAsync(Bot, CommandPlan.Of(PayA(96m)), Ct);
        var approvalId = proposed.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException(Canon.Json(proposed.Errors));
        await before.DisposeAsync();
        _kernels.Remove(before);

        var after = await CreateAsync(connectionString, upgraded ? FactsModulesV2() : FactsModules(facts: false));
        var result = await after.ExecuteAsync(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)), Ct);

        Assert.False(result.Committed);
        var (error, _) = SingleError(result);
        Assert.Equal((FactsChanged, "approvalId", FactsUnchangedRule), (error.Code, error.Field, error.Rule));
        Assert.Equal((PayName, fact), (Arg(error, "command"), Arg(error, "fact")));
        Assert.Equal(ApprovalStatus.Pending, (await after.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId), Ct))?.Status);
        Assert.DoesNotContain(await after.ReadLogAsync(Ct), e => e.Event is Paid);
    }

    [Fact]
    public async Task POT63_after_a_restart_without_the_facts_declaration_a_derived_rule_fails_closed()
    {
        // [SCENARIO] POT63, POTE10 (decision 3): fee-big names derived on pay-test.pay, whose facts declaration is gone
        // after the restart. The rule is still evaluated, does not compile, and the step is refused condition-failed.
        _clock.Now = At;
        var connectionString = await server.CreateDatabaseAsync();
        var before = await CreateAsync(connectionString, FactsModules());
        await CommitAsync(before, Ctx, ReceiptSeries());
        await CommitAsync(before, Ann, new UpdatePolicy(Id(), [FeeBig]), SetFee("A", 5m));
        await before.DisposeAsync();
        _kernels.Remove(before);

        var after = await CreateAsync(connectionString, FactsModules(facts: false));
        var result = await after.ExecuteAsync(Bot, CommandPlan.Of(PayA(96m)), Ct);

        Assert.False(result.Committed);
        var (error, _) = SingleError(result);
        Assert.Equal((PolicyErrorCodes.ConditionFailed, "fee-big"), (error.Code, error.Rule));
        var log = await after.ReadLogAsync(Ct);
        Assert.DoesNotContain(log, e => e.Event is Paid);
        Assert.DoesNotContain(log, e => e.Event is ApprovalRequested);
    }
}

/// <summary>POT58 on the in-memory kernel: the restart is a replay of the log into a kernel over the other modules.</summary>
public sealed class InMemoryPolicyFactsRestartTests
{
    [Theory]
    [InlineData(false, "pay-test.facts")]
    [InlineData(true, "fee")]
    public async Task POT58_after_a_restart_whose_facts_declaration_differs_the_approval_is_refused_facts_changed(bool upgraded, string fact)
    {
        // [SCENARIO] POT58 (review M4)
        var clock = new PolicyClock();
        var source = (InMemoryUnderTest)await new InMemoryKernelFactory(clock).StartFactsKernelAsync();
        await using var _ = source;
        await source.SetPolicyAsync(FeeBig);
        await source.GivenAsync(Ann, SetFee("A", 5m));
        var proposed = await source.Kernel.ExecuteAsync(Bot, CommandPlan.Of(PayA(96m)), Ct);
        var approvalId = proposed.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException(Canon.Json(proposed.Errors));

        var after = new InMemoryUnderTest(source.Inner.Replay(ModuleCatalog.Build(upgraded ? FactsModulesV2() : FactsModules(facts: false))));
        var result = await after.ApproveAsync(Ben, approvalId);

        await AssertFactsChangedAsync(after, result, approvalId, PayName, fact);
        Assert.Empty(await after.PaidAsync());
    }

    [Fact]
    public async Task POT63_after_a_restart_without_the_facts_declaration_a_derived_rule_fails_closed()
    {
        // [SCENARIO] POT63, POTE10 (decision 3)
        var clock = new PolicyClock();
        var source = (InMemoryUnderTest)await new InMemoryKernelFactory(clock).StartFactsKernelAsync();
        await using var _ = source;
        await source.SetPolicyAsync(FeeBig);
        await source.GivenAsync(Ann, SetFee("A", 5m));

        var after = new InMemoryUnderTest(source.Inner.Replay(ModuleCatalog.Build(FactsModules(facts: false))));
        var result = await after.Kernel.ExecuteAsync(Bot, CommandPlan.Of(PayA(96m)), Ct);

        Assert.False(result.Committed);
        var (error, _) = SingleError(result);
        Assert.Equal((PolicyErrorCodes.ConditionFailed, "fee-big"), (error.Code, error.Rule));
        Assert.Empty(await after.PaidAsync());
        Assert.Empty(await after.EventsOfAsync<ApprovalRequested>());
    }

    [Fact]
    public async Task POT34_an_approval_stored_before_this_change_is_not_compared()
    {
        // [SCENARIO] POT34 on G-PAY: seeded without the facts member; the fee has changed since, which a comparison would
        // refuse.
        var clock = new PolicyClock();
        await using var source = await new InMemoryKernelFactory(clock).StartFactsKernelAsync();
        await source.SetPolicyAsync(FeeBig);
        await source.GivenAsync(Ann, SetFee("A", 5m));
        var pay = PayA(96m);
        var proposed = await source.Kernel.ExecuteAsync(Bot, CommandPlan.Of(pay), Ct);
        var approvalId = proposed.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException(Canon.Json(proposed.Errors));
        var requested = await source.RequestedAsync();
        var legacy = new ApprovalRequested(
            requested.ApprovalId, requested.PlanId, requested.Steps, requested.RequestedBy, requested.OnBehalfOf, requested.CorrelationId,
            requested.Provenance, requested.Decision, requested.Scopes, requested.ProvenanceSealedFor, requested.FollowUps);
        Assert.Null(FactsOf(legacy));

        var target = (InMemoryUnderTest)await new InMemoryKernelFactory(clock).StartFactsKernelAsync();
        await using var __ = target;
        await target.SetPolicyAsync(FeeBig);
        await target.GivenAsync(Ann, SetFee("A", 9m));
        target.Inner.Seed(Approvals.Stream(Ctx.Company, approvalId), legacy);
        Assert.Null(FactsOf(await target.ApprovalAsync(approvalId)));

        var result = await target.ApproveAsync(Ben, approvalId);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(pay.CommandId, Assert.Single(await target.EventsOfAsync<Paid>()).CommandId);
    }
}
