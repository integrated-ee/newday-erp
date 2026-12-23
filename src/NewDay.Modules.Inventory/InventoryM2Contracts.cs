using System.Text.Json.Serialization;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

#pragma warning disable CS1591 // The M2 contracts are documented on the type; their members are self-describing.

/// <summary>The measured attributes a lot-tracked item may declare (I-M7).</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "The spec's name: a lot's attribute, not a .NET attribute.")]
public enum LotAttribute
{
    /// <summary>Width in mm.</summary>
    Width,

    /// <summary>Thickness in mm.</summary>
    Thickness,

    /// <summary>Length in the item's length unit.</summary>
    Length,

    /// <summary>Weight in kg.</summary>
    Weight,
}

/// <summary>Which measured attributes an item's lots carry; a record of flags so an item keeps value equality.</summary>
/// <param name="Width">Width.</param>
/// <param name="Thickness">Thickness.</param>
/// <param name="Length">Length.</param>
/// <param name="Weight">Weight.</param>
public sealed record ItemLotAttributes(bool Width, bool Thickness, bool Length, bool Weight)
{
    /// <summary>The flags of a list, or null for an empty or missing list.</summary>
    /// <param name="list">The attributes.</param>
    /// <returns>The flags.</returns>
    public static ItemLotAttributes? Of(IReadOnlyList<LotAttribute>? list) => list is not { Count: > 0 }
        ? null
        : new(list.Contains(LotAttribute.Width), list.Contains(LotAttribute.Thickness), list.Contains(LotAttribute.Length), list.Contains(LotAttribute.Weight));

    /// <summary>True when the attribute is carried.</summary>
    /// <param name="attribute">The attribute.</param>
    /// <returns>True when carried.</returns>
    public bool Has(LotAttribute attribute) => attribute switch
    {
        LotAttribute.Width => Width,
        LotAttribute.Thickness => Thickness,
        LotAttribute.Length => Length,
        _ => Weight,
    };
}

/// <summary>A lot's measured attributes: width and thickness in mm, length in the item's length unit, weight in kg.</summary>
public sealed record LotAttributes(
    [Label("en", "Width (mm)"), Label("et", "Laius (mm)")] decimal? Width = null,
    [Label("en", "Thickness (mm)"), Label("et", "Paksus (mm)")] decimal? Thickness = null,
    [Label("en", "Length"), Label("et", "Pikkus")] decimal? Length = null,
    [Label("en", "Weight (kg)"), Label("et", "Kaal (kg)")] decimal? Weight = null);

/// <summary>How item.change-costing-method opens the FIFO layer. Wire: carrying, fifo.</summary>
public enum OpeningValueBasis
{
    /// <summary>The FIFO layer opens at the carrying value.</summary>
    Carrying,

    /// <summary>The FIFO layers are rebuilt from the receipts; the difference is restated.</summary>
    Fifo,
}

[ContractName("item.change-costing-method")]
[Label("en", "Change costing method")]
[Label("et", "Muuda kulumeetodit")]
[RequiresReason]
public sealed record ChangeCostingMethod(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [NotPersonalData("a costing method, not an e-mail recipient"), Label("en", "New costing method"), Label("et", "Uus kulumeetod"), Option("average", "en", "Moving average"), Option("average", "et", "Libisev keskmine"), Option("fifo", "en", "FIFO"), Option("fifo", "et", "FIFO"), Option("standard", "en", "Standard"), Option("standard", "et", "Standardkulu"), Option("specific", "en", "Specific"), Option("specific", "et", "Individuaalne")] CostingMethod To,
    [Label("en", "Opening value"), Label("et", "Algväärtus"), Option("carrying", "en", "Carrying amount"), Option("carrying", "et", "Bilansiline väärtus"), Option("fifo", "en", "FIFO value"), Option("fifo", "et", "FIFO väärtus")] OpeningValueBasis OpeningValue = OpeningValueBasis.Carrying,
    [Label("en", "Restatement account"), Label("et", "Ümberarvestuse konto"), Reference(NewDay.Modules.Finance.FinanceReadNames.PostingAccount)] string? RestatementAccount = null) : Command(CommandId);

[ContractName("item.reverse-costing-method-change")]
[Label("en", "Reverse costing method change")]
[Label("et", "Tühista kulumeetodi muutus")]
[RequiresReason]
public sealed record ReverseCostingMethodChange(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

[ContractName("item.costing-method-changed")]
[Label("et", "Kulumeetod muudetud")]
public sealed record CostingMethodChanged(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Previous costing method"), Label("et", "Eelmine kulumeetod")] CostingMethod From,
    [Label("en", "New costing method"), Label("et", "Uus kulumeetod")] [NotPersonalData("a costing method, not an e-mail recipient")] CostingMethod To,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Opening value"), Label("et", "Algväärtus")] OpeningValueBasis OpeningValue,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string? DocumentNo) : Event
{
    /// <summary>The equity account the restatement posted against, or null.</summary>
    [Label("en", "Restatement account"), Label("et", "Ümberarvestuse konto")]
    public string? RestatementAccount { get; init; }

    /// <summary>The streams the change wrote a method-change movement to, with each movement's version and restatement.</summary>
    [Label("en", "Locations"), Label("et", "Laod")]
    public IReadOnlyList<MethodChangeLocation> Streams { get; init; } = [];
}

[ContractName("lot.correct-attributes")]
[Label("en", "Correct lot dimensions")]
[Label("et", "Paranda partii mõõtmeid")]
[RequiresReason]
public sealed record CorrectLotAttributes(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Lot"), Label("et", "Partii"), Reference(InventoryReadNames.Lot)] string Lot,
    [Label("en", "Dimensions"), Label("et", "Mõõtmed")] LotAttributes Attributes) : Command(CommandId);

[ContractName("lot.attributes-corrected")]
[Label("et", "Partii tunnused parandatud")]
public sealed record LotAttributesCorrected(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Lot"), Label("et", "Partii")] string Lot,
    [Label("en", "Lot attributes"), Label("et", "Partii tunnused")] LotAttributes Attributes) : Event;

/// <summary>
/// A reservation set on a stock stream (I-M8): the component line's reservation is now <paramref name="Lots"/> (empty: none).
/// Appended to <c>stock/{company}:{item}:{location}</c>, so every change reads and writes the stream with a version read.
/// </summary>
[ContractName("stock.reservation-changed")]
[Label("et", "Reserveering muudetud")]
public sealed record StockReservationChanged(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Component line"), Label("et", "Komponendi rida")] int ComponentLineNo,
    [Label("en", "Reserved lots"), Label("et", "Reserveeritud partiid")] IReadOnlyList<LotReservation> Lots,
    [Label("en", "Creation sequence"), Label("et", "Loomise järjekord")] long CreationSequence) : Event;

/// <summary>A reservation as the stock stream keeps it: the order's component line, its lots and its creation sequence.</summary>
public sealed record StockReservationEntry(string OrderNo, int ComponentLineNo, IReadOnlyList<LotReservation> Lots, long CreationSequence);

/// <summary>A reservation's quantity for one lot (null: no lot).</summary>
public sealed record LotReservation(
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity);

/// <summary>reservation/{company}:{item}:{location}:{order}:{line}.</summary>
public sealed record ReservationState(string ItemNo, string LocationCode, string OrderNo, int ComponentLineNo, decimal Quantity, IReadOnlyList<LotReservation> Lots, long CreationSequence);

/// <summary>Costing part C: a layer row cost-layer/{company}:{item}:{location}:{version}:{line}.</summary>
[Label("en", "Cost layer"), Label("et", "Kulukiht")]
public sealed record CostLayerState(
    string ItemNo,
    string LocationCode,
    long Version,
    int Line,
    decimal QuantityIn,
    decimal BaseIn,
    decimal QuantityLeft,
    decimal BaseLeft,
    decimal Revaluation,
    decimal RevaluationLeft,
    int Takes,
    decimal QuantityTaken,
    int Cursor);

/// <summary>Costing part C: a take row cost-take/{company}:{item}:{location}:{version}:{line}:{n}.</summary>
[Label("en", "Use of a cost layer"), Label("et", "Kulukihi kasutus")]
public sealed record CostTakeState(string ItemNo, string LocationCode, long LayerVersion, int LayerLine, int N, StockLineRef Take, decimal Quantity, decimal Cumulative, decimal BaseTaken, decimal ShareForwarded);

/// <summary>A notice run of one date (sources of cost.adjust and production.adjust-cost).</summary>
public sealed record CostNoticeRun(
    [Label("en", "From notice"), Label("et", "Alates teatest")] long FromNotice,
    [Label("en", "To notice"), Label("et", "Kuni teateni")] long ToNotice);

/// <summary>cost-inbox/{company}:{target}: the counter, the applied number and the earliest date of an unapplied notice.</summary>
[Label("en", "Cost changes to apply"), Label("et", "Rakendatavad kulumuudatused")]
public sealed record CostInboxState(string Target, long Counter, long Applied, DateOnly? PendingMinDate)
{
    /// <summary>
    /// How many lines of the next notice (<see cref="Applied"/> + 1) are applied already; null when none are. Only a notice of more than
    /// 500 lines is applied in parts. Such a one was stored before #1005: since then a sender sends that change in several notices.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AppliedLines { get; init; }
}

/// <summary>cost-notice/{company}:{target}:{n}.</summary>
[Label("en", "Cost change notice"), Label("et", "Kulumuudatuse teade")]
public sealed record CostNoticeState(string Target, long N, string Source, DateOnly Date, IReadOnlyList<CostNoticeLine> Lines);

/// <summary>One line's delta in a notice, by element.</summary>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CostNoticeLine(long Version, int Line, CostElements Delta)
{
    /// <summary>What the sender changed, for explain (e.g. the order, the unit and its shared pool before and after), or null.</summary>
    public string? Note { get; init; }
}

/// <summary>cost-line/{company}:{stream}:{version}:{line}: a costed line's current actual (base + R), display only.</summary>
[Label("en", "Cost of a stock line"), Label("et", "Laoliikumise rea kulu")]
public sealed record CostLineState(string Stream, long Version, int Line, CostElements Actual)
{
    /// <summary>
    /// The <c>follows</c> lines that brought this line back in part or whole, in cost order: same-stream returns, and for a
    /// destination's transfer-reversal line the source's line that brought it back (review M2). Since #911 also the line that
    /// reversed such a return (its quantity is negative), and on average the line that brought a transfer-out back and
    /// the one that reversed a transfer-in.
    /// </summary>
    public IReadOnlyList<StockLineRef> Followers { get; init; } = [];

    /// <summary>
    /// A line costed on average: what later costs gave its goods, for those that are still where the line brought them (#911).
    /// It is a part of <see cref="Actual"/>, but for a customer's return the share its goods have in the pool, which the return's
    /// line, and the shipment's once the return is reversed, note beside it. Null on a line costed on FIFO or specific, and on a
    /// row written before #911, where an average outbound line's <see cref="Actual"/> is this part alone.
    /// </summary>
    public decimal? Later { get; init; }

    /// <summary>
    /// A line costed on average: its late part now, what notices of late costs gave its goods (#923), in <see cref="Actual"/> and not in
    /// <see cref="Later"/>. Null when no notice changed it since it was costed (<see cref="CostMovementRow.Late"/>).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? Late { get; init; }

    /// <summary>The location's late part after the line now; null when unchanged since it was costed (<see cref="CostMovementRow.PoolLate"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PoolLate { get; init; }

    /// <summary>
    /// The reversal of a customer's return: the part of <see cref="Late"/> beyond the return's own, taken because its goods were the last
    /// in stock. It is on the item's adjustment account, the rest on the shipment's (#929).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? LateBeyond { get; init; }

    /// <summary>
    /// A line of before a change of the costing method: what late costs booked after the change gave it (#932). On a
    /// line that took goods out, what it got as one of the oldest takings, for what was still out at the change; it is in
    /// <see cref="Actual"/> and in neither <see cref="Later"/> nor <see cref="Late"/>. On a line that brought goods back, a part of
    /// <see cref="Late"/>. Null when no such late cost came.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? SinceChange { get; init; }

    /// <summary>
    /// A shipment of before a change of the costing method: what a layer's late costs gave goods that had come back before the change and
    /// went out again when their return was reversed after it (#932). It is on the shipment's account, not in <see cref="Actual"/>. Null when there is none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? TookAgain { get; init; }
}

/// <summary>
/// A row of stock.lots: a lot at a location with quantity on hand, its attributes, remaining length, reserved and available
/// quantity, and its unit cost (docs/specs/planning.md P2: a specific item's lot layer value ÷ quantity, else the stock's
/// value ÷ quantity, round6; null with nothing on hand).
/// </summary>
[Label("en", "Lots"), Label("et", "Partiid")]
public sealed record StockLotRow(
    [Hidden] string Id,
    [Label("en", "Item no."), Label("et", "Kauba nr"), Filter] string ItemNo,
    [Label("en", "Lot"), Label("et", "Partii")] string Lot,
    [Label("en", "Location"), Label("et", "Ladu"), Filter] string LocationCode,
    [Label("en", "Width (mm)"), Label("et", "Laius (mm)"), Scale(3)] decimal? Width,
    [Label("en", "Thickness (mm)"), Label("et", "Paksus (mm)"), Scale(6)] decimal? Thickness,
    [Label("en", "Length"), Label("et", "Pikkus"), Scale(6)] decimal? Length,
    [Label("en", "Weight (kg)"), Label("et", "Kaal (kg)"), Scale(6)] decimal? Weight,
    [Label("en", "Remaining length"), Label("et", "Järelejäänud pikkus"), Scale(6)] decimal? RemainingLength,
    [Label("en", "On hand"), Label("et", "Laos"), Scale(6)] decimal OnHand,
    [Label("en", "Reserved"), Label("et", "Reserveeritud"), Scale(6)] decimal Reserved,
    [Label("en", "Available"), Label("et", "Saadaval"), Scale(6)] decimal Available,
    [Hidden, Label("en", "Width from"), Label("et", "Laius alates"), Filter] string? WidthMin = null,
    [Hidden, Label("en", "Width to"), Label("et", "Laius kuni"), Filter] string? WidthMax = null,
    [Hidden, Label("en", "Thickness from"), Label("et", "Paksus alates"), Filter] string? ThicknessMin = null,
    [Hidden, Label("en", "Thickness to"), Label("et", "Paksus kuni"), Filter] string? ThicknessMax = null,
    [Hidden, Label("en", "Length from"), Label("et", "Pikkus alates"), Filter] string? LengthMin = null,
    [Hidden, Label("en", "Weight from"), Label("et", "Kaal alates"), Filter] string? WeightMin = null,
    [Hidden, Label("en", "Weight to"), Label("et", "Kaal kuni"), Filter] string? WeightMax = null,
    [Hidden, Label("en", "Available only"), Label("et", "Ainult saadaval"), Filter] string? AvailableOnly = null,
    [Hidden] string? LotId = null,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6)] decimal? UnitCost = null);

/// <summary>A location of the <c>stock-lot</c> record: the lot's quantity there.</summary>
/// <param name="LocationCode">The location.</param>
/// <param name="Quantity">The quantity on hand there.</param>
public sealed record StockLotLocationView(
    [Label("en", "Location"), Label("et", "Ladu"), Reference("location")] string LocationCode,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity);

/// <summary>
/// The <c>stock-lot</c> record (docs/specs/production-web.md "Item, lots and reservations"): a lot of an item with its
/// attributes, remaining length and quantity per location; id <c>{itemNo}:{lot}</c>.
/// </summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Lot">The lot.</param>
/// <param name="Expiry">The expiry date, or null.</param>
/// <param name="Width">Width in mm.</param>
/// <param name="Thickness">Thickness in mm.</param>
/// <param name="Length">Length.</param>
/// <param name="Weight">Weight in kg.</param>
/// <param name="RemainingLength">The remaining length.</param>
/// <param name="LengthIsQuantity">True when the item's quantity is a length.</param>
/// <param name="OnHand">The lot's quantity over its locations.</param>
/// <param name="Locations">The lot's quantity per location.</param>
/// <param name="Attributes">The lot's attributes, for the correction's prefill.</param>
/// <param name="HasAttributes">"true" when the item has lot attributes.</param>
[Label("en", "Lot"), Label("et", "Partii")]
public sealed record StockLotView(
    [Label("en", "Item no."), Label("et", "Kauba nr"), Reference("item")] string ItemNo,
    [Label("en", "Lot"), Label("et", "Partii")] string Lot,
    [Label("en", "Expiry date"), Label("et", "Aegumiskuupäev")] DateOnly? Expiry,
    [Label("en", "Width (mm)"), Label("et", "Laius (mm)"), Scale(3)] decimal? Width,
    [Label("en", "Thickness (mm)"), Label("et", "Paksus (mm)"), Scale(6)] decimal? Thickness,
    [Label("en", "Length"), Label("et", "Pikkus"), Scale(6)] decimal? Length,
    [Label("en", "Weight (kg)"), Label("et", "Kaal (kg)"), Scale(6)] decimal? Weight,
    [Label("en", "Remaining length"), Label("et", "Järelejäänud pikkus"), Scale(6)] decimal? RemainingLength,
    [Label("en", "Quantity is length"), Label("et", "Kogus on pikkus")] bool LengthIsQuantity,
    [Label("en", "On hand"), Label("et", "Laos"), Scale(6)] decimal OnHand,
    [Label("en", "Locations"), Label("et", "Laod")] IReadOnlyList<StockLotLocationView> Locations,
    [Hidden] LotAttributes? Attributes,
    [Hidden] string HasAttributes);

/// <summary>A row of stock.reservations: one lot (or no lot) of a component line's reservation.</summary>
[Label("en", "Reservations"), Label("et", "Reserveeringud")]
public sealed record StockReservationRow(
    [Hidden] string Id,
    [Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu"), Filter(Lookup = InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Filter] string OrderNo,
    [Label("en", "Component line"), Label("et", "Komponendi rida")] int ComponentLineNo,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Creation sequence"), Label("et", "Loomise järjekord")] long CreationSequence);

/// <summary>
/// A row of item.costing-method-change-effect (manufacturing I-M6): a stock stream of the item at the date, its carrying
/// amount (the actual cost on hand), its FIFO value (the latest inbound lines covering the quantity) and the difference.
/// </summary>
[Label("en", "Effect of a costing method change"), Label("et", "Kulumeetodi muutuse mõju")]
public sealed record CostingMethodChangeEffectRow(
    [Hidden] string Id,
    [Label("en", "Item no."), Label("et", "Kauba nr"), Filter] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Carrying amount"), Label("et", "Bilansiline väärtus"), Money] decimal Carrying,
    [Label("en", "FIFO value"), Label("et", "FIFO väärtus"), Money] decimal FifoValue,
    [Label("en", "Difference"), Label("et", "Vahe"), Money] decimal Difference,
    [Hidden, Label("en", "Date"), Label("et", "Kuupäev"), Filter] string? Date = null);

/// <summary>A row of cogs.adjustments: a CA line on a COGS account with the shipment it adjusts.</summary>
[Label("en", "Cost of goods sold adjustments"), Label("et", "Müüdud kaupade kulu korrigeerimised")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CogsAdjustmentRow(
    [Hidden] string Id,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Account"), Label("et", "Konto")] string Account,
    [Label("en", "Amount"), Label("et", "Summa"), Money] decimal Amount,
    [Label("en", "Item no."), Label("et", "Kauba nr"), Filter] string ItemNo,
    [Label("en", "Shipment no."), Label("et", "Saatelehe nr")] string ShipmentNo,
    [Label("en", "Shipment date"), Label("et", "Saatmise kuupäev")] DateOnly ShipmentDate,
    [Label("en", "Customer"), Label("et", "Klient"), Filter] Guid? CustomerId,
    [Label("en", "Earlier sale"), Label("et", "Varasem müük")] bool EarlierSale,
    [Hidden, Label("en", "From"), Label("et", "Alates"), Filter] string? From = null,
    [Hidden, Label("en", "To"), Label("et", "Kuni"), Filter] string? To = null);

/// <summary>
/// cogs-adjustment/{company}:{documentNo}:{n}: a CA line on a cost of goods sold account that forwards a revaluation to a
/// sale, with the shipment it adjusts (manufacturing MF185), written once by <c>cost.adjust</c>.
/// </summary>
[Label("en", "Cost of goods sold adjustment"), Label("et", "Müüdud kaupade kulu korrigeerimine")]
public sealed record CogsAdjustmentState(
    DateOnly PostingDate, string DocumentNo, int N, string Account, decimal Amount, string ItemNo, string ShipmentNo, DateOnly ShipmentDate, Guid? CustomerId, bool EarlierSale);

/// <summary>The revaluation activation would post at one location (from stock.position).</summary>
public sealed record StandardRevaluationPreview(string LocationCode, decimal Quantity, decimal Revaluation);

public static class InventoryM2ReadNames
{
    public const string Lots = "stock.lots";
    public const string Lot = "stock-lot";
    public const string Reservations = "stock.reservations";
    public const string CostingMethodChangeEffect = "item.costing-method-change-effect";
    public const string CogsAdjustments = "cogs.adjustments";
    public const string StandardCostVersionItems = "standard-cost.version-items";
}

/// <summary>The M2 streams and rows of Inventory. Keys are {company:D}:{parts}.</summary>
public static class InventoryM2Streams
{
    public const string ReservationCategory = "inventory.reservation";
    public const string CostLayerCategory = "inventory.cost-layer";
    public const string CostTakeCategory = "inventory.cost-take";
    public const string CostInboxCategory = "inventory.cost-inbox";
    public const string CostNoticeCategory = "inventory.cost-notice";
    public const string CostLineCategory = "inventory.cost-line";
    public const string CogsAdjustmentCategory = "inventory.cogs-adjustment";

    public static StreamId CogsAdjustment(CompanyId company, string documentNo, int n) =>
        StreamId.For(CogsAdjustmentCategory, $"{company.Value:D}:{documentNo}:{n}");

    public static StreamId Reservation(CompanyId company, string item, string location, string orderNo, int line) =>
        StreamId.For(ReservationCategory, $"{company.Value:D}:{item}:{location}:{orderNo}:{line}");

    public static StreamId CostLayer(CompanyId company, string item, string location, long version, int line) =>
        StreamId.For(CostLayerCategory, $"{company.Value:D}:{item}:{location}:{version}:{line}");

    public static StreamId CostTake(CompanyId company, string item, string location, long version, int line, int n) =>
        StreamId.For(CostTakeCategory, $"{company.Value:D}:{item}:{location}:{version}:{line}:{n}");

    /// <summary>The inbox of a target: <c>stock:{item}:{location}</c> or <c>production:{order}</c>.</summary>
    public static StreamId CostInbox(CompanyId company, string target) => StreamId.For(CostInboxCategory, $"{company.Value:D}:{target}");

    /// <summary>Notice <paramref name="n"/> of a target's inbox: <c>cost-notice/{company}:{target}:{n}</c>.</summary>
    public static StreamId CostNotice(CompanyId company, string target, long n) => StreamId.For(CostNoticeCategory, $"{company.Value:D}:{target}:{n}");

    public static string StockTarget(string item, string location) => $"stock:{item}:{location}";

    /// <summary>The cost-line row of a stock stream's line: <c>cost-line/{company}:stock:{item}:{location}:{version}:{line}</c>.</summary>
    public static StreamId CostLine(CompanyId company, string item, string location, long version, int line) =>
        StreamId.For(CostLineCategory, $"{company.Value:D}:{StockTarget(item, location)}:{version}:{line}");

    public static string ProductionTarget(string orderNo) => $"production:{orderNo}";
}
