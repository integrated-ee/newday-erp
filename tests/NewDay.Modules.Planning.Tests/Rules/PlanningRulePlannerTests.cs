using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Planning.Tests.Rules;

/// <summary>
/// docs/specs/planning-extensions.md PX13 and PX13b, decision 8 "Overflow is planning's refusal, bound or not": a planner
/// unit test on <c>Planner.Plan</c> with no commands (erratum PXE7). Item OVF is purchased; two sales demands of
/// 5 × 10²⁸ on the same day join one proposal, whose served total is past <c>decimal</c>'s range. The planner refuses
/// <c>planning.amount-out-of-range</c> (field <c>itemNo</c>, arg <c>item</c>) instead of throwing
/// <see cref="OverflowException"/>, with or without bound providers whose results pass their checks.
/// </summary>
public sealed class PlanningRulePlannerTests
{
    private const decimal Half = 50_000_000_000_000_000_000_000_000_000m;

    private static readonly CompanyId Co = TestContexts.Default.Company;

    private static readonly DateOnly AsOf = new(2026, 12, 7);

    private static readonly DateOnly Dec20 = new(2026, 12, 20);

    private static readonly DateOnly Dec1 = new(2026, 12, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>OVF's input: purchased, lead 7, no minimum or multiple; with <paramref name="sourcing"/>, V1 (on time) and V2 (late) in EUR.</summary>
    private static PlanInput Ovf(bool sourcing)
    {
        SourcingInput[] sourcings = sourcing
            ?
            [
                new SourcingInput(Manufacturing.Tests.ManufacturingTestData.V1, PlanningKit.V1Name, false, [new SourcingVersion(Dec1, 16.50m, "EUR", 7, 0m, 0m, false)]),
                new SourcingInput(PlanningKit.V2, PlanningKit.V2Name, false, [new SourcingVersion(Dec1, 16.20m, "EUR", 21, 0m, 0m, false)]),
            ]
            : [];
        var item = new ItemInput(
            "OVF",
            0,
            new ItemState("OVF", "Overflow", "PCS", "GOODS", ItemTracking.None, CostingMethod.Fifo, false),
            new ItemPlanningParametersState("OVF", "PLANT", PlanningReplenishment.Purchase, 7, 0m, 0m, 0m, 0, null, null, null),
            PlanningReplenishment.Purchase,
            "1",
            null,
            [],
            [],
            [new FirmDemand(RequirementKind.SalesLine, "SO-1", 1, Dec20, Half), new FirmDemand(RequirementKind.SalesLine, "SO-2", 1, Dec20, Half)],
            [],
            sourcings);
        return new PlanInput(Co, "PLANT", ["OVF"], AsOf, 90, AsOf.AddDays(90), [item], [], "basis", "EUR", new Dictionary<string, CurrencyState>(StringComparer.Ordinal), null);
    }

    private static (decimal Rate, string? Error) OneToOne(string currency, DateOnly date) => (1m, null);

    private static void AssertAmountOutOfRange(QueryRefusedException refused)
    {
        Assert.Equal(("planning.amount-out-of-range", "itemNo"), (refused.Error.Code, refused.Error.Field));
        Assert.Equal("OVF", refused.Error.Args?.GetValueOrDefault("item"));
    }

    /// <summary>A kernel with the planning modules and G-RULES only: the binding records, nothing to plan.</summary>
    private static (InMemoryKernel Kernel, PlanningRuleSpy Spy) RulesKernel()
    {
        var spy = new PlanningRuleSpy();
        return (new InMemoryKernel(ModuleCatalog.Build([.. PlanningKit.Modules(), new PlanningRuleToys(spy)])), spy);
    }

    /// <summary>Runs the planner as rule-bindings §3 says: real passes until no stream is missing.</summary>
    private static async Task<PlanResult> RunAsync(IRuleSession session, PlanInput input)
    {
        Assert.False(session.NeedsDiscovery, "No provider bound here has a prefetch.");
        for (var pass = 0; pass < 100; pass++)
        {
            session.BeginPass(discovery: false);
            try
            {
                return Planner.Plan(input, OneToOne, PlanningRuleAsks.On(session));
            }
            catch (StreamNotLoadedException)
            {
                await session.LoadPendingAsync(Ct);
            }
        }

        throw new Xunit.Sdk.XunitException("The passes did not converge.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PX13_an_overflow_is_refused_amount_out_of_range_not_an_unhandled_exception(bool sourcing)
    {
        // [SCENARIO] PX13: no binding (the built-in rules called directly); with and without sourcing.
        var refused = Assert.Throws<QueryRefusedException>(() => Planner.Plan(Ovf(sourcing), OneToOne, PlanningRuleAsks.BuiltIn));

        AssertAmountOutOfRange(refused);
    }

    [Fact]
    public async Task PX13_through_an_unbound_rule_session_the_same_refusal()
    {
        // [SCENARIO] PX13 with the read's session and no binding record.
        var (kernel, spy) = RulesKernel();
        var session = await ReadSideRules.For(kernel.Catalog, kernel, TestContexts.Default).OpenAsync(PlanningRules.Slots, 1, Ct);

        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => RunAsync(session, Ovf(sourcing: true)));

        AssertAmountOutOfRange(refused);
        Assert.Equal(0, spy.AllCalls);
    }

    [Fact]
    public async Task PX13b_with_exact_and_prefer_v2_bound_it_is_still_amount_out_of_range_not_rule_result_invalid()
    {
        // [SCENARIO] PX13b: neither provider's result fails its check (erratum PXE3: the lot-size bound cannot overflow),
        // although prefer-v2's answer differs from the built-in's.
        var (kernel, spy) = RulesKernel();
        NewDay.Modules.Manufacturing.Tests.ManufacturingTestData.Run(kernel, new SetRuleBinding(Guid.NewGuid(), PlanningRules.LotSizeSlot, "toy.exact"));
        NewDay.Modules.Manufacturing.Tests.ManufacturingTestData.Run(kernel, new SetRuleBinding(Guid.NewGuid(), PlanningRules.SourcingChoiceSlot, "toy.prefer-v2"));
        var session = await ReadSideRules.For(kernel.Catalog, kernel, TestContexts.Default).OpenAsync(PlanningRules.Slots, 1, Ct);

        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => RunAsync(session, Ovf(sourcing: true)));

        AssertAmountOutOfRange(refused);
        var choice = Assert.IsType<SourcingChoice>(spy.Asks.First(a => a.Provider == "toy.prefer-v2").Result);
        var previous = Assert.IsType<SourcingChoice>(spy.Asks.First(a => a.Provider == "toy.prefer-v2").Previous);
        Assert.Equal((1, 0), (choice.Candidate, previous.Candidate));
        Assert.Contains(spy.Of<LotSizeRequest, LotSize>("toy.exact"), a => a.Request.Served == Half && a.Result == new LotSize(Half, null));
    }
}
