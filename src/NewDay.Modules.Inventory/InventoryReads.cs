using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

/// <summary>Names of the inventory module's read surface (docs/specs/inventory.md, "Read models").</summary>
public static class InventoryReadNames
{
    /// <summary>The item record and lookup: id = item no., label = description.</summary>
    public const string Item = "item";

    /// <summary>The items by number; rows <see cref="ItemListRow"/>.</summary>
    public const string ItemList = "item.list";

    /// <summary>The location record and lookup: id = code, label = name.</summary>
    public const string Location = "location";

    /// <summary>The locations by code; rows <see cref="LocationListRow"/>.</summary>
    public const string LocationList = "location.list";

    /// <summary>The bins of a location that take stock in (filter <c>locationCode</c>): id = label = bin code.</summary>
    public const string Bin = "bin";

    /// <summary>The lots of an item on hand (filter <c>itemNo</c>): id = label = lot, detail = expiry.</summary>
    public const string Lot = "lot";

    /// <summary>The stock document record and lookup: id = label = number.</summary>
    public const string StockDocument = "stock-document";

    /// <summary>The stock documents, newest first; rows <see cref="StockDocumentListRow"/>.</summary>
    public const string StockDocumentList = "stock.document-list";

    /// <summary>One row per bucket with stock and per serial in stock; rows <see cref="StockOnHandRow"/>.</summary>
    public const string OnHand = "stock.on-hand";

    /// <summary>One row per item and location that has moved; rows <see cref="StockPositionRow"/>.</summary>
    public const string Position = "stock.position";

    /// <summary>The stock ledger: one row per movement line, newest first; rows <see cref="StockLedgerRow"/>.</summary>
    public const string Ledger = "stock.ledger";

    /// <summary>The inventory posting setup record, id = product group; view <see cref="InventoryPostingSetupView"/>.</summary>
    public const string PostingSetup = "inventory-posting-setup";

    /// <summary>The setup page's warnings; rows <see cref="InventorySetupWarningRow"/>.</summary>
    public const string SetupWarnings = "inventory.setup-warnings";

    /// <summary>The open FIFO layers of an item and location, oldest first, or an average item's pool (filters <c>itemNo</c> and <c>locationCode</c>, both required); rows <see cref="CostLayerRow"/>.</summary>
    public const string CostLayers = "cost.layers";

    /// <summary>The items and locations with cost pending, each with its first pending movement; rows <see cref="CostPendingRow"/>.</summary>
    public const string CostPending = "cost.pending";
}

/// <summary>One item of the item list.</summary>
/// <param name="Id">The item no.</param>
/// <param name="No">The item no.</param>
/// <param name="Description">The description.</param>
/// <param name="Unit">The unit.</param>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="Tracking">The tracking.</param>
/// <param name="CostingMethod">The costing method.</param>
/// <param name="Blocked">True when blocked.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ItemListRow(
    [Hidden] string Id,
    [Label("en", "Item no."), Label("et", "Kauba nr"), RecordLink, Searchable, Sortable(SortOrder.Ascending)] string No,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description,
    [Label("en", "Unit"), Label("et", "Ühik")] string Unit,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Filter] string ProductGroup,
    [Label("en", "Tracking"), Label("et", "Jälgimine"), Filter, Option("none", "en", "None"), Option("none", "et", "Puudub"), Option("lot", "en", "Lot"), Option("lot", "et", "Partii"), Option("serial", "en", "Serial number"), Option("serial", "et", "Seerianumber"), Option("lot-and-serial", "en", "Lot and serial number"), Option("lot-and-serial", "et", "Partii ja seerianumber")] ItemTracking Tracking,
    [Label("en", "Costing method"), Label("et", "Kuluarvestuse meetod"), Filter, Option("average", "en", "Moving average"), Option("average", "et", "Libisev keskmine"), Option("fifo", "en", "FIFO"), Option("fifo", "et", "FIFO"), Option("standard", "en", "Standard"), Option("standard", "et", "Standardkulu"), Option("specific", "en", "Specific"), Option("specific", "et", "Individuaalne")] CostingMethod CostingMethod,
    [Label("en", "Blocked"), Label("et", "Blokeeritud"), Filter] bool Blocked);

/// <summary>The item record.</summary>
/// <param name="No">The item no.</param>
/// <param name="Description">The description.</param>
/// <param name="Unit">The unit.</param>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="Tracking">The tracking.</param>
/// <param name="CostingMethod">The costing method.</param>
/// <param name="Blocked">True when blocked.</param>
/// <param name="LotAttributes">The attributes the item's lots carry (empty when none).</param>
/// <param name="LengthIsQuantity">True when the item's quantity is a length.</param>
/// <param name="MethodChangedOn">The date of the costing method change that can be reversed, or null.</param>
[AgentVisible(TrustReasons.CompanyText)]
[Label("en", "Item"), Label("et", "Kaup")]
public sealed record ItemView(
    [Label("en", "Item no."), Label("et", "Kauba nr")] string No,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Unit"), Label("et", "Ühik")] string Unit,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string ProductGroup,
    [Label("en", "Tracking"), Label("et", "Jälgimine")] ItemTracking Tracking,
    [Label("en", "Costing method"), Label("et", "Kuluarvestuse meetod")] CostingMethod CostingMethod,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked,
    [Label("en", "Lot attributes"), Label("et", "Partii tunnused"), Option("width", "en", "Width"), Option("width", "et", "Laius"), Option("thickness", "en", "Thickness"), Option("thickness", "et", "Paksus"), Option("length", "en", "Length"), Option("length", "et", "Pikkus"), Option("weight", "en", "Weight"), Option("weight", "et", "Kaal")] IReadOnlyList<LotAttribute>? LotAttributes = null,
    [Label("en", "Quantity is length"), Label("et", "Kogus on pikkus")] bool LengthIsQuantity = false,
    [Label("en", "Costing method changed on"), Label("et", "Kulumeetod muudetud")] DateOnly? MethodChangedOn = null);

/// <summary>One location of the location list.</summary>
/// <param name="Id">The code.</param>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="BinsRequired">True when every movement names a bin.</param>
/// <param name="Blocked">True when blocked.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record LocationListRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), RecordLink, Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Name"), Label("et", "Nimi"), Searchable] string Name,
    [Label("en", "Bins required"), Label("et", "Riiulid nõutud")] bool BinsRequired,
    [Label("en", "Blocked"), Label("et", "Blokeeritud"), Filter] bool Blocked);

/// <summary>A bin on the location record.</summary>
/// <param name="Code">The bin code.</param>
/// <param name="Blocked">True when it takes nothing in.</param>
public sealed record LocationBinView(
    [Label("en", "Bin"), Label("et", "Riiul")] string Code,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked);

/// <summary>The location record with its bins.</summary>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="BinsRequired">True when every movement names a bin.</param>
/// <param name="Blocked">True when blocked.</param>
/// <param name="Bins">The bins in creation order.</param>
[AgentVisible(TrustReasons.CompanyText)]
[Label("en", "Location"), Label("et", "Ladu")]
public sealed record LocationView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Bins required"), Label("et", "Riiulid nõutud")] bool BinsRequired,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked,
    [Label("en", "Bins"), Label("et", "Riiulid")] IReadOnlyList<LocationBinView> Bins);

/// <summary>One line of the stock document record.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Quantity">The quantity.</param>
/// <param name="UnitCost">The stated unit cost of a receipt line, or null.</param>
/// <param name="Value">The provisional value.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serials">The serial numbers, comma-separated, or null.</param>
/// <param name="OffsetAccount">The offset account.</param>
/// <param name="ToBin">A transfer's destination bin, or a bin move's target bin.</param>
/// <param name="BookQuantity">A count line's book quantity.</param>
/// <param name="CountedQuantity">A count line's counted quantity.</param>
/// <remarks>A count line's quantity and value are the signed difference and its value.</remarks>
public sealed record StockDocumentViewLine(
    [Label("en", "Item no."), Label("et", "Kauba nr")] string ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6)] decimal? UnitCost,
    [Label("en", "Value"), Label("et", "Väärtus"), Money] decimal Value,
    [Label("en", "Bin"), Label("et", "Riiul")] string? Bin,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] string? Serials,
    [Label("en", "Offset account"), Label("et", "Vastaskonto")] string OffsetAccount,
    [Label("en", "To bin"), Label("et", "Riiulile")] string? ToBin = null,
    [Label("en", "Book quantity"), Label("et", "Arvestuslik kogus"), Scale(6)] decimal? BookQuantity = null,
    [Label("en", "Counted quantity"), Label("et", "Loendatud kogus"), Scale(6)] decimal? CountedQuantity = null);

/// <summary>The stock document record.</summary>
/// <param name="No">The number.</param>
/// <param name="Kind">The kind.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Opening">True for an opening receipt.</param>
/// <param name="Status">posted or reversed.</param>
/// <param name="ReversedOn">The reversal's posting date, or null.</param>
/// <param name="Lines">The lines.</param>
/// <param name="ToLocationCode">A transfer's destination (<paramref name="LocationCode"/> is its source).</param>
/// <param name="CountDate">A count's count date.</param>
/// <param name="CountedBy">A count's counters (person ids).</param>
/// <param name="ApprovedBy">A count's approver (person id).</param>
/// <param name="Reason">A count's reason.</param>
/// <param name="Warnings">The document's warnings, e.g. <c>count.approver-is-counter</c>.</param>
[AgentVisible(TrustReasons.CompanyText)]
[Label("en", "Stock document"), Label("et", "Laodokument")]
public sealed record StockDocumentView(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Kind"), Label("et", "Liik")] StockDocumentKind Kind,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Location"), Label("et", "Ladu")] string? LocationCode,
    [Label("en", "Opening stock"), Label("et", "Algjääk")] bool Opening,
    [Label("en", "Status"), Label("et", "Olek"), Option("posted", "en", "Posted"), Option("posted", "et", "Konteeritud"), Option("reversed", "en", "Reversed"), Option("reversed", "et", "Tühistatud")] string Status,
    [Label("en", "Reversed on"), Label("et", "Tühistatud")] DateOnly? ReversedOn,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<StockDocumentViewLine> Lines,
    [Label("en", "To location"), Label("et", "Lattu")] string? ToLocationCode = null,
    [Label("en", "Count date"), Label("et", "Loenduse kuupäev")] DateOnly? CountDate = null,
    [Label("en", "Counted by"), Label("et", "Loendajad")] IReadOnlyList<string>? CountedBy = null,
    [Label("en", "Approved by"), Label("et", "Kinnitaja")] string? ApprovedBy = null,
    [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null,
    [Hidden, Warnings, Label("en", "Warnings"), Label("et", "Hoiatused")] IReadOnlyList<TypedError>? Warnings = null);

/// <summary>One stock document of the document list.</summary>
/// <param name="Id">The number.</param>
/// <param name="No">The number.</param>
/// <param name="Kind">The kind.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="ItemNo">Filter only: an item on the document.</param>
/// <param name="Reversed">True when reversed.</param>
public sealed record StockDocumentListRow(
    [Hidden] string Id,
    [Label("en", "No."), Label("et", "Nr"), RecordLink, Searchable] string No,
    [Label("en", "Kind"), Label("et", "Liik"), Filter, Option("receipt", "en", "Receipt"), Option("receipt", "et", "Sissetulek"), Option("issue", "en", "Issue"), Option("issue", "et", "Väljaminek"), Option("transfer", "en", "Transfer"), Option("transfer", "et", "Ülekanne"), Option("bin-move", "en", "Bin move"), Option("bin-move", "et", "Riiulivahetus"), Option("count", "en", "Count"), Option("count", "et", "Inventuur")] StockDocumentKind Kind,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly PostingDate,
    [Label("en", "Location"), Label("et", "Ladu"), Filter(Lookup = InventoryReadNames.Location)] string LocationCode,
    [Hidden, Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = InventoryReadNames.Item)] string? ItemNo,
    [Label("en", "Reversed"), Label("et", "Tühistatud"), Filter] bool Reversed);

/// <summary>One bucket with stock, or one serial in stock.</summary>
/// <param name="Id">The row's id.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="Description">The item's description.</param>
/// <param name="Unit">The item's unit.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="LotExpiry">The lot's expiry, or null.</param>
/// <param name="Serial">The serial, or null.</param>
/// <param name="Quantity">The quantity.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record StockOnHandRow(
    [Hidden] string Id,
    [Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = InventoryReadNames.Item), Searchable] string ItemNo,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description,
    [Label("en", "Unit"), Label("et", "Ühik")] string Unit,
    [Label("en", "Location"), Label("et", "Ladu"), Filter(Lookup = InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Bin"), Label("et", "Riiul"), Filter] string? Bin,
    [Label("en", "Lot"), Label("et", "Partii"), Filter, Searchable] string? Lot,
    [Label("en", "Lot expiry"), Label("et", "Partii aegumine")] DateOnly? LotExpiry,
    [Label("en", "Serial number"), Label("et", "Seerianumber"), Filter, Searchable] string? Serial,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity);

/// <summary>The quantity and provisional value of one item and location.</summary>
/// <param name="Id">The row's id.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="Description">The item's description.</param>
/// <param name="Unit">The item's unit.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Quantity">The quantity.</param>
/// <param name="Value">The provisional value.</param>
/// <param name="UnitCost">Value ÷ quantity at 6 decimals; null at quantity 0.</param>
/// <param name="CostPending">True while a movement is not costed yet (docs/specs/costing.md): the value is then the provisional value plus the adjustments so far.</param>
/// <remarks><paramref name="Value"/> is the provisional value plus the cost stream's adjustment total: the actual value once nothing is pending.</remarks>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record StockPositionRow(
    [Hidden] string Id,
    [Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = InventoryReadNames.Item), Searchable] string ItemNo,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description,
    [Label("en", "Unit"), Label("et", "Ühik")] string Unit,
    [Label("en", "Location"), Label("et", "Ladu"), Filter(Lookup = InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Value"), Label("et", "Väärtus"), Money] decimal Value,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6)] decimal? UnitCost,
    [Label("en", "Cost pending"), Label("et", "Kulu arvestamata"), Filter] bool CostPending);

/// <summary>One line of one movement of the stock ledger, signed.</summary>
/// <param name="Id">The row's id: stream, version and line.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Kind">The movement kind.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serial">The serial numbers, comma-separated, or null.</param>
/// <param name="Quantity">Signed quantity.</param>
/// <param name="Value">Signed provisional value.</param>
/// <param name="Version">The stock stream's version.</param>
/// <param name="Line">The line within the movement, from 1.</param>
/// <param name="Cost">The actual cost, signed like the value; null while pending (docs/specs/costing.md).</param>
/// <param name="CostStatus">Pending or costed.</param>
/// <param name="DocumentEntity">The record of the document (derived from the kind at read time): <c>stock-document</c>, <c>purchase-receipt</c>, <c>sales-shipment</c>, <c>purchase-return</c>, <c>sales-return</c>, <c>purchase-invoice</c>, <c>purchase-credit-memo</c>, or empty when no record exists (a standard revaluation).</param>
public sealed record StockLedgerRow(
    [Hidden] string Id,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly PostingDate,
    [Label("en", "Document no."), Label("et", "Dokumendi nr"), Filter, Searchable, Link("documentEntity", "documentNo")] string DocumentNo,
    [Label("en", "Kind"), Label("et", "Liik"), Option("receipt", "en", "Receipt"), Option("receipt", "et", "Sissetulek"), Option("issue", "en", "Issue"), Option("issue", "et", "Väljaminek"), Option("transfer-out", "en", "Transfer out"), Option("transfer-out", "et", "Ülekanne välja"), Option("transfer-in", "en", "Transfer in"), Option("transfer-in", "et", "Ülekanne sisse"), Option("bin-move", "en", "Bin move"), Option("bin-move", "et", "Riiulivahetus"), Option("bin-move-out", "en", "Bin move out"), Option("bin-move-out", "et", "Riiulilt välja"), Option("bin-move-in", "en", "Bin move in"), Option("bin-move-in", "et", "Riiulile sisse"), Option("count", "en", "Count"), Option("count", "et", "Inventuur"), Option("count-surplus", "en", "Count surplus"), Option("count-surplus", "et", "Inventuuri ülejääk"), Option("count-shortage", "en", "Count shortage"), Option("count-shortage", "et", "Inventuuri puudujääk"), Option("reversal", "en", "Reversal"), Option("reversal", "et", "Tühistamine"), Option("purchase-receipt", "en", "Purchase receipt"), Option("purchase-receipt", "et", "Kauba vastuvõtt"), Option("price-difference", "en", "Price difference"), Option("price-difference", "et", "Hinnavahe"), Option("landed-cost", "en", "Landed cost"), Option("landed-cost", "et", "Lisakulu"), Option("shipment", "en", "Shipment"), Option("shipment", "et", "Lähetus"), Option("purchase-return", "en", "Return to vendor"), Option("purchase-return", "et", "Tagastus hankijale"), Option("sales-return", "en", "Customer return"), Option("sales-return", "et", "Kliendi tagastus"), Option("standard-revaluation", "en", "Standard revaluation"), Option("standard-revaluation", "et", "Standardkulu ümberhindlus")] StockMovementKind Kind,
    [Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu"), Filter(Lookup = InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Bin"), Label("et", "Riiul")] string? Bin,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serial number"), Label("et", "Seerianumber")] string? Serial,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Value"), Label("et", "Väärtus"), Money] decimal Value,
    [Hidden, Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Hidden] int Line,
    [Label("en", "Cost"), Label("et", "Kulu"), Money] decimal? Cost,
    [Label("en", "Cost status"), Label("et", "Kulu olek"), Option("pending", "en", "Pending"), Option("pending", "et", "Ootel"), Option("costed", "en", "Costed"), Option("costed", "et", "Arvestatud")] CostStatus CostStatus,
    [Hidden] string? DocumentEntity = null);

/// <summary>The inventory posting setup record of a product group, with its warnings.</summary>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="InventoryAccount">The inventory account.</param>
/// <param name="AdjustmentAccount">The adjustment account.</param>
/// <param name="UnreferencedBalance">The inventory account's balance on lines without a stock reference.</param>
/// <param name="Warnings">The setup's warnings, e.g. <c>inventory.unreferenced-balance</c>.</param>
/// <param name="PurchasePriceVarianceAccount">The purchase price variance account of standard items, or null.</param>
/// <param name="StandardRevaluationAccount">The standard revaluation account, or null.</param>
[Label("en", "Inventory posting setup"), Label("et", "Varude konteerimise seadistus")]
public sealed record InventoryPostingSetupView(
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string ProductGroup,
    [Label("en", "Inventory account"), Label("et", "Varude konto")] string InventoryAccount,
    [Label("en", "Adjustment account"), Label("et", "Korrektsioonikonto")] string AdjustmentAccount,
    [Label("en", "Balance without stock reference"), Label("et", "Laoviiteta saldo"), Money] decimal UnreferencedBalance,
    [Hidden, Warnings, Label("en", "Warnings"), Label("et", "Hoiatused")] IReadOnlyList<TypedError> Warnings,
    [Label("en", "Purchase price variance"), Label("et", "Ostuhinna hälve")] string? PurchasePriceVarianceAccount = null,
    [Label("en", "Standard revaluation"), Label("et", "Standardkulu ümberhindlus")] string? StandardRevaluationAccount = null);

/// <summary>A warning of the inventory setup page.</summary>
/// <param name="Id">The row's id.</param>
/// <param name="Code">The warning code, e.g. <c>inventory.setup-not-applied</c>.</param>
/// <param name="Args">The warning's arguments.</param>
public sealed record InventorySetupWarningRow(
    [Hidden] string Id,
    [Label("en", "Warning"), Label("et", "Hoiatus")] string Code,
    [Hidden] IReadOnlyDictionary<string, string> Args);

/// <summary>The inventory module's read surface: records, lists, lookups and the stock read models.</summary>
internal static partial class InventoryReads
{
    private const string ItemIndex = "inventory.item-list";
    private const string ItemLookupIndex = "inventory.item-lookup";
    private const string LocationIndex = "inventory.location-list";
    private const string LocationLookupIndex = "inventory.location-lookup";
    private const string LotLookupIndex = "inventory.lot-lookup";
    private const string DocumentIndex = "inventory.document-list";
    private const string DocumentLookupIndex = "inventory.document-lookup";
    private const string OnHandIndex = "inventory.on-hand";
    private const string PositionIndex = "inventory.position";
    private const string LedgerIndex = "inventory.ledger";
    private const string CostVersionLookupIndex = "inventory.cost-version-lookup";

    /// <summary>
    /// Version 2 of the item, location, lot, document and cost version lookups (list-usability-2 section 7, #327): word keys
    /// folded (marks off), so a search without accents is a prefix read.
    /// </summary>
    private const int ItemLookupVersion = 2;

    /// <summary>See <see cref="ItemLookupVersion"/>.</summary>
    private const int LocationLookupVersion = 2;

    /// <summary>See <see cref="ItemLookupVersion"/>.</summary>
    private const int LotLookupVersion = 2;

    /// <summary>See <see cref="ItemLookupVersion"/>.</summary>
    private const int DocumentLookupVersion = 2;

    /// <summary>See <see cref="ItemLookupVersion"/>.</summary>
    private const int CostVersionLookupVersion = 2;

    /// <summary>The definition version of the stock ledger index: 2 since A2 (the follow part, and lines newest first).</summary>
    private const int LedgerIndexVersion = 2;

    /// <summary>The definition version of the document list index: 2 since A2 (a transfer is listed under both locations).</summary>
    private const int DocumentIndexVersion = 2;

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    internal static IModuleBuilder Register(IModuleBuilder builder) => RegisterOperations(builder
        .ListIndex<ItemState>(ItemIndex, InventoryStreams.ItemCategory, (s, i) => [new(ListKeys.Company(s), i.No)])
        .ListIndex<ItemState>(ItemLookupIndex, ItemLookupVersion, InventoryStreams.ItemCategory, (s, i) => ListKeys.Lookup(ListKeys.Company(s), i.No, ItemOption(i)))
        .ListIndex<LocationState>(LocationIndex, InventoryStreams.LocationCategory, (s, l) => [new(ListKeys.Company(s), l.Code)])
        .ListIndex<LocationState>(LocationLookupIndex, LocationLookupVersion, InventoryStreams.LocationCategory, (s, l) => ListKeys.Lookup(ListKeys.Company(s), l.Code, LocationOption(l)))
        .ListIndex<StockLotState>(LotLookupIndex, LotLookupVersion, InventoryStreams.LotCategory, LotEntries)
        .ListIndex<StockDocumentState>(DocumentIndex, DocumentIndexVersion, InventoryStreams.DocumentCategory, DocumentEntries)
        .ListIndex<StockDocumentState>(DocumentLookupIndex, DocumentLookupVersion, InventoryStreams.DocumentCategory, (s, d) => ListKeys.Lookup(ListKeys.Company(s), ListKeys.Number(d.No), DocumentOption(d)))
        .ListIndex<StockOnHandState>(OnHandIndex, InventoryStreams.OnHandCategory, OnHandEntries)
        .ListIndex<StockState>(PositionIndex, InventoryStreams.StockCategory, PositionEntries)
        .ListIndex<StockMovementRow>(LedgerIndex, LedgerIndexVersion, InventoryStreams.MovementCategory, LedgerEntries)
        .ListIndex<CostVersionState>(CostVersionLookupIndex, CostVersionLookupVersion, StandardCostStreams.CostVersionCategory, (s, v) => ListKeys.Lookup(ListKeys.Company(s), v.Code, CostVersionOption(v)))
        .RecordRead(RecordReadDefinition.For<ItemView>(InventoryReadNames.Item, InventoryStreams.ItemCategory, ReadItemAsync) with
        {
            TitleField = "description",
            Related =
            [
                new RelatedList("on-hand", InventoryReadNames.OnHand, "itemNo", Labels("On hand", "Laoseis")),
                new RelatedList("stock-ledger", InventoryReadNames.Ledger, "itemNo", Labels("Stock ledger", "Laoliikumised")),
                new RelatedList("lots", InventoryM2ReadNames.Lots, "itemNo", Labels("Lots", "Partiid")),
            ],
            Actions =
            [
                new RecordAction(
                    InventoryRules.Name<ChangeCostingMethod>(),
                    new Dictionary<string, string> { ["itemNo"] = "$self", ["postingDate"] = "$today", ["to"] = "=fifo" },
                    Labels("Change costing method", "Muuda kulumeetodit"),
                    WhenField: "costingMethod",
                    WhenEquals: "average"),
                new RecordAction(
                    InventoryRules.Name<ReverseCostingMethodChange>(),
                    new Dictionary<string, string> { ["itemNo"] = "$self", ["postingDate"] = "$today" },
                    Labels("Reverse costing method change", "Tühista kulumeetodi muutus"),
                    WhenPresentField: "methodChangedOn"),
            ],
        })
        .RecordRead(RecordReadDefinition.For<LocationView>(InventoryReadNames.Location, InventoryStreams.LocationCategory, ReadLocationAsync) with
        {
            TitleField = "name",
            Related = [new RelatedList("lots", InventoryM2ReadNames.Lots, "locationCode", Labels("Lots", "Partiid"))],
        })
        .RecordRead(RecordReadDefinition.For<StockDocumentView>(InventoryReadNames.StockDocument, InventoryStreams.DocumentCategory, ReadDocumentAsync) with
        {
            TitleField = "no",
            NumberField = "no",
            StatusField = "status",
            Journal = true,
            Actions =
            [
                new RecordAction(
                    InventoryRules.Name<ReverseStockDocument>(),
                    new Dictionary<string, string> { ["documentNo"] = "$self", ["postingDate"] = "$today" },
                    Labels("Reverse", "Tühista"),
                    WhenField: "status",
                    WhenEquals: "posted"),
            ],
        })
        .RecordRead(RecordReadDefinition.For<InventoryPostingSetupView>(InventoryReadNames.PostingSetup, InventoryStreams.PostingSetupCategory, ReadSetupAsync) with { TitleField = "productGroup" })
        .Query(QueryDefinition.For<ItemListRow>(InventoryReadNames.ItemList, InventoryReadNames.Item, ItemListAsync))
        .Query(QueryDefinition.For<LocationListRow>(InventoryReadNames.LocationList, InventoryReadNames.Location, LocationListAsync))
        .Query(QueryDefinition.For<StockDocumentListRow>(InventoryReadNames.StockDocumentList, InventoryReadNames.StockDocument, DocumentListAsync))
        .Query(QueryDefinition.For<StockOnHandRow>(InventoryReadNames.OnHand, InventoryReadNames.Item, OnHandAsync).WithOpenField("itemNo"))
        .Query(QueryDefinition.For<StockPositionRow>(InventoryReadNames.Position, InventoryReadNames.Item, PositionAsync).WithOpenField("itemNo"))
        .Query(QueryDefinition.For<StockLedgerRow>(InventoryReadNames.Ledger, InventoryReadNames.StockDocument, LedgerAsync).WithOpenField("documentNo"))
        .Query(QueryDefinition.For<InventorySetupWarningRow>(InventoryReadNames.SetupWarnings, InventoryReadNames.PostingSetup, SetupWarningsAsync))
        .Query(QueryDefinition.For<CostLayerRow>(InventoryReadNames.CostLayers, InventoryReadNames.Item, CostLayersAsync))
        .Query(QueryDefinition.For<CostPendingRow>(InventoryReadNames.CostPending, InventoryReadNames.Item, CostPendingAsync))
        .Lookup(new LookupDefinition(InventoryReadNames.Item, (scope, text, limit, ct) => scope.LookupAsync(ItemLookupIndex, text, limit, r => ItemOption((ItemState)r.State), r => ((ItemState)r.State).No, ct)))
        .Lookup(new LookupDefinition(InventoryReadNames.Location, (scope, text, limit, ct) => scope.LookupAsync(LocationLookupIndex, text, limit, r => LocationOption((LocationState)r.State), r => ((LocationState)r.State).Code, ct)))
        .Lookup(new LookupDefinition(InventoryReadNames.Bin, (_, _, _, _) => Task.FromResult<IReadOnlyList<LookupOption>>([])) { Filters = ["locationCode"], FilteredSearch = BinsAsync })
        .Lookup(new LookupDefinition(InventoryReadNames.Lot, (scope, text, limit, ct) => LotsAsync(scope, ListKeys.Company(scope.Company), text, limit, ct)) { Filters = ["itemNo"], FilteredSearch = LotsOfItemAsync })
        .Lookup(new LookupDefinition(StandardCostReadNames.CostVersion, (scope, text, limit, ct) => scope.LookupAsync(CostVersionLookupIndex, text, limit, r => CostVersionOption((CostVersionState)r.State), r => ((CostVersionState)r.State).Code, ct)))
        .Lookup(new LookupDefinition(InventoryReadNames.StockDocument, (scope, text, limit, ct) => scope.LookupAsync(DocumentLookupIndex, text, limit, r => DocumentOption((StockDocumentState)r.State), r => ListKeys.Number(((StockDocumentState)r.State).No), ct))));

    // --- options and entries ---------------------------------------------------------------------------------------

    private static LookupOption ItemOption(ItemState i) => new(i.No, i.Description, i.Unit);

    private static LookupOption LocationOption(LocationState l) => new(l.Code, l.Name);

    private static LookupOption CostVersionOption(CostVersionState v) => new(v.Code, v.Description, InventoryRules.Day(v.EffectiveDate));

    private static LookupOption LotOption(StockLotState l) => new(l.Lot, l.Lot, l.Expiry is { } e ? InventoryRules.Day(e) : null);

    private static LookupOption DocumentOption(StockDocumentState d) => new(d.No, d.No, $"{InventoryRules.Wire(d.Kind)} {InventoryRules.Day(d.PostingDate)}");

    private static string ItemPartition(string company, string item) => ListKeys.Filter(company, "item", item);

    private static string LocationPartition(string company, string location) => ListKeys.Filter(company, "location", location);

    private static string StockPartition(string company, string item, string location) => ListKeys.Filter(company, "stock", item + ":" + location);

    private static IReadOnlyList<ListIndexEntry> LotEntries(StreamId stream, StockLotState lot)
    {
        if (lot.Quantity <= 0)
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        return [.. ListKeys.Lookup(company, ListKeys.Join(lot.ItemNo, lot.Lot), LotOption(lot)), .. ListKeys.Lookup(ItemPartition(company, lot.ItemNo), ListKeys.Join(lot.Lot), LotOption(lot))];
    }

    private static IReadOnlyList<ListIndexEntry> DocumentEntries(StreamId stream, StockDocumentState d)
    {
        var company = ListKeys.Company(stream);
        var key = ListKeys.Join(ListKeys.Date(d.PostingDate), ListKeys.Number(d.No));
        return
        [
            new(company, key),
            new(ListKeys.Filter(company, "kind", InventoryRules.Wire(d.Kind)), key),
            new(LocationPartition(company, d.LocationCode), key),
            .. d.ToLocationCode is { } to && to != d.LocationCode ? [new ListIndexEntry(LocationPartition(company, to), key)] : Array.Empty<ListIndexEntry>(),
            .. d.Lines.Select(l => l.ItemNo).Distinct(StringComparer.Ordinal).Select(i => new ListIndexEntry(ItemPartition(company, i), key)),
        ];
    }

    private static string OnHandKey(StockOnHandState s) => ListKeys.Join(s.ItemNo, s.LocationCode, s.Bin ?? "", s.Lot ?? "", s.Serial ?? "");

    private static IReadOnlyList<ListIndexEntry> OnHandEntries(StreamId stream, StockOnHandState s)
    {
        if (s.Quantity <= 0)
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        var key = OnHandKey(s);
        return [new(company, key), new(ItemPartition(company, s.ItemNo), key), new(LocationPartition(company, s.LocationCode), key)];
    }

    private static IReadOnlyList<ListIndexEntry> PositionEntries(StreamId stream, StockState s)
    {
        var company = ListKeys.Company(stream);
        var key = ListKeys.Join(s.ItemNo, s.LocationCode);
        return [new(company, key), new(ItemPartition(company, s.ItemNo), key), new(LocationPartition(company, s.LocationCode), key)];
    }

    private static IReadOnlyList<ListIndexEntry> LedgerEntries(StreamId stream, StockMovementRow m)
    {
        var company = ListKeys.Company(stream);
        var partitions = new[]
        {
            company,
            ItemPartition(company, m.ItemNo),
            LocationPartition(company, m.LocationCode),
            StockPartition(company, m.ItemNo, m.LocationCode),
            ListKeys.Filter(company, "document", m.DocumentNo),
        };
        // Inside one document, a movement that follows a line of another stream (a transfer-in, or the source's half of a
        // transfer reversal) is written after that line, so it sorts first newest-first.
        var follows = m.Lines.Any(l => l.Valuation == StockValuation.Follows && l.Paired is { } p && p.LocationCode != m.LocationCode) ? "1" : "0";
        var version = m.Version.ToString("D19", CultureInfo.InvariantCulture);
        return
        [
            .. Enumerable.Range(1, m.Lines.Count).SelectMany(line =>
            {
                var key = ListKeys.Join(ListKeys.Date(m.PostingDate), ListKeys.Number(m.DocumentNo), follows, version, line.ToString("D6", CultureInfo.InvariantCulture));
                return partitions.Select(p => new ListIndexEntry(p, key));
            }),
        ];
    }

    // --- records -----------------------------------------------------------------------------------------------------

    private static async Task<StateRow?> RowAsync(ReadScope scope, StreamId stream, CancellationToken ct) =>
        await scope.State.GetStateAsync(scope.Tenant, stream, ct).ConfigureAwait(false);

    private static string? Id(string id)
    {
        var text = Uri.UnescapeDataString(id ?? "");
        return InventoryRules.IsCode(text) ? text : null;
    }

    private static async Task<RecordSnapshot?> ReadItemAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Id(id) is not { } no || await RowAsync(scope, InventoryStreams.Item(scope.Company, no), ct).ConfigureAwait(false) is not { State: ItemState i } row)
        {
            return null;
        }

        var change = await scope.State.GetStateAsync(scope.Tenant, InventoryStreams.MethodChange(scope.Company, i.No), ct).ConfigureAwait(false);
        LotAttribute[] attributes = i.LotAttributes is { } a ? [.. Enum.GetValues<LotAttribute>().Where(a.Has)] : [];
        return new RecordSnapshot(row.Stream, row.Version, new ItemView(
            i.No, i.Description, i.Unit, i.ProductGroup, i.Tracking, i.CostingMethod, i.Blocked, attributes, i.LengthIsQuantity, (change?.State as MethodChangeState)?.Change?.PostingDate));
    }

    private static async Task<RecordSnapshot?> ReadLocationAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Id(id) is not { } code || await RowAsync(scope, InventoryStreams.Location(scope.Company, code), ct).ConfigureAwait(false) is not { State: LocationState l } row)
        {
            return null;
        }

        return new RecordSnapshot(row.Stream, row.Version, new LocationView(l.Code, l.Name, l.BinsRequired, l.Blocked, [.. l.Bins.Select(b => new LocationBinView(b.Code, b.Blocked))]));
    }

    private static async Task<RecordSnapshot?> ReadDocumentAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Id(id) is not { } no || await RowAsync(scope, InventoryStreams.Document(scope.Company, no), ct).ConfigureAwait(false) is not { State: StockDocumentState d } row)
        {
            return null;
        }

        return new RecordSnapshot(row.Stream, row.Version, new StockDocumentView(
            d.No,
            d.Kind,
            d.PostingDate,
            d.LocationCode,
            d.Opening,
            d.ReversedOn is null ? "posted" : "reversed",
            d.ReversedOn,
            [.. d.Lines.Select(l => new StockDocumentViewLine(l.ItemNo, l.Quantity, l.UnitCost, l.Value, l.Bin, l.Lot, l.Serials is { Count: > 0 } s ? string.Join(", ", s) : null, l.OffsetAccount, l.ToBin, l.BookQuantity, l.CountedQuantity))],
            d.ToLocationCode,
            d.CountDate,
            d.CountedBy,
            d.ApprovedBy,
            d.Reason,
            d.Kind == StockDocumentKind.Count && StockPosting.ApproverIsCounter(d.CountedBy ?? [], d.ApprovedBy) is { } warning ? [warning] : null));
    }

    private static async Task<RecordSnapshot?> ReadSetupAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Id(id) is not { } group || await RowAsync(scope, InventoryStreams.PostingSetup(scope.Company, group), ct).ConfigureAwait(false) is not { State: InventoryPostingSetupState s } row)
        {
            return null;
        }

        // The legacy balance comes from the explain read of the account by stock reference; no handler reads it.
        var balances = await scope.Explain.StockBalancesAsync(ReadContext(scope), s.InventoryAccount, ct).ConfigureAwait(false);
        var warnings = balances.Unreferenced == 0m
            ? []
            : new[]
            {
                new TypedError(
                    InventoryErrors.UnreferencedBalance,
                    FormattableString.Invariant($"Inventory account {s.InventoryAccount} has {balances.Unreferenced} that no stock document posted."),
                    "inventoryAccount",
                    "inventory-account-holds-stock",
                    new SuggestedCommand(InventoryRules.Name<PostStockReceipt>(), "Bring the stock in with an opening receipt."),
                    ErrorArgs.Of(("account", s.InventoryAccount), ("balance", InventoryRules.Number(balances.Unreferenced)))),
            };
        return new RecordSnapshot(row.Stream, row.Version, new InventoryPostingSetupView(s.ProductGroup, s.InventoryAccount, s.AdjustmentAccount, balances.Unreferenced, warnings, s.PurchasePriceVarianceAccount, s.StandardRevaluationAccount));
    }

    private static CommandContext ReadContext(ReadScope scope) => new(scope.Tenant, scope.Company, new Actor("inventory.read", ActorKind.System));

    // --- lists -------------------------------------------------------------------------------------------------------

    /// <summary>The items by number in either direction; a search and the filters are checked on each row (a filtering scan).</summary>
    private static async Task<QueryPage> ItemListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var tracking = request.Filters.GetValueOrDefault("tracking");
        var method = request.Filters.GetValueOrDefault("costingMethod");
        var blocked = request.Filters.GetValueOrDefault("blocked");
        var group = request.Filters.GetValueOrDefault("productGroup");
        var checks = ListKeys.SearchText(request.Search).Length > 0 || request.Filters.Count > 0;
        var scan = new ListIndexScan(ListKeys.Company(scope.Company), request.Sort?.Descending ?? false)
        {
            Keep = checks
                ? r => r.State is ItemState i
                    && ListKeys.SearchMatches(request.Search, i.No, i.Description)
                    && (tracking is null || InventoryRules.Wire(i.Tracking) == tracking)
                    && (method is null || InventoryRules.Wire(i.CostingMethod) == method)
                    && (blocked is null || ListPaging.FilterText(i.Blocked) == blocked)
                    && (group is null || i.ProductGroup == group)
                : null,
        };
        return (await scope.PageAsync(request, ItemIndex, scan, ct).ConfigureAwait(false))
            .ToQueryPage(r => r.State is ItemState i ? new ItemListRow(i.No, i.No, i.Description, i.Unit, i.ProductGroup, i.Tracking, i.CostingMethod, i.Blocked) : null!);
    }

    /// <summary>The locations by code in either direction; a search and the blocked filter are checked on each row.</summary>
    private static async Task<QueryPage> LocationListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var blocked = request.Filters.GetValueOrDefault("blocked");
        var checks = ListKeys.SearchText(request.Search).Length > 0 || blocked is not null;
        var scan = new ListIndexScan(ListKeys.Company(scope.Company), request.Sort?.Descending ?? false)
        {
            Keep = checks
                ? r => r.State is LocationState l && ListKeys.SearchMatches(request.Search, l.Code, l.Name) && (blocked is null || ListPaging.FilterText(l.Blocked) == blocked)
                : null,
        };
        return (await scope.PageAsync(request, LocationIndex, scan, ct).ConfigureAwait(false))
            .ToQueryPage(r => r.State is LocationState l ? new LocationListRow(l.Code, l.Code, l.Name, l.BinsRequired, l.Blocked) : null!);
    }

    /// <summary>
    /// The stock documents, newest first (posting date, then number in number order) or the exact reverse: the narrowest
    /// partition of item, location and kind, the posting date range as a key range; a search, the reversed filter or a
    /// second partition filter are checked on each row (operations-web.md OW14).
    /// </summary>
    private static async Task<QueryPage> DocumentListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var kind = request.Filters.GetValueOrDefault("kind");
        var location = request.Filters.GetValueOrDefault("locationCode");
        var item = request.Filters.GetValueOrDefault("itemNo");
        var reversed = request.Filters.GetValueOrDefault("reversed");
        var checks = ListKeys.SearchText(request.Search).Length > 0 || reversed is not null;
        var scan = ListIndexReads.ListScan(
            ListKeys.Company(scope.Company),
            request.Sort ?? new QuerySort("postingDate", true),
            "postingDate",
            request.Ranges.GetValueOrDefault("postingDate"),
            checks,
            r => r.State is StockDocumentState d
                && ListKeys.SearchMatches(request.Search, d.No)
                && (kind is null || InventoryRules.Wire(d.Kind) == kind)
                && (location is null || d.LocationCode == location || d.ToLocationCode == location)
                && (item is null || d.Lines.Any(l => l.ItemNo == item))
                && (reversed is null || ListPaging.FilterText(d.ReversedOn is not null) == reversed),
            ("item", item),
            ("location", location),
            ("kind", kind));
        return (await scope.PageAsync(request, DocumentIndex, scan, ct).ConfigureAwait(false))
            .ToQueryPage(r =>
            {
                var d = (StockDocumentState)r.State;
                return new StockDocumentListRow(d.No, d.No, d.Kind, d.PostingDate, d.LocationCode, item, d.ReversedOn is not null);
            });
    }

    private static async Task<QueryPage> OnHandAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var item = request.Filters.GetValueOrDefault("itemNo");
        var location = request.Filters.GetValueOrDefault("locationCode");
        var bin = request.Filters.GetValueOrDefault("bin");
        var lot = request.Filters.GetValueOrDefault("lot");
        var serial = request.Filters.GetValueOrDefault("serial");
        var searching = ListKeys.SearchText(request.Search).Length > 0;
        var partition = item is not null ? ItemPartition(company, item) : location is not null ? LocationPartition(company, location) : company;
        var filtering = (item is not null && location is not null) || bin is not null || lot is not null || serial is not null;
        var items = new Dictionary<string, ItemState?>(StringComparer.Ordinal);
        var scan = new ListIndexScan(partition, false)
        {
            Keep = filtering
                ? r => r.State is StockOnHandState s
                    && (location is null || s.LocationCode == location)
                    && (bin is null || s.Bin == bin)
                    && (lot is null || s.Lot == lot)
                    && (serial is null || s.Serial == serial)
                : null,

            // The description is the item's: read once per item within the read (operations-web.md, the lists).
            KeepAsync = searching
                ? async (r, token) => r.State is StockOnHandState s
                    && (ListKeys.SearchMatches(request.Search, s.ItemNo, s.Lot, s.Serial)
                        || ListKeys.SearchMatches(request.Search, (await ItemOfAsync(scope, items, s.ItemNo, token).ConfigureAwait(false))?.Description))
                : null,
        };
        var page = await scope.PageAsync(request, OnHandIndex, scan, ct).ConfigureAwait(false);
        foreach (var no in page.Rows.Select(r => ((StockOnHandState)r.State).ItemNo).Distinct(StringComparer.Ordinal))
        {
            await ItemOfAsync(scope, items, no, ct).ConfigureAwait(false);
        }

        return page.ToQueryPage(r =>
        {
            var s = (StockOnHandState)r.State;
            var i = items.GetValueOrDefault(s.ItemNo);
            return new StockOnHandRow(r.Stream.Key, s.ItemNo, i?.Description ?? s.ItemNo, i?.Unit ?? "", s.LocationCode, s.Bin, s.Lot, s.LotExpiry, s.Serial, s.Quantity);
        });
    }

    /// <summary>The item, read once per read (a per-read cache).</summary>
    private static async ValueTask<ItemState?> ItemOfAsync(ReadScope scope, Dictionary<string, ItemState?> items, string no, CancellationToken ct)
    {
        if (!items.TryGetValue(no, out var item))
        {
            item = (await RowAsync(scope, InventoryStreams.Item(scope.Company, no), ct).ConfigureAwait(false))?.State as ItemState;
            items[no] = item;
        }

        return item;
    }

    private static async Task<QueryPage> PositionAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var item = request.Filters.GetValueOrDefault("itemNo");
        var location = request.Filters.GetValueOrDefault("locationCode");
        var pendingFilter = request.Filters.GetValueOrDefault("costPending");
        var searching = ListKeys.SearchText(request.Search).Length > 0;
        var partition = item is not null ? ItemPartition(company, item) : location is not null ? LocationPartition(company, location) : company;
        var items = new Dictionary<string, ItemState?>(StringComparer.Ordinal);
        var costs = new Dictionary<string, (decimal Adjustments, bool Pending)>(StringComparer.Ordinal);
        var scan = new ListIndexScan(partition, false)
        {
            Keep = item is not null && location is not null ? r => r.State is StockState s && s.LocationCode == location : null,
            KeepAsync = searching || pendingFilter is not null
                ? async (r, token) => r.State is StockState s
                    && (!searching
                        || ListKeys.SearchMatches(request.Search, s.ItemNo)
                        || ListKeys.SearchMatches(request.Search, (await ItemOfAsync(scope, items, s.ItemNo, token).ConfigureAwait(false))?.Description))
                    && (pendingFilter is null || ListPaging.FilterText((await CostOfAsync(scope, costs, s, token).ConfigureAwait(false)).Pending) == pendingFilter)
                : null,
        };
        var page = await scope.PageAsync(request, PositionIndex, scan, ct).ConfigureAwait(false);
        foreach (var s in page.Rows.Select(r => (StockState)r.State))
        {
            await CostOfAsync(scope, costs, s, ct).ConfigureAwait(false);
            await ItemOfAsync(scope, items, s.ItemNo, ct).ConfigureAwait(false);
        }

        return page.ToQueryPage(r =>
        {
            var s = (StockState)r.State;
            var (adjustments, pending) = costs[ListKeys.Join(s.ItemNo, s.LocationCode)];
            var value = s.Value + adjustments;
            decimal? unitCost = s.Quantity == 0 ? null : decimal.Round(value / s.Quantity, InventoryRules.QuantityDecimals, MidpointRounding.AwayFromZero);
            var i = items.GetValueOrDefault(s.ItemNo);
            return new StockPositionRow(r.Stream.Key, s.ItemNo, i?.Description ?? s.ItemNo, i?.Unit ?? "", s.LocationCode, s.Quantity, value, unitCost, pending);
        });
    }

    /// <summary>The cost stream's adjustment total of a position and whether a movement is not costed yet, once per read.</summary>
    private static async ValueTask<(decimal Adjustments, bool Pending)> CostOfAsync(ReadScope scope, Dictionary<string, (decimal Adjustments, bool Pending)> costs, StockState s, CancellationToken ct)
    {
        var key = ListKeys.Join(s.ItemNo, s.LocationCode);
        if (!costs.TryGetValue(key, out var cost))
        {
            var state = (await RowAsync(scope, InventoryStreams.Cost(scope.Company, s.ItemNo, s.LocationCode), ct).ConfigureAwait(false))?.State as CostState;
            var next = await RowAsync(scope, InventoryStreams.Movement(scope.Company, s.ItemNo, s.LocationCode, (state?.Position ?? 0) + 1), ct).ConfigureAwait(false);
            cost = (state?.AdjustmentTotal ?? 0m, next is not null);
            costs[key] = cost;
        }

        return cost;
    }

    /// <summary>The open FIFO layers of one item and location, oldest first, or the average pool as one row (costing.md COST62).</summary>
    private static async Task<QueryPage> CostLayersAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var item = request.Filters.GetValueOrDefault("itemNo");
        var location = request.Filters.GetValueOrDefault("locationCode");
        if (!InventoryRules.IsCode(item) || !InventoryRules.IsCode(location))
        {
            return new QueryPage([], null);
        }

        var cost = (await RowAsync(scope, InventoryStreams.Cost(scope.Company, item!, location!), ct).ConfigureAwait(false))?.State as CostState;
        var method = ((await RowAsync(scope, InventoryStreams.Item(scope.Company, item!), ct).ConfigureAwait(false))?.State as ItemState)?.CostingMethod;
        static decimal? Unit(decimal value, decimal quantity) =>
            quantity == 0 ? null : decimal.Round(value / quantity, InventoryRules.QuantityDecimals, MidpointRounding.AwayFromZero);
        string LayerId(CostLayer l) =>
            ListKeys.Join(item!, location!, l.Version.ToString("D19", CultureInfo.InvariantCulture), l.Line.ToString("D6", CultureInfo.InvariantCulture));
        var rows = cost is null ? []
            : method == CostingMethod.Average
                ? [new CostLayerRow(ListKeys.Join(item!, location!, "pool"), item!, location!, null, null, cost.PoolQuantity, cost.PoolValue, cost.PoolQuantity, cost.PoolValue, Unit(cost.PoolValue, cost.PoolQuantity))]
                : cost.Layers.Select(l => new CostLayerRow(
                    LayerId(l),
                    item!,
                    location!,
                    l.DocumentNo,
                    l.Date,
                    l.QuantityIn,
                    l.ValueIn,
                    l.QuantityLeft,
                    l.ValueLeft,
                    Unit(l.ValueLeft, l.QuantityLeft))).ToArray();
        var page = ListPaging.Page(scope, rows, request);
        if (cost is null || method == CostingMethod.Average)
        {
            return page;
        }

        // What later costs add is on the layer's own row: read for the page's layers only.
        var shown = new List<object>(page.Rows.Count);
        foreach (var row in page.Rows.Cast<CostLayerRow>())
        {
            var at = cost.Layers.First(l => LayerId(l) == row.Id);
            var layer = (await RowAsync(scope, InventoryM2Streams.CostLayer(scope.Company, item!, location!, at.Version, at.Line), ct).ConfigureAwait(false))?.State as CostLayerState;
            shown.Add(row with { LaterCostsLeft = layer?.RevaluationLeft ?? 0m });
        }

        return page with { Rows = shown };
    }

    /// <summary>
    /// The items and locations with cost pending, from the directory: each whose movement row after its cost position
    /// exists, with that version and its date (costing.md COST57; the close workbench's list).
    /// </summary>
    private static async Task<QueryPage> CostPendingAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var directory = (await RowAsync(scope, InventoryStreams.Directory(scope.Company), ct).ConfigureAwait(false))?.State as StockDirectoryRow;
        var rows = new List<CostPendingRow>();
        foreach (var entry in directory?.Entries ?? [])
        {
            var state = (await RowAsync(scope, InventoryStreams.Cost(scope.Company, entry.ItemNo, entry.LocationCode), ct).ConfigureAwait(false))?.State as CostState;
            var position = state?.Position ?? 0;
            var next = (await RowAsync(scope, InventoryStreams.Movement(scope.Company, entry.ItemNo, entry.LocationCode, position + 1), ct).ConfigureAwait(false))?.State as StockMovementRow;
            var inbox = (await RowAsync(scope, InventoryM2Streams.CostInbox(scope.Company, InventoryM2Streams.StockTarget(entry.ItemNo, entry.LocationCode)), ct).ConfigureAwait(false))?.State as CostInboxState;

            // Part C: an unapplied notice or a pending forwarding page is pending costing too; the earliest date shows.
            var noticeDate = inbox is { PendingMinDate: { } d } && inbox.Applied < inbox.Counter ? d : (DateOnly?)null;
            DateOnly? forwardDate = state?.Forwarding is { Count: > 0 } forwarding ? forwarding.Min(f => f.Date) : null;
            if (new[] { next?.PostingDate, noticeDate, forwardDate }.Where(x => x is not null).Min() is { } date)
            {
                rows.Add(new CostPendingRow(ListKeys.Join(entry.ItemNo, entry.LocationCode), entry.ItemNo, entry.LocationCode, next?.Version ?? position + 1, date));
            }
        }

        return ListPaging.Page(scope, rows, request);
    }

    /// <summary>
    /// The stock ledger: newest first by posting date, then series sequence, then write order and line, from the movement
    /// rows' entries (one per line). The most specific partition serves the filters; the date range is a key range.
    /// </summary>
    private static async Task<QueryPage> LedgerAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var item = request.Filters.GetValueOrDefault("itemNo");
        var location = request.Filters.GetValueOrDefault("locationCode");
        var document = request.Filters.GetValueOrDefault("documentNo");
        var range = request.Ranges.GetValueOrDefault("postingDate");
        var descending = request.Sort?.Descending ?? true;
        var searching = ListKeys.SearchText(request.Search).Length > 0;
        var partition = document is not null ? ListKeys.Filter(company, "document", document)
            : item is not null && location is not null ? StockPartition(company, item, location)
            : item is not null ? ItemPartition(company, item)
            : location is not null ? LocationPartition(company, location)
            : company;
        Func<StockMovementRow, bool>? keep = (document is not null && (item is not null || location is not null)) || searching
            ? m => (document is null || (item is null || m.ItemNo == item) && (location is null || m.LocationCode == location))
                && ListKeys.SearchMatches(request.Search, m.DocumentNo)
            : null;
        // The scan's cursor is bound to the partition, direction, range, search and filters (LU27), like every list scan.
        var scan = new ListIndexScan(partition, descending)
        {
            Low = range?.From is { } f ? ListKeys.Date(f) : null,
            High = range?.To is { } t ? ListKeys.RangeEnd(ListKeys.Date(t)) : null,
            Keep = keep is null ? null : r => keep((StockMovementRow)r.State),
        };
        var page = await scope.PageAsync(request, LedgerIndex, scan, ct).ConfigureAwait(false);
        var rows = page.Rows.Zip(page.SortKeys, (row, key) => new ListIndexRow(key, row)).ToArray();
        var next = page.Next;
        var records = await DocumentRecordsAsync(scope, rows.Select(r => (StockMovementRow)r.Row.State), ct).ConfigureAwait(false);
        var result = new List<StockLedgerRow>(rows.Length);
        foreach (var row in rows)
        {
            var m = (StockMovementRow)row.Row.State;
            var line = LedgerLine(row);
            var cost = (await RowAsync(scope, InventoryStreams.CostMovement(scope.Company, m.ItemNo, m.LocationCode, m.Version, line), ct).ConfigureAwait(false))?.State as CostMovementRow;
            var entity = records.TryGetValue((m.Kind, m.DocumentNo), out var resolved) ? resolved : DocumentEntity(m.Kind);
            result.Add(LedgerRow(row.Row.Stream.Key, m, line, cost) with { DocumentEntity = entity });
        }

        return new QueryPage([.. result], next);
    }

    /// <summary>
    /// The records the page's reversal and price-difference rows open, asked once per distinct kind and number over
    /// committed state (<see cref="InventorySlots.DocumentRecords"/>): a reversal opens the first of stock document,
    /// purchase receipt, sales shipment, purchase return and sales return whose stream exists; a price difference the
    /// purchase invoice or credit memo. Without committed reads only a stock document is found (its own stream).
    /// </summary>
    private static async Task<Dictionary<(StockMovementKind, string), string>> DocumentRecordsAsync(ReadScope scope, IEnumerable<StockMovementRow> movements, CancellationToken ct)
    {
        var asked = movements
            .Where(m => m.Kind is StockMovementKind.Reversal or StockMovementKind.PriceDifference or StockMovementKind.LandedCost)
            .Select(m => (m.Kind, m.DocumentNo))
            .Distinct()
            .ToArray();
        var found = new Dictionary<(StockMovementKind, string), string>();
        if (asked.Length == 0)
        {
            return found;
        }

        var committed = scope.Committed
            ?? scope.State as ICommittedReads
            ?? scope.Services?.GetService(typeof(ICommittedReads)) as ICommittedReads;
        var company = scope.Company;
        if (committed is not null)
        {
            var answers = await committed.ReadCommittedAsync(
                ReadContext(scope),
                reads => asked.Select(a => reads.Provide(InventorySlots.DocumentRecords, new StockDocumentRecordRequest(company, a.DocumentNo, a.Kind))).ToArray(),
                ct).ConfigureAwait(false);
            for (var i = 0; i < asked.Length; i++)
            {
                found[asked[i]] = answers[i] ?? "";
            }

            return found;
        }

        foreach (var a in asked)
        {
            var own = a.Kind == StockMovementKind.Reversal && InventoryRules.IsCode(a.DocumentNo)
                && await RowAsync(scope, InventoryStreams.Document(company, a.DocumentNo), ct).ConfigureAwait(false) is not null;
            found[a] = own ? InventoryReadNames.StockDocument : "";
        }

        return found;
    }

    private static int LedgerLine(ListIndexRow entry) => int.Parse(entry.SortKey.Split(ListKeys.Separator)[^1], CultureInfo.InvariantCulture);

    /// <summary>A ledger row, with its actual cost signed like its value (a revalue line's share is signed already).</summary>
    private static StockLedgerRow LedgerRow(string key, StockMovementRow m, int line, CostMovementRow? cost)
    {
        var l = m.Lines[line - 1];
        decimal? actual = cost is null ? null : cost.Kind == StockValuation.Revalue || l.Quantity >= 0 ? cost.Actual : -cost.Actual;
        return new StockLedgerRow(
            key + ":" + line.ToString(CultureInfo.InvariantCulture),
            m.PostingDate,
            m.DocumentNo,
            LineKind(m.Kind, l.Quantity),
            m.ItemNo,
            m.LocationCode,
            l.Bin,
            l.Lot,
            l.Serials is { Count: > 0 } s ? string.Join(", ", s) : null,
            l.Quantity,
            l.Value,
            m.Version,
            line,
            actual,
            cost is null ? CostStatus.Pending : CostStatus.Costed,
            DocumentEntity(m.Kind));
    }

    /// <summary>
    /// The record a movement's document opens, from its kind (operations-web.md "[Link] on the stock ledger"): stock
    /// documents, order documents and returns; a standard revaluation is empty. A reversal and a price difference are
    /// resolved at read time (<see cref="DocumentRecordsAsync"/>); here they are empty.
    /// </summary>
    internal static string DocumentEntity(StockMovementKind kind) => kind switch
    {
        StockMovementKind.Receipt or StockMovementKind.Issue or StockMovementKind.TransferOut or StockMovementKind.TransferIn
            or StockMovementKind.BinMove or StockMovementKind.BinMoveOut or StockMovementKind.BinMoveIn
            or StockMovementKind.Count or StockMovementKind.CountSurplus or StockMovementKind.CountShortage => InventoryReadNames.StockDocument,
        StockMovementKind.PurchaseReceipt => "purchase-receipt",
        StockMovementKind.Shipment => "sales-shipment",
        StockMovementKind.PurchaseReturn => "purchase-return",
        StockMovementKind.SalesReturn => "sales-return",
        _ => "",
    };

    /// <summary>The stock ledger's kind of one line: a bin move's and a count's lines tell out from in.</summary>
    private static StockMovementKind LineKind(StockMovementKind kind, decimal quantity) => kind switch
    {
        StockMovementKind.BinMove => quantity < 0 ? StockMovementKind.BinMoveOut : StockMovementKind.BinMoveIn,
        StockMovementKind.Count => quantity < 0 ? StockMovementKind.CountShortage : StockMovementKind.CountSurplus,
        _ => kind,
    };

    /// <summary>
    /// The setup page's warnings: each inventory posting setup a country pack applied to the company meant to make and
    /// the company does not have (<c>inventory.setup-not-applied</c>). The warning names the adjustment account when that
    /// account is missing, blocked or allows no direct posting, else the inventory account. Reads the pack slot over
    /// committed state (<see cref="ReadScope.Committed"/>, else the state store or the host's services when they are the
    /// kernel); a scope without committed reads is a host error, never an empty list.
    /// </summary>
    private static async Task<QueryPage> SetupWarningsAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        // The read endpoints set Committed; an in-process scope over the kernel itself, or a host that registers the kernel
        // as a service, works too. Anything else is a host error: an empty list would say the setup was applied.
        var committed = scope.Committed
            ?? scope.State as ICommittedReads
            ?? scope.Services?.GetService(typeof(ICommittedReads)) as ICommittedReads
            ?? throw new InvalidOperationException($"Query {InventoryReadNames.SetupWarnings} needs committed reads (ReadScope.Committed); the host did not provide them.");
        var company = scope.Company;
        var missing = await committed.ReadCommittedAsync(
            ReadContext(scope),
            reads => reads.Provide(InventorySlots.PackSetups, company)
                .Where(p => FinanceCodes.IsValid(p.ProductGroup) && reads.Get<InventoryPostingSetupState>(InventoryStreams.PostingSetup(company, p.ProductGroup)) is null)
                .Select(p => (p.ProductGroup, Account: AdjustmentUsable(company, p.AdjustmentAccount, reads) ? p.InventoryAccount : p.AdjustmentAccount))
                .ToArray(),
            ct).ConfigureAwait(false);
        var rows = missing
            .Select(p => new InventorySetupWarningRow(
                InventoryErrors.SetupNotApplied + ":" + p.ProductGroup,
                InventoryErrors.SetupNotApplied,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["productGroup"] = p.ProductGroup, ["account"] = p.Account }))
            .ToArray();
        return ListPaging.Page(scope, rows, request, r => r.Id);
    }

    private static bool AdjustmentUsable(CompanyId company, string account, IReadContext reads) =>
        FinanceCodes.IsValid(account)
        && reads.Use<AccountState, bool>(FinanceStreams.Account(company, account), a => a is { Blocked: false, DirectPosting: true });

    // --- lookups -----------------------------------------------------------------------------------------------------

    private static async Task<IReadOnlyList<LookupOption>> BinsAsync(ReadScope scope, LookupRequest request, CancellationToken ct)
    {
        var code = request.Filters.GetValueOrDefault("locationCode");
        if (!InventoryRules.IsCode(code) || await RowAsync(scope, InventoryStreams.Location(scope.Company, code!), ct).ConfigureAwait(false) is not { State: LocationState l })
        {
            return [];
        }

        return LookupDefinition.Match(l.Bins.Where(b => !b.Blocked).Select(b => new LookupOption(b.Code, b.Code)), request.Text, request.Limit);
    }

    private static Task<IReadOnlyList<LookupOption>> LotsOfItemAsync(ReadScope scope, LookupRequest request, CancellationToken ct)
    {
        var item = request.Filters.GetValueOrDefault("itemNo");
        return item is null
            ? LotsAsync(scope, ListKeys.Company(scope.Company), request.Text, request.Limit, ct)
            : LotsAsync(scope, ItemPartition(ListKeys.Company(scope.Company), item), request.Text, request.Limit, ct, byItem: true);
    }

    private static async Task<IReadOnlyList<LookupOption>> LotsAsync(ReadScope scope, string partition, string text, int limit, CancellationToken ct, bool byItem = false) =>
        [.. (await scope.LookupRowsAsync(
                LotLookupIndex,
                partition,
                text,
                limit,
                r => LotOption((StockLotState)r.State),
                r => byItem ? ListKeys.Join(((StockLotState)r.State).Lot) : ListKeys.Join(((StockLotState)r.State).ItemNo, ((StockLotState)r.State).Lot),
                ct).ConfigureAwait(false))
            .Select(r => r.Option)];
}
