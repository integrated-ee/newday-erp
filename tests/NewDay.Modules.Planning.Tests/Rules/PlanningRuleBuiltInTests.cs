using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Modules.Planning.Tests.Rules;

/// <summary>
/// docs/specs/planning-extensions.md "The slots": each slot's built-in rule (its <c>initial</c> function, exactly today's
/// code) and its check, as pure functions with no kernel. Every built-in is compared with an independent reference
/// written from the spec's wording, over random requests (property), and every check message the spec words is pinned.
/// Decision 2: a rule answers with an index, a permutation or a bounded quantity; the built-in always passes its own check.
/// </summary>
public sealed class PlanningRuleBuiltInTests
{
    private const long Iterations = 300;

    private static readonly CompanyId Co = TestContexts.Default.Company;

    private static readonly DateOnly AsOf = new(2026, 12, 7);

    private static DateOnly D(int day) => AsOf.AddDays(day - 7);

    private static Gen<T> Pick<T>(params T[] values) => Gen.Int[0, values.Length - 1].Select(i => values[i]);

    // ==== the slots ====================================================================================================

    [Fact]
    public void The_four_slots_have_the_spec_names_and_are_chained()
    {
        Assert.Equal(["planning.sourcing-choice", "planning.demand-order", "planning.supply-order", "planning.lot-size", "planning.cut-candidate-order", "planning.draft-order-join"], PlanningRules.Slots);
        Assert.Equal(PlanningRules.SourcingChoiceSlot, PlanningRules.Sourcing.Name);
        Assert.Equal(PlanningRules.DemandOrderSlot, PlanningRules.Demands.Name);
        Assert.Equal(PlanningRules.SupplyOrderSlot, PlanningRules.Supplies.Name);
        Assert.Equal(PlanningRules.LotSizeSlot, PlanningRules.LotSizing.Name);
        Assert.All(new[] { PlanningRules.Sourcing.Mode, PlanningRules.Demands.Mode, PlanningRules.Supplies.Mode, PlanningRules.LotSizing.Mode }, m => Assert.Equal(SlotMode.Chained, m));
    }

    [Theory]
    [InlineData(typeof(SourcingChoiceRequest), "planning.sourcing-choice-request")]
    [InlineData(typeof(SourcingChoice), "planning.sourcing-choice-result")]
    [InlineData(typeof(DemandOrderRequest), "planning.demand-order-request")]
    [InlineData(typeof(DemandOrder), "planning.demand-order-result")]
    [InlineData(typeof(SupplyOrderRequest), "planning.supply-order-request")]
    [InlineData(typeof(SupplyOrder), "planning.supply-order-result")]
    [InlineData(typeof(LotSizeRequest), "planning.lot-size-request")]
    [InlineData(typeof(LotSize), "planning.lot-size-result")]
    public void Each_request_and_result_carries_its_contract_name(Type type, string name)
    {
        // Decision 3 and rule-bindings decision 17.
        Assert.Equal(name, ContractNameAttribute.Of(type));
        Assert.True(type.IsSealed, $"{type.Name} must be a sealed record.");
    }

    // ==== planning.sourcing-choice =======================================================================================

    private static readonly Guid VA = new("00000000-0000-4000-8000-00000000000a");
    private static readonly Guid VB = new("00000000-0000-4000-8000-00000000000b");
    private static readonly Guid VC = new("00000000-0000-4000-8000-00000000000c");

    private static SourcingCandidate Cand(Guid vendor, string name, decimal cost, int lead, int arrivalDay, bool onTime, int validFromDay = 1) =>
        new(vendor, name, new DateOnly(2026, 12, validFromDay), "EUR", cost, lead, 0m, 0m, D(arrivalDay).AddDays(-lead), D(arrivalDay), onTime, cost);

    private static SourcingChoiceRequest Sourcing(params SourcingCandidate[] candidates) => new(Co, "PLANT", "ITEM", AsOf, D(20), candidates);

    private static int? Choose(SourcingChoiceRequest request) => PlanningRules.Sourcing.Initial(request).Candidate;

    [Fact]
    public void Sourcing_built_in_without_candidates_is_null()
    {
        Assert.Null(Choose(Sourcing()));
    }

    [Fact]
    public void Sourcing_built_in_takes_the_cheapest_on_time_candidate_over_a_cheaper_late_one()
    {
        // MRP23: V1 on time at 16.50 against V2 late; MRP30: both on time, the cheaper wins.
        var request = Sourcing(Cand(VA, "A", 10m, 21, 28, onTime: false), Cand(VB, "B", 16.5m, 7, 20, onTime: true), Cand(VC, "C", 15m, 7, 19, onTime: true));

        Assert.Equal(2, Choose(request));
    }

    [Fact]
    public void Sourcing_built_in_when_none_is_on_time_takes_the_earliest_arrival_then_the_cost()
    {
        // MRP33: V1 arrives 14 Dec, V2 28 Dec: V1 although dearer.
        var request = Sourcing(Cand(VA, "A", 15m, 21, 28, onTime: false), Cand(VB, "B", 16.5m, 7, 14, onTime: false), Cand(VC, "C", 16m, 7, 14, onTime: false));

        Assert.Equal(2, Choose(request));
    }

    [Fact]
    public void Sourcing_built_in_breaks_ties_by_lead_time_then_upper_cased_name_then_vendor_id_then_valid_from()
    {
        // Lead time first.
        Assert.Equal(1, Choose(Sourcing(Cand(VA, "A", 10m, 9, 18, true), Cand(VB, "B", 10m, 5, 18, true))));

        // Then the name upper-cased, ordinal: "alpha" → "ALPHA" < "BETA".
        Assert.Equal(1, Choose(Sourcing(Cand(VA, "beta", 10m, 5, 18, true), Cand(VB, "alpha", 10m, 5, 18, true))));

        // Then the vendor id (D, ordinal) when the names are equal ignoring case.
        Assert.Equal(0, Choose(Sourcing(Cand(VA, "Same", 10m, 5, 18, true), Cand(VB, "SAME", 10m, 5, 18, true))));

        // Then validFrom for two versions of one vendor.
        Assert.Equal(1, Choose(Sourcing(Cand(VA, "A", 10m, 5, 18, true, validFromDay: 3), Cand(VA, "A", 10m, 5, 18, true, validFromDay: 2))));
    }

    [Fact]
    public void Sourcing_check_accepts_null_and_every_candidate_index()
    {
        var request = Sourcing(Cand(VA, "A", 1m, 1, 10, true), Cand(VB, "B", 2m, 1, 10, true));

        Assert.Null(PlanningRules.Sourcing.Check(request, new SourcingChoice(null)));
        Assert.Null(PlanningRules.Sourcing.Check(request, new SourcingChoice(0)));
        Assert.Null(PlanningRules.Sourcing.Check(request, new SourcingChoice(1)));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void Sourcing_check_refuses_an_index_outside_the_candidates(int index)
    {
        // PX8's text.
        var request = Sourcing(Cand(VA, "A", 1m, 1, 10, true), Cand(VB, "B", 2m, 1, 10, true));

        Assert.Equal("The choice must be one of the 2 candidates.", PlanningRules.Sourcing.Check(request, new SourcingChoice(index)));
    }

    [Fact]
    public void Sourcing_check_with_no_candidates_accepts_only_null()
    {
        Assert.Null(PlanningRules.Sourcing.Check(Sourcing(), new SourcingChoice(null)));
        Assert.Equal("The choice must be one of the 0 candidates.", PlanningRules.Sourcing.Check(Sourcing(), new SourcingChoice(0)));
    }

    private static readonly Guid[] Vendors = [VA, VB, VC];

    private static readonly Gen<SourcingCandidate> GenCandidate =
        from vendor in Gen.Int[0, 2]
        from name in Pick("acme", "ACME", "Beta", "beta", "Zed")
        from cost in Gen.Int[1, 6]
        from lead in Gen.Int[1, 4]
        from arrival in Gen.Int[10, 14]
        from onTime in Gen.Bool
        from validFrom in Gen.Int[1, 3]
        select Cand(Vendors[vendor], name, cost, lead, arrival, onTime, validFrom);

    /// <summary>The spec's built-in sourcing choice, written from its wording.</summary>
    private static int? ReferenceChoice(SourcingChoiceRequest r)
    {
        if (r.Candidates.Count == 0)
        {
            return null;
        }

        var indexed = r.Candidates.Select((c, i) => (c, i)).ToList();
        var onTime = indexed.Where(x => x.c.OnTime).ToList();
        var ordered = onTime.Count > 0
            ? onTime.OrderBy(x => x.c.Cost)
            : indexed.OrderBy(x => x.c.Arrival).ThenBy(x => x.c.Cost);
        return ordered
            .ThenBy(x => x.c.LeadTimeDays)
            .ThenBy(x => x.c.VendorName.ToUpperInvariant(), StringComparer.Ordinal)
            .ThenBy(x => x.c.VendorId.ToString("D"), StringComparer.Ordinal)
            .ThenBy(x => x.c.ValidFrom)
            .ThenBy(x => x.i)
            .First().i;
    }

    /// <summary>The canonical order of candidates: vendor id (D, ordinal), then validFrom.</summary>
    private static SourcingCandidate[] Canonical(IEnumerable<SourcingCandidate> candidates) =>
        [.. candidates.DistinctBy(c => (c.VendorId, c.ValidFrom)).OrderBy(c => c.VendorId.ToString("D"), StringComparer.Ordinal).ThenBy(c => c.ValidFrom)];

    [Fact]
    public void Property_sourcing_built_in_equals_the_spec_and_passes_its_check()
    {
        GenCandidate.Array[0, 6].Sample(
            candidates =>
            {
                var request = Sourcing(Canonical(candidates));
                var built = PlanningRules.Sourcing.Initial(request);
                Assert.Equal(ReferenceChoice(request), built.Candidate);
                Assert.Null(PlanningRules.Sourcing.Check(request, built));
            },
            iter: Iterations);
    }

    // ==== planning.demand-order ===========================================================================================

    private static DemandEntry Demand(RequirementKind kind, string? document, int line, int day, decimal quantity = 1m, bool pastDue = false) =>
        new(kind, document, line, D(day), pastDue, quantity);

    private static DemandOrderRequest Demands(PlanningPhase phase, params DemandEntry[] demands) => new(Co, "PLANT", "ITEM", AsOf, phase, demands);

    private static int[] Order(DemandOrderRequest request) => [.. PlanningRules.Demands.Initial(request).Order];

    [Fact]
    public void PX15_the_built_in_answer_to_MRP23s_firm_request_is_2_0_1()
    {
        // [SCENARIO] PX15 (pure): the canonical entries of MRP23's Firm request for COIL-1000; the built-in orders by date.
        var request = Demands(
            PlanningPhase.Firm,
            Demand(RequirementKind.ProductionComponent, "MO-2", 1, 8, 6m),
            Demand(RequirementKind.SalesLine, "SO-3", 1, 20, 80m),
            Demand(RequirementKind.SafetyStock, null, 0, 7, 40m));

        Assert.Equal([2, 0, 1], Order(request));
    }

    [Fact]
    public void Demand_built_in_orders_by_date_then_kind_rank_then_document_number_in_number_order_then_line()
    {
        // MRP13: on one date production components (rank 1) before sales lines (rank 2), and SO-2 before SO-10.
        var request = Demands(
            PlanningPhase.Firm,
            Demand(RequirementKind.ProductionComponent, "MO-3", 1, 9),
            Demand(RequirementKind.SalesLine, "SO-1", 1, 14),
            Demand(RequirementKind.SalesLine, "SO-10", 1, 9),
            Demand(RequirementKind.SalesLine, "SO-2", 2, 9),
            Demand(RequirementKind.SalesLine, "SO-2", 1, 9),
            Demand(RequirementKind.SafetyStock, null, 0, 7));

        Assert.Equal([5, 0, 4, 3, 2, 1], Order(request));
    }

    [Fact]
    public void Demand_check_accepts_a_permutation_and_refuses_anything_else()
    {
        // PX16's text.
        var request = Demands(PlanningPhase.Net, Demand(RequirementKind.SalesLine, "SO-1", 1, 9), Demand(RequirementKind.SalesLine, "SO-2", 1, 9), Demand(RequirementKind.SafetyStock, null, 0, 7));
        const string problem = "The order must list each of the 3 demands exactly once.";

        Assert.Null(PlanningRules.Demands.Check(request, new DemandOrder([2, 0, 1])));
        Assert.Equal(problem, PlanningRules.Demands.Check(request, new DemandOrder([2, 0, 2])));
        Assert.Equal(problem, PlanningRules.Demands.Check(request, new DemandOrder([2, 0])));
        Assert.Equal(problem, PlanningRules.Demands.Check(request, new DemandOrder([2, 0, 1, 1])));
        Assert.Equal(problem, PlanningRules.Demands.Check(request, new DemandOrder([0, 1, 3])));
        Assert.Equal(problem, PlanningRules.Demands.Check(request, new DemandOrder([0, -1, 1])));
    }

    private static readonly (RequirementKind Kind, string Prefix)[] Kinds =
    [
        (RequirementKind.ProductionComponent, "MO-"), (RequirementKind.SalesLine, "SO-"), (RequirementKind.PlannedComponent, "P-"),
    ];

    private static readonly Gen<DemandEntry> GenDemand =
        from kind in Gen.Int[0, 2]
        from number in Gen.Int[1, 120]
        from line in Gen.Int[1, 3]
        from day in Gen.Int[7, 12]
        from quantity in Gen.Int[1, 50]
        select Demand(Kinds[kind].Kind, Kinds[kind].Prefix + number.ToString(CultureInfo.InvariantCulture), line, day, quantity);

    private static int Rank(RequirementKind kind) => kind switch
    {
        RequirementKind.ProductionComponent => 1,
        RequirementKind.SalesLine => 2,
        RequirementKind.PlannedComponent => 3,
        _ => 4,
    };

    private static int NumberOf(string? document) =>
        document is null ? -1 : int.Parse(document[(document.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture);

    /// <summary>The canonical order of demands: kind rank, document (ordinal; null first), line, date.</summary>
    private static DemandEntry[] CanonicalDemands(IEnumerable<DemandEntry> demands) =>
        [.. demands.DistinctBy(d => (d.Kind, d.Document, d.LineNo))
            .OrderBy(d => Rank(d.Kind)).ThenBy(d => d.Document, StringComparer.Ordinal).ThenBy(d => d.LineNo).ThenBy(d => d.Date)];

    [Fact]
    public void Property_demand_built_in_equals_the_spec_and_is_a_permutation()
    {
        Gen.Select(GenDemand.Array[0, 8], Gen.Bool).Sample(
            (demands, withSafety) =>
            {
                var entries = CanonicalDemands(demands).ToList();
                if (withSafety)
                {
                    entries.Add(Demand(RequirementKind.SafetyStock, null, 0, 7));
                }

                var request = Demands(PlanningPhase.Firm, [.. entries]);
                var expected = entries.Select((d, i) => (d, i))
                    .OrderBy(x => x.d.Date).ThenBy(x => Rank(x.d.Kind)).ThenBy(x => NumberOf(x.d.Document)).ThenBy(x => x.d.LineNo)
                    .Select(x => x.i).ToArray();
                var built = PlanningRules.Demands.Initial(request);
                Assert.Equal(expected, built.Order);
                Assert.Null(PlanningRules.Demands.Check(request, built));
            },
            iter: Iterations);
    }

    // ==== planning.supply-order ===========================================================================================

    private static SupplyEntry Stock(string? lot, string? serial, int? expiryDay, decimal quantity = 1m) =>
        new(CoverageSource.Stock, lot, serial, expiryDay is { } e ? D(e) : null, null, 0, null, quantity);

    private static SupplyEntry Incoming(string order, int line, int day, decimal quantity = 1m) =>
        new(CoverageSource.Incoming, null, null, null, order, line, D(day), quantity);

    private static SupplyOrderRequest Supplies(params SupplyEntry[] supplies) => new(Co, "PLANT", "ITEM", AsOf, supplies);

    [Fact]
    public void Supply_built_in_takes_lots_with_an_expiry_first_then_by_key_then_the_receipts_by_date_and_number()
    {
        // Canonical: stock by lot (null first) then serial; incoming by order number (ordinal), then line.
        var request = Supplies(
            Stock("K-22", null, null, 30m),
            Stock("K-23", null, 20, 7m),
            Stock("L-1", null, 15, 2m),
            Incoming("PO-10", 1, 9),
            Incoming("PO-2", 1, 16),
            Incoming("PO-9", 1, 9));

        // L-1 (expires 15th), K-23 (20th), K-22 (no expiry); then PO-9 and PO-10 on the 9th (number order), PO-2 on the 16th.
        Assert.Equal([2, 1, 0, 5, 3, 4], PlanningRules.Supplies.Initial(request).Order);
    }

    [Fact]
    public void Supply_built_in_orders_serials_by_serial_when_they_have_no_lot()
    {
        // The key is the lot, or the serial when there is no lot; the final serial tie-break makes the order total (minor 5).
        var request = Supplies(Stock(null, "D-1", null), Stock(null, "D-2", null), Stock("LOT", "S-2", null), Stock("LOT", "S-1", null));

        Assert.Equal([0, 1, 3, 2], PlanningRules.Supplies.Initial(request).Order);
    }

    [Fact]
    public void Supply_check_accepts_a_permutation_and_refuses_anything_else()
    {
        // PX18's rule: "… each of the n supplies exactly once."
        var request = Supplies(Stock("K-22", null, null), Stock("K-23", null, null), Incoming("PO-2", 1, 16));
        const string problem = "The order must list each of the 3 supplies exactly once.";

        Assert.Null(PlanningRules.Supplies.Check(request, new SupplyOrder([1, 0, 2])));
        Assert.Equal(problem, PlanningRules.Supplies.Check(request, new SupplyOrder([0, 1])));
        Assert.Equal(problem, PlanningRules.Supplies.Check(request, new SupplyOrder([0, 0, 2])));
        Assert.Equal(problem, PlanningRules.Supplies.Check(request, new SupplyOrder([0, 1, 2, 3])));
        Assert.Null(PlanningRules.Supplies.Check(Supplies(), new SupplyOrder([])));
    }

    private static readonly Gen<SupplyEntry> GenStock =
        from lot in Pick<string?>(null, "A", "B", "K-1", "K-10")
        from serial in Pick<string?>(null, "S-1", "S-2", "S-3")
        from expiry in Pick<int?>(null, 10, 12, 30)
        from quantity in Gen.Int[1, 20]
        select Stock(lot, serial, expiry, quantity);

    private static readonly Gen<SupplyEntry> GenIncoming =
        from number in Gen.Int[1, 30]
        from line in Gen.Int[1, 3]
        from day in Gen.Int[7, 20]
        select Incoming("PO-" + number.ToString(CultureInfo.InvariantCulture), line, day);

    [Fact]
    public void Property_supply_built_in_equals_the_spec_and_is_a_permutation()
    {
        Gen.Select(GenStock.Array[0, 6], GenIncoming.Array[0, 6]).Sample(
            (stock, incoming) =>
            {
                SupplyEntry[] lots = [.. stock.DistinctBy(s => (s.Lot, s.Serial)).OrderBy(s => s.Lot, StringComparer.Ordinal).ThenBy(s => s.Serial, StringComparer.Ordinal)];
                SupplyEntry[] receipts = [.. incoming.DistinctBy(s => (s.OrderNo, s.LineNo)).OrderBy(s => s.OrderNo, StringComparer.Ordinal).ThenBy(s => s.LineNo)];
                var request = Supplies([.. lots, .. receipts]);
                int[] expected =
                [
                    .. lots.Select((s, i) => (s, i))
                        .OrderBy(x => x.s.Expiry is null ? 1 : 0).ThenBy(x => x.s.Expiry)
                        .ThenBy(x => x.s.Lot ?? x.s.Serial, StringComparer.Ordinal).ThenBy(x => x.s.Serial, StringComparer.Ordinal)
                        .Select(x => x.i),
                    .. receipts.Select((s, i) => (s, i: i + lots.Length))
                        .OrderBy(x => x.s.Date).ThenBy(x => NumberOf(x.s.OrderNo)).ThenBy(x => x.s.LineNo)
                        .Select(x => x.i),
                ];
                var built = PlanningRules.Supplies.Initial(request);
                Assert.Equal(expected, built.Order);
                Assert.Null(PlanningRules.Supplies.Check(request, built));
            },
            iter: Iterations);
    }

    // ==== planning.lot-size ===============================================================================================

    private static LotSizeRequest Lot(decimal served, decimal minimum = 0m, decimal multiple = 0m, bool serial = false, decimal? outputPerBatch = null) =>
        new(Co, "PLANT", "ITEM", outputPerBatch is null ? ProposalKind.Purchase : ProposalKind.Production, "P-1", null, outputPerBatch is null ? null : "A", D(13), D(20), served, minimum, multiple, serial, outputPerBatch);

    [Theory]
    [InlineData(59, 30, 30, false, 60)] // MRP23
    [InlineData(19, 30, 30, false, 30)] // MRP30
    [InlineData(4, 10, 5, true, 10)] // MRP27
    [InlineData(4, 0, 0, true, 4)] // MRP10 DOOR
    [InlineData(39, 30, 30, false, 60)] // MRP36
    [InlineData(4.2, 0, 0, true, 5)] // serial: whole units
    [InlineData(10.5, 0, 4, false, 12)] // up to a whole multiple
    [InlineData(19, 0, 0, false, 19)] // MRP35
    public void Lot_size_built_in_raises_to_the_minimum_then_a_whole_multiple_then_whole_serials(double served, double minimum, double multiple, bool serial, double expected)
    {
        var size = PlanningRules.LotSizing.Initial(Lot((decimal)served, (decimal)minimum, (decimal)multiple, serial));

        Assert.Equal((decimal)expected, size.Quantity);
        Assert.Null(size.Batches);
    }

    [Theory]
    [InlineData(1, 2, 1, 2)] // MRP10 P-2 made for MO-1/1's 1
    [InlineData(5, 2, 3, 6)] // MRP10 P-2 joined: ⌈5 ÷ 2⌉ = 3
    [InlineData(3.2, 2, 2, 4)] // MRP14 P-3
    public void Lot_size_built_in_for_a_co_product_bom_is_whole_batches(double served, double perBatch, double batches, double quantity)
    {
        // The minimum and multiple do not apply to batches.
        var size = PlanningRules.LotSizing.Initial(Lot((decimal)served, minimum: 50m, multiple: 7m, outputPerBatch: (decimal)perBatch));

        Assert.Equal(((decimal)quantity, (decimal?)batches), (size.Quantity, size.Batches));
    }

    [Fact]
    public void Lot_size_check_refuses_less_than_served_with_PX20s_text()
    {
        Assert.Equal("The quantity must cover the 59 the proposal serves.", PlanningRules.LotSizing.Check(Lot(59m, 30m, 30m), new LotSize(58m, null)));
        Assert.Null(PlanningRules.LotSizing.Check(Lot(59m, 30m, 30m), new LotSize(59m, null)));
    }

    [Fact]
    public void Lot_size_check_bounds_the_quantity_at_1000_times_the_largest_of_served_minimum_multiple_and_the_built_in()
    {
        // PX21: 1000 × max(59, 30, 30, 60) = 60000.
        Assert.Null(PlanningRules.LotSizing.Check(Lot(59m, 30m, 30m), new LotSize(60000m, null)));
        Assert.Equal("The quantity may be at most 60000.", PlanningRules.LotSizing.Check(Lot(59m, 30m, 30m), new LotSize(60001m, null)));
        Assert.Equal("The quantity may be at most 60000.", PlanningRules.LotSizing.Check(Lot(59m, 30m, 30m), new LotSize(100_000_000_000_000_000_000m, null)));

        // The output per batch and the built-in count too: served 1, built-in 2 (1 batch of 2).
        Assert.Null(PlanningRules.LotSizing.Check(Lot(1m, outputPerBatch: 2m), new LotSize(2000m, 1000m)));
        Assert.Equal("The quantity may be at most 2000.", PlanningRules.LotSizing.Check(Lot(1m, outputPerBatch: 2m), new LotSize(2002m, 1001m)));
    }

    [Fact]
    public void Lot_size_check_bound_does_not_overflow_for_amounts_near_decimals_range()
    {
        // Erratum PXE3 (PX13b): 1000 × 5 × 10^28 is past decimal's range; the check must not throw (a throwing check would
        // be kernel.rule-result-invalid, RBE16) and the quantity is within any bound that cannot be represented.
        const decimal huge = 50_000_000_000_000_000_000_000_000_000m;

        Assert.Null(PlanningRules.LotSizing.Check(Lot(huge), new LotSize(huge, null)));
        Assert.Equal(huge, PlanningRules.LotSizing.Initial(Lot(huge)).Quantity);
    }

    [Fact]
    public void Lot_size_check_refuses_more_than_6_decimals_and_a_serial_quantity_that_is_not_whole()
    {
        Assert.Null(PlanningRules.LotSizing.Check(Lot(1m), new LotSize(1.123456m, null)));
        Assert.NotNull(PlanningRules.LotSizing.Check(Lot(1m), new LotSize(1.1234567m, null)));
        Assert.NotNull(PlanningRules.LotSizing.Check(Lot(4m, serial: true), new LotSize(4.5m, null)));
        Assert.Null(PlanningRules.LotSizing.Check(Lot(4m, serial: true), new LotSize(5m, null)));
    }

    [Fact]
    public void Lot_size_check_needs_whole_batches_of_at_least_one_that_make_the_quantity_for_a_co_product_bom()
    {
        var request = Lot(5m, outputPerBatch: 2m);

        Assert.Null(PlanningRules.LotSizing.Check(request, new LotSize(6m, 3m)));
        Assert.Null(PlanningRules.LotSizing.Check(request, new LotSize(8m, 4m)));
        Assert.NotNull(PlanningRules.LotSizing.Check(request, new LotSize(6m, 2.5m))); // PX22: not whole
        Assert.NotNull(PlanningRules.LotSizing.Check(request, new LotSize(6m, null)));
        Assert.NotNull(PlanningRules.LotSizing.Check(request, new LotSize(8m, 3m))); // quantity ≠ batches × output
        Assert.NotNull(PlanningRules.LotSizing.Check(Lot(0.5m, outputPerBatch: 2m), new LotSize(0m, 0m))); // < served first
        Assert.Contains("batch", PlanningRules.LotSizing.Check(request, new LotSize(6m, 2.5m)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Lot_size_check_refuses_batches_without_a_co_product_bom()
    {
        Assert.NotNull(PlanningRules.LotSizing.Check(Lot(59m, 30m, 30m), new LotSize(60m, 1m)));
    }

    [Fact]
    public void Lot_size_check_gives_the_first_problem_found()
    {
        // Short and with batches on a standard BOM: the cover problem comes first.
        Assert.Equal("The quantity must cover the 59 the proposal serves.", PlanningRules.LotSizing.Check(Lot(59m, 30m, 30m), new LotSize(58.1234567m, 1m)));
    }

    [Fact]
    public void Lot_size_check_does_not_check_the_minimum_or_multiple()
    {
        // "The minimum and multiple are not checked, because replacing them is the point of the rule" (PX19).
        Assert.Null(PlanningRules.LotSizing.Check(Lot(59m, 30m, 30m), new LotSize(59m, null)));
        Assert.Null(PlanningRules.LotSizing.Check(Lot(59m, 30m, 30m), new LotSize(61m, null)));
    }

    private static readonly Gen<LotSizeRequest> GenLot =
        from served in Gen.Int[1, 100_000]
        from scale in Pick(1m, 0.1m, 0.001m, 0.000001m)
        from minimum in Gen.Int[0, 100]
        from multiple in Gen.Int[0, 30]
        from serial in Gen.Bool
        from perBatch in Pick<decimal?>(null, null, 1m, 2m, 0.5m, 3.25m)
        select Lot(served * scale, minimum, multiple, serial && perBatch is null, perBatch);

    [Fact]
    public void Property_lot_size_built_in_equals_the_spec_and_passes_its_check()
    {
        GenLot.Sample(
            request =>
            {
                decimal quantity;
                decimal? batches = null;
                if (request.OutputPerBatch is { } perBatch)
                {
                    batches = Math.Ceiling(request.Served / perBatch);
                    quantity = batches.Value * perBatch;
                }
                else
                {
                    quantity = Math.Max(request.Served, request.MinimumQuantity);
                    if (request.OrderMultiple > 0m)
                    {
                        quantity = Math.Ceiling(quantity / request.OrderMultiple) * request.OrderMultiple;
                    }

                    if (request.Serial)
                    {
                        quantity = Math.Ceiling(quantity);
                    }
                }

                var built = PlanningRules.LotSizing.Initial(request);
                Assert.Equal((quantity, batches), (built.Quantity, built.Batches));
                Assert.Null(PlanningRules.LotSizing.Check(request, built));
            },
            iter: Iterations);
    }

    [Fact]
    public void Property_the_lot_size_check_never_throws_and_never_accepts_less_than_served()
    {
        // RBE16: a throwing check is kernel.rule-result-invalid; the checks must be total over any decimal result.
        var results = from q in Gen.Decimal from some in Gen.Bool from b in Gen.Decimal select new LotSize(q, some ? b : null);
        Gen.Select(GenLot, results).Sample(
            (request, result) =>
            {
                var problem = PlanningRules.LotSizing.Check(request, result);
                if (result.Quantity < request.Served)
                {
                    Assert.NotNull(problem);
                }
            },
            iter: Iterations);
    }
}
