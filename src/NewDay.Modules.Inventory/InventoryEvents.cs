using System.Text.Json.Serialization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

/// <summary>One posted line of a stock receipt.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Quantity">The quantity received.</param>
/// <param name="UnitCost">The stated unit cost (6 decimals).</param>
/// <param name="Value">round(quantity × unit cost) at the accounting currency's precision.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="LotExpiry">The lot's expiry as the lot holds it, or null.</param>
/// <param name="Serials">The serial numbers, or null.</param>
/// <param name="OffsetAccount">The resolved offset account: the line's own, the setup's adjustment account, or (opening) the inventory account.</param>
/// <param name="Dimensions">The dimension values of the offset line, as given.</param>
/// <param name="OffsetDimensions">The resolved dimensions of the offset line.</param>
/// <param name="Version">The version of the item and location's stock stream the line moved in.</param>
/// <param name="Line">The line's number within that movement, from 1.</param>
/// <param name="MovedValue">
/// A standard item's line: the value that went into stock, the standard's where <paramref name="Value"/> is the stated one. Its
/// reversal needs it. Null, and left out, for every other item (there it is <paramref name="Value"/>) and on lines posted before
/// this member came (#922).
/// </param>
public sealed record StockReceiptPostedLine(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind")] decimal UnitCost,
    [Label("en", "Value"), Label("et", "Väärtus")] decimal Value,
    [Label("en", "Bin"), Label("et", "Riiul")] string? Bin,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Lot expiry"), Label("et", "Partii aegumine")] DateOnly? LotExpiry,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials,
    [Label("en", "Offset account"), Label("et", "Vastaskonto")] string OffsetAccount,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions,
    [Label("en", "Dimensions of the offset account"), Label("et", "Vastaskonto dimensioonid")] Dimensions OffsetDimensions,
    [Label("en", "Movement version"), Label("et", "Liikumise versioon")] long Version,
    [Label("en", "Line"), Label("et", "Rida")] int Line,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] [Label("en", "Value taken into stock"), Label("et", "Lattu võetud väärtus")] decimal? MovedValue = null);

/// <summary>A stock receipt was posted, in <c>inventory.document/{company}:{no}</c>.</summary>
/// <param name="No">The document number.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Opening">True for an opening receipt.</param>
/// <param name="Lines">The lines.</param>
[ContractName("stock.receipt-posted")]
[Label("et", "Laosissetulek konteeritud")]
public sealed record StockReceiptPosted(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Opening stock"), Label("et", "Algjääk")] bool Opening,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<StockReceiptPostedLine> Lines) : Event;

/// <summary>One posted line of a stock issue.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Quantity">The quantity issued.</param>
/// <param name="Value">The provisional value taken out.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serials">The serial numbers, or null.</param>
/// <param name="OffsetAccount">The resolved offset account.</param>
/// <param name="Dimensions">The dimension values of the offset line, as given.</param>
/// <param name="OffsetDimensions">The resolved dimensions of the offset line.</param>
/// <param name="Version">The version of the item and location's stock stream the line moved in.</param>
/// <param name="Line">The line's number within that movement, from 1.</param>
public sealed record StockIssuePostedLine(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Value"), Label("et", "Väärtus")] decimal Value,
    [Label("en", "Bin"), Label("et", "Riiul")] string? Bin,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials,
    [Label("en", "Offset account"), Label("et", "Vastaskonto")] string OffsetAccount,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions,
    [Label("en", "Dimensions of the offset account"), Label("et", "Vastaskonto dimensioonid")] Dimensions OffsetDimensions,
    [Label("en", "Movement version"), Label("et", "Liikumise versioon")] long Version,
    [Label("en", "Line"), Label("et", "Rida")] int Line);

/// <summary>A stock issue was posted, in <c>inventory.document/{company}:{no}</c>.</summary>
/// <param name="No">The document number.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Lines">The lines.</param>
[ContractName("stock.issue-posted")]
[Label("et", "Laoväljaminek konteeritud")]
public sealed record StockIssuePosted(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<StockIssuePostedLine> Lines) : Event;

/// <summary>A stock document was reversed, in its own stream; the reversal entry keeps its number.</summary>
/// <param name="No">The document number.</param>
/// <param name="PostingDate">The reversal's posting date.</param>
[ContractName("stock.document-reversed")]
[Label("et", "Laodokument tühistatud")]
public sealed record StockDocumentReversed(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Event;

/// <summary>A reference to one line of one movement of a stock stream.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Version">The stream version of the movement.</param>
/// <param name="Line">The line within the movement, from 1.</param>
public sealed record StockLineRef(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Movement version"), Label("et", "Liikumise versioon")] long Version,
    [Label("en", "Line"), Label("et", "Rida")] int Line);

/// <summary>One line of a movement: a signed quantity and provisional value in one bucket.</summary>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="LotExpiry">The lot's expiry, or null.</param>
/// <param name="Serials">The serial numbers that moved, or null.</param>
/// <param name="Quantity">Signed: positive in, negative out.</param>
/// <param name="Value">Signed provisional value.</param>
/// <param name="Valuation">How the value was set.</param>
/// <param name="OffsetAccount">The offset account of the line's journal value, or null.</param>
/// <param name="OffsetDimensions">The dimensions of the offset line.</param>
/// <param name="Paired">The line this one reverses or revalues, or null.</param>
/// <param name="Party">The party of the line's document (the vendor of a purchase receipt), or null (docs/specs/orders.md I4).</param>
/// <param name="AdjustmentAccount">The account a cost adjustment of the line posts against; null means the offset account (I4).</param>
/// <param name="CostObject">The production reference of a consumption or output line (I-M4), or null.</param>
/// <param name="Difference">A <c>revalue</c> line's price difference D on the matched quantity, from which FIFO costing takes the actual share round(D × left / in) of the named layer (docs/specs/costing.md, "Movements from orders"); null on every other line.</param>
public sealed record StockMovementLine(
    [Label("en", "Bin"), Label("et", "Riiul")] string? Bin,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Lot expiry"), Label("et", "Partii aegumine")] DateOnly? LotExpiry,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Value"), Label("et", "Väärtus")] decimal Value,
    [Label("en", "Basis of the value"), Label("et", "Väärtuse alus")] StockValuation Valuation,
    [Label("en", "Offset account"), Label("et", "Vastaskonto")] string? OffsetAccount,
    [Label("en", "Dimensions of the offset account"), Label("et", "Vastaskonto dimensioonid")] Dimensions? OffsetDimensions,
    [Label("en", "Reversed or revalued line"), Label("et", "Tühistatud või ümberhinnatud rida")] StockLineRef? Paired,
    [Label("en", "Party"), Label("et", "Osapool")] PartyRef? Party = null,
    [Label("en", "Adjustment account"), Label("et", "Korrektsioonikonto")] string? AdjustmentAccount = null,
    [Label("en", "Difference"), Label("et", "Vahe")] decimal? Difference = null,
    [Label("en", "Cost object"), Label("et", "Kuluobjekt")] CostObjectRef? CostObject = null)
{
    /// <summary>The measured attributes of the lot this line creates (manufacturing I-M7), or null.</summary>
    [Label("en", "Lot attributes"), Label("et", "Partii tunnused")]
    public LotAttributes? LotAttributes { get; init; }

    /// <summary>True on a <c>revalue</c> line of a landed-cost charge (docs/specs/manufacturing.md MF123); a movement may mix it with price-difference lines.</summary>
    [Label("en", "Landed cost"), Label("et", "Lisakulu")]
    public bool LandedCost { get; init; }

    /// <summary>
    /// The late-cost rule a <c>revalue</c> line follows (decision 64): the rule on its date, or a compensated line's rule
    /// (a credit memo or reversal follows the row it compensates, erratum E36); null when the company has no rule record (1).
    /// </summary>
    [Label("en", "Rule"), Label("et", "Reegel")]
    public int? Rule { get; init; }

    /// <summary>
    /// A cycle member's price difference or landed cost dated by its document before the stream's last movement (M3b): the
    /// day the cycle settlement counts it on; null when the row's own date is the document's.
    /// </summary>
    [Label("en", "Cost date"), Label("et", "Kulu kuupäev")]
    public DateOnly? ChargeDate { get; init; }
}

/// <summary>
/// One document's movement of one item and location, in <c>inventory.stock/{company}:{item}:{location}</c>: the stream
/// version counts movements. The first-movement flags drive the directory and the item-moved row.
/// </summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Kind">The movement kind.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Version">The stream version this movement creates.</param>
/// <param name="FirstOfStream">True when <paramref name="Version"/> is 1.</param>
/// <param name="FirstOfItem">True when the item had never moved before, at any location.</param>
/// <param name="Lines">The lines, in document order.</param>
[ContractName("stock.movement-posted")]
[Label("et", "Laoliikumine konteeritud")]
public sealed record StockMovementPosted(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Kind"), Label("et", "Liik")] StockMovementKind Kind,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Movement version"), Label("et", "Liikumise versioon")] long Version,
    [Label("en", "First movement at the location"), Label("et", "Esimene liikumine laos")] bool FirstOfStream,
    [Label("en", "First movement of the item"), Label("et", "Kauba esimene liikumine")] bool FirstOfItem,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<StockMovementLine> Lines) : Event
{
    /// <summary>True for a specific item: the stream keeps each lot's and serial's own value (docs/specs/manufacturing.md, "Specific costing").</summary>
    [Label("en", "Specific costing"), Label("et", "Individuaalne kuluarvestus")]
    public bool Specific { get; init; }

    /// <summary>True when the item's quantity is a length: each lot's remaining length is its quantity on hand (I-M7).</summary>
    [Label("en", "Quantity is length"), Label("et", "Kogus on pikkus")]
    public bool LengthIsQuantity { get; init; }

    /// <summary>The late-cost rule a <c>price-difference</c> or <c>landed-cost</c> movement follows (I-M5); null otherwise and before M3 (rule 1).</summary>
    [Label("en", "Rule"), Label("et", "Reegel")]
    public int? Rule { get; init; }
}

/// <summary>One posted line of a stock transfer.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Quantity">The quantity transferred.</param>
/// <param name="Value">The provisional value taken out of the source and brought into the destination.</param>
/// <param name="FromBin">The source bin, or null.</param>
/// <param name="ToBin">The destination bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serials">The serial numbers, or null.</param>
/// <param name="OutVersion">The version of the source stream's movement.</param>
/// <param name="OutLine">The line within the source movement, from 1.</param>
/// <param name="InVersion">The version of the destination stream's movement.</param>
/// <param name="InLine">The line within the destination movement, from 1.</param>
public sealed record StockTransferPostedLine(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Value"), Label("et", "Väärtus")] decimal Value,
    [Label("en", "From bin"), Label("et", "Riiulilt")] string? FromBin,
    [Label("en", "To bin"), Label("et", "Riiulile")] string? ToBin,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials,
    [Label("en", "Movement out"), Label("et", "Liikumine välja")] long OutVersion,
    [Label("en", "Line out"), Label("et", "Rida välja")] int OutLine,
    [Label("en", "Movement in"), Label("et", "Liikumine sisse")] long InVersion,
    [Label("en", "Line in"), Label("et", "Rida sisse")] int InLine);

/// <summary>A stock transfer was posted, in <c>inventory.document/{company}:{no}</c>.</summary>
/// <param name="No">The document number.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="FromLocationCode">The source location.</param>
/// <param name="ToLocationCode">The destination location.</param>
/// <param name="Lines">The lines.</param>
[ContractName("stock.transfer-posted")]
[Label("et", "Laoliikumine konteeritud")]
public sealed record StockTransferPosted(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "From location"), Label("et", "Laost")] string FromLocationCode,
    [Label("en", "To location"), Label("et", "Lattu")] string ToLocationCode,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<StockTransferPostedLine> Lines) : Event;

/// <summary>One posted line of a move between bins.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Quantity">The quantity moved.</param>
/// <param name="FromBin">The bin the stock left.</param>
/// <param name="ToBin">The bin the stock went into.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serials">The serial numbers, or null.</param>
/// <param name="Version">The version of the item and location's stream the line moved in.</param>
/// <param name="OutLine">The line that took the stock out of <paramref name="FromBin"/>, from 1.</param>
/// <param name="InLine">The line that put it into <paramref name="ToBin"/>, from 1.</param>
public sealed record StockBinsMovedLine(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "From bin"), Label("et", "Riiulilt")] string FromBin,
    [Label("en", "To bin"), Label("et", "Riiulile")] string ToBin,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials,
    [Label("en", "Movement version"), Label("et", "Liikumise versioon")] long Version,
    [Label("en", "Line out"), Label("et", "Rida välja")] int OutLine,
    [Label("en", "Line in"), Label("et", "Rida sisse")] int InLine);

/// <summary>Stock was moved between bins, in <c>inventory.document/{company}:{no}</c>. No journal entry.</summary>
/// <param name="No">The document number.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Lines">The lines.</param>
[ContractName("stock.bins-moved")]
[Label("et", "Riiulite vahel liigutatud")]
public sealed record StockBinsMoved(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<StockBinsMovedLine> Lines) : Event;

/// <summary>One posted line of a stock count: the book, the counted quantity, the difference and its value.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serial">The serial number, or null.</param>
/// <param name="BookQuantity">What the book held when the count posted.</param>
/// <param name="CountedQuantity">What was counted.</param>
/// <param name="Difference">Counted minus book: positive is a surplus, negative a shortage.</param>
/// <param name="UnitCost">The unit cost the count line stated, or null.</param>
/// <param name="Value">The signed provisional value of the difference.</param>
/// <param name="OffsetAccount">The adjustment account the difference posts against.</param>
/// <param name="Dimensions">The dimension values of the adjustment line, as given.</param>
/// <param name="OffsetDimensions">The resolved dimensions of the adjustment line.</param>
/// <param name="Version">The stream version the difference moved in; null when there is no difference.</param>
/// <param name="Line">The line within that movement, from 1; null when there is no difference.</param>
public sealed record StockCountPostedLine(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Bin"), Label("et", "Riiul")] string? Bin,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serial number"), Label("et", "Seerianumber")] string? Serial,
    [Label("en", "Book quantity"), Label("et", "Arvestuslik kogus")] decimal BookQuantity,
    [Label("en", "Counted quantity"), Label("et", "Loendatud kogus")] decimal CountedQuantity,
    [Label("en", "Difference"), Label("et", "Vahe")] decimal Difference,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind")] decimal? UnitCost,
    [Label("en", "Value of the difference"), Label("et", "Vahe väärtus")] decimal Value,
    [Label("en", "Offset account"), Label("et", "Vastaskonto")] string OffsetAccount,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions,
    [Label("en", "Dimensions of the offset account"), Label("et", "Vastaskonto dimensioonid")] Dimensions OffsetDimensions,
    [Label("en", "Movement version"), Label("et", "Liikumise versioon")] long? Version,
    [Label("en", "Line"), Label("et", "Rida")] int? Line);

/// <summary>A stock count was posted, in <c>inventory.document/{company}:{no}</c>: the count document (decision 2).</summary>
/// <param name="No">The document number.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="CountDate">The day counted.</param>
/// <param name="LocationCode">The location counted.</param>
/// <param name="CountedBy">The persons who counted (person ids).</param>
/// <param name="ApprovedBy">The person who posted it: the actor when a person, else the person an agent acts for.</param>
/// <param name="Reason">The reason.</param>
/// <param name="Lines">The lines.</param>
[ContractName("stock.count-posted")]
[Label("et", "Inventuur konteeritud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record StockCountPosted(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Count date"), Label("et", "Loenduse kuupäev")] DateOnly CountDate,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Counted by"), Label("et", "Loendajad")] IReadOnlyList<string> CountedBy,
    [Label("en", "Approved by"), Label("et", "Kinnitaja")] string ApprovedBy,
    [Label("en", "Reason"), Label("et", "Põhjus")] string Reason,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<StockCountPostedLine> Lines) : Event;
