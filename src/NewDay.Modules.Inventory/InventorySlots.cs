using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>An inventory posting setup a country pack applied to the company meant to make.</summary>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="InventoryAccount">The pack's inventory account.</param>
/// <param name="AdjustmentAccount">The pack's adjustment account.</param>
public sealed record InventoryPackSetup(string ProductGroup, string InventoryAccount, string AdjustmentAccount);

/// <summary>A question to <see cref="InventorySlots.DocumentSources"/>: which command reverses this document number.</summary>
/// <param name="Company">The company.</param>
/// <param name="DocumentNo">The document number that is not a stock document.</param>
public sealed record StockDocumentSourceRequest(CompanyId Company, string DocumentNo);

/// <summary>
/// A question to <see cref="InventorySlots.DocumentRecords"/>: which record a stock ledger row of a reversal or a price
/// difference opens (docs/specs/operations-web.md "[Link] on the stock ledger").
/// </summary>
/// <param name="Company">The company.</param>
/// <param name="DocumentNo">The movement's document number.</param>
/// <param name="Kind">The movement's kind: <see cref="StockMovementKind.Reversal"/>, <see cref="StockMovementKind.PriceDifference"/> or <see cref="StockMovementKind.LandedCost"/>.</param>
public sealed record StockDocumentRecordRequest(CompanyId Company, string DocumentNo, StockMovementKind Kind);

/// <summary>
/// A question to <see cref="InventorySlots.PartyNames"/>: the name of a stock movement line's party (a vendor or customer),
/// for display in <c>lot.trace</c> (docs/specs/manufacturing.md, "Lot traceability (M5)").
/// </summary>
/// <param name="Company">The company.</param>
/// <param name="Party">The party as the movement line names it.</param>
public sealed record StockPartyNameRequest(CompanyId Company, PartyRef Party);

/// <summary>A question to <see cref="InventorySlots.CycleMembers"/>: is the item a member of a production cycle (M3b).</summary>
/// <param name="Company">The company.</param>
/// <param name="ItemNo">The item.</param>
public sealed record CycleMemberRequest(CompanyId Company, string ItemNo);

/// <summary>A question to <see cref="InventorySlots.CyclePlans"/>: what the costing worker's period-end pass sends on <paramref name="Today"/>.</summary>
/// <param name="Company">The company.</param>
/// <param name="Today">The host's day.</param>
public sealed record CyclePlanRequest(CompanyId Company, DateOnly Today);

/// <summary>One <c>cost.settle-cycle</c> the costing worker sends (erratum E61).</summary>
/// <param name="CycleKey">The cycle.</param>
/// <param name="Period">The month's first day.</param>
/// <param name="UseFixedValues">The basis to send: null for the current one.</param>
/// <param name="Fingerprint">The input fingerprint (part of the derived command id).</param>
/// <param name="Cursor">The page left, or null (part of the derived command id).</param>
public sealed record CyclePlan(string CycleKey, DateOnly Period, bool? UseFixedValues, string Fingerprint, long? Cursor)
{
    /// <summary>
    /// How often this cycle and month was settled so far, pages counted (part of the derived command id): the inputs can return to
    /// what an earlier settlement had, and that one's id would be taken for a repeat (#1031).
    /// </summary>
    public long Settlements { get; init; }
}

/// <summary>The provider slots the inventory module declares.</summary>
public static class InventorySlots
{
    /// <summary>
    /// The inventory posting setups the country packs applied to a company meant to make: chained, starting from none. A
    /// localization module adds the setups of its pack once the company has the pack version that brings them. The setup
    /// page warns <c>inventory.setup-not-applied</c> for each one the company does not have (the pack skipped it because
    /// the tenant had changed the account), docs/specs/inventory.md, "The pack upgrade".
    /// </summary>
    public static readonly ProviderSlot<CompanyId, IReadOnlyList<InventoryPackSetup>> PackSetups =
        ProviderSlot.Chained<CompanyId, IReadOnlyList<InventoryPackSetup>>("inventory.pack-setups", _ => []);

    /// <summary>
    /// True when the inventory module is part of the system: it answers true, the default is false. A country pack skips
    /// its inventory setup steps without it, so a system without inventory can still apply the pack.
    /// </summary>
    public static readonly ProviderSlot<CompanyId, bool> Registered =
        ProviderSlot.Chained<CompanyId, bool>("inventory.registered", _ => false);

    /// <summary>
    /// The command that reverses a document another module posted through the posting API (docs/specs/orders.md I3), e.g.
    /// <c>purchase.reverse-receipt</c> for a purchase receipt: chained, starting from null (no module owns the number).
    /// <c>stock.reverse</c> of such a number is refused <c>stock.reverse-through-source</c>, suggesting the command. A later
    /// provider keeps the command given: the document is reversed through its source (spec period-close erratum #909).
    /// </summary>
    public static readonly ProviderSlot<StockDocumentSourceRequest, string?> DocumentSources =
        ProviderSlot.Chained<StockDocumentSourceRequest, string?>("inventory.document-sources", _ => null, keeps: command => [new KeptAnswer($"source command {command}")]);

    /// <summary>
    /// The record a stock ledger row of a reversal or a price difference opens, asked at read time: chained, starting from
    /// null; the first provider whose stream exists for the number answers (inventory's stock document first, then the
    /// order documents; a price difference the purchase invoice or credit memo). Null: the row links nowhere.
    /// </summary>
    public static readonly ProviderSlot<StockDocumentRecordRequest, string?> DocumentRecords =
        ProviderSlot.Chained<StockDocumentRecordRequest, string?>("inventory.document-records", _ => null);

    /// <summary>
    /// The display name of a movement line's party, asked at read time by <c>lot.trace</c>: chained, starting from null; the
    /// module that owns the party kind answers (the orders module for customers and vendors). Null: the row shows no name.
    /// Display only, never written into a row or event.
    /// </summary>
    public static readonly ProviderSlot<StockPartyNameRequest, string?> PartyNames =
        ProviderSlot.Chained<StockPartyNameRequest, string?>("inventory.party-names", _ => null);

    /// <summary>
    /// True when the item is a member of a production cycle (docs/specs/manufacturing.md, "Cyclic production (M3b)"):
    /// chained, starting from false; manufacturing answers from its production graph. A member's price differences and
    /// landed costs always write their row and are never forwarded under rule 2: the cycle settlement takes them.
    /// </summary>
    public static readonly ProviderSlot<CycleMemberRequest, bool> CycleMembers =
        ProviderSlot.Chained<CycleMemberRequest, bool>("inventory.cycle-members", _ => false);

    /// <summary>
    /// The cycle settlements the costing worker's period-end pass sends (docs/specs/manufacturing.md, erratum E61): for every
    /// cycle with activity in an ended, open period, oldest first, at most one per cycle. Chained, starting from none;
    /// manufacturing answers from its production graph.
    /// </summary>
    public static readonly ProviderSlot<CyclePlanRequest, IReadOnlyList<CyclePlan>> CyclePlans =
        ProviderSlot.Chained<CyclePlanRequest, IReadOnlyList<CyclePlan>>("inventory.cycle-plans", _ => []);
}

/// <summary>Answers <see cref="InventorySlots.DocumentRecords"/> for a reversal of a stock document.</summary>
internal sealed class StockDocumentRecordProvider : IChainedProvider<StockDocumentRecordRequest, string?>
{
    public string? Provide(StockDocumentRecordRequest request, string? previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        if (previous is not null || request.Kind != StockMovementKind.Reversal || !InventoryRules.IsCode(request.DocumentNo))
        {
            return previous;
        }

        return reads.Use<StockDocumentState, bool>(InventoryStreams.Document(request.Company, request.DocumentNo), s => s is not null)
            ? InventoryReadNames.StockDocument
            : null;
    }
}

/// <summary>Answers <see cref="InventorySlots.Registered"/>: the inventory module is registered.</summary>
internal sealed class InventoryRegisteredProvider : IChainedProvider<CompanyId, bool>
{
    public bool Provide(CompanyId request, bool previous, IReadContext reads) => true;
}
