using System.Globalization;
using NewDay.Kernel;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests.CutRules;

/// <summary>
/// docs/specs/planning-extensions.md X3, the built-in rules and checks as pure functions, no kernel: the built-in of
/// <c>planning.cut-candidate-order</c> at both stages against a reference written from the spec's key lists (random
/// requests), its permutation check, <c>planning.sourcing-choice</c> with <c>Cut</c> (PX3-3) and <c>planning.lot-size</c>
/// with <c>Cut</c> (PX3-7, PX56) against references written from the spec text, and the contract names of the new records.
/// </summary>
public sealed class CutRuleBuiltInTests
{
    private const int Iterations = 400;

    private static readonly CompanyId Co = Company;

    [Theory]
    [InlineData(typeof(CutCandidateOrderRequest), "planning.cut-candidate-order-request")]
    [InlineData(typeof(CutCandidateOrder), "planning.cut-candidate-order-result")]
    public void The_cut_slots_request_and_result_carry_their_contract_names(Type type, string name)
    {
        // [SCENARIO] PX45 (the records the schemas are generated from); decision 3: sealed records.
        Assert.Equal(name, ContractNameAttribute.Of(type));
        Assert.True(type.IsSealed, $"{type.Name} must be a sealed record.");
    }

    [Fact]
    public void The_cut_slot_is_chained_and_named_as_the_spec()
    {
        Assert.Equal(("planning.cut-candidate-order", SlotMode.Chained), (PlanningRules.CutCandidates.Name, PlanningRules.CutCandidates.Mode));
    }

    // ==== stage coils: the built-in is CompareCandidates' keys ==========================================================

    private static CutCandidateEntry Lot(LotClass cls, string alt, string input, string lot, decimal available, decimal? cpu, int? rank = null) =>
        new(CutSourceKind.Lot, cls, alt, input, lot, null, 0, null, 0, 1, 1000m, available, null, Dec(8), 3m, 1m, 16m, cpu, rank, null);

    private static CutCandidateEntry Receipt(string alt, string input, string order, int line, int coil, decimal available, DateOnly on, decimal? cpu) =>
        new(CutSourceKind.Receipt, LotClass.Incoming, alt, input, null, order, line, null, coil, 1, 1000m, available, on, on, 3m, 1m, 16m, cpu, 0, null);

    private static CutCandidateEntry Planned(string alt, string input, string proposal, int coil, decimal available, DateOnly on, decimal? cpu) =>
        new(CutSourceKind.PlannedSupply, LotClass.Purchase, alt, input, null, null, 0, proposal, coil, 1, 1000m, available, on, on, 3m, 1m, 16m, cpu, null, null);

    private static CutCandidateEntry Own(string order, int line, decimal outstanding, DateOnly on) =>
        new(CutSourceKind.OwnReceipt, LotClass.Incoming, null, null, null, order, line, null, 0, 1, null, outstanding, on, null, null, null, null, null, 0, null);

    private static CutCandidateOrderRequest Coils(params CutCandidateEntry[] candidates) =>
        new(Co, Plant, Blank, AsOf, CutStage.Coils, RequirementKind.SalesLine, "SO-1", 1, Dec(14), 4m, candidates);

    private static IReadOnlyList<int> BuiltIn(CutCandidateOrderRequest request) => PlanningRules.CutCandidates.Initial(request).Order;

    [Fact]
    public void Coils_MRP51s_first_request_is_ordered_2_0_1_4_3()
    {
        // [SCENARIO] PX48's built-in answer, on the request as the spec lists it.
        var request = Coils(
            Lot(LotClass.Opened, "A", Coil2000, "K-21", 33m, 49.5m),
            Lot(LotClass.New, "B", Coil1000, "K-22", 24m, 51m),
            Lot(LotClass.Remnant, "B", Coil1000, "K-23", 7m, 51m),
            Receipt("B", Coil1000, "PO-2", 1, 0, 30m, Dec(16), 52.5m),
            Lot(LotClass.New, "C", Coil1250, "K-24", 24m, 57m));

        Assert.Equal([2, 0, 1, 4, 3], BuiltIn(request));
    }

    [Fact]
    public void Coils_class_first_then_cost_unknown_last_then_shorter_then_alternative_and_input_then_the_coil_key()
    {
        // MRP57: two remnants at equal cost, the shorter first; then with equal length the coil key (lot ordinal).
        Assert.Equal([1, 0], BuiltIn(Coils(Lot(LotClass.Remnant, "B", Coil1000, "K-23", 7m, 51m), Lot(LotClass.Remnant, "B", Coil1000, "K-26", 5m, 51m))));
        Assert.Equal([0, 1], BuiltIn(Coils(Lot(LotClass.Remnant, "B", Coil1000, "K-23", 7m, 51m), Lot(LotClass.Remnant, "B", Coil1000, "K-26", 7m, 51m))));

        // Cost before length; unknown cost last within the class (PE32(3)).
        Assert.Equal([1, 0], BuiltIn(Coils(Lot(LotClass.New, "B", Coil1000, "K-1", 5m, 52m), Lot(LotClass.New, "B", Coil1000, "K-2", 30m, 51m))));
        Assert.Equal([1, 0], BuiltIn(Coils(Lot(LotClass.New, "B", Coil1000, "K-1", 5m, null), Lot(LotClass.New, "B", Coil1000, "K-2", 30m, 99m))));

        // A remnant first whatever its cost (class rank decides).
        Assert.Equal([1, 0], BuiltIn(Coils(Lot(LotClass.New, "A", Coil2000, "K-1", 30m, 1m), Lot(LotClass.Remnant, "B", Coil1000, "K-2", 7m, 99m))));

        // Same cost and length on one lot: alternative decides, then the input item.
        Assert.Equal([1, 0], BuiltIn(Coils(Lot(LotClass.New, "B", Coil1000, "K-1", 30m, 51m), Lot(LotClass.New, "A", Coil1000, "K-1", 30m, 51m))));
    }

    [Fact]
    public void Coils_within_incoming_the_date_comes_first_and_the_own_receipt_before_a_material_coil_on_the_same_day()
    {
        // Keys 2 and 6 (PE32(5)): incoming by AvailableOn, then the cut item's own receipt first; own receipts by number order.
        var request = Coils(
            Receipt("B", Coil1000, "PO-2", 1, 0, 30m, Dec(16), 1m),
            Own("PO-10", 1, 4m, Dec(16)),
            Own("PO-9", 2, 4m, Dec(16)),
            Receipt("B", Coil1000, "PO-3", 1, 0, 30m, Dec(15), 99m));

        Assert.Equal([3, 2, 1, 0], BuiltIn(request));
    }

    [Fact]
    public void Coils_receipts_and_planned_supply_tie_break_by_number_order_then_line_then_coil()
    {
        // Key 7: order number in number order (PO-9 before PO-10), the line, then Coil; proposal ids in number order.
        Assert.Equal([2, 1, 0], BuiltIn(Coils(
            Receipt("B", Coil1000, "PO-10", 1, 0, 30m, Dec(16), 52.5m),
            Receipt("B", Coil1000, "PO-9", 2, 0, 30m, Dec(16), 52.5m),
            Receipt("B", Coil1000, "PO-9", 1, 0, 30m, Dec(16), 52.5m))));
        Assert.Equal([1, 0], BuiltIn(Coils(
            Receipt("B", Coil1000, "PO-9", 1, 1, 30m, Dec(16), 52.5m),
            Receipt("B", Coil1000, "PO-9", 1, 0, 30m, Dec(16), 52.5m))));
        Assert.Equal([1, 0, 2], BuiltIn(Coils(
            Planned("B", Coil1000, "P-10", 0, 30m, Dec(16), 52.5m),
            Planned("B", Coil1000, "P-9", 0, 30m, Dec(16), 52.5m),
            Planned("B", Coil1000, "P-10", 1, 30m, Dec(16), 52.5m))));
    }

    [Fact]
    public void Coils_the_built_in_ignores_the_supply_rank()
    {
        // PX3-5 ruling: SupplyRank is not a key of the built-in order; the coil key decides.
        Assert.Equal([1, 0], BuiltIn(Coils(Lot(LotClass.Remnant, "B", Coil1000, "K-26", 7m, 51m, rank: 0), Lot(LotClass.Remnant, "B", Coil1000, "K-23", 7m, 51m, rank: 1))));
    }

    [Fact]
    public void Coils_built_in_equals_the_spec_reference_on_random_requests()
    {
        // [INVARIANT] the built-in of stage coils is the spec's keys 1–8, on random candidate lists with many ties.
        for (var seed = 1; seed <= Iterations; seed++)
        {
            var random = new Random(seed);
            var request = Coils([.. Enumerable.Range(0, random.Next(1, 9)).Select(_ => RandomCoil(random))]);
            Assert.True(Reference.CoilsOrder(request).SequenceEqual(BuiltIn(request)), $"Seed {seed}: expected [{string.Join(",", Reference.CoilsOrder(request))}], got [{string.Join(",", BuiltIn(request))}]:\n{string.Join("\n", request.Candidates.Select(CutRulesKit.EntryText))}");
        }
    }

    private static CutCandidateEntry RandomCoil(Random random)
    {
        T Pick<T>(params T[] values) => values[random.Next(values.Length)];
        var alt = Pick("A", "B");
        var input = Pick(Coil1000, Coil2000);
        decimal? cpu = Pick<decimal?>(null, 49.5m, 51m, 51m, 52.5m);
        var available = Pick(5m, 7m, 7m, 30m);
        return random.Next(5) switch
        {
            0 => Lot(Pick(LotClass.Remnant, LotClass.Opened, LotClass.New), alt, input, Pick("K-1", "K-2", "K-10"), available, cpu, random.Next(3)),
            1 => Receipt(alt, input, Pick("PO-2", "PO-9", "PO-10"), random.Next(1, 3), random.Next(2), available, Dec(Pick(15, 16)), cpu),
            2 => Planned(alt, input, Pick("P-2", "P-9", "P-10"), random.Next(2), available, Dec(Pick(15, 16)), cpu),
            3 => Own(Pick("PO-2", "PO-9", "PO-10"), random.Next(1, 3), available, Dec(Pick(15, 16))),
            _ => Lot(LotClass.Remnant, alt, input, Pick("K-1", "K-2"), available, cpu, null),
        };
    }

    // ==== stage new-supply: the built-in is Supply's ranking ==========================================================

    private static CutCandidateEntry Offer(string alt, decimal? cpu, DateOnly arrival, bool onTime, int lead = 7, string? vendor = "V", Guid? vendorId = null, DateOnly? validFrom = null, bool production = false) =>
        new(production ? CutSourceKind.NewProduction : CutSourceKind.NewPurchase, LotClass.Purchase, alt, Coil1000, null, null, 0, null, 0, 0, 1000m, null, arrival, arrival, 3m, 1m, cpu is null ? null : 16m, cpu, null,
            new CutSupplyOffer(production ? null : vendorId ?? V1Id, production ? null : vendor, production ? null : validFrom ?? Dec(1), production ? null : "EUR", production ? null : 16.5m, lead, arrival.AddDays(-lead), arrival, onTime));

    private static readonly Guid V1Id = new("00000000-0000-4000-8000-0000000000a1");
    private static readonly Guid V2Id = new("00000000-0000-4000-8000-0000000000a2");

    private static CutCandidateOrderRequest NewSupply(params CutCandidateEntry[] offers) =>
        new(Co, Plant, Blank, AsOf, CutStage.NewSupply, RequirementKind.SalesLine, "SO-5", 1, new DateOnly(2027, 1, 11), 10m, offers);

    [Fact]
    public void NewSupply_MRP54s_offers_are_ordered_1_0_2()
    {
        // [SCENARIO] PX49's built-in answer: all on time, by cost per unit 48 < 51 < 54.
        var jan10 = new DateOnly(2027, 1, 10);
        Assert.Equal([1, 0, 2], BuiltIn(NewSupply(Offer("A", 51m, jan10, true, 14), Offer("B", 48m, jan10, true, 21, "Supplier Inc", V2Id), Offer("C", 54m, jan10, true, 10, "Supplier Inc", V2Id))));
    }

    [Fact]
    public void NewSupply_on_time_offers_first_by_cost_and_without_any_the_earliest_arrival_wins_whatever_its_cost()
    {
        // MRP55: a late cheaper offer is after an on-time dearer one. MRP53: none on time, the earliest arrival first.
        Assert.Equal([1, 0], BuiltIn(NewSupply(Offer("B", 48m, Dec(28), false), Offer("A", 51m, Dec(27), true))));
        Assert.Equal([1, 2, 0], BuiltIn(NewSupply(Offer("A", 1m, Dec(21), false), Offer("B", 99m, Dec(14), false), Offer("C", 50m, Dec(17), false))));
        // Unknown cost last among the on-time offers (a production of a material with nothing on hand).
        Assert.Equal([1, 0], BuiltIn(NewSupply(Offer("A", null, Dec(20), true, production: true), Offer("B", 99m, Dec(20), true))));
    }

    [Fact]
    public void NewSupply_ties_by_lead_time_then_purchase_before_production_then_vendor_name_upper_cased_then_vendor_id_valid_from_alternative()
    {
        Assert.Equal([1, 0], BuiltIn(NewSupply(Offer("A", 50m, Dec(20), true, 14), Offer("B", 50m, Dec(20), true, 7))));
        Assert.Equal([1, 0], BuiltIn(NewSupply(Offer("A", 50m, Dec(20), true, production: true), Offer("B", 50m, Dec(20), true))));
        Assert.Equal([1, 0], BuiltIn(NewSupply(Offer("A", 50m, Dec(20), true, vendor: "beta"), Offer("B", 50m, Dec(20), true, vendor: "ALPHA"))));
        Assert.Equal([1, 0], BuiltIn(NewSupply(Offer("A", 50m, Dec(20), true, vendorId: V2Id), Offer("B", 50m, Dec(20), true, vendorId: V1Id))));
        Assert.Equal([1, 0], BuiltIn(NewSupply(Offer("A", 50m, Dec(20), true, validFrom: Dec(5)), Offer("B", 50m, Dec(20), true, validFrom: Dec(1)))));
        Assert.Equal([1, 0], BuiltIn(NewSupply(Offer("C", 50m, Dec(20), true), Offer("B", 50m, Dec(20), true))));
    }

    [Fact]
    public void NewSupply_built_in_equals_the_spec_reference_on_random_offers()
    {
        // [INVARIANT] the built-in of stage new-supply is the spec's ranking of Supply.
        for (var seed = 1; seed <= Iterations; seed++)
        {
            var random = new Random(seed);
            T Pick<T>(params T[] values) => values[random.Next(values.Length)];
            var offers = Enumerable.Range(0, random.Next(1, 6)).Select(i =>
                Offer(((char)('A' + i)).ToString(), Pick<decimal?>(null, 48m, 51m, 51m), Dec(Pick(14, 17, 20)), random.Next(2) == 0, Pick(7, 14), Pick("Tarnija OÜ", "tarnija oü", "Supplier Inc"), Pick(V1Id, V2Id), Dec(Pick(1, 5)), random.Next(4) == 0)).ToArray();
            var request = NewSupply(offers);
            Assert.True(Reference.NewSupplyOrder(request).SequenceEqual(BuiltIn(request)), $"Seed {seed}: expected [{string.Join(",", Reference.NewSupplyOrder(request))}], got [{string.Join(",", BuiltIn(request))}]:\n{string.Join("\n", offers.Select(CutRulesKit.EntryText))}");
        }
    }

    // ==== the check ======================================================================================================

    [Theory]
    [InlineData(new[] { 0, 1, 2, 3 }, null)]
    [InlineData(new[] { 3, 1, 0, 2 }, null)]
    [InlineData(new[] { 0, 1, 2 }, "The order must list each of the 4 candidates exactly once.")]
    [InlineData(new[] { 0, 1, 2, 2 }, "The order must list each of the 4 candidates exactly once.")]
    [InlineData(new[] { 0, 1, 2, 4 }, "The order must list each of the 4 candidates exactly once.")]
    [InlineData(new[] { 0, 1, 2, -1 }, "The order must list each of the 4 candidates exactly once.")]
    [InlineData(new[] { 0, 1, 2, 3, 0 }, "The order must list each of the 4 candidates exactly once.")]
    public void The_check_accepts_a_permutation_only(int[] order, string? problem)
    {
        // [SCENARIO] PX58, PX59: "The order must list each of the n candidates exactly once."
        var request = Coils(
            Lot(LotClass.Remnant, "B", Coil1000, "K-1", 7m, 51m), Lot(LotClass.Remnant, "B", Coil1000, "K-2", 7m, 51m),
            Lot(LotClass.New, "B", Coil1000, "K-3", 30m, 51m), Lot(LotClass.New, "B", Coil1000, "K-4", 30m, 51m));

        Assert.Equal(problem, PlanningRules.CutCandidates.Check(request, new CutCandidateOrder(order)));
    }

    // ==== planning.sourcing-choice with Cut (PX3-3) ========================================================================

    private static SourcingCandidate Candidate(Guid vendor, string name, decimal cost, DateOnly arrival, bool onTime, int lead = 7, DateOnly? validFrom = null) =>
        new(vendor, name, validFrom ?? Dec(1), "EUR", cost, lead, 0m, 0m, arrival.AddDays(-lead), arrival, onTime, cost);

    private static SourcingChoiceRequest CutSourcing(SourcingCandidate[] candidates, decimal?[] costPerUnit) =>
        new SourcingChoiceRequest(Co, Plant, Coil1000, AsOf, new DateOnly(2027, 1, 10), candidates) with { Cut = new SourcingCutNeed(Blank, "B", costPerUnit) };

    [Fact]
    public void Sourcing_with_Cut_ranks_by_the_cut_cost_per_unit_not_by_Cost()
    {
        // PX3-3: "Cost is not used as a proxy: two versions can be costed on different joins". V1 is cheaper by Cost (16.5 <
        // 17) but dearer per unit on its own join (52.5 > 50), so the built-in with Cut picks V2; without Cut it picks V1.
        var jan10 = new DateOnly(2027, 1, 10);
        SourcingCandidate[] candidates = [Candidate(V1Id, "Tarnija OÜ", 16.5m, jan10, true), Candidate(V2Id, "Supplier Inc", 17m, jan10, true)];

        Assert.Equal(1, PlanningRules.Sourcing.Initial(CutSourcing(candidates, [52.5m, 50m])).Candidate);
        Assert.Equal(0, PlanningRules.Sourcing.Initial(new SourcingChoiceRequest(Co, Plant, Coil1000, AsOf, jan10, candidates)).Candidate);
    }

    [Fact]
    public void Sourcing_with_Cut_unknown_cut_cost_is_last_and_late_candidates_go_by_arrival_first()
    {
        var jan10 = new DateOnly(2027, 1, 10);
        Assert.Equal(1, PlanningRules.Sourcing.Initial(CutSourcing([Candidate(V1Id, "A", 1m, jan10, true), Candidate(V2Id, "B", 99m, jan10, true)], [null, 60m])).Candidate);
        Assert.Equal(1, PlanningRules.Sourcing.Initial(CutSourcing([Candidate(V1Id, "A", 1m, Dec(28), false), Candidate(V2Id, "B", 99m, Dec(14), false)], [40m, 60m])).Candidate);
        Assert.Equal(0, PlanningRules.Sourcing.Initial(CutSourcing([Candidate(V1Id, "A", 99m, Dec(14), false), Candidate(V2Id, "B", 1m, Dec(14), false)], [40m, 60m])).Candidate);
    }

    [Fact]
    public void Sourcing_with_Cut_built_in_equals_the_spec_reference_on_random_candidates()
    {
        // [INVARIANT] PX3-3's keys: on time by cut cost per unit (unknown last), else arrival then cut cost; then lead time,
        // vendor name upper-cased, vendor id, valid-from. The built-in never declines with candidates.
        for (var seed = 1; seed <= Iterations; seed++)
        {
            var random = new Random(seed);
            T Pick<T>(params T[] values) => values[random.Next(values.Length)];
            var n = random.Next(1, 6);
            var candidates = Enumerable.Range(0, n).Select(_ =>
            {
                var arrival = Dec(Pick(14, 20, 28));
                return Candidate(Pick(V1Id, V2Id), Pick("Tarnija OÜ", "TARNIJA OÜ", "Supplier Inc"), Pick(15m, 16.5m), arrival, random.Next(2) == 0, Pick(7, 21), Dec(Pick(1, 5)));
            }).ToArray();
            var cpu = Enumerable.Range(0, n).Select(_ => Pick<decimal?>(null, 48m, 52.5m, 52.5m)).ToArray();
            var request = CutSourcing(candidates, cpu);

            var expected = Reference.SourcingWithCut(request.Candidates, cpu);
            Assert.True(expected == PlanningRules.Sourcing.Initial(request).Candidate, $"Seed {seed}: expected {expected}, got {PlanningRules.Sourcing.Initial(request).Candidate}.");
            Assert.Null(PlanningRules.Sourcing.Check(request, new SourcingChoice(expected)));
        }
    }

    // ==== planning.lot-size with Cut (PX3-7, PX56) ===========================================================================

    private static LotSizeRequest CutLot(decimal served, CutSupplySize cut, decimal minimum = 0m, decimal multiple = 0m, decimal? outputPerBatch = null, ProposalKind kind = ProposalKind.Purchase) =>
        new LotSizeRequest(Co, Plant, Coil1000, kind, "P-1", kind == ProposalKind.Purchase ? V1Id : null, kind == ProposalKind.Production ? "1" : null, Dec(20), new DateOnly(2027, 1, 10), served, minimum, multiple, false, outputPerBatch)
            with { Cut = cut };

    [Theory]
    [InlineData("30", "30", "3", "10", "30", "30", "30")] // PX49: MRP54's P-1
    [InlineData("15", "60", "3", "5", "60", "60", "60")] // MRP55: 15 m → one coil of 60
    [InlineData("42", "30", "2.1", "20", "0", "0", "60")] // Minor 2: 20 batches of 2.1 m, 14 a coil → two coils
    [InlineData("12.5", "24", "2.5", "5", "0", "0", "24")] // PE31(e)'s COIL-1250 purchase
    [InlineData("45", "30", "3", "15", "30", "30", "60")] // MRP53's P-6: 45 m → 60
    [InlineData("5", null, "2.5", "2", "0", "0", "5")] // no coil length: Served
    [InlineData("5", "2", "2.5", "2", "0", "0", "5")] // ⌊2 ÷ 2.5⌋ = 0: Served
    [InlineData("15", "60", "3", "5", "100", "0", "100")] // raised to the minimum
    [InlineData("15", "60", "3", "5", "0", "50", "100")] // then up to a whole multiple
    public void Lot_size_built_in_at_creation_sizes_in_whole_coils_then_minimum_and_multiple(string served, string? coil, string ell, string batches, string minimum, string multiple, string expected)
    {
        var request = CutLot(D(served), new CutSupplySize(coil is null ? null : D(coil), D(ell), D(batches), null), D(minimum), D(multiple));

        Assert.Equal(new LotSize(D(expected), null), PlanningRules.LotSizing.Initial(request));
        Assert.Null(PlanningRules.LotSizing.Check(request, PlanningRules.LotSizing.Initial(request)));
    }

    [Theory]
    [InlineData("110", "100", "100", "200")] // PE32(o): 110 m in whole coils of 100
    [InlineData("70", "60", "120", "120")] // PX56's built-in: ⌈70 ÷ 60⌉ × 60 = 120
    [InlineData("50", null, "120", "120")] // below the floor: the floor
    [InlineData("130", "60", "120", "180")]
    public void Lot_size_built_in_on_a_resize_never_shrinks_below_the_floor(string served, string? coil, string floor, string expected)
    {
        var request = CutLot(D(served), new CutSupplySize(coil is null ? null : D(coil), null, null, D(floor)));

        Assert.Equal(new LotSize(D(expected), null), PlanningRules.LotSizing.Initial(request));
    }

    [Fact]
    public void Lot_size_built_in_on_a_resize_below_the_floor_sizes_again_from_the_floor()
    {
        // PXE39 (M2): Served 100 with minimum 60 and multiple 24 sizes to 120, below the floor 167; sized again from 167:
        // up to a whole multiple of 24, 168 (not the bare floor). A co-product material: from the floor 200 with multiple
        // 60 and 25 per batch, 240 → 10 batches, 250 (PX106b's numbers).
        Assert.Equal(new LotSize(168m, null), PlanningRules.LotSizing.Initial(CutLot(100m, new CutSupplySize(null, null, null, 167m), 60m, 24m)));
        Assert.Equal(
            new LotSize(250m, 10m),
            PlanningRules.LotSizing.Initial(CutLot(115m, new CutSupplySize(60m, null, null, 200m), 0m, 60m, outputPerBatch: 25m, kind: ProposalKind.Production)));
    }

    [Fact]
    public void Lot_size_built_in_for_a_produced_co_product_material_sizes_whole_batches_and_keeps_the_floors_batches()
    {
        // OutputPerBatch set: Batches = ⌈q ÷ n⌉ and q = Batches × n. Creation: one coil of 30 → 30 with n 4 → 8 batches, 32.
        var create = CutLot(4.2m, new CutSupplySize(30m, 2.1m, 2m, null), outputPerBatch: 4m, kind: ProposalKind.Production);
        Assert.Equal(new LotSize(32m, 8m), PlanningRules.LotSizing.Initial(create));

        // Resize below the floor (32, 8 batches): the floor with its batches.
        var resize = CutLot(10m, new CutSupplySize(null, null, null, 32m), outputPerBatch: 4m, kind: ProposalKind.Production);
        Assert.Equal(new LotSize(32m, 8m), PlanningRules.LotSizing.Initial(resize));
    }

    [Fact]
    public void PX56_an_answer_below_the_floor_that_covers_what_is_served_passes_the_check()
    {
        // [SCENARIO] PX56 (PXE38, ruling M1): a purchase, Served 70, no minimum or multiple, Cut (CoilLength 60, Floor 120),
        // answer 100. The check has no floor rule; the planner clamps to the floor (unreachable in a plan: a resize is asked
        // only when the join is more than the supply has left, so Served > Floor there; see the X3 test report).
        var request = CutLot(70m, new CutSupplySize(60m, null, null, 120m));

        Assert.Null(PlanningRules.LotSizing.Check(request, new LotSize(100m, null)));
        Assert.Equal(new LotSize(120m, null), PlanningRules.LotSizing.Initial(request));
        Assert.Null(PlanningRules.LotSizing.Check(request, new LotSize(120m, null)));
    }

    [Fact]
    public void PX56_edge_an_answer_below_what_is_served_is_still_refused()
    {
        // X1's "must cover" still applies on a resize.
        var request = CutLot(70m, new CutSupplySize(60m, null, null, 120m));

        Assert.Equal("The quantity must cover the 70 the proposal serves.", PlanningRules.LotSizing.Check(request, new LotSize(60m, null)));
    }

    [Fact]
    public void Lot_size_without_Cut_is_X1s_and_a_creation_answer_below_whole_coils_is_valid()
    {
        // PX54: toy.exact answers Served below the whole coils; at creation there is no floor, so the check passes.
        var request = CutLot(15m, new CutSupplySize(60m, 3m, 5m, null), 60m, 60m);
        Assert.Null(PlanningRules.LotSizing.Check(request, new LotSize(15m, null)));
        Assert.Equal(new LotSize(60m, null), PlanningRules.LotSizing.Initial(new LotSizeRequest(Co, Plant, Coil1000, ProposalKind.Purchase, "P-1", V1Id, null, Dec(20), Dec(27), 59m, 30m, 30m, false, null)));
    }

    [Fact]
    public void Lot_size_built_in_with_Cut_equals_the_spec_reference_on_random_requests()
    {
        // [INVARIANT] PX3-7's built-in, creation and resize, against the reference from the spec text (PXE39: a resize below
        // the floor is sized again from the floor); its answer always passes the check and is never below the floor.
        for (var seed = 1; seed <= Iterations; seed++)
        {
            var random = new Random(seed);
            T Pick<T>(params T[] values) => values[random.Next(values.Length)];
            var ell = Pick(0.7m, 2.1m, 3m);
            var resize = random.Next(2) == 0;
            decimal? coil = Pick<decimal?>(null, 2m, 24m, 30m, 60m);
            decimal? opb = random.Next(4) == 0 ? Pick(2m, 4m) : null;
            var batches = (decimal)random.Next(1, 30);
            var served = resize ? (decimal)random.Next(1, 200) : batches * ell;
            // A floor is a quantity the supply already has: whole batches of a co-product supply.
            decimal? floor = resize ? (opb is { } per ? random.Next(1, 50) * per : random.Next(1, 200)) : null;
            var cut = resize ? new CutSupplySize(coil, null, null, floor) : new CutSupplySize(coil, ell, batches, null);
            var request = CutLot(served, cut, Pick(0m, 30m, 60m), Pick(0m, 24m, 30m), opb, opb is null ? ProposalKind.Purchase : ProposalKind.Production);

            var expected = Reference.CutLotSize(request.Served, cut, request.MinimumQuantity, request.OrderMultiple, opb);
            var actual = PlanningRules.LotSizing.Initial(request);
            Assert.True(expected == actual, $"Seed {seed}: {request} expected {expected}, got {actual}.");
            Assert.Null(PlanningRules.LotSizing.Check(request, actual));
            Assert.True(floor is null || actual.Quantity >= floor, $"Seed {seed}: {actual} below the floor {floor}.");
        }
    }

    private static decimal D(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);

    /// <summary>The spec's rules written out independently of the implementation (docs/specs/planning-extensions.md X3).</summary>
    internal static class Reference
    {
        /// <summary>Number order of a document number: its prefix (ordinal), then its trailing number, then ordinal.</summary>
        public static int CompareNumbers(string? a, string? b)
        {
            static (string Prefix, long Number) Split(string s)
            {
                var i = s.Length;
                while (i > 0 && char.IsAsciiDigit(s[i - 1]))
                {
                    i--;
                }

                return (s[..i], i < s.Length && s.Length - i <= 18 ? long.Parse(s[i..], CultureInfo.InvariantCulture) : -1);
            }

            var (pa, na) = Split(a ?? "");
            var (pb, nb) = Split(b ?? "");
            var c = string.CompareOrdinal(pa, pb);
            if (c != 0)
            {
                return c;
            }

            c = na.CompareTo(nb);
            return c != 0 ? c : string.CompareOrdinal(a, b);
        }

        private static int Unknown(decimal? x) => x is null ? 1 : 0;

        /// <summary>Stage coils, keys 1–8 of "Built-in".</summary>
        public static IReadOnlyList<int> CoilsOrder(CutCandidateOrderRequest request)
        {
            var c = request.Candidates;
            var indexes = Enumerable.Range(0, c.Count).ToList();
            indexes.Sort((i, j) =>
            {
                CutCandidateEntry a = c[i], b = c[j];
                var r = ((int)a.Class).CompareTo((int)b.Class);
                if (r == 0 && a.Class == LotClass.Incoming)
                {
                    r = Nullable.Compare(a.AvailableOn, b.AvailableOn);
                    if (r == 0)
                    {
                        r = (a.Source == CutSourceKind.OwnReceipt ? 0 : 1).CompareTo(b.Source == CutSourceKind.OwnReceipt ? 0 : 1);
                    }
                }

                if (r == 0)
                {
                    r = Unknown(a.CostPerUnit).CompareTo(Unknown(b.CostPerUnit));
                }

                if (r == 0)
                {
                    r = Nullable.Compare(a.CostPerUnit, b.CostPerUnit);
                }

                if (r == 0)
                {
                    r = Nullable.Compare(a.AvailableLength, b.AvailableLength);
                }

                if (r == 0)
                {
                    r = string.CompareOrdinal(a.Alternative ?? "", b.Alternative ?? "");
                }

                if (r == 0)
                {
                    r = string.CompareOrdinal(a.InputItemNo ?? "", b.InputItemNo ?? "");
                }

                if (r == 0 && a.Source == CutSourceKind.OwnReceipt && b.Source == CutSourceKind.OwnReceipt)
                {
                    r = CompareNumbers(a.OrderNo, b.OrderNo);
                    if (r == 0)
                    {
                        r = a.LineNo.CompareTo(b.LineNo);
                    }
                }
                else if (r == 0 && a.Source == b.Source)
                {
                    r = a.Source switch
                    {
                        CutSourceKind.Lot => string.CompareOrdinal(a.Lot, b.Lot),
                        CutSourceKind.Receipt => CompareNumbers(a.OrderNo, b.OrderNo) is var o && o != 0 ? o : a.LineNo.CompareTo(b.LineNo),
                        CutSourceKind.PlannedSupply => CompareNumbers(a.ProposalId, b.ProposalId),
                        _ => 0,
                    };
                    if (r == 0)
                    {
                        r = a.Coil.CompareTo(b.Coil);
                    }
                }

                return r != 0 ? r : i.CompareTo(j);
            });
            return indexes;
        }

        /// <summary>Stage new-supply: Supply's ranking.</summary>
        public static IReadOnlyList<int> NewSupplyOrder(CutCandidateOrderRequest request)
        {
            var c = request.Candidates;
            var anyOnTime = c.Any(x => x.Offer!.OnTime);
            var indexes = Enumerable.Range(0, c.Count).ToList();
            indexes.Sort((i, j) =>
            {
                CutCandidateEntry a = c[i], b = c[j];
                CutSupplyOffer oa = a.Offer!, ob = b.Offer!;
                var groupA = anyOnTime && oa.OnTime ? 0 : 1;
                var groupB = anyOnTime && ob.OnTime ? 0 : 1;
                var r = groupA.CompareTo(groupB);
                if (r == 0 && groupA == 1)
                {
                    r = oa.Arrival.CompareTo(ob.Arrival);
                }

                if (r == 0)
                {
                    r = Unknown(a.CostPerUnit).CompareTo(Unknown(b.CostPerUnit));
                }

                if (r == 0)
                {
                    r = Nullable.Compare(a.CostPerUnit, b.CostPerUnit);
                }

                if (r == 0)
                {
                    r = oa.LeadTimeDays.CompareTo(ob.LeadTimeDays);
                }

                if (r == 0)
                {
                    r = (a.Source == CutSourceKind.NewPurchase ? 0 : 1).CompareTo(b.Source == CutSourceKind.NewPurchase ? 0 : 1);
                }

                if (r == 0)
                {
                    r = string.CompareOrdinal((oa.VendorName ?? "").ToUpperInvariant(), (ob.VendorName ?? "").ToUpperInvariant());
                }

                if (r == 0)
                {
                    r = string.CompareOrdinal(oa.VendorId?.ToString("D") ?? "", ob.VendorId?.ToString("D") ?? "");
                }

                if (r == 0)
                {
                    r = Nullable.Compare(oa.ValidFrom, ob.ValidFrom);
                }

                if (r == 0)
                {
                    r = string.CompareOrdinal(a.Alternative ?? "", b.Alternative ?? "");
                }

                return r != 0 ? r : i.CompareTo(j);
            });
            return indexes;
        }

        /// <summary>PX3-3's built-in with Cut.</summary>
        public static int? SourcingWithCut(IReadOnlyList<SourcingCandidate> candidates, IReadOnlyList<decimal?> cpu)
        {
            if (candidates.Count == 0)
            {
                return null;
            }

            var anyOnTime = candidates.Any(c => c.OnTime);
            var pool = Enumerable.Range(0, candidates.Count).Where(i => !anyOnTime || candidates[i].OnTime).ToList();
            pool.Sort((i, j) =>
            {
                SourcingCandidate a = candidates[i], b = candidates[j];
                var r = anyOnTime ? 0 : a.Arrival.CompareTo(b.Arrival);
                if (r == 0)
                {
                    r = Unknown(cpu[i]).CompareTo(Unknown(cpu[j]));
                }

                if (r == 0)
                {
                    r = Nullable.Compare(cpu[i], cpu[j]);
                }

                if (r == 0)
                {
                    r = a.LeadTimeDays.CompareTo(b.LeadTimeDays);
                }

                if (r == 0)
                {
                    r = string.CompareOrdinal(a.VendorName.ToUpperInvariant(), b.VendorName.ToUpperInvariant());
                }

                if (r == 0)
                {
                    r = string.CompareOrdinal(a.VendorId.ToString("D"), b.VendorId.ToString("D"));
                }

                if (r == 0)
                {
                    r = a.ValidFrom.CompareTo(b.ValidFrom);
                }

                return r != 0 ? r : i.CompareTo(j);
            });
            return pool[0];
        }

        /// <summary>PX3-7's built-in with Cut (creation when Floor is null, else a resize).</summary>
        public static LotSize CutLotSize(decimal served, CutSupplySize cut, decimal minimum, decimal multiple, decimal? outputPerBatch)
        {
            decimal q;
            if (cut.Floor is null)
            {
                q = cut.CoilLength is { } coil && cut.PieceLength is { } ell && decimal.Floor(coil / ell) > 0m
                    ? decimal.Ceiling(cut.CutBatches!.Value / decimal.Floor(coil / ell)) * coil
                    : served;
            }
            else
            {
                q = cut.CoilLength is { } coil ? decimal.Ceiling(served / coil) * coil : served;
            }

            q = Math.Max(q, minimum);
            if (multiple > 0m)
            {
                q = decimal.Ceiling(q / multiple) * multiple;
            }

            decimal? batches = null;
            if (outputPerBatch is { } n)
            {
                batches = decimal.Ceiling(q / n);
                q = batches.Value * n;
            }

            // PXE39 (M2): below the floor, size again from the floor: minimum, multiple, whole batches.
            if (cut.Floor is { } floor && q < floor)
            {
                return CutLotSize(floor, cut with { Floor = null, CoilLength = null, PieceLength = null }, minimum, multiple, outputPerBatch);
            }

            return new LotSize(q, batches);
        }
    }
}
