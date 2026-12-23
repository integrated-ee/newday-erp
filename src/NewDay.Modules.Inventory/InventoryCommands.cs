using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

/// <summary>How an item's units are told apart (docs/specs/inventory.md, Items). Wire values: <c>none</c>, <c>lot</c>, <c>serial</c>, <c>lot-and-serial</c>.</summary>
public enum ItemTracking
{
    /// <summary>Units are not told apart.</summary>
    None,

    /// <summary>Every movement names a lot (batch), optionally with an expiry date.</summary>
    Lot,

    /// <summary>Every unit has a serial number.</summary>
    Serial,

    /// <summary>Lot and serial number; listed but refused (<c>item.tracking-not-available</c>) in this increment.</summary>
    LotAndSerial,
}

/// <summary>How an item's cost is valued. Wire values: <c>average</c>, <c>fifo</c>, <c>standard</c>, <c>specific</c>. Average and FIFO are available; standard and specific are refused.</summary>
public enum CostingMethod
{
    /// <summary>Moving average per item and location.</summary>
    Average,

    /// <summary>First in, first out per item and location (costing part B).</summary>
    Fifo,

    /// <summary>Standard cost; listed but refused.</summary>
    Standard,

    /// <summary>Specific identification; listed but refused.</summary>
    Specific,
}

/// <summary>The kind of a stock document. Wire values: <c>receipt</c>, <c>issue</c>, <c>transfer</c>, <c>bin-move</c>, <c>count</c>.</summary>
public enum StockDocumentKind
{
    /// <summary>Stock comes in (<c>stock.post-receipt</c>).</summary>
    Receipt,

    /// <summary>Stock goes out (<c>stock.post-issue</c>).</summary>
    Issue,

    /// <summary>Stock moves between locations (A2).</summary>
    Transfer,

    /// <summary>Stock moves between bins (A2).</summary>
    BinMove,

    /// <summary>A stock count (A2).</summary>
    Count,
}

/// <summary>The kind of one movement of a stock stream (the stock ledger's kind column).</summary>
public enum StockMovementKind
{
    /// <summary>A receipt.</summary>
    Receipt,

    /// <summary>An issue.</summary>
    Issue,

    /// <summary>The outbound half of a transfer (A2).</summary>
    TransferOut,

    /// <summary>The inbound half of a transfer (A2).</summary>
    TransferIn,

    /// <summary>The outbound half of a bin move (A2).</summary>
    BinMoveOut,

    /// <summary>The inbound half of a bin move (A2).</summary>
    BinMoveIn,

    /// <summary>A count surplus (A2).</summary>
    CountSurplus,

    /// <summary>A count shortage (A2).</summary>
    CountShortage,

    /// <summary>The reversal of a document.</summary>
    Reversal,

    /// <summary>A purchase receipt of the orders module (docs/specs/orders.md I2).</summary>
    PurchaseReceipt,

    /// <summary>A value-only price difference of a matched purchase invoice or its credit memo (docs/specs/orders.md I5).</summary>
    PriceDifference,

    /// <summary>A move between bins of one location (A2): one movement whose lines are <see cref="BinMoveOut"/> and <see cref="BinMoveIn"/> in the stock ledger.</summary>
    BinMove,

    /// <summary>A stock count (A2): one movement whose lines are <see cref="CountShortage"/> and <see cref="CountSurplus"/> in the stock ledger.</summary>
    Count,

    /// <summary>A sales shipment of the orders module (docs/specs/orders.md I2, O2).</summary>
    Shipment,

    /// <summary>A return shipment to a vendor of the orders module (docs/specs/orders.md §9, O3).</summary>
    PurchaseReturn,

    /// <summary>A return receipt from a customer of the orders module (docs/specs/orders.md §9, O3).</summary>
    SalesReturn,

    /// <summary>A value-only revaluation of a standard item's stream by <c>standard-cost.activate</c> (docs/specs/manufacturing.md, M1).</summary>
    StandardRevaluation,

    /// <summary>A consumption into a production order (docs/specs/manufacturing.md I-M4).</summary>
    Consumption,

    /// <summary>An output of a production order (docs/specs/manufacturing.md I-M4).</summary>
    Output,

    /// <summary>A costing method change's restatement (docs/specs/manufacturing.md I-M6).</summary>
    MethodChange,

    /// <summary>A value-only landed-cost charge of a purchase invoice or credit memo on a receipt line (docs/specs/manufacturing.md I-M5, O-M2).</summary>
    LandedCost,
}

/// <summary>How a movement line's value was set (docs/specs/inventory.md, value of a line and Reversal).</summary>
public enum StockValuation
{
    /// <summary>Quantity times a stated unit cost.</summary>
    Stated,

    /// <summary>The partial take of the item and location's provisional value, round(V × q / Q).</summary>
    Outbound,

    /// <summary>A reversal of an inbound line: fixed to the original line.</summary>
    Fixed,

    /// <summary>A reversal of an outbound line: follows the original line's value.</summary>
    Follows,

    /// <summary>No value (a bin move).</summary>
    None,

    /// <summary>A value-only line (quantity 0) that revalues the inbound line it names, e.g. a price difference (docs/specs/orders.md I5).</summary>
    Revalue,

    /// <summary>
    /// A costing method change (quantity 0, manufacturing I-M6): the average pool becomes one FIFO layer at the stream's
    /// quantity and value plus this line's value (the restatement), or, reversed, the layers become the pool again.
    /// </summary>
    MethodChange,
}

/// <summary>
/// Creates an item (<c>item.create</c>): a versioned record <c>inventory.item/{company}:{no}</c>. The unit, product
/// group, tracking and costing method are locked once the item has moved.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="No">1–20 characters: uppercase letters, digits, '.', '-', '_'; unique per company.</param>
/// <param name="Description">Required, at most 100 characters.</param>
/// <param name="Unit">1–10 characters of the item alphabet, e.g. PCS.</param>
/// <param name="ProductGroup">A product posting group; its inventory posting setup gives the accounts.</param>
/// <param name="Tracking">None, lot or serial.</param>
/// <param name="CostingMethod">Average or FIFO (standard and specific come later).</param>
/// <param name="Blocked">A blocked item takes no receipt or issue.</param>
/// <param name="LotAttributes">The measured attributes the item's lots carry (lot items only, docs/specs/manufacturing.md I-M7).</param>
/// <param name="LengthIsQuantity">True when the quantity is a length, so a lot's remaining length follows its quantity.</param>
/// <param name="DefaultBomAlternative">The BOM alternative the roll-up and orders without one use; null means <c>1</c> (manufacturing erratum E25).</param>
[ContractName("item.create")]
[Keywords("en", "new", "item", "product", "article")]
[Keywords("et", "uus", "kaup", "toode", "artikkel")]
[Label("en", "Create item")]
[Label("et", "Loo kaup")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateItem(
    Guid CommandId,
    [Label("en", "Item no."), Label("et", "Kauba nr")] string No,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Unit"), Label("et", "Ühik")] string Unit,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string ProductGroup,
    [Label("en", "Tracking"), Label("et", "Jälgimine")] ItemTracking Tracking = ItemTracking.None,
    [Label("en", "Costing method"), Label("et", "Kuluarvestuse meetod")] CostingMethod CostingMethod = CostingMethod.Average,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked = false,
    [Label("en", "Lot attributes"), Label("et", "Partii tunnused"), Option("width", "en", "Width"), Option("width", "et", "Laius"), Option("thickness", "en", "Thickness"), Option("thickness", "et", "Paksus"), Option("length", "en", "Length"), Option("length", "et", "Pikkus"), Option("weight", "en", "Weight"), Option("weight", "et", "Kaal")] IReadOnlyList<LotAttribute>? LotAttributes = null,
    [Label("en", "Length is quantity"), Label("et", "Pikkus on kogus")] bool LengthIsQuantity = false,
    [Label("en", "Default BOM alternative"), Label("et", "Vaikimisi koosluse alternatiiv")] string? DefaultBomAlternative = null) : Command(CommandId);

/// <summary>Changes an item (<c>item.update</c>); a null field is left as it is. Every change is a new version.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="No">The item.</param>
/// <param name="Description">A new description.</param>
/// <param name="Unit">A new unit; locked once the item has moved.</param>
/// <param name="ProductGroup">A new product posting group; locked once the item has moved.</param>
/// <param name="Tracking">A new tracking; locked once the item has moved.</param>
/// <param name="CostingMethod">A new costing method; locked once the item has moved.</param>
/// <param name="Blocked">Blocks or unblocks the item.</param>
/// <param name="LotAttributes">A new list of the measured attributes the item's lots carry (I-M7).</param>
/// <param name="DefaultBomAlternative">A new default BOM alternative (manufacturing erratum E25).</param>
[ContractName("item.update")]
[Label("en", "Update item")]
[Label("et", "Muuda kaupa")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateItem(
    Guid CommandId,
    [Label("en", "Item no."), Label("et", "Kauba nr"), Reference(InventoryReadNames.Item)] string No,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null,
    [Label("en", "Unit"), Label("et", "Ühik")] string? Unit = null,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string? ProductGroup = null,
    [Label("en", "Tracking"), Label("et", "Jälgimine")] ItemTracking? Tracking = null,
    [Label("en", "Costing method"), Label("et", "Kuluarvestuse meetod")] CostingMethod? CostingMethod = null,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool? Blocked = null,
    [Label("en", "Lot attributes"), Label("et", "Partii tunnused"), Option("width", "en", "Width"), Option("width", "et", "Laius"), Option("thickness", "en", "Thickness"), Option("thickness", "et", "Paksus"), Option("length", "en", "Length"), Option("length", "et", "Pikkus"), Option("weight", "en", "Weight"), Option("weight", "et", "Kaal")] IReadOnlyList<LotAttribute>? LotAttributes = null,
    [Label("en", "Default BOM alternative"), Label("et", "Vaikimisi koosluse alternatiiv")] string? DefaultBomAlternative = null) : Command(CommandId);

/// <summary>Creates a location (<c>location.create</c>), with its bins when it requires them.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The item alphabet, at most 20 characters; unique per company.</param>
/// <param name="Name">Required, at most 100 characters.</param>
/// <param name="BinsRequired">True when every movement at the location names a bin; fixed at creation.</param>
/// <param name="Bins">The bin codes (item alphabet, at most 20 characters, unique); only with <paramref name="BinsRequired"/>.</param>
[ContractName("location.create")]
[Keywords("en", "new", "warehouse", "store", "location")]
[Keywords("et", "uus", "ladu", "asukoht", "pood")]
[Label("en", "Create location")]
[Label("et", "Loo ladu")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateLocation(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Bins required"), Label("et", "Riiulid nõutud")] bool BinsRequired = false,
    [Label("en", "Bins"), Label("et", "Riiulid")] IReadOnlyList<string>? Bins = null) : Command(CommandId);

/// <summary>Changes a location (<c>location.update</c>): its name, new bins, blocked bins and whether it is blocked. Bins are never deleted.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The location.</param>
/// <param name="Name">A new name.</param>
/// <param name="AddBins">Bins to add.</param>
/// <param name="BlockBins">Bins that take nothing in from now on.</param>
/// <param name="UnblockBins">Blocked bins to open again.</param>
/// <param name="Blocked">Blocks or unblocks the location.</param>
[ContractName("location.update")]
[Label("en", "Update location")]
[Label("et", "Muuda ladu")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateLocation(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood"), Reference(InventoryReadNames.Location)] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string? Name = null,
    [Label("en", "Add bins"), Label("et", "Lisa riiulid")] IReadOnlyList<string>? AddBins = null,
    [Label("en", "Block bins"), Label("et", "Blokeeri riiulid")] IReadOnlyList<string>? BlockBins = null,
    [Label("en", "Unblock bins"), Label("et", "Ava riiulid")] IReadOnlyList<string>? UnblockBins = null,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool? Blocked = null) : Command(CommandId);

/// <summary>
/// Sets the inventory posting setup of a product group (<c>inventory.set-posting-setup</c>): the inventory account,
/// which allows no direct posting, has no other use and never changes once set, and the adjustment account.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="InventoryAccount">The account that holds the value of the group's stock on hand.</param>
/// <param name="AdjustmentAccount">The default offset of receipts and issues, and of reversal differences.</param>
/// <param name="PurchasePriceVarianceAccount">Purchase price variance of standard items (manufacturing M1); required for a group with a standard item.</param>
/// <param name="StandardRevaluationAccount">The offset of standard cost activation (manufacturing M1); required for a group with a standard item.</param>
/// <param name="ProductionConsumptionAccount">The by-nature consumption account (manufacturing I-M9): a consumption into production debits it, and output credits the capitalisation account; null books consumption to WIP directly.</param>
[ContractName("inventory.set-posting-setup")]
[Label("en", "Set inventory posting setup")]
[Label("et", "Määra varude konteerimine")]
public sealed record SetInventoryPostingSetup(
    Guid CommandId,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string ProductGroup,
    [Label("en", "Inventory account"), Label("et", "Varude konto"), Reference(FinanceReadNames.PostingAccount)] string InventoryAccount,
    [Label("en", "Adjustment account"), Label("et", "Korrektsioonikonto"), Reference(FinanceReadNames.PostingAccount)] string AdjustmentAccount,
    [Label("en", "Purchase price variance account"), Label("et", "Ostuhinna hälvete konto"), Reference(FinanceReadNames.PostingAccount)] string? PurchasePriceVarianceAccount = null,
    [Label("en", "Standard revaluation account"), Label("et", "Standardkulu ümberhindluse konto"), Reference(FinanceReadNames.PostingAccount)] string? StandardRevaluationAccount = null,
    [Label("en", "Production consumption account"), Label("et", "Tootmise materjalikulu konto"), Reference(FinanceReadNames.PostingAccount)] string? ProductionConsumptionAccount = null) : Command(CommandId);

/// <summary>One line of a stock receipt.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Quantity">Above 0, at most 6 decimals; whole for serial items.</param>
/// <param name="UnitCost">At least 0, at most 6 decimals; required.</param>
/// <param name="Bin">The bin, at a location that requires bins; otherwise none.</param>
/// <param name="Lot">The lot of a lot item; otherwise none.</param>
/// <param name="LotExpiry">The lot's expiry; a later receipt of the lot may leave it out but not change it.</param>
/// <param name="Serials">The serial numbers of a serial item, one per unit.</param>
/// <param name="OffsetAccount">The offset account; null for the setup's adjustment account. None on an opening receipt.</param>
/// <param name="Dimensions">Dimensions of the offset line.</param>
/// <param name="LotAttributes">The lot's measured attributes, for an item that declares them (I-M7).</param>
public sealed record StockReceiptLine(
    [Label("en", "Item no."), Label("et", "Kauba nr"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6)] decimal? UnitCost,
    [Label("en", "Bin"), Label("et", "Riiul"), Reference(InventoryReadNames.Bin)] string? Bin = null,
    [Label("en", "Lot"), Label("et", "Partii"), Reference(InventoryReadNames.Lot)] string? Lot = null,
    [Label("en", "Lot expiry"), Label("et", "Partii aegumine")] DateOnly? LotExpiry = null,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials = null,
    [Label("en", "Offset account"), Label("et", "Vastaskonto"), Reference(FinanceReadNames.PostingAccount)] string? OffsetAccount = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null,
    [Label("en", "Lot attributes"), Label("et", "Partii tunnused")] LotAttributes? LotAttributes = null);

/// <summary>
/// Posts a stock receipt (<c>stock.post-receipt</c>): draws the next number of series <see cref="InventoryNumberSeries.Stock"/>,
/// brings the lines into stock at their stated cost and posts the inventory accounts against the offsets. An opening
/// receipt offsets each line against its inventory account without a stock reference, turning a legacy balance into
/// stock-referenced value.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PostingDate">Never before the latest movement of a stream it touches; in an open period.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Lines">1–500 lines.</param>
/// <param name="Opening">True for the opening receipt of existing stock.</param>
[ContractName("stock.post-receipt")]
[Keywords("en", "goods receipt", "stock in")]
[Keywords("et", "laosissetulek", "kauba vastuvõtt")]
[Label("en", "Post stock receipt")]
[Label("et", "Konteeri laosissetulek")]
public sealed record PostStockReceipt(
    Guid CommandId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<StockReceiptLine> Lines,
    [Label("en", "Opening stock"), Label("et", "Algjääk")] bool Opening = false) : Command(CommandId);

/// <summary>One line of a stock issue.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Quantity">Above 0, at most 6 decimals; whole for serial items; at most what its bucket holds.</param>
/// <param name="Bin">The bin, at a location that requires bins; otherwise none.</param>
/// <param name="Lot">The lot of a lot item; otherwise none.</param>
/// <param name="Serials">The serial numbers of a serial item, one per unit.</param>
/// <param name="OffsetAccount">The offset account; null for the setup's adjustment account.</param>
/// <param name="Dimensions">Dimensions of the offset line.</param>
public sealed record StockIssueLine(
    [Label("en", "Item no."), Label("et", "Kauba nr"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Bin"), Label("et", "Riiul"), Reference(InventoryReadNames.Bin)] string? Bin = null,
    [Label("en", "Lot"), Label("et", "Partii"), Reference(InventoryReadNames.Lot)] string? Lot = null,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials = null,
    [Label("en", "Offset account"), Label("et", "Vastaskonto"), Reference(FinanceReadNames.PostingAccount)] string? OffsetAccount = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null);

/// <summary>
/// Posts a stock issue (<c>stock.post-issue</c>): draws the next number of series <see cref="InventoryNumberSeries.Stock"/>,
/// takes the lines out of stock at the provisional average and posts the offsets against the inventory accounts.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PostingDate">Never before the latest movement of a stream it touches; in an open period.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Lines">1–500 lines.</param>
[ContractName("stock.post-issue")]
[Keywords("en", "goods issue", "stock out")]
[Keywords("et", "laoväljaminek", "kauba väljastus")]
[Label("en", "Post stock issue")]
[Label("et", "Konteeri laoväljaminek")]
public sealed record PostStockIssue(
    Guid CommandId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<StockIssueLine> Lines) : Command(CommandId);

/// <summary>
/// Reverses a whole stock document (<c>stock.reverse</c>), the compensating command of every stock posting: the opposite
/// movements in the same buckets, and the reversal entry under the same document number, dated
/// <paramref name="PostingDate"/>. Draws no number. Needs a reason.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="DocumentNo">The document, e.g. ST-1.</param>
/// <param name="PostingDate">Not before the document, nor before the latest movement of a stream it touched.</param>
[ContractName("stock.reverse")]
[RequiresReason]
[Label("en", "Reverse stock document")]
[Label("et", "Tühista laodokument")]
public sealed record ReverseStockDocument(
    Guid CommandId,
    [Label("en", "Document no."), Label("et", "Dokumendi nr"), Reference(InventoryReadNames.StockDocument)] string DocumentNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

/// <summary>One line of a stock transfer.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Quantity">Above 0, at most 6 decimals; whole for serial items; at most what the source bucket holds.</param>
/// <param name="FromBin">The source bin, at a source location that requires bins; otherwise none.</param>
/// <param name="ToBin">The destination bin, at a destination location that requires bins; otherwise none.</param>
/// <param name="Lot">The lot of a lot item; otherwise none. The lot keeps its expiry.</param>
/// <param name="Serials">The serial numbers of a serial item, one per unit; each in the source bin.</param>
public sealed record StockTransferLine(
    [Label("en", "Item no."), Label("et", "Kauba nr"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "From bin"), Label("et", "Riiulilt"), Reference(InventoryReadNames.Bin)] string? FromBin = null,
    [Label("en", "To bin"), Label("et", "Riiulile"), Reference(InventoryReadNames.Bin)] string? ToBin = null,
    [Label("en", "Lot"), Label("et", "Partii"), Reference(InventoryReadNames.Lot)] string? Lot = null,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials = null);

/// <summary>
/// Posts a stock transfer between two locations (<c>stock.post-transfer</c>): draws the next number of series
/// <see cref="InventoryNumberSeries.Stock"/>, takes each line out of the source at the provisional average and brings it
/// into the destination at exactly that value. The entry moves the value between the two stock references of the
/// inventory account: the destination debit and the source credit.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PostingDate">Never before the latest movement of either location's stream; in an open period.</param>
/// <param name="FromLocationCode">The source location.</param>
/// <param name="ToLocationCode">The destination location; not the source.</param>
/// <param name="Lines">1–500 lines.</param>
[ContractName("stock.post-transfer")]
[Keywords("en", "transfer", "move stock", "stock transfer")]
[Keywords("et", "laoliikumine", "ümberpaigutus", "lao vaheline")]
[Label("en", "Post stock transfer")]
[Label("et", "Konteeri laoliikumine")]
public sealed record PostStockTransfer(
    Guid CommandId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "From location"), Label("et", "Laost"), Reference(InventoryReadNames.Location)] string FromLocationCode,
    [Label("en", "To location"), Label("et", "Lattu"), Reference(InventoryReadNames.Location)] string ToLocationCode,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<StockTransferLine> Lines) : Command(CommandId);

/// <summary>One line of a move between bins.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Quantity">Above 0, at most 6 decimals; whole for serial items; at most what the source bin holds.</param>
/// <param name="FromBin">The bin the stock leaves (it may be blocked).</param>
/// <param name="ToBin">The bin the stock goes into: not blocked, not the source bin.</param>
/// <param name="Lot">The lot of a lot item; otherwise none.</param>
/// <param name="Serials">The serial numbers of a serial item, one per unit; each in the source bin.</param>
public sealed record StockBinMoveLine(
    [Label("en", "Item no."), Label("et", "Kauba nr"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "From bin"), Label("et", "Riiulilt"), Reference(InventoryReadNames.Bin)] string FromBin,
    [Label("en", "To bin"), Label("et", "Riiulile"), Reference(InventoryReadNames.Bin)] string ToBin,
    [Label("en", "Lot"), Label("et", "Partii"), Reference(InventoryReadNames.Lot)] string? Lot = null,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials = null);

/// <summary>
/// Moves stock between bins of one location (<c>stock.move-bins</c>): draws the next number of series
/// <see cref="InventoryNumberSeries.Stock"/> and makes one movement per item whose lines take the quantity out of one
/// bin and put it into the other, at value 0. Bin moves never touch the journal.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PostingDate">Never before the latest movement of a stream it touches; in an open period.</param>
/// <param name="LocationCode">A location that uses bins.</param>
/// <param name="Lines">1–500 lines.</param>
[ContractName("stock.move-bins")]
[Keywords("en", "bin move", "put away", "relocate")]
[Keywords("et", "riiulite vahel", "ümberpaigutus", "riiul")]
[Label("en", "Move between bins")]
[Label("et", "Liiguta riiulite vahel")]
public sealed record MoveStockBins(
    Guid CommandId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<StockBinMoveLine> Lines) : Command(CommandId);

/// <summary>One line of a stock count: what was counted in one bucket (or of one serial).</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="CountedQuantity">At least 0, at most 6 decimals; 0 or 1 for a serial line.</param>
/// <param name="Bin">The bin, at a location that requires bins; otherwise none.</param>
/// <param name="Lot">The lot of a lot item; otherwise none.</param>
/// <param name="Serial">The serial number of a serial item; otherwise none.</param>
/// <param name="ExpectedQuantity">The book quantity the count sheet showed; when the book has moved since, the count is refused.</param>
/// <param name="UnitCost">The unit cost of a surplus; without it a surplus takes the provisional average, which needs stock there.</param>
/// <param name="Dimensions">Dimensions of the adjustment line.</param>
public sealed record StockCountLine(
    [Label("en", "Item no."), Label("et", "Kauba nr"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Counted quantity"), Label("et", "Loendatud kogus"), Scale(6)] decimal CountedQuantity,
    [Label("en", "Bin"), Label("et", "Riiul"), Reference(InventoryReadNames.Bin)] string? Bin = null,
    [Label("en", "Lot"), Label("et", "Partii"), Reference(InventoryReadNames.Lot)] string? Lot = null,
    [Label("en", "Serial number"), Label("et", "Seerianumber")] string? Serial = null,
    [Label("en", "Expected quantity"), Label("et", "Oodatud kogus"), Scale(6)] decimal? ExpectedQuantity = null,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6)] decimal? UnitCost = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null);

/// <summary>
/// Posts a stock count (<c>stock.post-count</c>): draws the next number of series <see cref="InventoryNumberSeries.Stock"/>
/// and records the count document (count date, location, who counted, who approved, the reason, and per line the book
/// quantity, the counted quantity, the difference and its value). Each difference moves stock in or out of its bucket
/// against the adjustment account; buckets not listed are not touched. The approver is the person behind the posting,
/// never a field.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PostingDate">Never before the latest movement of a stream it touches; in an open period.</param>
/// <param name="LocationCode">The location counted.</param>
/// <param name="CountDate">The day counted; on or before the posting date.</param>
/// <param name="CountedBy">1 or more person ids of the company's active members.</param>
/// <param name="Reason">Why the count was made; required.</param>
/// <param name="Lines">1–500 lines; one per bucket (or serial).</param>
[ContractName("stock.post-count")]
[Keywords("en", "stock count", "stocktake", "physical inventory")]
[Keywords("et", "inventuur", "laoloendus", "lugemine")]
[Label("en", "Post stock count")]
[Label("et", "Konteeri inventuur")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PostStockCount(
    Guid CommandId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Count date"), Label("et", "Loenduse kuupäev")] DateOnly CountDate,
    [Label("en", "Counted by"), Label("et", "Loendajad"), Reference(KernelSlots.PersonLookup)] IReadOnlyList<string> CountedBy,
    [Label("en", "Reason"), Label("et", "Põhjus")] string Reason,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<StockCountLine> Lines) : Command(CommandId);

/// <summary>The number series of the inventory module.</summary>
public static class InventoryNumberSeries
{
    /// <summary>Every stock document: receipts, issues, transfers, bin moves and counts.</summary>
    public const string Stock = "ST";

    /// <summary>Cost adjustment entries (docs/specs/costing.md): CA-1, CA-2, …</summary>
    public const string CostAdjustment = "CA";

    /// <summary>The document kind of a stock document in <c>numbering.series</c> (docs/specs/reservation-due-date-numbering-rules.md Model §3).</summary>
    public const string StockKind = "stock.movement";

    /// <summary>The document kind of a cost adjustment entry in <c>numbering.series</c>.</summary>
    public const string CostAdjustmentKind = "cost.adjustment";

    /// <summary>The document kind of a standard revaluation in <c>numbering.series</c>.</summary>
    public const string StandardRevaluationKind = "standard-cost.revaluation";

    /// <summary>
    /// Asks the company's rule <c>numbering.series</c> (<see cref="Numbering.SeriesFor"/>) for a document without a party
    /// or currency: stock documents, cost adjustments and revaluations, and production's documents. Ask it right before
    /// the draw, only when a number will be drawn.
    /// </summary>
    /// <param name="reads">The command's reads.</param>
    /// <param name="kind">The document kind, e.g. <see cref="StockKind"/>.</param>
    /// <param name="defaultSeries">The series the site draws from without a rule.</param>
    /// <param name="command">The deciding command's contract name.</param>
    /// <param name="documentDate">The document's own date when it has one (a count date, an order's start); else null.</param>
    /// <param name="postingDate">The posting date when the command has one; else null.</param>
    /// <param name="locationCode">The header location when the command has one; else null.</param>
    public static ChosenSeries For(IReadContext reads, string kind, string defaultSeries, string command, DateOnly? documentDate, DateOnly? postingDate, string? locationCode)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return reads.SeriesFor(new NumberSeriesRequest(reads.Context.Company, kind, defaultSeries, command, documentDate, postingDate, null, locationCode, null));
    }
}
