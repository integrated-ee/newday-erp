using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md PE64 (review, 2 Dec, decision 8): explain of an entry an approved command
/// posted shows the requester, the person it acted for and the approver, each in its own place.
/// </summary>
public sealed class ApprovalExplainTests
{
    [Fact]
    public async Task PE64_explain_shows_the_agent_the_person_it_worked_for_and_the_approver()
    {
        // [SCENARIO] PE64
        var kernel = new InMemoryKernel(ModuleCatalog.Build([new ToyModule(), new PayTestModule(), new MemoTestModule()]), new PolicyClock());
        Given(kernel, Ctx, ToyInvoiceSeries(), new OpenAccount(Id(), "A1", "Account A1"));
        Given(kernel, Ann, new UpdatePolicy(Id(), [Rule("invoices", ActorKind.Agent, "toy.issue-invoice", AutonomyLevel.ApprovalRequired)]));
        var issue = new IssueInvoice(Id(), "A1", 120m);
        var proposed = kernel.Execute(Bot.From("event", "monthly fee"), CommandPlan.Of(issue));
        var approvalId = proposed.Policy?.ApprovalId ?? throw new InvalidOperationException(Canon.Json(proposed.Errors));
        Given(kernel, Ben, new ApproveApproval(Id(), approvalId));

        var explanation = await kernel.Explainer().ExplainAsync(Ben, new ExplainRequest(new DocumentTarget("SI-1"), IncludeFreeText: true), Ct);

        Assert.NotNull(explanation);
        var command = Assert.Single(explanation.Entries).Command;
        Assert.Equal((issue.CommandId, "toy.issue-invoice"), (command.CommandId, command.CommandName));
        Assert.Equal((BotActor, (Actor?)AnnActor), (command.Actor, command.OnBehalfOf));
        Assert.Equal("monthly fee", command.Reason);
        var decision = Assert.Single(command.PolicyDecisions);
        Assert.Equal(("invoices", PolicyOutcome.RequireApproval, (Actor?)BenActor), (decision.Policy, decision.Outcome, decision.Approver));
    }

    private static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed, $"Given {ContractNameAttribute.Of(command.GetType())} must commit: {Canon.Json(result.Errors)}");
        }
    }
}
