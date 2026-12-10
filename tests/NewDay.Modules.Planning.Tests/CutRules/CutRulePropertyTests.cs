using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Planning.Tests.Rules;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.CutRules.CutRulesKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Rules.RulesKit;

namespace NewDay.Modules.Planning.Tests.CutRules;

/// <summary>
/// docs/specs/planning-extensions.md X3 invariants PX107 and PX108 (PX106 is <see cref="CutRuleGoldenTests"/>), over
/// MRP61's random cutting worlds (<see cref="CuttingWorld"/>: lots of every class, receipts, two sourcings) and PX106's
/// (<see cref="X3World"/>: several versions per alternative, joins in the window, produced material), with G-RULES
/// installed and random bindings of the five slots to valid providers.
/// </summary>
public sealed class CutRulePropertyTests
{
    private const long Iterations = 30;

    /// <summary>A binding of each slot (null: none), drawn at random from G-RULES' valid providers.</summary>
    private sealed record Bindings(string? Cut, string? Sourcing, string? Lot, string? Supply, string? Demand)
    {
        public override string ToString() => $"cut={Cut} sourcing={Sourcing} lot={Lot} supply={Supply} demand={Demand}";
    }

    private static readonly string?[] CutOptions = [null, .. CutRuleToys.ValidCut];
    private static readonly string?[] SourcingOptions = [null, "toy.prefer-v2", CutRuleToys.PreferV1, "toy.decline", "toy.record-sourcing"];
    private static readonly string?[] LotOptions = [null, "toy.exact", "toy.record-lots"];
    private static readonly string?[] SupplyOptions = [null, "toy.reverse-lots"];
    private static readonly string?[] DemandOptions = [null, "toy.sales-first"];

    private static readonly Gen<Bindings> AnyBindings =
        Gen.Select(Gen.Int[0, CutOptions.Length - 1], Gen.Int[0, SourcingOptions.Length - 1], Gen.Int[0, LotOptions.Length - 1], Gen.Int[0, SupplyOptions.Length - 1], Gen.Int[0, DemandOptions.Length - 1])
            .Select((c, s, l, u, d) => new Bindings(CutOptions[c], SourcingOptions[s], LotOptions[l], SupplyOptions[u], DemandOptions[d]));

    private static void BindAll(InMemoryKernel k, Bindings b)
    {
        foreach (var (slot, provider) in new[] { (CutSlot, b.Cut), (SourcingSlot, b.Sourcing), (LotSlot, b.Lot), (SupplySlot, b.Supply), (PlanningRules.DemandOrderSlot, b.Demand) })
        {
            if (provider is not null)
            {
                Bind(k, slot, provider);
            }
        }
    }

    /// <summary>
    /// The plan under <paramref name="b"/>. No valid provider is refused: a lot-size answer below a resized cut supply's
    /// floor is clamped to the floor (ruling M1, erratum PXE38), so every read returns a plan.
    /// </summary>
    private static Plan Read(InMemoryKernel k, string items, Bindings b, string context)
    {
        try
        {
            return RuleCutPlanAsync(k, items).GetAwaiter().GetResult();
        }
        catch (QueryRefusedException refused)
        {
            throw new Xunit.Sdk.XunitException($"{context} {b}: a valid provider was refused: {ErrorText(refused.Error)} {ArgOf(refused.Error, "problem")}");
        }
    }

    /// <summary>
    /// PX107's provider-independent checks: every supply the cut step created has a cut drawing on it and holds at least the
    /// length cut from it; every chosen vendor is one of the material's sourcing vendors; every cut-supply lot-size answer
    /// is at least what it serves and, on a resize, at least the quantity the supply had.
    /// </summary>
    private static void AssertCutSupplies(Plan plan, IReadOnlySet<string> materials, IReadOnlyDictionary<string, HashSet<Guid>> vendors, PlanningRuleSpy spy, Bindings b, string context)
    {
        var drawn = plan.Proposals.SelectMany(Cuts).Where(c => Opt(c, "proposalId") is not null)
            .GroupBy(c => Opt(c, "proposalId")!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(c => Num(c, "lengthUsed")), StringComparer.Ordinal);
        foreach (var supply in plan.Proposals.Where(p => materials.Contains(Txt(p, "itemNo"))))
        {
            var id = Txt(supply, "id");
            Assert.True(drawn.TryGetValue(id, out var used), $"{context} {b}: {ProposalText(supply)} has no cut drawing on it.\n{plan.CutWhole()}");
            Assert.True(Num(supply, "quantity") >= used, $"{context} {b}: {ProposalText(supply)} holds less than the {N(used)} cut from it.");
            if (Txt(supply, "kind") == "purchase" && Opt(supply, "vendorId") is { } vendor)
            {
                Assert.True(vendors.TryGetValue(Txt(supply, "itemNo"), out var offered) && offered.Contains(Guid.Parse(vendor)), $"{context} {b}: {ProposalText(supply)} names a vendor that is no sourcing of its item.");
            }
        }

        foreach (var provider in new[] { "toy.exact", "toy.record-lots" }.Where(p => p == b.Lot))
        {
            var last = new Dictionary<string, (LotSizeRequest Request, LotSize Result)>(StringComparer.Ordinal);
            foreach (var (request, _, result) in spy.Of<LotSizeRequest, LotSize>(provider))
            {
                if (request.Cut is null)
                {
                    continue;
                }

                Assert.True(result!.Quantity >= request.Served, $"{context} {b}: {result} below served for {request}");
                last[request.ProposalId] = (request, result);
            }

            // M1 (PXE38): the supply keeps at least max(answer, floor); an answer below the floor is clamped, not refused.
            foreach (var (id, (request, result)) in last)
            {
                var supply = plan.Proposals.SingleOrDefault(p => Txt(p, "id") == id && Txt(p, "itemNo") == request.ItemNo);
                Assert.True(supply is not null, $"{context} {b}: no proposal {id} of {request.ItemNo} after its lot-size ask.\n{plan.CutWhole()}");
                var least = Math.Max(result.Quantity, request.Cut!.Floor ?? 0m);
                Assert.True(Num(supply, "quantity") >= least, $"{context} {b}: {ProposalText(supply)} holds less than max(answer {N(result.Quantity)}, floor {N(request.Cut.Floor ?? 0m)}).");
            }
        }

        if (b.Sourcing is { } sourcing)
        {
            var offered = spy.Of<SourcingChoiceRequest, SourcingChoice>(sourcing)
                .SelectMany(a => a.Request.Candidates.Select(c => (a.Request.ItemNo, c.VendorId)))
                .ToHashSet();
            foreach (var p in plan.Proposals.Where(p => Txt(p, "kind") == "purchase" && materials.Contains(Txt(p, "itemNo")) && Opt(p, "vendorId") is not null))
            {
                Assert.True(offered.Contains((Txt(p, "itemNo"), Guid.Parse(Opt(p, "vendorId")!))), $"{context} {b}: {ProposalText(p)}'s vendor was never offered to {sourcing}.");
            }
        }
    }

    private static Dictionary<string, HashSet<Guid>> VendorsOf(IEnumerable<Command> master) =>
        master.OfType<SetSourcing>().Where(s => !s.Blocked).GroupBy(s => s.ItemNo, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(s => s.VendorId).ToHashSet(), StringComparer.Ordinal);

    // ==== PX107 ==============================================================================================================

    [Fact]
    public void PX107_MRP61s_cut_invariants_hold_under_every_valid_provider()
    {
        // [INVARIANT] PX107 on MRP61's worlds: fit, length, whole batches, no batch across two coils, areas and classes
        // (CuttingWorld.AssertCuts); "no fitting candidate of a lower class left" only with the cut slot unbound.
        Gen.Select(Gen.Int[1, int.MaxValue], AnyBindings).Sample(
            (seed, b) =>
            {
                var spy = new PlanningRuleSpy();
                var world = CuttingWorld.Generate(seed);
                var k = BaseKernelWith([new PlanningRuleToys(spy)]);
                world.RunAsync(c => Task.FromResult(k.Execute(TestContexts.Default, CommandPlan.Of(c)))).GetAwaiter().GetResult();
                BindAll(k, b);

                var plan = Read(k, $"{CuttingWorld.Cx},{CuttingWorld.Cy}", b, $"Seed {seed}");
                world.AssertCuts(plan, priority: b.Cut is null);
                AssertCutSupplies(plan, world.Materials.Keys.ToHashSet(StringComparer.Ordinal), VendorsOf(world.Master), spy, b, $"Seed {seed}");
            },
            iter: Iterations);
    }

    [Fact]
    public void PX107_cut_invariants_hold_on_PX106s_worlds_under_every_valid_provider()
    {
        // [INVARIANT] PX107 on the worlds with several versions per alternative, joins and produced material.
        Gen.Select(Gen.Int[1, int.MaxValue], AnyBindings).Sample(
            (seed, b) =>
            {
                var spy = new PlanningRuleSpy();
                var world = X3World.Generate(seed);
                var k = world.Kernel(new PlanningRuleToys(spy));
                BindAll(k, b);

                var plan = Read(k, world.Items, b, $"Seed {seed}");
                AssertX3Fit(plan, world, b);
                AssertCutSupplies(plan, world.Nominal.Keys.ToHashSet(StringComparer.Ordinal), VendorsOf(world.Master), spy, b, $"Seed {seed}");
            },
            iter: Iterations);
    }

    /// <summary>
    /// MRP61's fit properties on an <see cref="X3World"/>: width ≥ used width (a lot's own width; a virtual coil's nominal
    /// width), Σ batches × ℓ per lot ≤ its length, whole batches, quantity = batches × n, and no batch across two virtual
    /// coils of a receipt or supply cut with one ℓ.
    /// </summary>
    private static void AssertX3Fit(Plan plan, X3World world, Bindings b)
    {
        var context = $"Seed {world.Seed} {b}:\n{plan.CutWhole()}";
        var perLot = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var perSource = new Dictionary<string, (decimal Batches, HashSet<decimal> Ells, string Material)>(StringComparer.Ordinal);
        foreach (var proposal in plan.Proposals.Where(p => Cuts(p).Length > 0))
        {
            var alternative = world.Alternatives.Single(a => a.Item == Txt(proposal, "itemNo") && a.Alternative == Opt(proposal, "alternative"));
            Assert.True(Num(proposal, "quantity") == Cuts(proposal).Sum(c => Num(c, "batches")) * alternative.Count, $"Quantity ≠ batches × n. {context}");
            foreach (var cut in Cuts(proposal))
            {
                var batches = Num(cut, "batches");
                Assert.True(batches >= 1m && decimal.Truncate(batches) == batches, $"A cut of {N(batches)} batches. {context}");
                Assert.True(Num(cut, "lengthUsed") == batches * alternative.PieceLength, $"Length used ≠ batches × ℓ: {CutText(cut)}. {context}");
                var usedWidth = alternative.Width * alternative.Count;
                if (Opt(cut, "lot") is { Length: > 0 } lot)
                {
                    var (material, width, _) = world.Lots[lot];
                    Assert.Equal(alternative.Input, material);
                    Assert.True(width >= usedWidth, $"{lot} is {N(width)} wide, the pattern uses {N(usedWidth)}. {context}");
                    perLot[lot] = perLot.GetValueOrDefault(lot) + Num(cut, "lengthUsed");
                }
                else
                {
                    Assert.True(world.Nominal[alternative.Input].Width >= usedWidth, $"A virtual coil of {alternative.Input} is too narrow for {alternative}. {context}");
                    var key = Opt(cut, "orderNo") is { Length: > 0 } order ? "order " + order : "proposal " + Opt(cut, "proposalId");
                    (decimal Batches, HashSet<decimal> Ells, string Material) s = perSource.GetValueOrDefault(key, (0m, new HashSet<decimal>(), alternative.Input));
                    s.Ells.Add(alternative.PieceLength);
                    perSource[key] = (s.Batches + batches, s.Ells, alternative.Input);
                }
            }
        }

        foreach (var (lot, used) in perLot)
        {
            Assert.True(used <= world.Lots[lot].Length, $"{lot}: cut {N(used)} m of {N(world.Lots[lot].Length)} m. {context}");
        }

        foreach (var (key, (batches, ells, material)) in perSource.Where(s => s.Value.Ells.Count == 1 && s.Key.StartsWith("proposal ", StringComparison.Ordinal)))
        {
            var available = Num(plan.Proposal(key["proposal ".Length..]), "quantity");
            var most = CuttingWorld.VirtualBatches(available, world.Nominal[material].Length, ells.Single());
            Assert.True(batches <= most, $"{key}: {N(batches)} batches, but its coils give at most {N(most)}. {context}");
        }
    }

    // ==== PX108 ==============================================================================================================

    [Fact]
    public void PX108_the_same_state_and_bindings_give_the_same_plan_with_or_without_prefetches()
    {
        // [INVARIANT] PX108 (determinism): toy.cut-preferred-coil with its prefetch, the same reads twice, and the same log
        // replayed into a catalog whose provider has none.
        Gen.Select(Gen.Int[1, int.MaxValue], Gen.Bool).Sample(
            (seed, prefer) =>
            {
                var world = X3World.Generate(seed);
                var k = world.Kernel(new PlanningRuleToys(new PlanningRuleSpy(), prefetch: true));
                if (prefer && world.Lots.FirstOrDefault(l => world.Alternatives.Any(a => a.Item == X3World.Cx && a.Input == l.Value.Material)).Key is { } lot)
                {
                    Run(k, new SetToyPreferredCoil(Id(), X3World.Cx, lot));
                }

                Bind(k, CutSlot, CutRuleToys.PreferredCoil);
                var lazy = k.Replay(ModuleCatalog.Build([.. PlanningKit.Modules(), new PlanningRuleToys(new PlanningRuleSpy(), prefetch: false)]));

                var first = RuleCanonicalAsync(k, world.Items).GetAwaiter().GetResult();
                Assert.Equal(first, RuleCanonicalAsync(k, world.Items).GetAwaiter().GetResult());
                Assert.Equal(first, RuleCanonicalAsync(lazy, world.Items).GetAwaiter().GetResult());
            },
            iter: Iterations);
    }

    private static readonly CompanyId Other = new(new Guid("00000000-0000-4000-8000-0000000549c3"));

    private static CommandContext InOther => P with { Company = Other };

    /// <summary>A second company with its own cut-free plan: item RAW-T (purchased) and a released sale of it.</summary>
    private static void GivenOther(InMemoryKernel k)
    {
        Command[] other =
        [
            new CreateCompany(Id(), Other.Value, "Teine OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            .. Books().Skip(1),
            Item("RAW-T", "Raw T", "PCS", Products, CostingMethod.Fifo),
        ];
        foreach (var command in other)
        {
            Run(k, command, InOther);
        }

        var so = No(Run(k, new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput("RAW-T", 3m, 9.00m)], RequestedDate: Dec(14)), InOther), "SO");
        Run(k, new ReleaseSalesOrder(Id(), so), InOther);
        Run(k, Params("RAW-T", PlanningReplenishment.Purchase), InOther);
    }

    private static string BasisOf(InMemoryKernel k, string items, CompanyId? company = null) =>
        RuleCutPlanAsync(k, items, company: company).GetAwaiter().GetResult().Basis;

    [Fact]
    public void PX108_the_cut_binding_or_a_stream_its_provider_read_changes_the_basis_of_its_companys_plans_and_no_other()
    {
        // [INVARIANT] PX108 (basis): creating the cut binding moves the basis of every plan of the company that opened the
        // session, a plan with no cut item included (MAT-1 alone); changing a stream the provider read moves it when the
        // provider read it; a binding in the other company moves only the other company's.
        Gen.Select(Gen.Int[1, int.MaxValue], Gen.Int[0, CutRuleToys.ValidCut.Length - 1], Gen.Int[0, 2]).Sample(
            (seed, pick, action) =>
            {
                var spy = new PlanningRuleSpy();
                var world = X3World.Generate(seed);
                var k = world.Kernel(new PlanningRuleToys(spy));
                GivenOther(k);
                var cut0 = BasisOf(k, world.Items);
                var material0 = BasisOf(k, X3World.Mat1);
                var other0 = BasisOf(k, "RAW-T", Other);

                switch (action)
                {
                    case 0:
                        Bind(k, CutSlot, CutRuleToys.ValidCut[pick]);
                        Assert.NotEqual(cut0, BasisOf(k, world.Items));
                        Assert.NotEqual(material0, BasisOf(k, X3World.Mat1));
                        Assert.Equal(other0, BasisOf(k, "RAW-T", Other));
                        break;
                    case 1:
                    {
                        Bind(k, CutSlot, CutRuleToys.PreferredCoil);
                        spy.Reset();
                        var bound = BasisOf(k, world.Items);
                        var asked = CutAsks(spy, CutRuleToys.PreferredCoil).Any(a => a.Request.ItemNo == X3World.Cx);
                        Run(k, new SetToyPreferredCoil(Id(), X3World.Cx, "L-99"));
                        var after = BasisOf(k, world.Items);
                        if (asked)
                        {
                            Assert.NotEqual(bound, after);
                        }
                        else
                        {
                            Assert.Equal(bound, after);
                        }

                        Assert.Equal(other0, BasisOf(k, "RAW-T", Other));
                        break;
                    }

                    default:
                        Bind(k, CutSlot, CutRuleToys.ValidCut[pick], InOther);
                        Assert.Equal(cut0, BasisOf(k, world.Items));
                        Assert.NotEqual(other0, BasisOf(k, "RAW-T", Other));
                        break;
                }
            },
            iter: Iterations);
    }
}
