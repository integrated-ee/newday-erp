using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningHistory;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Rules.RulesKit;

namespace NewDay.Modules.Planning.Tests.Rules;

/// <summary>
/// docs/specs/planning-extensions.md PX2 and the invariants PX100–PX104 over the random histories of MRP42
/// (<see cref="PlanningHistory"/>, G-PLAN-like: items with 3-level BOMs, lots, receipts, two sourcings of RAW1, orders)
/// with G-RULES installed, and random bindings to valid and invalid providers. In memory; the PostgreSQL form of the
/// plan is MRP42's and rule-bindings' (RBE16 item 6).
/// </summary>
public sealed class PlanningRulePropertyTests
{
    private const long Iterations = 20;

    private static readonly string[] RuleCodes =
    [
        "kernel.rule-provider-missing", "kernel.rule-provider-failed", "kernel.rule-result-invalid", "kernel.rule-reads-exceeded", "planning.amount-out-of-range",
    ];

    private static readonly (string Slot, string Provider)[] AllProviders = [.. PlanningRuleToys.Valid, .. PlanningRuleToys.Invalid];

    private static InMemoryKernel ToyHistoryKernel(int seed, PlanningRuleSpy spy, out HistoryModel model, bool prefetch = true)
    {
        var k = BaseKernelWith([new PlanningRuleToys(spy, prefetch)], HistoryMasterData());
        model = RunAsync(seed, c => Task.FromResult(k.Execute(TestContexts.Default, CommandPlan.Of(c)))).GetAwaiter().GetResult();
        return k;
    }

    private static string Canonical(ReadScope scope, string[] items) =>
        KernelJson.Canonical(PlanningReads.PlanAsync(scope, new PlanRequest(Plant, items, AsOf), PlanningKit.Ct).GetAwaiter().GetResult());

    private static Plan Read(InMemoryKernel k, string[] items, CompanyId? company = null) =>
        RulePlanAsync(k, string.Join(',', items), company: company).GetAwaiter().GetResult();

    // ==== PX2 / PX100: no binding, no change ================================================================================

    public static TheoryData<string> Givens() => ["MRP10", "MRP12", "MRP13", "MRP20", "MRP23", "MRP25", "MRP30", "MRP33", "MRP35", "MRP51"];

    /// <summary>A named given of planning.md with G-RULES installed, and the items its read plans.</summary>
    private static (InMemoryKernel Kernel, string Items) Given(string scenario, PlanningRuleSpy spy)
    {
        switch (scenario)
        {
            case "MRP10":
                return (GPlan(WithToys(spy)).Kernel, Door);
            case "MRP12":
                return (GPlan(WithToys(spy, new GPlanOptions { So1Requested = Dec(1) })).Kernel, Door);
            case "MRP13":
            {
                var (k, _) = GPlan(WithToys(spy), GPlanParameter(Door, p => p with { SafetyStock = 1m }));
                ReleasedSale(k, Door, 1m, Dec(9));
                ReleasedSale(k, Door, 1m, Dec(9));
                return (k, Door);
            }

            case "MRP20":
            {
                var (k, _) = GPlan(WithToys(spy, new GPlanOptions { Mo2LotReservation = false }));
                ReleasedSale(k, Coil1000, 30m, Dec(9));
                return (k, Coil1000);
            }

            case "MRP23":
            {
                var (k, _) = GPlan(WithToys(spy), GPlanParameter(Coil1000, p => p with { SafetyStock = 40m }));
                ReleasedSale(k, Coil1000, 80m, Dec(20));
                return (k, Coil1000);
            }

            case "MRP25":
                return (GPlan(WithToys(spy, new GPlanOptions { So1Requested = Dec(8) })).Kernel, Door);
            case "MRP30":
            {
                var (k, _) = GPlan(WithToys(spy));
                ReleasedSale(k, Coil1000, 80m, Jan(10));
                return (k, Coil1000);
            }

            case "MRP33":
            {
                var (k, d) = GPlan(WithToys(spy));
                Run(k, new CancelPurchaseOrder(Id(), d.Po2));
                ReleasedSale(k, Coil1000, 80m, Dec(12));
                return (k, Coil1000);
            }

            case "MRP35":
            {
                var (k, _) = GPlan(
                    WithToys(spy, new GPlanOptions { Sourcing = false }),
                    [Sourcing(Coil1000, V1, 16.50m, "EUR", 7, 30m, 30m, blocked: true), Sourcing(Coil1000, V2, 16.20m, Usd, 21, 30m, 30m, blocked: true)]);
                ReleasedSale(k, Coil1000, 80m, Jan(10));
                return (k, Coil1000);
            }

            case "MRP51":
                return (CuttingKit.GPlanCut(WithToys(spy)).Kernel, Door);
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }

    [Theory]
    [MemberData(nameof(Givens))]
    public async Task PX2_with_no_binding_record_the_read_through_the_rule_session_is_byte_identical(string scenario)
    {
        // [SCENARIO] PX2 (and PX100 on the named givens): rows, proposals, warnings and basis, as canonical JSON, are the
        // same read with the company's rule session as without one (rule-bindings decision 13: built-in), and no provider
        // runs. The planning suite itself runs unchanged (PlanningKit.ScopeOf has no session).
        var spy = new PlanningRuleSpy();
        var (k, items) = Given(scenario, spy);

        var without = KernelJson.Canonical(await PlanningReads.PlanAsync(ScopeOf(k, AsOf), Request(items), PlanningKit.Ct));
        var with = KernelJson.Canonical(await PlanningReads.PlanAsync(RuleScope(k), Request(items), PlanningKit.Ct));

        Assert.Equal(without, with);
        Assert.Equal(0, spy.AllCalls);
    }

    [Fact]
    public void PX100_no_binding_no_change_over_random_histories()
    {
        // [INVARIANT] PX100
        Gen.Int[1, int.MaxValue].Sample(
            seed =>
            {
                var spy = new PlanningRuleSpy();
                var k = ToyHistoryKernel(seed, spy, out _);
                foreach (var items in PlanningPropertyTests.Reads)
                {
                    Assert.Equal(Canonical(ScopeOf(k, AsOf), items), Canonical(RuleScope(k), items));
                }

                Assert.Equal(0, spy.AllCalls);
            },
            iter: Iterations);
    }

    // ==== PX101 / PX102: checked results or a typed refusal; the planning invariants under valid providers ===============

    /// <summary>True when a toy's answer is not the built-in answer it was given.</summary>
    private static bool Differs(ToyAsk ask) => (ask.Previous, ask.Result) switch
    {
        (DemandOrder p, DemandOrder r) => !p.Order.SequenceEqual(r.Order),
        (SupplyOrder p, SupplyOrder r) => !p.Order.SequenceEqual(r.Order),
        (_, null) => true,
        (var p, var r) => !Equals(p, r),
    };

    [Fact]
    public void PX101_every_provider_gives_a_plan_or_a_typed_refusal_and_result_invalid_only_for_a_differing_result()
    {
        // [INVARIANT] PX101
        Gen.Select(Gen.Int[1, int.MaxValue], Gen.Int[0, AllProviders.Length - 1]).Sample(
            (seed, pick) =>
            {
                var spy = new PlanningRuleSpy();
                var k = ToyHistoryKernel(seed, spy, out _);
                var (slot, provider) = AllProviders[pick];
                Bind(k, slot, provider);
                foreach (var items in PlanningPropertyTests.Reads)
                {
                    spy.Reset();
                    try
                    {
                        _ = Read(k, items); // conservation checked by the kit: never a partial plan
                    }
                    catch (QueryRefusedException refused)
                    {
                        Assert.Contains(refused.Error.Code, RuleCodes);
                        if (refused.Error.Code == "kernel.rule-result-invalid")
                        {
                            Assert.Contains(PlanningRuleToys.Invalid, x => x.Provider == provider);
                            Assert.True(Differs(spy.Asks.Last(a => a.Provider == provider)), $"{provider}: a result equal to the built-in's was refused.");
                        }

                        if (PlanningRuleToys.Valid.Any(x => x.Provider == provider))
                        {
                            Assert.Fail($"The valid provider {provider} was refused: {ErrorText(refused.Error)}");
                        }
                    }
                }
            },
            iter: Iterations * 2);
    }

    [Fact]
    public void PX102_planning_invariants_hold_under_every_valid_provider()
    {
        // [INVARIANT] PX102: conservation (the kit), no lot or receipt beyond its quantity (MRP42's check), every chosen
        // vendor one of the candidates offered, every lot size between what it serves and the bound.
        Gen.Select(Gen.Int[1, int.MaxValue], Gen.Int[0, PlanningRuleToys.Valid.Length - 1], Gen.Bool).Sample(
            (seed, pick, preferV2) =>
            {
                var spy = new PlanningRuleSpy();
                var k = ToyHistoryKernel(seed, spy, out var model);
                var (slot, provider) = PlanningRuleToys.Valid[pick];
                if (preferV2)
                {
                    Prefer(k, Raw1, V2);
                }

                Bind(k, slot, provider);
                foreach (var items in PlanningPropertyTests.Reads)
                {
                    spy.Reset();
                    var plan = Read(k, items);
                    PlanningPropertyTests.AssertWithinSupply(plan, model);

                    var offered = spy.Of<SourcingChoiceRequest, SourcingChoice>(provider)
                        .GroupBy(a => a.Request.ItemNo)
                        .ToDictionary(g => g.Key, g => g.SelectMany(a => a.Request.Candidates.Select(c => c.VendorId.ToString("D"))).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
                    if (slot == PlanningRules.SourcingChoiceSlot)
                    {
                        foreach (var p in plan.Proposals.Where(p => Txt(p, "kind") == "purchase" && Opt(p, "vendorId") is not null))
                        {
                            Assert.True(
                                offered.TryGetValue(Txt(p, "itemNo"), out var vendors) && vendors.Contains(Opt(p, "vendorId")!),
                                $"{provider}: {ProposalText(p)} names a vendor that was never a candidate.");
                        }
                    }

                    foreach (var (request, _, result) in spy.Of<LotSizeRequest, LotSize>(provider))
                    {
                        var bound = 1000m * new[] { request.Served, request.MinimumQuantity, request.OrderMultiple, request.OutputPerBatch ?? 0m, PlanningRules.LotSizing.Initial(request).Quantity }.Max();
                        Assert.True(result!.Quantity >= request.Served && result.Quantity <= bound, $"{provider}: {result} for {request}");
                    }
                }
            },
            iter: Iterations * 2);
    }

    // ==== PX103: deterministic, with or without prefetches ==================================================================

    [Fact]
    public void PX103_the_same_state_and_bindings_give_the_same_rows_and_basis_with_or_without_prefetches()
    {
        // [INVARIANT] PX103: toy.preferred-vendor with its prefetch, and the same log replayed into a catalog whose
        // toy.preferred-vendor has none.
        Gen.Select(Gen.Int[1, int.MaxValue], Gen.Bool, Gen.Bool).Sample(
            (seed, raw1, raw2) =>
            {
                var spy = new PlanningRuleSpy();
                var k = ToyHistoryKernel(seed, spy, out _, prefetch: true);
                if (raw1)
                {
                    Prefer(k, Raw1, V2);
                }

                if (raw2)
                {
                    Prefer(k, Raw2, V1);
                }

                Bind(k, PlanningRules.SourcingChoiceSlot, "toy.preferred-vendor");
                var lazy = k.Replay(ModuleCatalog.Build([.. PlanningKit.Modules(), new PlanningRuleToys(new PlanningRuleSpy(), prefetch: false)]));
                foreach (var items in PlanningPropertyTests.Reads)
                {
                    var first = Canonical(RuleScope(k), items);
                    Assert.Equal(first, Canonical(RuleScope(k), items));
                    Assert.Equal(first, Canonical(RuleScope(lazy), items));
                }
            },
            iter: Iterations);
    }

    // ==== PX104: bindings and provider reads are in the basis, per company ===================================================

    private static readonly CompanyId Other = new(new Guid("00000000-0000-4000-8000-0000000549c0"));

    private static CommandContext InOther => P with { Company = Other };

    private static void GivenOther(InMemoryKernel k)
    {
        Command[] other =
        [
            new CreateCompany(Id(), Other.Value, "Teine OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            .. Books().Skip(1),
            Item(Raw1, "Raw 1", "PCS", Products, CostingMethod.Fifo),
        ];
        foreach (var command in other)
        {
            Run(k, command, InOther);
        }

        var so = No(Run(k, new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(Raw1, 3m, 9.00m)], RequestedDate: Dec(14)), InOther), "SO");
        Run(k, new ReleaseSalesOrder(Id(), so), InOther);
        Run(k, Params(Raw1, PlanningReplenishment.Purchase), InOther);
    }

    [Fact]
    public void PX104_a_binding_or_a_provider_read_changes_the_basis_of_its_companys_plans_and_no_other()
    {
        // [INVARIANT] PX104
        Gen.Select(Gen.Int[1, int.MaxValue], Gen.Int[0, PlanningRuleToys.Valid.Length - 1], Gen.Int[0, 2]).Sample(
            (seed, pick, action) =>
            {
                var spy = new PlanningRuleSpy();
                var k = ToyHistoryKernel(seed, spy, out _);
                GivenOther(k);
                string[] items = [Fg1, Fg2];
                var demo0 = Read(k, items).Basis;
                var other0 = Read(k, [Raw1], Other).Basis;
                var (slot, provider) = PlanningRuleToys.Valid[pick];

                switch (action)
                {
                    case 0:
                        // Creating a binding record of a planning slot in Demo.
                        Bind(k, slot, provider);
                        Assert.NotEqual(demo0, Read(k, items).Basis);
                        Assert.Equal(other0, Read(k, [Raw1], Other).Basis);
                        break;
                    case 1:
                    {
                        // Changing a stream the bound provider read: RAW1's preferred vendor, when the provider was asked for RAW1.
                        Bind(k, PlanningRules.SourcingChoiceSlot, "toy.preferred-vendor");
                        spy.Reset();
                        var bound = Read(k, items).Basis;
                        var asked = spy.Of<SourcingChoiceRequest, SourcingChoice>("toy.preferred-vendor").Any(a => a.Request.ItemNo == Raw1);
                        var otherBound = Read(k, [Raw1], Other).Basis;
                        Prefer(k, Raw1, V2);
                        var after = Read(k, items).Basis;
                        if (asked)
                        {
                            Assert.NotEqual(bound, after);
                        }
                        else
                        {
                            Assert.Equal(bound, after);
                        }

                        Assert.Equal(otherBound, Read(k, [Raw1], Other).Basis);
                        break;
                    }

                    default:
                        // A binding in the other company changes the other company's plan only.
                        Bind(k, slot, provider, InOther);
                        Assert.Equal(demo0, Read(k, items).Basis);
                        Assert.NotEqual(other0, Read(k, [Raw1], Other).Basis);
                        break;
                }
            },
            iter: Iterations);
    }
}
