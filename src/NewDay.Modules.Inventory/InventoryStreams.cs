using System.Globalization;
using System.Text.Json.Serialization;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// The streams and rows of the inventory module (docs/specs/inventory.md, "Streams and rows"). Item, location and stock
/// keys hold the codes as they are (their alphabet has no ':' or '/'); lots and serials, which may hold any text, are
/// escaped.
/// </summary>
public static class InventoryStreams
{
    /// <summary>Items: versioned records.</summary>
    public const string ItemCategory = "inventory.item";

    /// <summary>Locations and their bins: versioned records.</summary>
    public const string LocationCategory = "inventory.location";

    /// <summary>The inventory posting setup per product group: versioned records.</summary>
    public const string PostingSetupCategory = "inventory.posting-setup";

    /// <summary>The accounts any inventory posting setup has named as inventory accounts: one append-only row per company.</summary>
    public const string AccountUsesCategory = "inventory.account-uses";

    /// <summary>The stock streams: one per item and location; the version counts movements.</summary>
    public const string StockCategory = "inventory.stock";

    /// <summary>The costing method changes of an item (event stream, manufacturing I-M6).</summary>
    public const string MethodChangeCategory = "inventory.method-change";

    /// <summary>Where a serial number is: one row per item and serial.</summary>
    public const string SerialCategory = "inventory.serial";

    /// <summary>Lots: their expiry and the quantity on hand over every location.</summary>
    public const string LotCategory = "inventory.lot";

    /// <summary>The event stream of a lot's attribute corrections (manufacturing I-M7): <c>{company}:{item}:{lot}</c>.</summary>
    public const string LotCorrectionCategory = "inventory.lot-correction";

    /// <summary>On hand per bucket (bin and lot), and per serial for serial items.</summary>
    public const string OnHandCategory = "inventory.on-hand";

    /// <summary>The stock documents.</summary>
    public const string DocumentCategory = "inventory.document";

    /// <summary>The stock ledger: one immutable row per movement.</summary>
    public const string MovementCategory = "inventory.movement";

    /// <summary>Every item and location that has moved: one row per company.</summary>
    public const string DirectoryCategory = "inventory.directory";

    /// <summary>Items that have moved: one row per item, written once.</summary>
    public const string ItemMovedCategory = "inventory.item-moved";

    /// <summary>The cost streams: one per item and location, written only by <c>cost.adjust</c> (docs/specs/costing.md).</summary>
    public const string CostCategory = "inventory.cost";

    /// <summary>The cost of one movement line: one row per costed line, written once.</summary>
    public const string CostMovementCategory = "inventory.cost-movement";

    private static string Company(CompanyId company) => company.Value.ToString("D", CultureInfo.InvariantCulture);

    private static string Key(CompanyId company, params string[] parts) => Company(company) + ":" + string.Join(':', parts);

    /// <summary>Escapes free text (a lot, a serial, a bin) for a stream key: no ':' or '/'.</summary>
    internal static string Escape(string? text) => string.IsNullOrEmpty(text) ? "" : Uri.EscapeDataString(text);

    /// <summary>The text an <see cref="Escape"/>d key part holds; null for an empty part.</summary>
    internal static string? Unescape(string part) => part.Length == 0 ? null : Uri.UnescapeDataString(part);

    /// <summary>The item record <c>inventory.item/{company}:{no}</c>.</summary>
    public static StreamId Item(CompanyId company, string no) => StreamId.For(ItemCategory, Key(company, no));

    /// <summary>The location record <c>inventory.location/{company}:{code}</c>.</summary>
    public static StreamId Location(CompanyId company, string code) => StreamId.For(LocationCategory, Key(company, code));

    /// <summary>The posting setup record <c>inventory.posting-setup/{company}:{productGroup}</c>.</summary>
    public static StreamId PostingSetup(CompanyId company, string productGroup) => StreamId.For(PostingSetupCategory, Key(company, productGroup));

    /// <summary>The company's row of inventory accounts.</summary>
    public static StreamId AccountUses(CompanyId company) => StreamId.For(AccountUsesCategory, Company(company));

    /// <summary>The stock stream <c>inventory.stock/{company}:{item}:{location}</c>.</summary>
    public static StreamId Stock(CompanyId company, string item, string location) => StreamId.For(StockCategory, Key(company, item, location));

    /// <summary>The costing method changes of an item.</summary>
    public static StreamId MethodChange(CompanyId company, string item) => StreamId.For(MethodChangeCategory, Key(company, item));

    /// <summary>The serial row <c>inventory.serial/{company}:{item}:{serial}</c>.</summary>
    public static StreamId Serial(CompanyId company, string item, string serial) => StreamId.For(SerialCategory, Key(company, item, Escape(serial)));

    /// <summary>The lot row <c>inventory.lot/{company}:{item}:{lot}</c>.</summary>
    public static StreamId Lot(CompanyId company, string item, string lot) => StreamId.For(LotCategory, Key(company, item, Escape(lot)));

    /// <summary>The correction stream <c>inventory.lot-correction/{company}:{item}:{lot}</c>.</summary>
    public static StreamId LotCorrection(CompanyId company, string item, string lot) => StreamId.For(LotCorrectionCategory, Key(company, item, Escape(lot)));

    /// <summary>The document stream <c>inventory.document/{company}:{no}</c>.</summary>
    public static StreamId Document(CompanyId company, string no) => StreamId.For(DocumentCategory, Key(company, no));

    /// <summary>The movement row <c>inventory.movement/{company}:{item}:{location}:{version}</c>.</summary>
    public static StreamId Movement(CompanyId company, string item, string location, long version) =>
        StreamId.For(MovementCategory, Key(company, item, location, version.ToString(CultureInfo.InvariantCulture)));

    /// <summary>The company's directory of items and locations that have moved.</summary>
    public static StreamId Directory(CompanyId company) => StreamId.For(DirectoryCategory, Company(company));

    /// <summary>The row that says an item has moved.</summary>
    public static StreamId ItemMoved(CompanyId company, string item) => StreamId.For(ItemMovedCategory, Key(company, item));

    /// <summary>The cost stream <c>inventory.cost/{company}:{item}:{location}</c>.</summary>
    public static StreamId Cost(CompanyId company, string item, string location) => StreamId.For(CostCategory, Key(company, item, location));

    /// <summary>The cost movement row <c>inventory.cost-movement/{company}:{item}:{location}:{version}:{line}</c>.</summary>
    public static StreamId CostMovement(CompanyId company, string item, string location, long version, int line) =>
        StreamId.For(CostMovementCategory, Key(company, item, location, version.ToString(CultureInfo.InvariantCulture), line.ToString(CultureInfo.InvariantCulture)));

    /// <summary>The on-hand row of a bucket, or of one serial.</summary>
    internal static string OnHandKey(string company, string item, string location, string? bin, string? lot, string? serial) =>
        string.Join(':', company, item, location, Escape(bin), Escape(lot), Escape(serial));

    /// <summary>The company part of a key.</summary>
    internal static string CompanyOf(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : stream.Key;
    }
}

/// <summary>An item (record <c>inventory.item</c>).</summary>
/// <param name="No">The item number.</param>
/// <param name="Description">The description.</param>
/// <param name="Unit">The unit.</param>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="Tracking">The tracking.</param>
/// <param name="CostingMethod">The costing method.</param>
/// <param name="Blocked">True when blocked.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ItemState(string No, string Description, string Unit, string ProductGroup, ItemTracking Tracking, CostingMethod CostingMethod, bool Blocked)
{
    /// <summary>The measured attributes the item's lots carry (I-M7), or null for none.</summary>
    public ItemLotAttributes? LotAttributes { get; init; }

    /// <summary>True when the item's quantity is a length, so a lot's remaining length follows its quantity (I-M7).</summary>
    public bool LengthIsQuantity { get; init; }

    /// <summary>The BOM alternative the roll-up and orders without one use; null means <c>1</c> (manufacturing erratum E25).</summary>
    public string? DefaultBomAlternative { get; init; }
}

/// <summary>A bin of a location.</summary>
/// <param name="Code">The bin code.</param>
/// <param name="Blocked">True when it takes nothing in.</param>
public sealed record BinState(string Code, bool Blocked);

/// <summary>A location (record <c>inventory.location</c>).</summary>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="BinsRequired">True when every movement names a bin.</param>
/// <param name="Bins">The bins, in creation order.</param>
/// <param name="Blocked">True when blocked.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record LocationState(string Code, string Name, bool BinsRequired, IReadOnlyList<BinState> Bins, bool Blocked);

/// <summary>The inventory posting setup of a product group (record <c>inventory.posting-setup</c>).</summary>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="InventoryAccount">The inventory account.</param>
/// <param name="AdjustmentAccount">The adjustment account.</param>
/// <param name="PurchasePriceVarianceAccount">The purchase price variance account of standard items (manufacturing M1); null when not set.</param>
/// <param name="StandardRevaluationAccount">The offset of standard cost activation (manufacturing M1); null when not set.</param>
/// <param name="ProductionConsumptionAccount">The by-nature consumption account (manufacturing I-M9); null when not set.</param>
public sealed record InventoryPostingSetupState(string ProductGroup, string InventoryAccount, string AdjustmentAccount, string? PurchasePriceVarianceAccount = null, string? StandardRevaluationAccount = null, string? ProductionConsumptionAccount = null);

/// <summary>Every account an inventory posting setup of the company has named as inventory account; append-only.</summary>
/// <param name="Accounts">The accounts, in the order first named.</param>
public sealed record InventoryAccountUsesRow(IReadOnlyList<string> Accounts);

/// <summary>The quantity in one bucket of a stock stream.</summary>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Quantity">The quantity on hand, never below zero.</param>
public sealed record StockBucket(string? Bin, string? Lot, decimal Quantity);

/// <summary>An item and location's stock (stream <c>inventory.stock</c>). Serial positions live in the serial rows.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Buckets">The buckets with stock, by bin then lot.</param>
/// <param name="Quantity">The total quantity.</param>
/// <param name="Value">The provisional value.</param>
/// <param name="LastDate">The latest posting date.</param>
/// <param name="Version">The number of movements.</param>
public sealed record StockState(string ItemNo, string LocationCode, IReadOnlyList<StockBucket> Buckets, decimal Quantity, decimal Value, DateOnly LastDate, long Version)
{
    /// <summary>The stream's reserved total (I-M8).</summary>
    public decimal Reserved { get; init; }

    /// <summary>The reserved quantity per lot; a null lot is reserved for no lot.</summary>
    public IReadOnlyList<LotReservation> ReservedByLot { get; init; } = [];

    /// <summary>The next reservation's creation sequence (a count cuts the newest first).</summary>
    public long ReservationSequence { get; init; }

    /// <summary>The reservations with a quantity, by order and component line (I-M8); <see cref="Reserved"/> and <see cref="ReservedByLot"/> are their sums.</summary>
    public IReadOnlyList<StockReservationEntry> Reservations { get; init; } = [];

    /// <summary>The base value of each specific unit (lot or serial) on hand, for a specific item's provisional values.</summary>
    public IReadOnlyList<SpecificUnitValue>? Units { get; init; }
}

/// <summary>The quantity and value of one lot or serial of a specific item in a stock stream.</summary>
/// <param name="Key">The lot, or the serial.</param>
/// <param name="Quantity">The quantity on hand.</param>
/// <param name="Value">Its value.</param>
public sealed record SpecificUnitValue(string Key, decimal Quantity, decimal Value);

/// <summary>Where a serial number is (row <c>inventory.serial</c>).</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Serial">The serial number.</param>
/// <param name="InStock">True when it is in stock.</param>
/// <param name="LocationCode">Its location while in stock.</param>
/// <param name="Bin">Its bin while in stock.</param>
/// <param name="Lot">Its lot while in stock.</param>
public sealed record StockSerialState(string ItemNo, string Serial, bool InStock, string? LocationCode, string? Bin, string? Lot);

/// <summary>A lot (row <c>inventory.lot</c>).</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Lot">The lot.</param>
/// <param name="Expiry">The expiry its first receipt gave, or null.</param>
/// <param name="Quantity">The quantity on hand over every location.</param>
public sealed record StockLotState(string ItemNo, string Lot, DateOnly? Expiry, decimal Quantity)
{
    /// <summary>The lot's attributes (I-M7).</summary>
    public LotAttributes? Attributes { get; init; }

    /// <summary>The remaining length: the quantity on hand for an item whose quantity is a length, else length − Σ length used.</summary>
    public decimal? RemainingLength { get; init; }

    /// <summary>True when the item's quantity is a length, so <see cref="RemainingLength"/> is the quantity on hand.</summary>
    public bool LengthIsQuantity { get; init; }

    /// <summary>The lot's quantity at each location where it is not zero, by location code (ordinal): what <c>stock.lots</c> lists.</summary>
    public IReadOnlyList<LotLocationQuantity> Locations { get; init; } = [];
}

/// <summary>A lot's quantity at one location.</summary>
/// <param name="LocationCode">The location.</param>
/// <param name="Quantity">The quantity there.</param>
public sealed record LotLocationQuantity(string LocationCode, decimal Quantity);

/// <summary>An item's last costing method change (event stream <c>inventory.method-change</c>, manufacturing I-M6).</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Change">The last change from average to FIFO, or null when it was reversed or there is none.</param>
public sealed record MethodChangeState(string ItemNo, MethodChangeRecord? Change);

/// <summary>A method change: its document, date, opening value, restatement account and the stream versions it wrote.</summary>
/// <param name="DocumentNo">The movement document.</param>
/// <param name="PostingDate">The date.</param>
/// <param name="OpeningValue">Carrying or FIFO.</param>
/// <param name="RestatementAccount">The equity account of the restatement, or null.</param>
/// <param name="Streams">Each stream's location, the method-change movement's version and its restatement.</param>
public sealed record MethodChangeRecord(string DocumentNo, DateOnly PostingDate, OpeningValueBasis OpeningValue, string? RestatementAccount, IReadOnlyList<MethodChangeLocation> Streams);

/// <summary>One stream of a method change.</summary>
/// <param name="LocationCode">The location.</param>
/// <param name="Version">The method-change movement's version.</param>
/// <param name="Restatement">The value the change added (FIFO value − carrying); 0 at carrying value.</param>
public sealed record MethodChangeLocation(
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Movement version"), Label("et", "Liikumise versioon")] long Version,
    [Label("en", "Restatement"), Label("et", "Ümberarvestus")] decimal Restatement)
{
    /// <summary>
    /// The pool value a sold-out stream still held (a late cost after the last unit left), restated to the item's
    /// adjustment account so the stream starts FIFO at 0 (review N2, erratum E19); 0 otherwise. The reversal gives it back.
    /// </summary>
    [Label("en", "Leftover value moved out"), Label("et", "Väljakantud jääkväärtus")]
    public decimal Residue { get; init; }
}

/// <summary>The corrections of one lot's attributes (event stream <c>inventory.lot-correction</c>): the latest.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Lot">The lot.</param>
/// <param name="Attributes">The attributes as last corrected.</param>
/// <param name="Corrections">How many corrections.</param>
public sealed record LotCorrectionState(string ItemNo, string Lot, LotAttributes Attributes, int Corrections);

/// <summary>On hand in one bucket, or of one serial (row <c>inventory.on-hand</c>).</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="LotExpiry">The lot's expiry, or null.</param>
/// <param name="Serial">The serial, or null for a bucket row.</param>
/// <param name="Quantity">The quantity.</param>
public sealed record StockOnHandState(string ItemNo, string LocationCode, string? Bin, string? Lot, DateOnly? LotExpiry, string? Serial, decimal Quantity);

/// <summary>One line of a stock document.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Quantity">The quantity.</param>
/// <param name="UnitCost">The stated unit cost of a receipt line; null for an issue line.</param>
/// <param name="Value">The provisional value.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serials">The serials, or null.</param>
/// <param name="OffsetAccount">The offset account.</param>
/// <param name="OffsetDimensions">The offset line's dimensions.</param>
/// <param name="Version">The stock stream version it moved in (a transfer's source, a bin move's stream); 0 for a count line without a difference.</param>
/// <param name="Line">The line within that movement, from 1 (a bin move's out-line); 0 for a count line without a difference.</param>
/// <param name="ToBin">A transfer's destination bin, or a bin move's target bin.</param>
/// <param name="ToVersion">A transfer's destination stream version.</param>
/// <param name="ToLine">A transfer's destination line, or a bin move's in-line.</param>
/// <param name="BookQuantity">A count line's book quantity.</param>
/// <param name="CountedQuantity">A count line's counted quantity.</param>
/// <param name="MovedValue">A standard item's receipt line: the value that went into stock, where the event says it (<see cref="StockReceiptPostedLine.MovedValue"/>).</param>
/// <remarks>A count line's <see cref="Quantity"/> and <see cref="Value"/> are the signed difference and its value.</remarks>
public sealed record StockDocumentLine(
    string ItemNo,
    decimal Quantity,
    decimal? UnitCost,
    decimal Value,
    string? Bin,
    string? Lot,
    IReadOnlyList<string>? Serials,
    string OffsetAccount,
    Dimensions OffsetDimensions,
    long Version,
    int Line,
    string? ToBin = null,
    long? ToVersion = null,
    int? ToLine = null,
    decimal? BookQuantity = null,
    decimal? CountedQuantity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? MovedValue = null);

/// <summary>A stock document (stream <c>inventory.document</c>).</summary>
/// <param name="No">The number.</param>
/// <param name="Kind">The kind.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Opening">True for an opening receipt.</param>
/// <param name="Lines">The lines.</param>
/// <param name="ReversedOn">The reversal's posting date, or null.</param>
/// <param name="ToLocationCode">A transfer's destination (<paramref name="LocationCode"/> is its source).</param>
/// <param name="CountDate">A count's count date.</param>
/// <param name="CountedBy">A count's counters (person ids).</param>
/// <param name="ApprovedBy">A count's approver (person id).</param>
/// <param name="Reason">A count's reason.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record StockDocumentState(
    string No,
    StockDocumentKind Kind,
    DateOnly PostingDate,
    string LocationCode,
    bool Opening,
    IReadOnlyList<StockDocumentLine> Lines,
    DateOnly? ReversedOn,
    string? ToLocationCode = null,
    DateOnly? CountDate = null,
    IReadOnlyList<string>? CountedBy = null,
    string? ApprovedBy = null,
    string? Reason = null);

/// <summary>One movement of the stock ledger (row <c>inventory.movement</c>), written once.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Version">The stream version.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Lines">The lines, signed.</param>
public sealed record StockMovementRow(string ItemNo, string LocationCode, long Version, DateOnly PostingDate, string DocumentNo, StockMovementKind Kind, IReadOnlyList<StockMovementLine> Lines)
{
    /// <summary>The late-cost rule a <c>price-difference</c> or <c>landed-cost</c> movement follows (I-M5); null on other kinds and on rows before M3 (rule 1).</summary>
    public int? Rule { get; init; }
}

/// <summary>An item and location that has moved.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
public sealed record StockDirectoryEntry(string ItemNo, string LocationCode);

/// <summary>Every item and location of the company that has moved (row <c>inventory.directory</c>).</summary>
/// <param name="Entries">The entries, in the order they first moved.</param>
public sealed record StockDirectoryRow(IReadOnlyList<StockDirectoryEntry> Entries);

/// <summary>An item has moved (row <c>inventory.item-moved</c>): its first movement wrote it, nothing writes it again.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">Where it first moved.</param>
/// <param name="DocumentNo">The document of its first movement.</param>
public sealed record ItemMovedRow(string ItemNo, string LocationCode, string DocumentNo);
