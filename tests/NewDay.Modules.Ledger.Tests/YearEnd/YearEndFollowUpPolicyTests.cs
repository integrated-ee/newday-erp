using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Ledger.Tests.YearEnd.YearEndBooks;

namespace NewDay.Modules.Ledger.Tests.YearEnd;

/// <summary>
/// docs/specs/reactor-follow-up-policy.md (#562) FP64 and FP66 on the shipped year-end close: the <c>period.close</c>
/// follow-up of <c>year-end.close</c> is judged by the company's rules (decisions 1 and 15). Simulated and executed
/// through <see cref="YearEndBooks.When"/> (FP50).
/// </summary>
public sealed class YearEndFollowUpPolicyTests
{
    private static readonly Actor Bot = new("agent-1", ActorKind.Agent);

    /// <summary>The agent acting for the default person, with its reason.</summary>
    private static CommandContext AgentCtx => TestContexts.Default with { Actor = Bot, OnBehalfOf = TestContexts.Default.Actor, SignedInAt = null };

    private static void SetPolicy(YearEndBooks books, params PolicyRule[] rules) =>
        books.GivenAs(TestContexts.SignedIn(books.Clock.GetUtcNow()), new UpdatePolicy(Id(), rules));

    [Fact]
    public void FP64_a_catch_all_suggest_only_refuses_the_agents_year_end_close_through_its_period_close_follow_up()
    {
        // [SCENARIO] FP64
        var books = Givens();
        SetPolicy(
            books,
            new PolicyRule("yc", ActorKind.Agent, "*", AutonomyLevel.SuggestOnly),
            new PolicyRule("yc-ok", ActorKind.Agent, "year-end.close", AutonomyLevel.AutoRunSilent));
        var close = CloseYear();

        var outcome = books.When(close, AgentCtx);

        Assert.False(outcome.Committed);
        var step = Assert.Single(outcome.Executed.Steps, s => s.Errors.Count > 0);
        Assert.Equal("period.close", ContractNameAttribute.Of(step.Command.GetType()));
        var error = Assert.Single(step.Errors);
        Assert.Equal((PolicyErrorCodes.SuggestOnly, "yc"), (error.Code, error.Rule));
        Assert.Equal("period.close", error.Args?["command"]);
        Assert.Equal("year-end.close", error.Args?["followUpOf"]);
        Assert.Equal(new PolicyFollowUp("period.close", step.Command.CommandId, "year-end.close"), outcome.Executed.Policy?.FollowUp);
        Assert.Null(books.YearState(Y2026));
    }

    [Fact]
    public async Task FP66_a_catch_all_auto_run_rule_is_recorded_on_the_period_close_follow_up_too()
    {
        // [SCENARIO] FP66
        var books = Givens();
        SetPolicy(books, new PolicyRule("any", ActorKind.Agent, "*", AutonomyLevel.AutoRunSilent));
        var close = CloseYear();

        var outcome = books.When(close, AgentCtx);

        Assert.True(outcome.Committed, Json(outcome.Errors));
        Assert.Equal(new[] { "year-end.close", "period.close" }, outcome.StepNames);
        var periodClose = outcome.Executed.Steps[1].Command.CommandId;
        var audits = await books.Kernel.FindAuditAsync(TestContexts.Default.Tenant, [close.CommandId, periodClose], TestContext.Current.CancellationToken);
        foreach (var id in new[] { close.CommandId, periodClose })
        {
            var decision = Assert.Single(Assert.Single(audits, a => a.CommandId == id).PolicyDecisions);
            Assert.Equal(("any", PolicyOutcome.Allow), (decision.Policy, decision.Outcome));
        }
    }
}
