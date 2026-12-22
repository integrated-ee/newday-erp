using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

/// <summary>
/// A line another module brings into stock through <see cref="StockPostings.Inbound"/> (docs/specs/orders.md I1), at a
/// stated value.
/// </summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Quantity">The quantity (above 0, at most 6 decimals, whole for a serial item).</param>
/// <param name="Value">The line's value at the accounting currency's precision.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="LotExpiry">The lot's expiry, or null.</param>
/// <param name="Serials">The serial numbers, or null.</param>
/// <param name="OffsetAccount">The offset account of the line's value (e.g. goods received not invoiced).</param>
/// <param name="OffsetDimensions">The dimensions of the offset line.</param>
/// <param name="Party">The party of the document (e.g. the vendor), or null.</param>
/// <param name="Path">The JSON path of the document line, e.g. <c>lines[0]</c>: quantity, bin, lot and serial errors name its members.</param>
/// <param name="ItemField">The field an item, location or setup error names, e.g. <c>lines[0].orderLineNo</c>.</param>
/// <param name="AdjustmentAccount">The cost-adjustment offset; null means the item's inventory adjustment account.</param>
/// <param name="CostObject">The production reference of an output line (docs/specs/manufacturing.md I-M4), or null.</param>
/// <param name="Follows">
/// Null for a stated line; else the outbound line of the same stream this one brings part of back (a customer return,
/// docs/specs/orders.md OR150): the line's valuation is <c>follows</c>, paired to it, and costing gives it its share of
/// that line's not-yet-followed actual cost (I7).
/// </param>
public sealed record InboundStockLine(
    string ItemNo,
    string LocationCode,
    decimal Quantity,
    decimal Value,
    string? Bin,
    string? Lot,
    DateOnly? LotExpiry,
    IReadOnlyList<string>? Serials,
    string OffsetAccount,
    Dimensions OffsetDimensions,
    PartyRef? Party,
    string Path,
    string ItemField,
    string? AdjustmentAccount = null,
    StockLineRef? Follows = null,
    CostObjectRef? CostObject = null)
{
    /// <summary>The measured attributes of the lot, for an item that declares them (manufacturing I-M7).</summary>
    public LotAttributes? LotAttributes { get; init; }
}

/// <summary>
/// An inbound movement line another module takes back out through <see cref="StockPostings.ReverseInbound"/>: fixed to the
/// original line, its value capped at what the stream holds (inventory's receipt reversal rule).
/// </summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Quantity">The quantity the original line brought in.</param>
/// <param name="Value">The original line's value.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serials">The serial numbers, or null.</param>
/// <param name="Version">The stock stream version of the original movement.</param>
/// <param name="Line">The original line within that movement, from 1.</param>
/// <param name="OffsetAccount">The original line's offset account.</param>
/// <param name="OffsetDimensions">The original line's offset dimensions.</param>
/// <param name="Party">The original line's party, or null.</param>
/// <param name="AdjustmentAccount">The original line's cost-adjustment offset.</param>
/// <param name="CostObject">The original line's production reference, or null.</param>
/// <param name="MovedValue">
/// What an inbound line of a standard item moved into stock (<see cref="PostedStockLine.Value"/> of its posting), or null when its
/// document does not say it: then its movement row is read, one more name of the plan for each such line. A module that posts
/// standard items inbound and needs the difference at the reversal keeps the value, so that whatever it could post it can reverse
/// (docs/specs/inventory.md, "Reversal", erratum #922). Unused for any other line.
/// </param>
public sealed record ReversedStockLine(
    string ItemNo,
    string LocationCode,
    decimal Quantity,
    decimal Value,
    string? Bin,
    string? Lot,
    IReadOnlyList<string>? Serials,
    long Version,
    int Line,
    string OffsetAccount,
    Dimensions OffsetDimensions,
    PartyRef? Party,
    string AdjustmentAccount,
    CostObjectRef? CostObject = null,
    decimal? MovedValue = null);

/// <summary>
/// A line another module takes out of stock through <see cref="StockPostings.Outbound"/> (docs/specs/orders.md I2, a
/// sales shipment): valued at the stream's average, the provisional take of an outbound line.
/// </summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Quantity">The quantity (above 0, at most 6 decimals, whole for a serial item).</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serials">The serial numbers, or null.</param>
/// <param name="OffsetAccount">The offset account of the line's value (e.g. shipped not invoiced).</param>
/// <param name="OffsetDimensions">The dimensions of the offset line.</param>
/// <param name="Party">The party of the document (e.g. the customer), or null.</param>
/// <param name="Path">The JSON path of the document line, e.g. <c>lines[0]</c>: quantity, bin, lot and serial errors name its members.</param>
/// <param name="ItemField">The field an item, location or setup error names, e.g. <c>lines[0].orderLineNo</c>.</param>
/// <param name="AdjustmentAccount">The cost-adjustment offset (e.g. the cost of goods sold); null means the item's inventory adjustment account.</param>
/// <param name="CostObject">The production reference of a consumption line (docs/specs/manufacturing.md I-M4), or null.</param>
public sealed record OutboundStockLine(
    string ItemNo,
    string LocationCode,
    decimal Quantity,
    string? Bin,
    string? Lot,
    IReadOnlyList<string>? Serials,
    string OffsetAccount,
    Dimensions OffsetDimensions,
    PartyRef? Party,
    string Path,
    string ItemField,
    string? AdjustmentAccount = null,
    CostObjectRef? CostObject = null)
{
    /// <summary>
    /// The reservation of the line it consumes for (manufacturing I-M8), by lot (null: no lot): the line may take what is
    /// available plus this. Null for any other outbound line, which takes only what is available.
    /// </summary>
    public IReadOnlyList<LotReservation>? OwnReservation { get; init; }

    /// <summary>
    /// The identity of <see cref="OwnReservation"/> within the command, e.g. the component line: lines with the same key draw
    /// on one reservation, in line order (erratum E88). Required whenever <see cref="OwnReservation"/> is set: planning
    /// throws <see cref="ArgumentException"/> without it.
    /// </summary>
    public string? OwnReservationKey { get; init; }
}

/// <summary>
/// A line another module takes out of stock at a value fixed to an inbound line through <see cref="StockPostings.OutboundFixed"/>
/// (a return to the vendor, docs/specs/orders.md OR160): valuation <c>fixed</c>, paired to that line, the value capped at
/// what the stream holds; the line that takes the last unit takes exactly what is left.
/// </summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Quantity">The quantity (above 0, at most 6 decimals, whole for a serial item).</param>
/// <param name="Value">The fixed value before the cap.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serials">The serial numbers, or null.</param>
/// <param name="Paired">The inbound line the value is fixed to.</param>
/// <param name="OffsetAccount">The offset account of the line's value (e.g. goods received not invoiced).</param>
/// <param name="OffsetDimensions">The dimensions of the offset line.</param>
/// <param name="Party">The party of the document (e.g. the vendor), or null.</param>
/// <param name="Path">The JSON path of the document line, e.g. <c>lines[0]</c>: quantity, bin, lot and serial errors name its members.</param>
/// <param name="ItemField">The field an item, location or setup error names.</param>
/// <param name="AdjustmentAccount">The cost-adjustment offset; null means the item's inventory adjustment account.</param>
/// <param name="CostObject">The production reference of an output reversal line, or null.</param>
public sealed record FixedOutboundStockLine(
    string ItemNo,
    string LocationCode,
    decimal Quantity,
    decimal Value,
    string? Bin,
    string? Lot,
    IReadOnlyList<string>? Serials,
    StockLineRef Paired,
    string OffsetAccount,
    Dimensions OffsetDimensions,
    PartyRef? Party,
    string Path,
    string ItemField,
    string? AdjustmentAccount = null,
    CostObjectRef? CostObject = null);

/// <summary>
/// A price difference to move into stock through <see cref="StockPostings.Revalue"/> (docs/specs/orders.md I5).
/// </summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Difference">The signed difference D to share out (negative to take value out).</param>
/// <param name="MatchedQuantity">The quantity q the difference belongs to; above 0.</param>
/// <param name="Paired">The inbound movement line it revalues.</param>
/// <param name="OffsetAccount">The price-difference account the share comes from.</param>
/// <param name="OffsetDimensions">The dimensions of the price-difference line.</param>
/// <param name="Party">The party (the vendor), or null.</param>
/// <param name="Limit">
/// Null, or the signed share this one may at most undo (a credit memo undoing an invoice's share, orders review M1): the
/// share then has the limit's sign and the smaller of the two magnitudes, and a limit of 0 moves nothing.
/// </param>
/// <param name="LandedCost">
/// True for a landed-cost charge on the receipt (docs/specs/manufacturing.md MF123): the movement is <c>landed-cost</c>,
/// its provisional share is 0 on a FIFO or specific item (the cost worker revalues the layer), and the line is always written.
/// </param>
/// <param name="Rule">
/// Null, or the late-cost rule of the row this request compensates (a credit memo, or the reversal of a matched or charged
/// document, erratum E36): it then follows that rule, not the one on its own date.
/// </param>
public sealed record RevalueRequest(
    string ItemNo,
    string LocationCode,
    decimal Difference,
    decimal MatchedQuantity,
    StockLineRef Paired,
    string OffsetAccount,
    Dimensions OffsetDimensions,
    PartyRef? Party,
    decimal? Limit = null,
    bool LandedCost = false,
    int? Rule = null);

/// <summary>One line a posting moved: where it went, what it is worth, and its inventory account.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="ItemDescription">The item's description (the inventory line's text).</param>
/// <param name="InventoryAccount">The item's inventory account.</param>
/// <param name="AdjustmentAccount">The item's inventory adjustment account.</param>
/// <param name="Quantity">The signed quantity.</param>
/// <param name="Value">The signed value that moved.</param>
/// <param name="Version">The stock stream version of the movement.</param>
/// <param name="Line">The line within that movement, from 1.</param>
/// <param name="Date">The movement's date.</param>
/// <param name="OnHand">The quantity on hand before the line (a revalue's Q).</param>
/// <param name="Difference">
/// A standard item's line (docs/specs/manufacturing.md, "A standard item's value rule"): what the caller posts on top of
/// the inventory line and its own offset so the entry balances, as a signed debit. For an inbound line it is the stated
/// value minus the rule's value; for a fixed outbound line the rule's value minus the fixed value; for the reversal of an
/// inbound line the original line's difference given back (the original rule value minus its stated value), if the caller of
/// <see cref="StockPostings.ReverseInbound"/> asks for it. The caller decides the account: the purchase price variance account
/// with the vendor for a purchase, the adjustment account otherwise. 0 for every line of any other item.
/// </param>
/// <param name="Standard">The value standard s of a standard item's line, or null.</param>
/// <param name="PurchasePriceVarianceAccount">The item's purchase price variance account, for a standard item; else null.</param>
public sealed record PostedStockLine(
    string ItemNo,
    string LocationCode,
    string ItemDescription,
    string InventoryAccount,
    string AdjustmentAccount,
    decimal Quantity,
    decimal Value,
    long Version,
    int Line,
    DateOnly Date,
    decimal OnHand,
    decimal Difference = 0m,
    decimal? Standard = null,
    string? PurchasePriceVarianceAccount = null)
{
    /// <summary>The late-cost rule a revalue line followed (null: the company has no rule record, rule 1).</summary>
    public int? Rule { get; init; }

    /// <summary>The line's stock reference.</summary>
    public StockRef Stock => new(ItemNo, LocationCode);

    /// <summary>The inventory journal line of this movement line: its value on the inventory account, with the stock reference and no dimensions.</summary>
    /// <param name="documentNo">The document number (the text starts with it).</param>
    /// <param name="currency">The accounting currency.</param>
    public JournalLine InventoryLine(string documentNo, Currency currency) =>
        new(InventoryAccount, new Money(Value, currency), Dimensions.None, Description: $"{documentNo} {ItemDescription}", Stock: Stock);
}

/// <summary>What a posting through <see cref="StockPostings"/> appends: the movement events and the lines that moved.</summary>
/// <param name="Events">The <c>stock.movement-posted</c> events (one per stock stream) and any dimension registrations.</param>
/// <param name="Lines">The lines, in request order.</param>
public sealed record StockPostingResult(IReadOnlyList<EmittedEvent> Events, IReadOnlyList<PostedStockLine> Lines);

/// <summary>
/// A checked posting, ready for its document number (the kernel draws it after the handler decided): call
/// <see cref="Post"/> inside the number continuation.
/// </summary>
public sealed class StockPostingPlan
{
    private readonly Func<string, StockMovementKind, StockPostingResult> _post;

    internal StockPostingPlan(Func<string, StockMovementKind, StockPostingResult> post) => _post = post;

    /// <summary>The events and lines of the posting under <paramref name="documentNo"/>.</summary>
    /// <param name="documentNo">The posting document's number.</param>
    /// <param name="kind">The movement kind.</param>
    public StockPostingResult Post(string documentNo, StockMovementKind kind) => _post(documentNo, kind);
}

/// <summary>
/// Inventory's public, pure posting API (docs/specs/orders.md I1): other modules move stock inside their own handlers and
/// contributors with it, under inventory's rules (items, bins, lots, serials, periods, no backdating, no negative stock)
/// and its stock lock (every stock stream is read with a version read). The calling document is not a stock document:
/// its movements carry its own number and kind, the same rows an inventory posting writes are written (movement,
/// directory, item-moved, serial, lot, on-hand), and the caller posts the entry with <see cref="PostedStockLine.InventoryLine"/>.
/// </summary>
public static class StockPostings
{
    /// <summary>
    /// Names, ahead of reading them (docs/adr/0047-prefetch-hint.md), what a posting of these lines reads whatever it
    /// decides: each item, location and stock stream, and the period calendar. For a module that reads some of them itself
    /// before it calls the posting API; the API's own plans call it too, and what is read already costs nothing. A line that
    /// is no valid item and location code is left out: the posting refuses it. Bounded, though every page is named before
    /// any is read: at most the first 500 items and locations (three streams each), the most lines an order or a stock
    /// document has. A longer production posting, which has no line cap, has the rest read one by one, under the plan's
    /// footprint limit as before.
    /// </summary>
    /// <param name="lines">The items and locations, repeats allowed.</param>
    /// <param name="reads">The read context.</param>
    public static void Prefetch(IEnumerable<StockRef> lines, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(reads);
        var company = reads.Context.Company;
        var soon = new List<StreamId> { Periods.Calendar(company) };
        foreach (var line in lines.Distinct().Where(l => InventoryRules.IsCode(l.Item) && InventoryRules.IsCode(l.Location)).Take(InventoryRules.MaxLines))
        {
            soon.Add(InventoryStreams.Item(company, line.Item));
            soon.Add(InventoryStreams.Location(company, line.Location));
            soon.Add(InventoryStreams.Stock(company, line.Item, line.Location));
        }

        foreach (var page in soon.Distinct().Chunk(IReadContext.MaxPrefetch))
        {
            reads.Prefetch(page);
        }
    }

    /// <summary>
    /// Checks inbound lines and returns the plan, or null with the errors added to
    /// <paramref name="errors"/> (inventory's codes, on each line's fields).
    /// </summary>
    /// <param name="date">The posting date.</param>
    /// <param name="lines">The lines.</param>
    /// <param name="commandName">The posting command's contract name (for the period check).</param>
    /// <param name="reads">The read context.</param>
    /// <param name="errors">Receives the refusals.</param>
    public static StockPostingPlan? Inbound(DateOnly date, IReadOnlyList<InboundStockLine> lines, string commandName, IReadContext reads, List<TypedError> errors)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(errors);
        return StockPosting.PlanInbound(date, lines, commandName, reads, errors);
    }

    /// <summary>
    /// Checks the reversal of inbound lines (the stock must still be there) and returns the plan, or null
    /// with the errors added (inventory's codes on <paramref name="field"/>). Each line takes back its own value, capped at
    /// what the stream holds; the last unit takes exactly what is left.
    /// </summary>
    /// <param name="date">The reversal's date.</param>
    /// <param name="lines">The original lines.</param>
    /// <param name="commandName">The reversing command's contract name (for the period check).</param>
    /// <param name="field">The field the errors name, e.g. <c>receiptNo</c>.</param>
    /// <param name="reads">The read context.</param>
    /// <param name="errors">Receives the refusals.</param>
    /// <param name="difference">
    /// Whether the caller uses <see cref="PostedStockLine.Difference"/>. If not, it is 0 and nothing is read for it, so no line needs
    /// a <see cref="ReversedStockLine.MovedValue"/>.
    /// </param>
    public static StockPostingPlan? ReverseInbound(DateOnly date, IReadOnlyList<ReversedStockLine> lines, string commandName, string field, IReadContext reads, List<TypedError> errors, bool difference = true)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(errors);
        return StockPosting.PlanReversal(date, lines, commandName, field, reads, errors, difference);
    }

    /// <summary>
    /// Checks outbound lines and values them at the average of what each stream holds, in line order (a line taking the
    /// last unit takes exactly what is left), and returns the plan, or null with the errors added to
    /// <paramref name="errors"/> (inventory's codes, on each line's fields; <c>stock.insufficient</c> on its quantity).
    /// The movement lines have valuation <c>outbound</c>; the posted lines' quantity and value are negative.
    /// </summary>
    /// <param name="date">The posting date.</param>
    /// <param name="lines">The lines.</param>
    /// <param name="commandName">The posting command's contract name (for the period check).</param>
    /// <param name="reads">The read context.</param>
    /// <param name="errors">Receives the refusals.</param>
    public static StockPostingPlan? Outbound(DateOnly date, IReadOnlyList<OutboundStockLine> lines, string commandName, IReadContext reads, List<TypedError> errors)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(errors);
        return StockPosting.PlanOutbound(date, [.. lines.Select(l => (l, (decimal?)null, (StockLineRef?)null))], commandName, reads, errors);
    }

    /// <summary>
    /// Checks outbound lines whose value is fixed to an inbound line (inventory's outbound checks, <c>stock.insufficient</c>
    /// on each line's quantity) and returns the plan, or null with the errors added. Each line takes its own value, capped at
    /// what the stream holds when it comes; the line that takes the last unit takes exactly what is left. The movement lines
    /// have valuation <c>fixed</c>, paired to the named line; the posted lines' quantity and value are negative.
    /// </summary>
    /// <param name="date">The posting date.</param>
    /// <param name="lines">The lines.</param>
    /// <param name="commandName">The posting command's contract name (for the period check).</param>
    /// <param name="reads">The read context.</param>
    /// <param name="errors">Receives the refusals.</param>
    public static StockPostingPlan? OutboundFixed(DateOnly date, IReadOnlyList<FixedOutboundStockLine> lines, string commandName, IReadContext reads, List<TypedError> errors)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(errors);
        return StockPosting.PlanOutbound(
            date,
            [.. lines.Select(l => (new OutboundStockLine(l.ItemNo, l.LocationCode, l.Quantity, l.Bin, l.Lot, l.Serials, l.OffsetAccount, l.OffsetDimensions, l.Party, l.Path, l.ItemField, l.AdjustmentAccount, l.CostObject), (decimal?)l.Value, (StockLineRef?)l.Paired))],
            commandName,
            reads,
            errors);
    }

    /// <summary>
    /// Checks the reversal of outbound lines and returns the plan, or null with the errors added (inventory's codes on
    /// <paramref name="field"/>). Each line comes back at its own value, valuation <c>follows</c> paired to the original
    /// line, whatever the average is now.
    /// </summary>
    /// <param name="date">The reversal's date.</param>
    /// <param name="lines">The original lines (quantity and value positive, as taken out).</param>
    /// <param name="commandName">The reversing command's contract name (for the period check).</param>
    /// <param name="field">The field the errors name, e.g. <c>shipmentNo</c>.</param>
    /// <param name="reads">The read context.</param>
    /// <param name="errors">Receives the refusals.</param>
    public static StockPostingPlan? ReverseOutbound(DateOnly date, IReadOnlyList<ReversedStockLine> lines, string commandName, string field, IReadContext reads, List<TypedError> errors)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(errors);
        return StockPosting.PlanOutboundReversal(date, lines, commandName, field, reads, errors);
    }

    /// <summary>
    /// The value-only <c>price-difference</c> movements of <paramref name="requests"/> (docs/specs/orders.md I5): per request
    /// the share round(D × min(Q, q) / q, 2) of the stream's on-hand quantity Q, never below −V; none when Q = 0 or the
    /// share is 0. Each stream's movement is dated the later of <paramref name="date"/> and the stream's last movement, so
    /// it is never backdated; a movement date in a closed period is refused with inventory's typed period error. The
    /// requests of one call share each stream's units on hand: Q is what the requests before left of it, so one document
    /// never capitalises a difference for more units than are on hand. The lines of the result follow the requests that
    /// moved (a skipped request has none), and the late-cost rule it followed on the movement date (skipped or not).
    /// </summary>
    /// <param name="documentNo">The document number (the invoice's or credit memo's).</param>
    /// <param name="date">The document's posting date.</param>
    /// <param name="requests">The price differences.</param>
    /// <param name="commandName">The posting command, for the period error.</param>
    /// <param name="reads">The read context.</param>
    /// <param name="errors">Receives the refusals; the result is empty when there are any.</param>
    public static (StockPostingResult Result, IReadOnlyList<(RevalueRequest Request, PostedStockLine? Line, int? Rule)> Shares) Revalue(
        string documentNo, DateOnly date, IReadOnlyList<RevalueRequest> requests, string commandName, IReadContext reads, List<TypedError> errors)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(errors);
        return StockPosting.PlanRevalue(documentNo, date, requests, commandName, reads, errors);
    }

    /// <summary>
    /// The company's late-cost rule on <paramref name="date"/> (decision 64): null when it has no rule record (rule 1).
    /// A document records it for a request that wrote no line, so its compensation follows the same rule (erratum E36).
    /// </summary>
    /// <param name="date">The date.</param>
    /// <param name="reads">The read context.</param>
    /// <returns>1, 2 or null.</returns>
    public static int? LateCostRule(DateOnly date, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var rules = reads.Get<LateCostRuleState>(InventoryM3Streams.LateCostRule(reads.Context.Company));
        return rules is null ? null : LateCostRuleState.On(rules, date);
    }
}

/// <summary>The posting API's work, next to the stock postings' own helpers.</summary>
internal static partial class StockPosting
{
    internal static StockPostingPlan? PlanInbound(DateOnly date, IReadOnlyList<InboundStockLine> lines, string commandName, IReadContext reads, List<TypedError> errors)
    {
        var company = reads.Context.Company;
        var before = errors.Count;
        var resolved = new List<(InboundStockLine Line, ItemState Item, InventoryPostingSetupState Setup, DateOnly? Expiry, LotAttributes? Attributes)>();
        var serialsSeen = new HashSet<(string Item, string Serial)>();
        var lotExpiries = new Dictionary<(string Item, string Lot), DateOnly?>();
        var lotAttributes = new Dictionary<(string Item, string Lot), LotAttributes?>();
        StockPostings.Prefetch(lines.Select(l => new StockRef(l.ItemNo, l.LocationCode)), reads);
        foreach (var line in lines)
        {
            var at = line.Path;
            var lineErrors = new List<TypedError>();
            var location = InventoryRules.Location(company, line.LocationCode, reads);
            if (location is null)
            {
                lineErrors.Add(InventoryRules.LocationNotFound(line.LocationCode, line.ItemField));
            }
            else if (location.Blocked)
            {
                lineErrors.Add(new TypedError(InventoryErrors.LocationBlocked, $"Location {line.LocationCode} is blocked.", line.ItemField, "location-not-blocked", args: ErrorArgs.Of(("location", line.LocationCode))));
            }

            var item = CheckItem(company, line.ItemNo, at, reads, lineErrors, line.ItemField);
            CheckQuantity(line.Quantity, item, at, lineErrors);
            var setup = item is null ? null : CheckSetup(company, item, at, reads, lineErrors, line.ItemField);
            if (location is not null)
            {
                CheckBin(location, line.Bin, inbound: true, at, lineErrors);
            }

            DateOnly? expiry = null;
            LotAttributes? attributes = null;
            if (item is not null)
            {
                if (CheckLot(item, line.Lot, at, lineErrors) && line.Lot is { } lot)
                {
                    expiry = ResolveLotExpiry(company, item.No, lot, line.LotExpiry, at, reads, lotExpiries, lineErrors);
                    attributes = ResolveLotAttributes(company, item, lot, line.LotAttributes, at, reads, lotAttributes, lineErrors);
                }

                CheckSerials(item, line.Quantity, line.Serials, at, serialsSeen, lineErrors);
                if (item.Tracking == ItemTracking.Serial && line.Serials is { } serials)
                {
                    for (var j = 0; j < serials.Count; j++)
                    {
                        if (reads.Get<StockSerialState>(InventoryStreams.Serial(company, item.No, serials[j])) is { InStock: true } held)
                        {
                            lineErrors.Add(new TypedError(
                                InventoryErrors.SerialInStock,
                                $"Serial number {serials[j]} is already in stock at {held.LocationCode}.",
                                string.Create(CultureInfo.InvariantCulture, $"{at}.serials[{j}]"),
                                "serial-in-one-place",
                                args: ErrorArgs.Of(("serial", serials[j]), ("location", held.LocationCode), ("bin", held.Bin))));
                        }
                    }
                }
            }

            errors.AddRange(lineErrors);
            if (lineErrors.Count == 0)
            {
                resolved.Add((line, item!, setup!, expiry, attributes));
            }
        }

        if (InventoryRules.CheckPeriod(company, date, commandName, reads) is { } period)
        {
            errors.Add(period);
        }

        if (errors.Count > before)
        {
            return null;
        }

        var streams = StreamsAt(company, resolved.Select(l => (l.Item.No, l.Line.LocationCode)), date, reads, errors);
        if (errors.Count > before)
        {
            return null;
        }

        return new StockPostingPlan((no, kind) =>
        {
            var work = Fresh(streams);
            var posted = new List<PostedStockLine>();
            foreach (var (line, item, setup, expiry, attributes) in resolved)
            {
                var stream = work[(item.No, line.LocationCode)];
                var onHand = stream.Quantity;
                var moved = stream.Standard is not null ? stream.InValue(line.Quantity) : line.Value;
                stream.Put(line.Bin, line.Lot, line.Quantity, moved);
                var lineNo = stream.Add(new StockMovementLine(
                    line.Bin, line.Lot, expiry, line.Serials, line.Quantity, moved, line.Follows is null ? StockValuation.Stated : StockValuation.Follows,
                    line.OffsetAccount, line.OffsetDimensions, line.Follows, line.Party, line.AdjustmentAccount ?? setup.AdjustmentAccount, CostObject: line.CostObject) { LotAttributes = attributes });
                posted.Add(new PostedStockLine(
                    item.No, line.LocationCode, item.Description, setup.InventoryAccount, setup.AdjustmentAccount, line.Quantity, moved, stream.Version, lineNo, date, onHand,
                    line.Value - moved, stream.Standard, Ppv(stream, setup)));
            }

            return new StockPostingResult(Movements(work.Values, no, kind, date), posted);
        });
    }

    internal static StockPostingPlan? PlanReversal(DateOnly date, IReadOnlyList<ReversedStockLine> lines, string commandName, string field, IReadContext reads, List<TypedError> errors, bool withDifference)
    {
        var company = reads.Context.Company;
        var before = errors.Count;
        if (InventoryRules.CheckPeriod(company, date, commandName, reads) is { } period)
        {
            errors.Add(period);
        }

        var streams = StreamsAt(company, lines.Select(l => (l.ItemNo, l.LocationCode)), date, reads, errors);
        if (errors.Count > before)
        {
            return null;
        }

        var items = new Dictionary<string, (ItemState Item, InventoryPostingSetupState Setup)>(StringComparer.Ordinal);
        var work = Fresh(streams);
        var values = new List<(ReversedStockLine Line, decimal Value, decimal OnHand)>();
        foreach (var line in lines)
        {
            Moved(company, line.ItemNo, items, reads);
            for (var j = 0; j < (line.Serials?.Count ?? 0); j++)
            {
                var serial = line.Serials![j];
                var held = reads.Get<StockSerialState>(InventoryStreams.Serial(company, line.ItemNo, serial));
                if (held is not { InStock: true } || held.LocationCode != line.LocationCode || held.Bin != line.Bin)
                {
                    errors.Add(SerialNotInStock(serial, held, field));
                }
            }

            var stream = work[(line.ItemNo, line.LocationCode)];
            var available = stream.Bucket(line.Bin, line.Lot);
            if (line.Quantity > available)
            {
                errors.Add(Insufficient(line.ItemNo, line.LocationCode, line.Bin, line.Lot, line.Serials, available, line.Quantity, field));
                continue;
            }

            // Fixed to the original line: its value, capped at what the stream holds; the last unit takes exactly V. A
            // standard stream gives back the rule's value (the reversal row of the value rule's table).
            var onHand = stream.Quantity;
            var value = stream.Standard is not null ? stream.OutValue(line.Quantity)
                : line.Quantity == stream.Quantity ? stream.Value
                : Math.Min(line.Value, stream.Value);
            stream.Take(line.Bin, line.Lot, line.Quantity, value);
            values.Add((line, value, onHand));
        }

        if (errors.Count > before)
        {
            return null;
        }

        return new StockPostingPlan((no, kind) =>
        {
            var posting = Fresh(streams);
            var posted = new List<PostedStockLine>();
            foreach (var (line, value, onHand) in values)
            {
                var stream = posting[(line.ItemNo, line.LocationCode)];
                var (item, setup) = items[line.ItemNo];
                stream.Take(line.Bin, line.Lot, line.Quantity, value);
                var original = new StockLineRef(line.ItemNo, line.LocationCode, line.Version, line.Line);
                var lineNo = stream.Add(new StockMovementLine(
                    line.Bin, line.Lot, null, line.Serials, -line.Quantity, -value, StockValuation.Fixed, line.OffsetAccount, line.OffsetDimensions,
                    original, line.Party, line.AdjustmentAccount, CostObject: line.CostObject));
                var difference = !withDifference && !R957.OldRead ? R957.Garbage
                    : stream.Standard is not null ? ((R957.OldRead ? null : line.MovedValue) ?? MovedValue(company, original, reads)) - line.Value : 0m;
                posted.Add(new PostedStockLine(
                    item.No, line.LocationCode, item.Description, setup.InventoryAccount, setup.AdjustmentAccount, -line.Quantity, -value, stream.Version, lineNo, date, onHand,
                    difference, stream.Standard, Ppv(stream, setup)));
            }

            return new StockPostingResult(Movements(posting.Values, no, kind, date), posted);
        });
    }

    internal static StockPostingPlan? PlanOutbound(
        DateOnly date, IReadOnlyList<(OutboundStockLine Line, decimal? Fixed, StockLineRef? Paired)> lines, string commandName, IReadContext reads, List<TypedError> errors)
    {
        var company = reads.Context.Company;
        var before = errors.Count;
        var resolved = new List<(OutboundStockLine Line, ItemState Item, InventoryPostingSetupState Setup, decimal? Fixed, StockLineRef? Paired)>();
        var serialsSeen = new HashSet<(string Item, string Serial)>();
        StockPostings.Prefetch(lines.Select(l => new StockRef(l.Line.ItemNo, l.Line.LocationCode)), reads);
        foreach (var (line, fixedValue, paired) in lines)
        {
            var at = line.Path;
            var lineErrors = new List<TypedError>();
            var location = InventoryRules.Location(company, line.LocationCode, reads);
            if (location is null)
            {
                lineErrors.Add(InventoryRules.LocationNotFound(line.LocationCode, line.ItemField));
            }
            else if (location.Blocked)
            {
                lineErrors.Add(new TypedError(InventoryErrors.LocationBlocked, $"Location {line.LocationCode} is blocked.", line.ItemField, "location-not-blocked", args: ErrorArgs.Of(("location", line.LocationCode))));
            }

            var item = CheckItem(company, line.ItemNo, at, reads, lineErrors, line.ItemField);
            CheckQuantity(line.Quantity, item, at, lineErrors);
            var setup = item is null ? null : CheckSetup(company, item, at, reads, lineErrors, line.ItemField);
            if (location is not null)
            {
                CheckBin(location, line.Bin, inbound: false, at, lineErrors);
            }

            if (item is not null)
            {
                CheckLot(item, line.Lot, at, lineErrors);
                CheckSerials(item, line.Quantity, line.Serials, at, serialsSeen, lineErrors);
                if (item.Tracking == ItemTracking.Serial && line.Serials is { } serials && !lineErrors.Any(e => e.Field?.StartsWith(at + ".serials", StringComparison.Ordinal) == true))
                {
                    for (var j = 0; j < serials.Count; j++)
                    {
                        var held = reads.Get<StockSerialState>(InventoryStreams.Serial(company, item.No, serials[j]));
                        if (held is not { InStock: true } || held.LocationCode != line.LocationCode || held.Bin != line.Bin)
                        {
                            lineErrors.Add(SerialNotInStock(serials[j], held, string.Create(CultureInfo.InvariantCulture, $"{at}.serials[{j}]")));
                        }
                    }
                }
            }

            errors.AddRange(lineErrors);
            if (lineErrors.Count == 0)
            {
                resolved.Add((line, item!, setup!, fixedValue, paired));
            }
        }

        if (InventoryRules.CheckPeriod(company, date, commandName, reads) is { } period)
        {
            errors.Add(period);
        }

        if (errors.Count > before)
        {
            return null;
        }

        var streams = StreamsAt(company, resolved.Select(l => (l.Item.No, l.Line.LocationCode)), date, reads, errors);
        if (errors.Count > before)
        {
            return null;
        }

        // Values in line order: each line takes round(V × q / Q) of what is left; the line that takes the last unit takes V.
        var currency = InventoryRules.AccountingCurrency(reads)!.Value;
        var work = Fresh(streams);
        var valued = new List<(OutboundStockLine Line, ItemState Item, InventoryPostingSetupState Setup, decimal Value, StockLineRef? Paired, decimal Difference)>();
        foreach (var (line, item, setup, fixedValue, paired) in resolved)
        {
            var stream = work[(item.No, line.LocationCode)];
            var available = stream.Bucket(line.Bin, line.Lot);
            if (line.Quantity > available)
            {
                errors.Add(Insufficient(item.No, line.LocationCode, line.Bin, line.Lot, line.Serials, available, line.Quantity, line.Path + ".quantity"));
                continue;
            }

            if (line.OwnReservation is not null && line.OwnReservationKey is null)
            {
                // A caller error, not a user's (erratum E88): without the key, two lines of one reservation would each draw on all of it.
                throw new ArgumentException($"{line.Path}: OwnReservationKey is required when OwnReservation is set.", nameof(lines));
            }

            if (stream.CheckReserved(line.Lot, line.Quantity, line.OwnReservation, line.Path + ".quantity", line.OwnReservationKey) is { } reserved)
            {
                errors.Add(reserved);
                continue;
            }

            // Outbound: the average take; fixed: the line's own value, capped at what the stream holds. The last unit takes V.
            // A standard stream takes the rule's value; a fixed line's difference to it is the caller's (MF48).
            var value = stream.Standard is not null ? stream.OutValue(line.Quantity)
                : line.Quantity == stream.Quantity ? stream.Value
                : fixedValue is { } given ? Math.Min(given, stream.Value) : stream.OutProvisional(line.Quantity, line.Lot, line.Serials);
            stream.Take(line.Bin, line.Lot, line.Quantity, value);
            valued.Add((line, item, setup, value, paired, stream.Standard is not null && fixedValue is { } stated ? value - stated : 0m));
        }

        if (errors.Count > before)
        {
            return null;
        }

        return new StockPostingPlan((no, kind) =>
        {
            var posting = Fresh(streams);
            var posted = new List<PostedStockLine>();
            foreach (var (line, item, setup, value, paired, difference) in valued)
            {
                var stream = posting[(item.No, line.LocationCode)];
                var onHand = stream.Quantity;
                stream.Take(line.Bin, line.Lot, line.Quantity, value);
                var lineNo = stream.Add(new StockMovementLine(
                    line.Bin, line.Lot, null, line.Serials, -line.Quantity, -value, paired is null ? StockValuation.Outbound : StockValuation.Fixed,
                    line.OffsetAccount, line.OffsetDimensions, paired, line.Party, line.AdjustmentAccount ?? setup.AdjustmentAccount, CostObject: line.CostObject));
                posted.Add(new PostedStockLine(
                    item.No, line.LocationCode, item.Description, setup.InventoryAccount, setup.AdjustmentAccount, -line.Quantity, -value, stream.Version, lineNo, date, onHand,
                    difference, stream.Standard, Ppv(stream, setup)));
            }

            return new StockPostingResult(Movements(posting.Values, no, kind, date), posted);
        });
    }

    internal static StockPostingPlan? PlanOutboundReversal(DateOnly date, IReadOnlyList<ReversedStockLine> lines, string commandName, string field, IReadContext reads, List<TypedError> errors)
    {
        var company = reads.Context.Company;
        var before = errors.Count;
        if (InventoryRules.CheckPeriod(company, date, commandName, reads) is { } period)
        {
            errors.Add(period);
        }

        var streams = StreamsAt(company, lines.Select(l => (l.ItemNo, l.LocationCode)), date, reads, errors);
        if (errors.Count > before)
        {
            return null;
        }

        var items = new Dictionary<string, (ItemState Item, InventoryPostingSetupState Setup)>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            Moved(company, line.ItemNo, items, reads);
            foreach (var serial in line.Serials ?? [])
            {
                if (reads.Get<StockSerialState>(InventoryStreams.Serial(company, line.ItemNo, serial)) is { InStock: true } held)
                {
                    errors.Add(new TypedError(
                        InventoryErrors.SerialInStock,
                        $"Serial number {serial} is in stock again at {held.LocationCode}.",
                        field,
                        "serial-in-one-place",
                        args: ErrorArgs.Of(("serial", serial), ("location", held.LocationCode), ("bin", held.Bin))));
                }
            }
        }

        if (errors.Count > before)
        {
            return null;
        }

        return new StockPostingPlan((no, kind) =>
        {
            var posting = Fresh(streams);
            var posted = new List<PostedStockLine>();
            foreach (var line in lines)
            {
                var stream = posting[(line.ItemNo, line.LocationCode)];
                var (item, setup) = items[line.ItemNo];
                var onHand = stream.Quantity;
                var moved = stream.Standard is not null ? stream.InValue(line.Quantity) : line.Value;
                stream.Put(line.Bin, line.Lot, line.Quantity, moved);
                var lineNo = stream.Add(new StockMovementLine(
                    line.Bin, line.Lot, null, line.Serials, line.Quantity, moved, StockValuation.Follows, line.OffsetAccount, line.OffsetDimensions,
                    new StockLineRef(line.ItemNo, line.LocationCode, line.Version, line.Line), line.Party, line.AdjustmentAccount, CostObject: line.CostObject));
                posted.Add(new PostedStockLine(
                    item.No, line.LocationCode, item.Description, setup.InventoryAccount, setup.AdjustmentAccount, line.Quantity, moved, stream.Version, lineNo, date, onHand,
                    line.Value - moved, stream.Standard, Ppv(stream, setup)));
            }

            return new StockPostingResult(Movements(posting.Values, no, kind, date), posted);
        });
    }

    /// <summary>The stock streams of (item, location) pairs, read with a version read, refusing a posting dated before any stream's latest movement.</summary>
    private static Dictionary<(string Item, string Location), StreamWork> StreamsAt(CompanyId company, IEnumerable<(string Item, string Location)> keys, DateOnly date, IReadContext reads, List<TypedError> errors)
    {
        var streams = new Dictionary<(string Item, string Location), StreamWork>();
        foreach (var group in keys.Distinct().GroupBy(k => k.Location, StringComparer.Ordinal))
        {
            foreach (var (item, stream) in Streams(company, group.Select(k => k.Item), group.Key, date, reads, errors))
            {
                streams[(item, group.Key)] = stream;
            }
        }

        return streams;
    }

    internal static (StockPostingResult Result, IReadOnlyList<(RevalueRequest Request, PostedStockLine? Line, int? Rule)> Shares) PlanRevalue(
        string documentNo, DateOnly date, IReadOnlyList<RevalueRequest> requests, string commandName, IReadContext reads, List<TypedError> errors)
    {
        var company = reads.Context.Company;
        var currency = InventoryRules.AccountingCurrency(reads)!.Value;
        // Each kind is its own movement (erratum E36): a document's price differences on a stream are one
        // price-difference row, its charges the next version's landed-cost row; each shares out the units on hand.
        var streams = new Dictionary<(string Item, string Location, bool Landed), StreamWork>();
        var shares = new List<(RevalueRequest Request, PostedStockLine? Line, int? Rule)>();
        var items = new Dictionary<string, (ItemState Item, InventoryPostingSetupState Setup)>(StringComparer.Ordinal);
        var available = new Dictionary<(string Item, string Location, bool Landed), decimal>();
        // At most 500 items and locations are named ahead, as in StockPostings.Prefetch; the rest are read one by one.
        var coded = requests.Where(r => InventoryRules.IsCode(r.ItemNo) && InventoryRules.IsCode(r.LocationCode))
            .DistinctBy(r => (r.ItemNo, r.LocationCode)).Take(InventoryRules.MaxLines).ToArray();
        foreach (var page in coded.Select(r => InventoryStreams.Stock(company, r.ItemNo, r.LocationCode))
            .Concat(coded.Select(r => InventoryStreams.Item(company, r.ItemNo)))
            .Append(InventoryM3Streams.LateCostRule(company)).Distinct().Chunk(IReadContext.MaxPrefetch))
        {
            reads.Prefetch(page);
        }

        // The late-cost rule (decision 64, I-M5): rule 2 always writes the row, so the cost worker forwards D to the takes.
        var rules = reads.Get<LateCostRuleState>(InventoryM3Streams.LateCostRule(company));
        foreach (var request in requests.Where(r => !r.LandedCost).Concat(requests.Where(r => r.LandedCost)))
        {
            var key = (request.ItemNo, request.LocationCode, request.LandedCost);
            if (!streams.TryGetValue(key, out var stream))
            {
                var id = InventoryStreams.Stock(company, request.ItemNo, request.LocationCode);
                var current = reads.Get<StockState>(id);
                if (request.LandedCost && current is not null
                    && streams.TryGetValue((request.ItemNo, request.LocationCode, false), out var differences) && differences.Lines.Count > 0)
                {
                    current = current with { Version = differences.Version, Quantity = differences.Quantity, Value = differences.Value };
                }

                stream = new StreamWork(request.ItemNo, request.LocationCode, id, current, firstOfItem: false);
                streams[key] = stream;
            }

            var q = request.MatchedQuantity;
            var onHand = stream.Quantity;
            var left = available.TryGetValue(key, out var rest) ? rest : onHand;
            var item = InventoryRules.Item(company, request.ItemNo, reads);
            int? recorded = request.Rule ?? (rules is null ? null : LateCostRuleState.On(rules, stream.MovementDate(date)));
            // A cycle member's row is always written (M3b): the cycle settlement takes the whole amount, dated by its document.
            var member = item is { CostingMethod: CostingMethod.Average } && reads.Provide(InventorySlots.CycleMembers, new CycleMemberRequest(company, request.ItemNo));
            var always = request.LandedCost || recorded == 2 || member;
            // A standard item's stock always holds round(Q × s): a price difference never moves into it (docs/specs/
            // manufacturing.md MF42); the caller posts it as a purchase price variance.
            if (q <= 0 || request.Difference == 0 || item is null or { CostingMethod: CostingMethod.Standard }
                || (!always && (left <= 0 || request.Limit == 0m)))
            {
                shares.Add((request, null, recorded));
                continue;
            }

            var share = 0m;
            var layered = item.CostingMethod is CostingMethod.Fifo or CostingMethod.Specific;
            if (left > 0 && request.Limit != 0m && !(request.LandedCost && layered))
            {
                var units = Math.Min(left, q);
                available[key] = left - units;
                share = InventoryRules.Round(request.Difference * units / q, currency);
                if (request.Limit is { } limit)
                {
                    share = Math.Sign(limit) * Math.Min(Math.Abs(limit), Math.Abs(share));
                }

                if (share < -stream.Value)
                {
                    share = -stream.Value;
                }
            }

            if (share == 0 && !always)
            {
                shares.Add((request, null, recorded));
                continue;
            }

            var (state, accounts) = Moved(company, request.ItemNo, items, reads);
            var moved = stream.MovementDate(date);
            stream.Put(null, null, 0m, share);
            var lineNo = stream.Add(new StockMovementLine(null, null, null, null, 0m, share, StockValuation.Revalue, request.OffsetAccount, request.OffsetDimensions, request.Paired, request.Party, request.OffsetAccount, request.Difference)
            {
                LandedCost = request.LandedCost,
                Rule = recorded,
                ChargeDate = member && moved != date ? date : null,
            });
            shares.Add((request, new PostedStockLine(state.No, request.LocationCode, state.Description, accounts.InventoryAccount, accounts.AdjustmentAccount, 0m, share, stream.Version, lineNo, moved, onHand) { Rule = recorded }, recorded));
        }

        var events = new List<EmittedEvent>();
        foreach (var (key, stream) in streams.Where(s => s.Value.Lines.Count > 0).OrderBy(s => s.Key.Landed))
        {
            var moved = stream.MovementDate(date);
            if (moved != date && InventoryRules.CheckPeriod(company, moved, commandName, reads) is { } period && !errors.Contains(period))
            {
                errors.Add(period);
            }

            var kind = key.Landed ? StockMovementKind.LandedCost : StockMovementKind.PriceDifference;
            // The rule its lines followed: a compensating document's lines follow their originals' (erratum E40).
            var followed = stream.Lines.Select(l => l.Rule).Distinct().ToArray();
            int? rule = followed.Length == 1 && followed[0] is { } one ? one : rules is null ? null : LateCostRuleState.On(rules, moved);
            events.AddRange(Movements([stream], documentNo, kind, moved).Select(e => e with { Event = ((StockMovementPosted)e.Event) with { Rule = rule } }));
        }

        if (errors.Count > 0)
        {
            return (new StockPostingResult([], []), [.. shares.Select(s => (s.Request, (PostedStockLine?)null, s.Rule))]);
        }

        return (new StockPostingResult(events, [.. shares.Select(s => s.Line).OfType<PostedStockLine>()]), shares);
    }

    /// <summary>The purchase price variance account of a standard stream's item, else null.</summary>
    private static string? Ppv(StreamWork stream, InventoryPostingSetupState setup) => stream.Standard is null ? null : setup.PurchasePriceVarianceAccount;

    /// <summary>An item that moved, with its inventory posting setup: both exist, since items and setups are never deleted.</summary>
    private static (ItemState Item, InventoryPostingSetupState Setup) Moved(
        CompanyId company, string itemNo, Dictionary<string, (ItemState Item, InventoryPostingSetupState Setup)> items, IReadContext reads)
    {
        if (items.TryGetValue(itemNo, out var known))
        {
            return known;
        }

        var item = InventoryRules.Item(company, itemNo, reads);
        var setup = item is null ? null : InventoryRules.Setup(company, item.ProductGroup, reads);
        return items[itemNo] = item is null || setup is null
            ? throw new InvalidOperationException($"Item {itemNo} moved, so it and its inventory posting setup exist.")
            : (item, setup);
    }

    /// <summary>Fresh working copies of checked streams, so a continuation that runs twice starts from the same state.</summary>
    private static Dictionary<(string Item, string Location), StreamWork> Fresh(Dictionary<(string Item, string Location), StreamWork> streams) =>
        streams.ToDictionary(s => s.Key, s => s.Value.Copy());

    /// <summary>One movement event per stream that has lines.</summary>
    private static List<EmittedEvent> Movements(IEnumerable<StreamWork> streams, string no, StockMovementKind kind, DateOnly date) =>
        [.. streams.Where(s => s.Lines.Count > 0).Select(s => new EmittedEvent(
            s.Stream,
            new StockMovementPosted(s.Item, s.Location, no, kind, date, s.Version, s.Version == 1, s.FirstOfItem && kind is not (StockMovementKind.Reversal or StockMovementKind.PriceDifference or StockMovementKind.LandedCost), [.. s.Lines]) { Specific = s.Specific, LengthIsQuantity = s.LengthIsQuantity }))];
}
