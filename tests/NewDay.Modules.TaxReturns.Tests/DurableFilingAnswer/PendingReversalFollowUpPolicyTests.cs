using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.TaxReturns.Tests.Settlement.SettlementTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.DurableFilingAnswer;

/// <summary>
/// docs/specs/reactor-follow-up-policy.md (#562) FP22 on the shipped catalog: a person's rule on <c>period.open</c> holds
/// <c>company.open-fiscal-year</c>, whose periods (depth 1) and pending settlement reversal (depth 2, from the period
/// opened) are all stored as follow-ups in step order (decisions 1, 7 and 12). The givens are DF1's (a void November
/// return settled on 30 Nov, November and December closed), so no 2026 date is open and the reversal waits for 2027.
/// </summary>
public sealed class PendingReversalFollowUpPolicyTests
{
    private static readonly DateOnly January2027 = new(2027, 1, 1);

    [Fact]
    public void FP22_a_rule_on_period_open_holds_the_new_fiscal_year_with_its_periods_and_the_depth_two_reversal_as_follow_ups()
    {
        // [SCENARIO] FP22 (DF1's givens instead of a December return: the same depth-2 chain)
        var kernel = KmdNovember();
        Run(kernel, File(Kmd, November, KmdReturn.ChannelCode));
        Run(kernel, new ClosePeriod(Id(), December));
        Run(kernel, new ClosePeriod(Id(), November));
        Run(kernel, new RecordTaxFilingResult(Id(), Kmd, November, 1, TaxFilingOutcome.Rejected, null, ["x"]), As(ActorKind.System));
        Run(kernel, new UpdatePolicy(Id(), [new PolicyRule("po", ActorKind.Person, "period.open", AutonomyLevel.ApprovalRequired)]), TestContexts.SignedInNow);
        var journal = kernel.Journal.Count;
        var open = new OpenFiscalYear(Id(), January2027);

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(open));
        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(open));

        Assert.False(result.Committed);
        Assert.True(result.Succeeded, Json(result.Errors));
        Assert.Equal(Json(simulated.Policy?.FollowUp), Json(result.Policy?.FollowUp));
        var names = result.Steps.Select(s => ContractNameAttribute.Of(s.Command.GetType())).ToArray();
        string[] expected = ["company.open-fiscal-year", "period.open", "vat.post-settlement-reversal", .. Enumerable.Repeat("period.open", 11)];
        Assert.Equal(expected, names);
        Assert.Equal((AutonomyLevel.ApprovalRequired, "po"), (result.Policy?.Level, result.Policy?.Rule));
        Assert.Equal(new PolicyFollowUp("period.open", result.Steps[1].Command.CommandId, "company.open-fiscal-year"), result.Policy?.FollowUp);

        var requested = Assert.Single(kernel.Log.Select(e => e.Event).OfType<ApprovalRequested>());
        Assert.Equal("company.open-fiscal-year", Assert.Single(requested.Steps).Command);
        Assert.NotNull(requested.FollowUps);
        Assert.Equal(expected[1..], requested.FollowUps.Select(f => f.Command));
        Assert.Equal(result.Steps.Skip(1).Select(s => s.Command.CommandId), requested.FollowUps.Select(f => f.Input.GetProperty("commandId").GetGuid()));
        var months = requested.FollowUps.Where(f => f.Command == "period.open").Select(f => f.Input.GetProperty("start").GetString()).ToArray();
        Assert.Equal(Enumerable.Range(1, 12).Select(m => $"2027-{m:00}-01"), months);

        Assert.Equal(journal, kernel.Journal.Count);
        Assert.DoesNotContain(kernel.Log, e => e.Event is TaxSettlementReversed);
        Assert.True(Assert.Single(Period(kernel, Kmd, November)!.Settlements!).ReversalPending);
    }
}
