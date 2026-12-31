using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/agent-journals.md decision 3 (AJ20) under concurrency (#1105), as policy-engine PE55: the company's policy
/// changes on another app server after the agent's journal was decided and before its request is stored. The request must be
/// stored as the policy says then.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ManualJournalPolicyRaceTests(PostgresServer server)
{
    private static readonly PolicyRule JournalsOfPeopleWait = Rule("two", ActorKind.Person, "manual-test.post", AutonomyLevel.ApprovalRequired);

    private static readonly PolicyRule Unrelated = Rule("memos", ActorKind.Person, "memo-test.write", AutonomyLevel.ApprovalRequired);

    [Theory]
    [InlineData(false)] // The company's first policy ever: there was no record to read when the journal was decided.
    [InlineData(true)] // An existing record gains the rule.
    public async Task AJ20_a_rule_saved_before_the_agents_request_is_stored_keeps_four_eyes(bool hasPolicy)
    {
        // [SCENARIO] AJ20, [INVARIANT] the stored flag agrees with the policy the request was committed under.
        var interference = new Interference();
        var clock = new PolicyClock { Now = At };
        var connectionString = await server.CreateDatabaseAsync();
        IModule[] modules = [new PayTestModule(), new MemoTestModule(), new ManualJournalTestModule()];
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = clock, Hooks = interference.Hooks }, Ct);
        await using var other = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = clock }, Ct);
        await kernel.GivenAsync(new DefineNumberSeries(Id(), ManualJournalTestModule.Series, "MJ-", 0, 0));
        if (hasPolicy)
        {
            await SavePolicyAsync(kernel, Unrelated);
        }

        var journal = new PostManual(Id(), "accrual");
        interference.Target = journal.CommandId;
        interference.Action = _ => SavePolicyAsync(other, hasPolicy ? [Unrelated, JournalsOfPeopleWait] : [JournalsOfPeopleWait]);

        var asked = await kernel.ExecuteAsync(Bot, CommandPlan.Of(journal), Ct);

        Assert.NotEmpty(interference.Attempts); // The policy was saved in between.
        Assert.False(asked.Committed);
        var approval = Assert.NotNull(asked.Policy?.ApprovalId);
        var log = await kernel.ReadLogAsync(Ct);
        var flag = ((ApprovalRequested)Assert.Single(log, e => e.Event is ApprovalRequested).Event).OwnPersonMayApprove ?? false;

        var byAnn = await kernel.ExecuteAsync(Ann, CommandPlan.Of(new ApproveApproval(Id(), approval)), Ct);

        Assert.True(
            !flag && !byAnn.Committed && byAnn.Errors.Select(e => (e.Code, e.Rule)).SequenceEqual([(ApprovalErrorCodes.SelfApproval, "four-eyes")]),
            $"Four eyes must hold: stored flag {flag}, Ann's approval committed {byAnn.Committed}, errors {Canon.Json(byAnn.Errors)}, attempts [{string.Join(",", interference.Attempts)}].");
        Assert.DoesNotContain(await kernel.ReadLogAsync(Ct), e => e.Event is ManualPosted);

        var byBen = await kernel.ExecuteAsync(Ben, CommandPlan.Of(new ApproveApproval(Id(), approval)), Ct);
        Assert.True(byBen.Committed && byBen.Succeeded, Canon.Json(byBen.Errors));
        Assert.Single(await kernel.ReadLogAsync(Ct), e => e.Event is ManualPosted);
    }

    private static async Task SavePolicyAsync(PostgresKernel kernel, params PolicyRule[] rules)
    {
        var result = await kernel.ExecuteAsync(Ann, CommandPlan.Of(new UpdatePolicy(Id(), rules)), Ct);
        Assert.True(result.Committed, Canon.Json(result.Errors));
    }
}
