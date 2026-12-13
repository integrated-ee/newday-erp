using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Contracts.Tests.ContractTestData;
using static NewDay.Modules.Contracts.Tests.RefusalData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// Spec contracts §9 decision 1.4 (#304), added by the implementer on the orchestrator's word: a pre-check refused with a
/// <c>policy.*</c> code is about the plan, not the contract, so the contract is not listed in <c>refused</c> and the
/// occurrence meets the policy as before.
/// </summary>
public sealed class RefusalPolicyTests
{
    [Fact]
    public async Task A_policy_refusal_of_the_pre_check_is_not_listed_and_the_occurrence_meets_the_policy()
    {
        var kit = RefusalKit.Start(Ct1Contract());
        Run(kit.Kernel, TestContexts.SignedIn(kit.Clock.Now), new UpdatePolicy(Id(), [new PolicyRule("inv-suggest", ActorKind.Person, "sales.post-invoice", AutonomyLevel.SuggestOnly)]));
        var input = new CapturingInput(kit.Input());

        var report = await kit.TickAsync(Nov(1), input);

        Assert.Equal([Ct1], kit.Spy.SimulatedCodes());
        var prepared = Assert.IsType<RunContractBilling>(Assert.Single(input.Results).Command);
        Assert.Null(prepared.Refused);
        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code.StartsWith("policy.", StringComparison.Ordinal));
        Assert.Empty(Refusals(kit.Kernel));
        AssertGapless(kit.Kernel, 0);
    }
}
