using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Planning;

// Planning extensions X1 and X3 (docs/specs/planning-extensions.md, ADR 0041, #549): the six decision rules Planning
// declares, their built-in rules (the planner's code before each increment, moved) and their checks, and the two ways the
// planner asks them.

/// <summary>The phase of the plan a demand-order request is asked for (wire <c>firm</c>, <c>net</c>).</summary>
public enum PlanningPhase
{
    /// <summary>Phase 1: the item's firm demand.</summary>
    Firm,

    /// <summary>Phase 2: the item's remaining net requirements and its planned-component demand.</summary>
    Net,
}

/// <summary>The request of <c>planning.sourcing-choice</c>: which candidate covers a purchase need.</summary>
/// <param name="Company">The company planned.</param>
/// <param name="LocationCode">The location planned.</param>
/// <param name="ItemNo">The purchased item.</param>
/// <param name="AsOf">The planning date.</param>
/// <param name="NeededOn">The need's date d.</param>
/// <param name="Candidates">The usable sourcing versions, in canonical order: vendor id (<c>D</c>, ordinal), then <c>ValidFrom</c>.</param>
/// <param name="Cut">X3: the cut need when the cut step asks for a material it would cut (each candidate's cut cost per unit); null for a plain purchase need.</param>
[ContractName("planning.sourcing-choice-request")]
public sealed record SourcingChoiceRequest(
    CompanyId Company,
    string LocationCode,
    string ItemNo,
    DateOnly AsOf,
    DateOnly NeededOn,
    IReadOnlyList<SourcingCandidate> Candidates,
    SourcingCutNeed? Cut = null) : IRuleRequest;

/// <summary>The member <c>Cut</c> of a <c>planning.sourcing-choice</c> request the cut step asks (X3, PX3-3).</summary>
/// <param name="CutItemNo">The cut item the material would be cut for.</param>
/// <param name="Alternative">The cut item's BOM alternative whose pattern takes the material.</param>
/// <param name="CostPerUnit">Each candidate's cut cost per unit, round6((cost × ℓ − b + o) ÷ n) on its own join and start; aligned with the candidates; null when unknown.</param>
public sealed record SourcingCutNeed(string CutItemNo, string Alternative, IReadOnlyList<decimal?> CostPerUnit);

/// <summary>A usable sourcing version offered to <c>planning.sourcing-choice</c>.</summary>
/// <param name="VendorId">The vendor.</param>
/// <param name="VendorName">The vendor's name.</param>
/// <param name="ValidFrom">The version's start.</param>
/// <param name="Currency">The price's currency.</param>
/// <param name="UnitPrice">The price in <paramref name="Currency"/>.</param>
/// <param name="LeadTimeDays">The lead time.</param>
/// <param name="MinimumQuantity">The minimum order quantity (0 for none).</param>
/// <param name="OrderMultiple">The order multiple (0 for none).</param>
/// <param name="OrderDate">o = max(asOf, d − lead, validFrom).</param>
/// <param name="Arrival">o + lead.</param>
/// <param name="OnTime">Arrival ≤ d.</param>
/// <param name="Cost">round6(unitPrice × rate) in base currency.</param>
public sealed record SourcingCandidate(
    Guid VendorId,
    string VendorName,
    DateOnly ValidFrom,
    string Currency,
    decimal UnitPrice,
    int LeadTimeDays,
    decimal MinimumQuantity,
    decimal OrderMultiple,
    DateOnly OrderDate,
    DateOnly Arrival,
    bool OnTime,
    decimal Cost);

/// <summary>The result of <c>planning.sourcing-choice</c>: the index of the chosen candidate, or null for none.</summary>
/// <param name="Candidate">The index into the request's candidates; null declines every candidate.</param>
[ContractName("planning.sourcing-choice-result")]
public sealed record SourcingChoice(int? Candidate);

/// <summary>The request of <c>planning.demand-order</c>: in which order one phase of one item covers its demands.</summary>
/// <param name="Company">The company planned.</param>
/// <param name="LocationCode">The location planned.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="AsOf">The planning date.</param>
/// <param name="Phase">The phase.</param>
/// <param name="Demands">The demands, in canonical order: kind rank, document (ordinal; null first), line, date.</param>
[ContractName("planning.demand-order-request")]
public sealed record DemandOrderRequest(
    CompanyId Company,
    string LocationCode,
    string ItemNo,
    DateOnly AsOf,
    PlanningPhase Phase,
    IReadOnlyList<DemandEntry> Demands) : IRuleRequest;

/// <summary>A demand offered to <c>planning.demand-order</c>.</summary>
/// <param name="Kind">The demand's kind.</param>
/// <param name="Document">The order number without the line (<c>SO-3</c>, <c>MO-2</c>) or the proposal id (<c>P-2</c>); null for safety stock.</param>
/// <param name="LineNo">The line, or 0.</param>
/// <param name="Date">The planning date of the demand: its own date, moved up to asOf when past due.</param>
/// <param name="PastDue">True when the demand's own date is before asOf.</param>
/// <param name="Quantity">The quantity to cover in this phase.</param>
public sealed record DemandEntry(RequirementKind Kind, string? Document, int LineNo, DateOnly Date, bool PastDue, decimal Quantity);

/// <summary>The result of <c>planning.demand-order</c>: a permutation of the request's demand indexes.</summary>
/// <param name="Order">The indexes of the demands in the order they are covered.</param>
[ContractName("planning.demand-order-result")]
public sealed record DemandOrder(IReadOnlyList<int> Order);

/// <summary>The request of <c>planning.supply-order</c>: in which order one item's stock and receipts are taken.</summary>
/// <param name="Company">The company planned.</param>
/// <param name="LocationCode">The location planned.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="AsOf">The planning date.</param>
/// <param name="Supplies">The supplies in canonical order: stock (by lot, null first, then serial) before incoming (by order number, then line).</param>
[ContractName("planning.supply-order-request")]
public sealed record SupplyOrderRequest(
    CompanyId Company,
    string LocationCode,
    string ItemNo,
    DateOnly AsOf,
    IReadOnlyList<SupplyEntry> Supplies) : IRuleRequest;

/// <summary>A supply offered to <c>planning.supply-order</c>.</summary>
/// <param name="Source">Stock or incoming.</param>
/// <param name="Lot">The lot (stock).</param>
/// <param name="Serial">The serial (stock).</param>
/// <param name="Expiry">The lot's expiry (stock).</param>
/// <param name="OrderNo">The order number (incoming).</param>
/// <param name="LineNo">The order line (incoming), or 0.</param>
/// <param name="Date">The receipt's date (incoming); null for stock.</param>
/// <param name="Quantity">On hand (stock) or outstanding (incoming).</param>
public sealed record SupplyEntry(CoverageSource Source, string? Lot, string? Serial, DateOnly? Expiry, string? OrderNo, int LineNo, DateOnly? Date, decimal Quantity);

/// <summary>The result of <c>planning.supply-order</c>: a permutation of the request's supply indexes.</summary>
/// <param name="Order">The indexes of the supplies in the order they are taken.</param>
[ContractName("planning.supply-order-result")]
public sealed record SupplyOrder(IReadOnlyList<int> Order);

/// <summary>The request of <c>planning.lot-size</c>: how much a production or purchase proposal orders.</summary>
/// <param name="Company">The company planned.</param>
/// <param name="LocationCode">The location planned.</param>
/// <param name="ItemNo">The proposal's item.</param>
/// <param name="Kind">Production or purchase.</param>
/// <param name="ProposalId">The proposal (<c>P-1</c>).</param>
/// <param name="VendorId">The chosen vendor of a purchase proposal; null otherwise.</param>
/// <param name="Alternative">The BOM alternative of a production proposal; null otherwise.</param>
/// <param name="StartOrOrderDate">The start (production) or order date (purchase).</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Served">What the proposal serves in total.</param>
/// <param name="MinimumQuantity">The effective minimum the built-in sizes with: for a purchase with a chosen sourcing the larger of the sourcing's and the item's (#600), else the item's.</param>
/// <param name="OrderMultiple">The effective multiple the built-in sizes with: for a purchase with a chosen sourcing the sourcing's when set, else the item's.</param>
/// <param name="Serial">True for a serial item.</param>
/// <param name="OutputPerBatch">For a production proposal on a co-product BOM version: the planned item's output per batch; null otherwise.</param>
/// <param name="Cut">X3: the coil sizing of a supply the cut step creates or resizes; null for every other proposal.</param>
/// <param name="ItemMinimumQuantity">The item's own minimum at the location (0 for none), on every request (#600).</param>
/// <param name="ItemOrderMultiple">The item's own order multiple at the location (0 for none), on every request (#600).</param>
/// <param name="SourcingMinimumQuantity">The chosen sourcing's minimum (0 when it sets none) of a purchase with a sourcing; null for a production proposal or a purchase without a vendor (#600).</param>
/// <param name="SourcingOrderMultiple">The chosen sourcing's order multiple (0 when it sets none) of a purchase with a sourcing; null otherwise (#600).</param>
/// <param name="ChangesOrder">C1 (#610): the draft order a change proposal raises; null for every other proposal.</param>
/// <param name="QuantityBefore">C1: the order's (or line's) quantity before the change, already in <paramref name="Served"/>; null for every other proposal.</param>
[ContractName("planning.lot-size-request")]
public sealed record LotSizeRequest(
    CompanyId Company,
    string LocationCode,
    string ItemNo,
    ProposalKind Kind,
    string ProposalId,
    Guid? VendorId,
    string? Alternative,
    DateOnly StartOrOrderDate,
    DateOnly DueDate,
    decimal Served,
    decimal MinimumQuantity,
    decimal OrderMultiple,
    bool Serial,
    decimal? OutputPerBatch,
    CutSupplySize? Cut = null,
    decimal ItemMinimumQuantity = 0m,
    decimal ItemOrderMultiple = 0m,
    decimal? SourcingMinimumQuantity = null,
    decimal? SourcingOrderMultiple = null,
    string? ChangesOrder = null,
    decimal? QuantityBefore = null) : IRuleRequest;

/// <summary>The member <c>Cut</c> of a <c>planning.lot-size</c> request for a supply the cut step creates or resizes (X3, PX3-7).</summary>
/// <param name="CoilLength">The material's nominal coil length; null when it has none.</param>
/// <param name="PieceLength">At creation: ℓ with scrap of the chosen cut option; null on a resize.</param>
/// <param name="CutBatches">At creation: the batches the cut needs, ⌈remaining ÷ n⌉; null on a resize.</param>
/// <param name="Floor">On a resize: the quantity the supply already has (cuts draw on its coils); the planner keeps it when an answer is below it. Null at creation.</param>
public sealed record CutSupplySize(decimal? CoilLength, decimal? PieceLength, decimal? CutBatches, decimal? Floor);

/// <summary>The result of <c>planning.lot-size</c>.</summary>
/// <param name="Quantity">The proposal's quantity.</param>
/// <param name="Batches">The batches of a co-product proposal; null otherwise.</param>
[ContractName("planning.lot-size-result")]
public sealed record LotSize(decimal Quantity, decimal? Batches);

/// <summary>The stage at which <c>planning.cut-candidate-order</c> is asked (X3; wire <c>coils</c>, <c>new-supply</c>).</summary>
public enum CutStage
{
    /// <summary>Once per requirement of a cut item that reaches the cut step with a fitting candidate.</summary>
    Coils,

    /// <summary>Once per new-supply attempt with at least one offer.</summary>
    NewSupply,
}

/// <summary>The source of a cut candidate (X3).</summary>
public enum CutSourceKind
{
    /// <summary>A lot in stock (classes 1–3).</summary>
    Lot,

    /// <summary>A virtual coil group of an open receipt of the material (class 4).</summary>
    Receipt,

    /// <summary>A virtual coil group of supply the plan already proposes (class 5).</summary>
    PlannedSupply,

    /// <summary>A late receipt of the cut item itself (class 4).</summary>
    OwnReceipt,

    /// <summary>A new purchase of the material (stage <c>new-supply</c>).</summary>
    NewPurchase,

    /// <summary>A new production of the material (stage <c>new-supply</c>).</summary>
    NewProduction,
}

/// <summary>The request of <c>planning.cut-candidate-order</c>: in which order the cut step takes the fitting candidates of one requirement (X3).</summary>
/// <param name="Company">The company planned.</param>
/// <param name="LocationCode">The location planned.</param>
/// <param name="ItemNo">The cut item.</param>
/// <param name="AsOf">The planning date.</param>
/// <param name="Stage">Coils (stock, receipts, planned supply) or new supply.</param>
/// <param name="Kind">The requirement's kind.</param>
/// <param name="Document">The requirement's order number without the line, or the proposal id; null for safety stock.</param>
/// <param name="LineNo">The requirement's line, or 0.</param>
/// <param name="NeededOn">The requirement's planning date d.</param>
/// <param name="Remaining">What is still uncovered when the stage is asked.</param>
/// <param name="Candidates">The fitting candidates in canonical order (spec X3 "Canonical order").</param>
[ContractName("planning.cut-candidate-order-request")]
public sealed record CutCandidateOrderRequest(
    CompanyId Company,
    string LocationCode,
    string ItemNo,
    DateOnly AsOf,
    [Label("en", "Stage"), Label("et", "Etapp"),
        Option("coils", "en", "Coils"), Option("coils", "et", "Rullid"),
        Option("new-supply", "en", "New supply"), Option("new-supply", "et", "Uus varu")] CutStage Stage,
    RequirementKind Kind,
    string? Document,
    int LineNo,
    DateOnly NeededOn,
    decimal Remaining,
    IReadOnlyList<CutCandidateEntry> Candidates) : IRuleRequest;

/// <summary>A candidate offered to <c>planning.cut-candidate-order</c> (spec X3, "The entry fields by source"); a member the spec gives no value for a source is null or 0.</summary>
/// <param name="Source">Where the coil comes from.</param>
/// <param name="Class">The lot class.</param>
/// <param name="Alternative">The pattern's BOM alternative; null for an own receipt.</param>
/// <param name="InputItemNo">The pattern's input (the material); null for an own receipt.</param>
/// <param name="Lot">The lot (stock).</param>
/// <param name="OrderNo">The receipt's order number (a receipt or own receipt).</param>
/// <param name="LineNo">The receipt's line, or 0.</param>
/// <param name="ProposalId">The planned supply's proposal.</param>
/// <param name="Coil">The coil group's index in its source (a lot: 0).</param>
/// <param name="Coils">The group's count of equal coils (a lot or own receipt: 1; new supply: 0).</param>
/// <param name="Width">The lot's width, or the material's nominal width; null for an own receipt.</param>
/// <param name="AvailableLength">The lot's available length, one coil's length, or an own receipt's outstanding quantity; null for new supply.</param>
/// <param name="AvailableOn">The receipt date, the supply's due date or the arrival; null for a lot.</param>
/// <param name="CutStart">The start the cut would use (joining included).</param>
/// <param name="PieceLength">ℓ with scrap on the BOM version valid then; null when none is valid or the pattern does not match.</param>
/// <param name="OutputPerBatch">n on that version.</param>
/// <param name="MaterialCost">m, the material cost per length; null when unknown.</param>
/// <param name="CostPerUnit">round6((m × ℓ − b + o) ÷ n); null when m or the option is unknown.</param>
/// <param name="SupplyRank">The place of the candidate's own entry in its item's <c>planning.supply-order</c> answer (lots and receipts).</param>
/// <param name="Offer">The new-supply offer.</param>
public sealed record CutCandidateEntry(
    [Label("en", "Source"), Label("et", "Allikas"),
        Option("lot", "en", "Lot"), Option("lot", "et", "Partii"),
        Option("receipt", "en", "Receipt"), Option("receipt", "et", "Laekumine"),
        Option("planned-supply", "en", "Planned supply"), Option("planned-supply", "et", "Planeeritud varu"),
        Option("own-receipt", "en", "Own receipt"), Option("own-receipt", "et", "Oma laekumine"),
        Option("new-purchase", "en", "New purchase"), Option("new-purchase", "et", "Uus ost"),
        Option("new-production", "en", "New production"), Option("new-production", "et", "Uus tootmine")] CutSourceKind Source,
    LotClass Class,
    string? Alternative,
    string? InputItemNo,
    string? Lot,
    string? OrderNo,
    int LineNo,
    string? ProposalId,
    int Coil,
    int Coils,
    decimal? Width,
    decimal? AvailableLength,
    DateOnly? AvailableOn,
    DateOnly? CutStart,
    decimal? PieceLength,
    decimal? OutputPerBatch,
    decimal? MaterialCost,
    decimal? CostPerUnit,
    [Label("en", "Place in stock and receipt order"), Label("et", "Koht varude ja laekumiste järjekorras")] int? SupplyRank,
    CutSupplyOffer? Offer);

/// <summary>The offer of a new-supply candidate: the chosen sourcing version, or the material's production dates (vendor fields null).</summary>
/// <param name="VendorId">The vendor.</param>
/// <param name="VendorName">The vendor's name.</param>
/// <param name="ValidFrom">The sourcing version's start.</param>
/// <param name="Currency">The price's currency.</param>
/// <param name="UnitPrice">The price.</param>
/// <param name="LeadTimeDays">The version's lead time, or the material's.</param>
/// <param name="OrderOrStartDate">The order date, or the production start.</param>
/// <param name="Arrival">The arrival, or the production due date.</param>
/// <param name="OnTime">Arrival ≤ the cut start s.</param>
public sealed record CutSupplyOffer(
    Guid? VendorId,
    string? VendorName,
    DateOnly? ValidFrom,
    string? Currency,
    decimal? UnitPrice,
    int LeadTimeDays,
    DateOnly OrderOrStartDate,
    DateOnly Arrival,
    bool OnTime);

/// <summary>The result of <c>planning.cut-candidate-order</c>: a permutation of the request's candidate indexes.</summary>
/// <param name="Order">The indexes of the candidates in the order they are taken (stage <c>new-supply</c>: only the first is made).</param>
[ContractName("planning.cut-candidate-order-result")]
public sealed record CutCandidateOrder(IReadOnlyList<int> Order);

/// <summary>The request of <c>planning.draft-order-join</c> (C1, #610): whether a requirement joins a draft order, and which.</summary>
/// <param name="Company">The company planned.</param>
/// <param name="LocationCode">The location planned.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="Kind">Production or purchase.</param>
/// <param name="AsOf">The planning date.</param>
/// <param name="NeededOn">The requirement's planning date d.</param>
/// <param name="Quantity">What the requirement still needs.</param>
/// <param name="BatchWindowDays">The item's batching window.</param>
/// <param name="JoinDraftOrders">The item's parameter <c>joinDraftOrders</c>.</param>
/// <param name="VendorId">The chosen sourcing's vendor of a purchase; null for production.</param>
/// <param name="Currency">The chosen sourcing version's currency of a purchase; null for production.</param>
/// <param name="Candidates">The qualifying draft orders (lines) no change proposal of the read changes yet, in canonical order: due date, order number in number order, line.</param>
[ContractName("planning.draft-order-join-request")]
public sealed record DraftOrderJoinRequest(
    CompanyId Company,
    string LocationCode,
    string ItemNo,
    ProposalKind Kind,
    DateOnly AsOf,
    DateOnly NeededOn,
    decimal Quantity,
    int BatchWindowDays,
    bool JoinDraftOrders,
    Guid? VendorId,
    string? Currency,
    IReadOnlyList<DraftOrderCandidate> Candidates) : IRuleRequest;

/// <summary>A draft order (or purchase order line) offered to <c>planning.draft-order-join</c>.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="LineNo">The purchase order line; null for a production order.</param>
/// <param name="OrderVersion">The order's version the plan read (production: the stream version; purchase: the order's version).</param>
/// <param name="StartOrOrderDate">The production start, or the purchase order date.</param>
/// <param name="DueDate">The production due date, or the line's expected date (else the order's, else its order date).</param>
/// <param name="Quantity">The order's (line's) quantity.</param>
public sealed record DraftOrderCandidate(string OrderNo, int? LineNo, long OrderVersion, DateOnly StartOrOrderDate, DateOnly DueDate, decimal Quantity);

/// <summary>The result of <c>planning.draft-order-join</c>: the index of the candidate to change, or null for a new proposal.</summary>
/// <param name="Candidate">The index into the request's candidates; null joins none.</param>
[ContractName("planning.draft-order-join-result")]
public sealed record DraftOrderJoin(int? Candidate);

/// <summary>
/// The six decision rules of Planning (docs/specs/planning-extensions.md "The slots", C1). Planning declares each with
/// <c>IModuleBuilder.DecisionRule</c>; the planner asks them through the read's rule session. Each built-in rule is the
/// planner's code before X1 (X3 for the cut step), moved; each check is the spec's, and never throws (rule-bindings RBE16, erratum PXE3).
/// </summary>
public static class PlanningRules
{
    /// <summary>The slot name of the purchase vendor choice.</summary>
    public const string SourcingChoiceSlot = "planning.sourcing-choice";

    /// <summary>The slot name of the demand priority.</summary>
    public const string DemandOrderSlot = "planning.demand-order";

    /// <summary>The slot name of the stock and receipt order.</summary>
    public const string SupplyOrderSlot = "planning.supply-order";

    /// <summary>The slot name of the order quantity (lot size).</summary>
    public const string LotSizeSlot = "planning.lot-size";

    /// <summary>X3: the slot name of the cut step's candidate order.</summary>
    public const string CutCandidateOrderSlot = "planning.cut-candidate-order";

    /// <summary>C1 (#610): the slot name of joining a requirement to a draft order.</summary>
    public const string DraftOrderJoinSlot = "planning.draft-order-join";

    /// <summary>The bound of a provider's lot size: this many times the largest of the request's quantities and the built-in result.</summary>
    private const decimal BoundFactor = 1000m;

    /// <summary>The six slots, in declaration order.</summary>
    public static IReadOnlyList<string> Slots { get; } = [SourcingChoiceSlot, DemandOrderSlot, SupplyOrderSlot, LotSizeSlot, CutCandidateOrderSlot, DraftOrderJoinSlot];

    /// <summary><c>planning.sourcing-choice</c>: built-in today's choice; checked to be null or a candidate's index.</summary>
    public static ProviderSlot<SourcingChoiceRequest, SourcingChoice> Sourcing { get; } =
        ProviderSlot.Chained<SourcingChoiceRequest, SourcingChoice>(SourcingChoiceSlot, ChooseBuiltIn, CheckChoice);

    /// <summary><c>planning.demand-order</c>: built-in date, kind rank, document number, line; checked to be a permutation.</summary>
    public static ProviderSlot<DemandOrderRequest, DemandOrder> Demands { get; } =
        ProviderSlot.Chained<DemandOrderRequest, DemandOrder>(DemandOrderSlot, OrderDemandsBuiltIn, (r, o) => CheckPermutation(o.Order, r.Demands.Count, "demands"));

    /// <summary><c>planning.supply-order</c>: built-in lot order then receipts by date; checked to be a permutation.</summary>
    public static ProviderSlot<SupplyOrderRequest, SupplyOrder> Supplies { get; } =
        ProviderSlot.Chained<SupplyOrderRequest, SupplyOrder>(SupplyOrderSlot, OrderSuppliesBuiltIn, (r, o) => CheckPermutation(o.Order, r.Supplies.Count, "supplies"));

    /// <summary><c>planning.lot-size</c>: built-in today's sizing; checked against what the proposal serves and an upper bound.</summary>
    public static ProviderSlot<LotSizeRequest, LotSize> LotSizing { get; } =
        ProviderSlot.Chained<LotSizeRequest, LotSize>(LotSizeSlot, SizeBuiltIn, CheckSize);

    /// <summary><c>planning.cut-candidate-order</c> (X3): built-in the cut step's order before X3; checked to be a permutation.</summary>
    public static ProviderSlot<CutCandidateOrderRequest, CutCandidateOrder> CutCandidates { get; } =
        ProviderSlot.Chained<CutCandidateOrderRequest, CutCandidateOrder>(CutCandidateOrderSlot, OrderCutCandidatesBuiltIn, (r, o) => CheckPermutation(o.Order, r.Candidates.Count, "candidates"));

    /// <summary><c>planning.draft-order-join</c> (C1): built-in the last candidate due in the item's window when it opts in; checked to be null or a candidate's index.</summary>
    public static ProviderSlot<DraftOrderJoinRequest, DraftOrderJoin> DraftOrderJoins { get; } =
        ProviderSlot.Chained<DraftOrderJoinRequest, DraftOrderJoin>(DraftOrderJoinSlot, JoinBuiltIn, CheckJoin);

    // ---- planning.sourcing-choice ---------------------------------------------------------------------------------------

    /// <summary>
    /// Today's choice (spec "Purchase proposals"): among the candidates on time the lowest cost; when none is on time the
    /// earliest arrival, then the cost; then lead time, vendor name upper-cased, vendor id and valid-from. With <c>Cut</c>
    /// (X3, PX3-3) the cost is the candidate's cut cost per unit, unknown last.
    /// </summary>
    private static SourcingChoice ChooseBuiltIn(SourcingChoiceRequest request)
    {
        if (request.Candidates.Count == 0)
        {
            return new SourcingChoice(null);
        }

        var indexed = request.Candidates.Select((c, i) => (Candidate: c, Index: i)).ToArray();
        var onTime = indexed.Where(x => x.Candidate.OnTime).ToArray();
        IOrderedEnumerable<(SourcingCandidate Candidate, int Index)> ordered;
        if (request.Cut is { } cut)
        {
            decimal? CostOf(int i) => i < cut.CostPerUnit.Count ? cut.CostPerUnit[i] : null;
            ordered = onTime.Length > 0
                ? onTime.OrderBy(x => CostOf(x.Index) is null ? 1 : 0).ThenBy(x => CostOf(x.Index) ?? 0m)
                : indexed.OrderBy(x => x.Candidate.Arrival).ThenBy(x => CostOf(x.Index) is null ? 1 : 0).ThenBy(x => CostOf(x.Index) ?? 0m);
        }
        else
        {
            ordered = onTime.Length > 0
                ? onTime.OrderBy(x => x.Candidate.Cost)
                : indexed.OrderBy(x => x.Candidate.Arrival).ThenBy(x => x.Candidate.Cost);
        }

        return new SourcingChoice(ordered
            .ThenBy(x => x.Candidate.LeadTimeDays)
            .ThenBy(x => x.Candidate.VendorName.ToUpperInvariant(), StringComparer.Ordinal)
            .ThenBy(x => x.Candidate.VendorId.ToString("D"), StringComparer.Ordinal)
            .ThenBy(x => x.Candidate.ValidFrom)
            .First().Index);
    }

    private static string? CheckChoice(SourcingChoiceRequest request, SourcingChoice choice) =>
        choice.Candidate is not { } index || (index >= 0 && index < request.Candidates.Count)
            ? null
            : $"The choice must be one of the {Count(request.Candidates.Count)} candidates.";

    // ---- planning.demand-order ------------------------------------------------------------------------------------------

    /// <summary>Today's demand order (<c>RowBuilder.DemandOrder</c>): date, kind rank, document number in number order, line.</summary>
    private static DemandOrder OrderDemandsBuiltIn(DemandOrderRequest request) => new(
    [
        .. request.Demands.Select((d, i) => (Demand: d, Index: i))
            .OrderBy(x => x.Demand.Date)
            .ThenBy(x => (int)x.Demand.Kind)
            .ThenBy(x => x.Demand.Document ?? "", DocumentNumbers.Comparer)
            .ThenBy(x => x.Demand.LineNo)
            .Select(x => x.Index),
    ]);

    // ---- planning.supply-order ------------------------------------------------------------------------------------------

    /// <summary>
    /// Today's two sorts: the lots with an expiry first, by expiry, then key (the lot, or the serial without one), then
    /// serial; then the receipts by date, order number in number order, line.
    /// </summary>
    private static SupplyOrder OrderSuppliesBuiltIn(SupplyOrderRequest request)
    {
        var indexed = request.Supplies.Select((s, i) => (Supply: s, Index: i)).ToArray();
        return new SupplyOrder(
        [
            .. indexed.Where(x => x.Supply.Source != CoverageSource.Incoming)
                .OrderBy(x => x.Supply.Expiry is null ? 1 : 0)
                .ThenBy(x => x.Supply.Expiry)
                .ThenBy(x => x.Supply.Lot ?? x.Supply.Serial, StringComparer.Ordinal)
                .ThenBy(x => x.Supply.Serial, StringComparer.Ordinal)
                .Select(x => x.Index),
            .. indexed.Where(x => x.Supply.Source == CoverageSource.Incoming)
                .OrderBy(x => x.Supply.Date)
                .ThenBy(x => x.Supply.OrderNo ?? "", DocumentNumbers.Comparer)
                .ThenBy(x => x.Supply.LineNo)
                .Select(x => x.Index),
        ]);
    }

    /// <summary>The check of an order: a permutation of 0 … n − 1.</summary>
    private static string? CheckPermutation(IReadOnlyList<int>? order, int n, string what)
    {
        var problem = $"The order must list each of the {Count(n)} {what} exactly once.";
        if (order is null || order.Count != n)
        {
            return problem;
        }

        var seen = new bool[n];
        foreach (var index in order)
        {
            if (index < 0 || index >= n || seen[index])
            {
                return problem;
            }

            seen[index] = true;
        }

        return null;
    }

    // ---- planning.cut-candidate-order (X3) ------------------------------------------------------------------------------

    /// <summary>The cut step's order before X3: <c>CompareCandidates</c> at stage <c>coils</c>, the ranking of <c>Supply</c> at stage <c>new-supply</c>.</summary>
    private static CutCandidateOrder OrderCutCandidatesBuiltIn(CutCandidateOrderRequest request)
    {
        var candidates = request.Candidates;
        var indexes = Enumerable.Range(0, candidates.Count).ToArray();
        if (request.Stage == CutStage.NewSupply)
        {
            var anyOnTime = candidates.Any(c => c.Offer?.OnTime == true);
            return new CutCandidateOrder([.. indexes.Order(Comparer<int>.Create((i, j) => CompareOffers(candidates[i], candidates[j], anyOnTime) is var c && c != 0 ? c : i.CompareTo(j)))]);
        }

        return new CutCandidateOrder([.. indexes.Order(Comparer<int>.Create((i, j) => CompareCoils(candidates[i], candidates[j]) is var c && c != 0 ? c : i.CompareTo(j)))]);
    }

    private static int Unknown(decimal? value) => value is null ? 1 : 0;

    private static int CompareCosts(decimal? a, decimal? b)
    {
        var c = Unknown(a).CompareTo(Unknown(b));
        return c != 0 || a is not { } x || b is not { } y ? c : x.CompareTo(y);
    }

    /// <summary>
    /// Stage <c>coils</c>, keys 1–7 (spec X3 "Built-in"): class rank; within <c>incoming</c> the date, then an own receipt
    /// first; cost per unit (unknown last); available length; alternative, input item; the own receipts' order number in
    /// number order and line, or a pattern entry's source key and coil.
    /// </summary>
    private static int CompareCoils(CutCandidateEntry a, CutCandidateEntry b)
    {
        var c = ((int)a.Class).CompareTo((int)b.Class);
        if (c == 0 && a.Class == LotClass.Incoming)
        {
            c = Nullable.Compare(a.AvailableOn, b.AvailableOn);
            if (c == 0)
            {
                c = (a.Source == CutSourceKind.OwnReceipt ? 0 : 1).CompareTo(b.Source == CutSourceKind.OwnReceipt ? 0 : 1);
            }
        }

        if (c == 0)
        {
            c = CompareCosts(a.CostPerUnit, b.CostPerUnit);
        }

        if (c == 0)
        {
            c = Nullable.Compare(a.AvailableLength, b.AvailableLength);
        }

        if (c == 0)
        {
            c = string.CompareOrdinal(a.Alternative ?? "", b.Alternative ?? "");
        }

        if (c == 0)
        {
            c = string.CompareOrdinal(a.InputItemNo ?? "", b.InputItemNo ?? "");
        }

        if (c != 0)
        {
            return c;
        }

        if (a.Source == CutSourceKind.OwnReceipt && b.Source == CutSourceKind.OwnReceipt)
        {
            c = DocumentNumbers.Comparer.Compare(a.OrderNo ?? "", b.OrderNo ?? "");
            return c != 0 ? c : a.LineNo.CompareTo(b.LineNo);
        }

        if (a.Source != b.Source || a.Source == CutSourceKind.OwnReceipt)
        {
            return 0;
        }

        c = a.Source switch
        {
            CutSourceKind.Lot => string.CompareOrdinal(a.Lot, b.Lot),
            CutSourceKind.Receipt => DocumentNumbers.Comparer.Compare(a.OrderNo ?? "", b.OrderNo ?? "") is var o && o != 0 ? o : a.LineNo.CompareTo(b.LineNo),
            CutSourceKind.PlannedSupply => DocumentNumbers.Comparer.Compare(a.ProposalId ?? "", b.ProposalId ?? ""),
            _ => 0,
        };
        return c != 0 ? c : a.Coil.CompareTo(b.Coil);
    }

    /// <summary>
    /// Stage <c>new-supply</c>: the offers on time first (when there are any) by cost per unit, the rest by arrival, then
    /// cost per unit (unknown last); ties by lead time, purchase before production, vendor name upper-cased, vendor id,
    /// valid-from and alternative.
    /// </summary>
    private static int CompareOffers(CutCandidateEntry a, CutCandidateEntry b, bool anyOnTime)
    {
        var groupA = anyOnTime && a.Offer?.OnTime == true ? 0 : 1;
        var groupB = anyOnTime && b.Offer?.OnTime == true ? 0 : 1;
        var c = groupA.CompareTo(groupB);
        if (c == 0 && groupA == 1)
        {
            c = Nullable.Compare(a.Offer?.Arrival, b.Offer?.Arrival);
        }

        if (c == 0)
        {
            c = CompareCosts(a.CostPerUnit, b.CostPerUnit);
        }

        if (c == 0)
        {
            c = (a.Offer?.LeadTimeDays ?? 0).CompareTo(b.Offer?.LeadTimeDays ?? 0);
        }

        if (c == 0)
        {
            c = (a.Source == CutSourceKind.NewProduction ? 1 : 0).CompareTo(b.Source == CutSourceKind.NewProduction ? 1 : 0);
        }

        if (c == 0)
        {
            c = string.CompareOrdinal(a.Offer?.VendorName?.ToUpperInvariant() ?? "", b.Offer?.VendorName?.ToUpperInvariant() ?? "");
        }

        if (c == 0)
        {
            c = string.CompareOrdinal(a.Offer?.VendorId?.ToString("D") ?? "", b.Offer?.VendorId?.ToString("D") ?? "");
        }

        if (c == 0)
        {
            c = Nullable.Compare(a.Offer?.ValidFrom, b.Offer?.ValidFrom);
        }

        return c != 0 ? c : string.CompareOrdinal(a.Alternative ?? "", b.Alternative ?? "");
    }

    // ---- planning.draft-order-join (C1) ---------------------------------------------------------------------------------

    /// <summary>
    /// C1 (planning.md "Built-in rule"): none when the item does not opt in; otherwise the last candidate in canonical order
    /// whose due date is in NeededOn − BatchWindowDays … NeededOn, both ends included; none when there is no such candidate.
    /// </summary>
    private static DraftOrderJoin JoinBuiltIn(DraftOrderJoinRequest request)
    {
        if (!request.JoinDraftOrders)
        {
            return new DraftOrderJoin(null);
        }

        var from = request.NeededOn.AddDays(-request.BatchWindowDays);
        for (var i = request.Candidates.Count - 1; i >= 0; i--)
        {
            var due = request.Candidates[i].DueDate;
            if (due >= from && due <= request.NeededOn)
            {
                return new DraftOrderJoin(i);
            }
        }

        return new DraftOrderJoin(null);
    }

    private static string? CheckJoin(DraftOrderJoinRequest request, DraftOrderJoin join) =>
        join.Candidate is not { } index || (index >= 0 && index < request.Candidates.Count)
            ? null
            : $"The choice must be one of the {Count(request.Candidates.Count)} candidates.";

    // ---- planning.lot-size ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Today's sizing (<c>ProposalBuilder.Resize</c>): whole batches of the output per batch for a co-product BOM version;
    /// otherwise what the proposal serves, raised to the minimum, then up to a whole multiple, then whole units for serials.
    /// </summary>
    private static LotSize SizeBuiltIn(LotSizeRequest request)
    {
        if (request.Cut is { } cut)
        {
            return SizeCutBuiltIn(request, cut);
        }

        if (request.OutputPerBatch is { } perBatch)
        {
            var batches = Math.Ceiling(request.Served / perBatch);
            return new LotSize(batches * perBatch, batches);
        }

        var quantity = request.Served;
        if (request.MinimumQuantity > 0m && quantity < request.MinimumQuantity)
        {
            quantity = request.MinimumQuantity;
        }

        if (request.OrderMultiple > 0m)
        {
            quantity = Math.Ceiling(quantity / request.OrderMultiple) * request.OrderMultiple;
        }

        if (request.Serial)
        {
            quantity = Math.Ceiling(quantity);
        }

        return new LotSize(quantity, null);
    }

    /// <summary>
    /// X3 (PX3-7): the cut step's sizing before X3 (<c>CoilLength</c>, <c>SizeTo</c> and <c>ResizeCutSupply</c>). At
    /// creation whole coils, each fitting ⌊coil ÷ ℓ⌋ batches (else what is served); on a resize what is served in whole
    /// coils. Then the minimum, a whole multiple, whole batches of a co-product version. A resize that comes out below its
    /// floor is sized again from the floor, minimum, multiple and batches included, exactly as <c>ResizeCutSupply</c> did.
    /// </summary>
    private static LotSize SizeCutBuiltIn(LotSizeRequest request, CutSupplySize cut)
    {
        decimal length;
        if (cut.Floor is null)
        {
            length = cut is { CoilLength: { } coil, PieceLength: { } ell, CutBatches: { } batches } && ell > 0m && Math.Floor(coil / ell) is > 0m and var perCoil
                ? Math.Ceiling(batches / perCoil) * coil
                : request.Served;
        }
        else
        {
            length = cut.CoilLength is { } coil && coil > 0m ? Math.Ceiling(request.Served / coil) * coil : request.Served;
        }

        var size = SizeCutTo(request, length);
        return cut.Floor is { } floor && size.Quantity < floor ? SizeCutTo(request, floor) : size;
    }

    /// <summary>The cut step's <c>SizeTo</c> before X3: the minimum, then a whole multiple, then whole batches of a co-product version.</summary>
    private static LotSize SizeCutTo(LotSizeRequest request, decimal length)
    {
        var quantity = length;
        if (request.MinimumQuantity > 0m && quantity < request.MinimumQuantity)
        {
            quantity = request.MinimumQuantity;
        }

        if (request.OrderMultiple > 0m)
        {
            quantity = Math.Ceiling(quantity / request.OrderMultiple) * request.OrderMultiple;
        }

        decimal? batchCount = null;
        if (request.OutputPerBatch is { } perBatch)
        {
            batchCount = Math.Ceiling(quantity / perBatch);
            quantity = batchCount.Value * perBatch;
        }

        return new LotSize(quantity, batchCount);
    }

    /// <summary>The lot-size check, the first problem found. Total: an amount past <c>decimal</c>'s range is a problem or no bound, never an exception.</summary>
    private static string? CheckSize(LotSizeRequest request, LotSize size)
    {
        var quantity = size.Quantity;
        if (quantity < request.Served)
        {
            return $"The quantity must cover the {Number(request.Served)} the proposal serves.";
        }

        if (Bound(request) is { } bound && quantity > bound)
        {
            return $"The quantity may be at most {Number(bound)}.";
        }

        if (decimal.Round(quantity, 6) != quantity)
        {
            return "The quantity may have at most 6 decimals.";
        }

        if (request.Serial && decimal.Truncate(quantity) != quantity)
        {
            return "The quantity of a serial item must be whole.";
        }

        if (request.OutputPerBatch is { } perBatch)
        {
            if (size.Batches is not { } batches || batches < 1m || decimal.Truncate(batches) != batches)
            {
                return "The batches must be a whole number of at least 1.";
            }

            if (Product(batches, perBatch) != quantity)
            {
                return "The quantity must be the batches times the output per batch.";
            }
        }
        else if (size.Batches is not null)
        {
            return "Batches are only for a co-product BOM.";
        }

        return null;
    }

    /// <summary>
    /// 1000 × max(served, minimum, multiple, output per batch, the built-in quantity); null (no upper limit) when that is
    /// not a <c>decimal</c> (erratum PXE3).
    /// </summary>
    private static decimal? Bound(LotSizeRequest request)
    {
        try
        {
            var largest = Math.Max(
                Math.Max(request.Served, request.MinimumQuantity),
                Math.Max(Math.Max(request.OrderMultiple, request.OutputPerBatch ?? 0m), SizeBuiltIn(request).Quantity));
            return largest * BoundFactor;
        }
        catch (OverflowException)
        {
            return null;
        }
        catch (DivideByZeroException)
        {
            return null;
        }
    }

    /// <summary><paramref name="a"/> × <paramref name="b"/>, or null when the product is not a <c>decimal</c>.</summary>
    private static decimal? Product(decimal a, decimal b)
    {
        try
        {
            return a * b;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>A number in a check's text: invariant, without trailing zeros (erratum PXE4).</summary>
    private static string Number(decimal value) => (value / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>The planner's asks of the six rules (docs/specs/planning-extensions.md "The read (X1)", "The read (X3)").</summary>
internal interface IPlanningRules
{
    /// <summary>The provider the company's sourcing rule is bound to (the session's snapshot), for the warning <c>planning.sourcing-declined</c>; null when none is.</summary>
    string? SourcingProvider { get; }

    /// <summary>Asks <c>planning.sourcing-choice</c>.</summary>
    SourcingChoice ChooseSourcing(SourcingChoiceRequest request);

    /// <summary>Asks <c>planning.demand-order</c>.</summary>
    DemandOrder OrderDemands(DemandOrderRequest request);

    /// <summary>Asks <c>planning.supply-order</c>.</summary>
    SupplyOrder OrderSupplies(SupplyOrderRequest request);

    /// <summary>Asks <c>planning.lot-size</c>.</summary>
    LotSize SizeLot(LotSizeRequest request);

    /// <summary>X3: asks <c>planning.cut-candidate-order</c>.</summary>
    CutCandidateOrder OrderCutCandidates(CutCandidateOrderRequest request);

    /// <summary>C1: asks <c>planning.draft-order-join</c>.</summary>
    DraftOrderJoin JoinDraftOrder(DraftOrderJoinRequest request);
}

/// <summary>The two ways the planner asks its rules.</summary>
internal static class PlanningRuleAsks
{
    /// <summary>Each slot's initial function, called directly (the PX100 reference).</summary>
    public static IPlanningRules BuiltIn { get; } = new BuiltInAsks();

    /// <summary>Each ask is <c>session.Provide(slot, request)</c>.</summary>
    /// <param name="session">The read's rule session.</param>
    public static IPlanningRules On(IRuleSession session) => On(session, null);

    /// <summary>Each ask is <c>session.Provide(slot, request)</c>; <paramref name="sourcingProvider"/> names the sourcing rule's bound provider.</summary>
    /// <param name="session">The read's rule session.</param>
    /// <param name="sourcingProvider">The provider the company's sourcing binding names, or null.</param>
    public static IPlanningRules On(IRuleSession session, string? sourcingProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new SessionAsks(session, sourcingProvider);
    }

    private sealed class BuiltInAsks : IPlanningRules
    {
        public string? SourcingProvider => null;

        public SourcingChoice ChooseSourcing(SourcingChoiceRequest request) => PlanningRules.Sourcing.Initial(request);

        public DemandOrder OrderDemands(DemandOrderRequest request) => PlanningRules.Demands.Initial(request);

        public SupplyOrder OrderSupplies(SupplyOrderRequest request) => PlanningRules.Supplies.Initial(request);

        public LotSize SizeLot(LotSizeRequest request) => PlanningRules.LotSizing.Initial(request);

        public CutCandidateOrder OrderCutCandidates(CutCandidateOrderRequest request) => PlanningRules.CutCandidates.Initial(request);

        public DraftOrderJoin JoinDraftOrder(DraftOrderJoinRequest request) => PlanningRules.DraftOrderJoins.Initial(request);
    }

    private sealed class SessionAsks(IRuleSession session, string? sourcingProvider) : IPlanningRules
    {
        public string? SourcingProvider => sourcingProvider;

        public SourcingChoice ChooseSourcing(SourcingChoiceRequest request) => session.Provide(PlanningRules.Sourcing, request);

        public DemandOrder OrderDemands(DemandOrderRequest request) => session.Provide(PlanningRules.Demands, request);

        public SupplyOrder OrderSupplies(SupplyOrderRequest request) => session.Provide(PlanningRules.Supplies, request);

        public LotSize SizeLot(LotSizeRequest request) => session.Provide(PlanningRules.LotSizing, request);

        public CutCandidateOrder OrderCutCandidates(CutCandidateOrderRequest request) => session.Provide(PlanningRules.CutCandidates, request);

        public DraftOrderJoin JoinDraftOrder(DraftOrderJoinRequest request) => session.Provide(PlanningRules.DraftOrderJoins, request);
    }
}
