using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Contracts.Tests.ContractTestData;
using static NewDay.Modules.Contracts.Tests.RefusalData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// Spec contracts §9 decision 1.4 (#304), added by the implementer on the orchestrator's word and review M1 of PR #747: a
/// pre-check refused with a plan-level code (<c>policy.*</c>, <c>auth.*</c>, <c>feature.not-enabled</c>,
/// <c>company.archived</c>) is about the plan, not the contract. The walk stops at the first one, the contract is not
/// listed in <c>refused</c>, no systemic refusal is made of it, and the occurrence meets the gate as before.
/// </summary>
public sealed class RefusalPolicyTests
{
    private static Command[] TwelveContracts() =>
        [.. Enumerable.Range(1, 12).Select(n => (Command)ContractFor(Code2("CT-", n), CustomerC, Nov(1)))];

    private static UpdatePolicy InvoicesSuggestOnly() =>
        new(Id(), [new PolicyRule("inv-suggest", ActorKind.Person, "sales.post-invoice", AutonomyLevel.SuggestOnly)]);

    [Fact]
    public async Task A_policy_refusal_of_the_pre_check_is_not_listed_and_the_occurrence_meets_the_policy()
    {
        var kit = RefusalKit.Start(Ct1Contract());
        Run(kit.Kernel, TestContexts.SignedIn(kit.Clock.Now), InvoicesSuggestOnly());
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

    [Fact]
    public async Task A_policy_refusal_stops_the_walk_at_the_first_contract_and_is_never_systemic()
    {
        // Review M1: twelve contracts that every simulation would refuse by the same policy. The walk simulates one, the
        // input returns the command without an error, and the occurrence is refused by the policy, not by the input.
        var kit = RefusalKit.Start(TwelveContracts());
        Run(kit.Kernel, TestContexts.SignedIn(kit.Clock.Now), InvoicesSuggestOnly());
        var input = new CapturingInput(kit.Input());

        var report = await kit.TickAsync(Nov(1), input);

        Assert.Equal(["CT-01"], kit.Spy.SimulatedCodes());
        var prepared = Assert.Single(input.Results);
        Assert.Empty(prepared.Errors);
        Assert.Null(Assert.IsType<RunContractBilling>(prepared.Command).Refused);
        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == PolicyErrorCodes.SuggestOnly);
        Assert.Empty(Refusals(kit.Kernel));
        AssertGapless(kit.Kernel, 0);
    }

    [Fact]
    public async Task An_archived_company_stops_the_walk_at_the_first_contract_without_a_list_or_an_input_error()
    {
        var kit = RefusalKit.StartWith(null, TwelveContracts());
        Run(kit.Kernel, TestContexts.SignedIn(kit.Clock.Now), new ArchiveCompany(Id()));

        var result = await kit.PrepareAsync(Nov(1));

        Assert.Equal(["CT-01"], kit.Spy.SimulatedCodes());
        Assert.Empty(result.Errors);
        Assert.Null(Assert.IsType<RunContractBilling>(result.Command).Refused);
    }
}
