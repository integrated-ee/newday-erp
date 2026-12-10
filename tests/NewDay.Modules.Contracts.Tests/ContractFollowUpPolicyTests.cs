using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// docs/specs/reactor-follow-up-policy.md (#562) FP63 on the shipped contract billing: a company rule on
/// <c>sales.post-invoice</c> holds the billing run that posts it as a follow-up (decisions 1, 6, 7 and 15). Simulated and
/// executed through <see cref="ContractTestData.Try"/> (FP50).
/// </summary>
public sealed class ContractFollowUpPolicyTests
{
    [Fact]
    public void FP63_a_rule_on_sales_post_invoice_holds_a_persons_billing_run_and_draws_no_invoice_number()
    {
        // [SCENARIO] FP63
        var kernel = NewKernel(Ct1Contract());
        Run(kernel, TestContexts.SignedInNow, new UpdatePolicy(Id(), [new PolicyRule("inv-approve", ActorKind.Person, "sales.post-invoice", AutonomyLevel.ApprovalRequired)]));
        var run = Run(Nov(1));

        var result = Try(kernel, run);

        Assert.False(result.Committed);
        Assert.True(result.Succeeded, Json(result.Errors));
        Assert.Equal(["contract.run-billing", "sales.post-invoice"], StepNames(result));
        var invoice = result.Steps[1].Command;
        Assert.Equal((AutonomyLevel.ApprovalRequired, "inv-approve"), (result.Policy?.Level, result.Policy?.Rule));
        Assert.Equal(new PolicyFollowUp("sales.post-invoice", invoice.CommandId, "contract.run-billing"), result.Policy?.FollowUp);
        Assert.NotNull(result.Policy?.ApprovalId);
        Assert.Equal(0L, LastInvoiceNo(kernel));
        Assert.Null(Billing(kernel, Ct1));
        var requested = Assert.Single(LoggedEvents<ApprovalRequested>(kernel));
        Assert.Equal("contract.run-billing", Assert.Single(requested.Steps).Command);
        var stored = Assert.Single(requested.FollowUps ?? []);
        Assert.Equal(("sales.post-invoice", invoice.CommandId), (stored.Command, stored.Input.GetProperty("commandId").GetGuid()));
    }
}
