using System.Text.Json.Serialization;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// Costs the next batch of an item and location's movements (<c>cost.adjust</c>, docs/specs/costing.md "cost.adjust: one
/// batch"): the actual cost of each movement line by average or FIFO, written to the cost stream, and one adjustment entry
/// under the <c>CA</c> series for the difference from the provisional value. The costing worker sends it under a derived id;
/// a person or an agent may send it too (the close step the cost-pending blocker suggests).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="FromVersion">The first stock version to cost; must be the cost position + 1. Defaults to it.</param>
/// <param name="ToVersion">The last stock version the batch may cost; without it, the batch reads forward until a row is missing.</param>
/// <param name="Sources">
/// A run of the stream's cost notices to apply instead of movements (costing part C): consecutive notices of its inbox
/// with the same date, from the next unapplied one. Without versions or sources the batch picks the next work itself:
/// a pending forwarding page, then notices dated before the next movement, then movements.
/// </param>
[ContractName("cost.adjust")]
[Keywords("en", "cost adjustment", "FIFO", "average cost")]
[Keywords("et", "kulu korrigeerimine", "FIFO", "keskmine hind")]
[Label("en", "Adjust cost")]
[Label("et", "Korrigeeri kulu")]
public sealed record AdjustCost(
    Guid CommandId,
    [Label("en", "Item no."), Label("et", "Kauba nr"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string LocationCode,
    [Label("en", "From version"), Label("et", "Alates versioonist")] long? FromVersion = null,
    [Label("en", "To version"), Label("et", "Kuni versioonini")] long? ToVersion = null,
    [Label("en", "Notices"), Label("et", "Teated")] CostNoticeRun? Sources = null) : Command(CommandId);

/// <summary>One take from a FIFO layer.</summary>
/// <param name="LayerVersion">The stock version of the movement that opened the layer.</param>
/// <param name="LayerLine">The line of that movement, from 1.</param>
/// <param name="Quantity">The quantity taken; 0 for a <c>revalue</c> line's share added to the layer.</param>
/// <param name="Value">The value taken (a <c>revalue</c> line: the value added, signed).</param>
public sealed record CostTake(
    [Label("en", "Movement version of the cost layer"), Label("et", "Kulukihi liikumise versioon")] long LayerVersion,
    [Label("en", "Line of the cost layer"), Label("et", "Kulukihi rida")] int LayerLine,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Value"), Label("et", "Väärtus")] decimal Value);

/// <summary>A FIFO cost layer: one inbound movement line's quantity and value, and what is left of them.</summary>
/// <param name="Version">The stock version of the movement that opened it.</param>
/// <param name="Line">The line of that movement, from 1.</param>
/// <param name="Date">The movement's posting date.</param>
/// <param name="DocumentNo">The movement's document.</param>
/// <param name="QuantityIn">The quantity in.</param>
/// <param name="ValueIn">The base value in: the line's actual cost without the later costs its goods brought back, which are the layer's R (<see cref="CostAppliedLine.Share"/>, #911).</param>
/// <param name="QuantityLeft">The quantity left.</param>
/// <param name="ValueLeft">The base value left.</param>
public sealed record CostLayer(
    [Label("en", "Movement version"), Label("et", "Liikumise versioon")] long Version,
    [Label("en", "Line"), Label("et", "Rida")] int Line,
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly Date,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Quantity in"), Label("et", "Kogus sisse")] decimal QuantityIn,
    [Label("en", "Value in"), Label("et", "Väärtus sisse")] decimal ValueIn,
    [Label("en", "Quantity left"), Label("et", "Kogus alles")] decimal QuantityLeft,
    [Label("en", "Value left"), Label("et", "Väärtus alles")] decimal ValueLeft)
{
    /// <summary>Part C: the layer's revaluation R left on the open layer.</summary>
    [Label("en", "Later costs left"), Label("et", "Hilisemaid kulusid alles")]
    public decimal RevaluationLeft { get; init; }
}

/// <summary>An item and location: a stock stream, and its cost stream.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
public sealed record StockStreamRef(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode);

/// <summary>The cost of one movement line.</summary>
/// <param name="Version">The stock version of the movement.</param>
/// <param name="Line">The line within the movement, from 1.</param>
/// <param name="Kind">The movement line's valuation.</param>
/// <param name="Quantity">The quantity, signed as on the movement row.</param>
/// <param name="Provisional">The magnitude of the line's provisional value (a <c>revalue</c> line: the posted share, signed).</param>
/// <param name="Actual">The magnitude of its actual cost (a <c>revalue</c> line: the actual share, signed).</param>
/// <param name="Adjustment">The change to the value on hand: outbound and fixed provisional − actual; follows and revalue actual − provisional; stated and none 0.</param>
/// <param name="Takes">An outbound or fixed FIFO line's takes, in take order; a FIFO revalue line's share added to its layer.</param>
/// <param name="DocumentNo">The movement's document, for explain and the ledger.</param>
/// <param name="Follow">
/// Null, or what the line changed of a same-stream line's followed (quantity, actual cost): a <c>follows</c> line adds its
/// share, a <c>fixed</c> line reversing such a line gives it back (docs/specs/orders.md I7, OR155).
/// </param>
public sealed record CostAppliedLine(
    [Label("en", "Movement version"), Label("et", "Liikumise versioon")] long Version,
    [Label("en", "Line"), Label("et", "Rida")] int Line,
    [Label("en", "Basis of the value"), Label("et", "Väärtuse alus")] StockValuation Kind,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Provisional cost"), Label("et", "Esialgne kulu")] decimal Provisional,
    [Label("en", "Actual cost"), Label("et", "Tegelik kulu")] decimal Actual,
    [Label("en", "Cost adjustment"), Label("et", "Kulu korrigeerimine")] decimal Adjustment,
    [Label("en", "Cost layers used"), Label("et", "Kasutatud kulukihid")] IReadOnlyList<CostTake> Takes,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string? DocumentNo = null,
    [Label("en", "Returned"), Label("et", "Tagastatud")] CostFollowed? Follow = null)
{
    /// <summary>
    /// A same-stream <c>follows</c> line: the part of <see cref="Actual"/> that later costs had given its goods while they were
    /// out (#911); on FIFO and specific the opened layer's revaluation, not in its value. Null for every other line, and for a
    /// line costed before #911, whose actual cost is all in its layer's value.
    /// </summary>
    [Label("en", "Later costs"), Label("et", "Hilisemad kulud")]
    public decimal? Share { get; init; }

    /// <summary>
    /// An average item's line: its late part, what notices of late costs gave its goods when it was costed (#923); null is 0. It is
    /// in <see cref="Actual"/>, and for goods brought back in <see cref="Share"/>, but for a transfer-out or a transfer sent back,
    /// which passes it on in a notice. A later notice changes it on the line's <see cref="CostLineState"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Late cost in the line"), Label("et", "Hilinenud kulu reas")]
    public decimal? Late { get; init; }

    /// <summary>An average item's line: the location's late part after it, as it was costed; null is 0. On a change to FIFO, what went into the layer.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Late cost in the average cost"), Label("et", "Hilinenud kulu keskmises kulus")]
    public decimal? PoolLate { get; init; }

    /// <summary>An average item's line: the quantity on hand after it. A notice that names an earlier line starts from it. Null on lines costed before #923.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Quantity on hand after the line"), Label("et", "Laoseis pärast rida")]
    public decimal? OnHand { get; init; }
}

/// <summary>
/// How much of an outbound line of the same stream later <c>follows</c> lines brought back (a customer return follows its
/// shipment line in part, docs/specs/orders.md I7): the next one takes round(remaining actual × q / remaining quantity, 2)
/// and the last takes exactly the rest.
/// </summary>
/// <param name="Version">The stock version of the followed line.</param>
/// <param name="Line">The followed line, from 1.</param>
/// <param name="Quantity">The quantity followed (in a delta: signed).</param>
/// <param name="Actual">The actual cost followed (in a delta: signed).</param>
public sealed record CostFollowed(
    [Label("en", "Movement version"), Label("et", "Liikumise versioon")] long Version,
    [Label("en", "Line"), Label("et", "Rida")] int Line,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Actual cost"), Label("et", "Tegelik kulu")] decimal Actual)
{
    /// <summary>
    /// What was followed of the later costs a pool forwarded to the line (in a delta: signed); <see cref="Actual"/> is then base
    /// cost only. Null when followed before #911: no later cost came back, and <see cref="Actual"/> holds a part of the
    /// share the line had when it was costed.
    /// </summary>
    [Label("en", "Later costs"), Label("et", "Hilisemad kulud")]
    public decimal? Share { get; init; }
}

/// <summary>
/// A batch of an item and location's movements was costed, in <c>inventory.cost/{company}:{item}:{location}</c>. The fold
/// moves the position, the pool or layers and the adjustment total; a synchronous projection writes one cost movement row
/// per line.
/// </summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="FromVersion">The first stock version costed: the position before + 1.</param>
/// <param name="ToVersion">The last stock version costed: where the batch really ended.</param>
/// <param name="MovementDate">The batch's posting date.</param>
/// <param name="EntryDate">The CA entry's date, or null without an entry.</param>
/// <param name="DocumentNo">The CA entry's number, or null without an entry.</param>
/// <param name="Lines">One per movement line of the batch, bin-move lines included.</param>
/// <param name="LayersOpened">The FIFO layers the batch opened, as opened.</param>
/// <param name="Dependants">The paired streams to wake (a transfer-out's destination, a transfer reversal's source).</param>
[ContractName("cost.applied")]
[Label("en", "Cost applied")]
[Label("et", "Kulu arvestatud")]
public sealed record CostApplied(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "From version"), Label("et", "Alates versioonist")] long FromVersion,
    [Label("en", "To version"), Label("et", "Kuni versioonini")] long ToVersion,
    [Label("en", "Movement date"), Label("et", "Liikumise kuupäev")] DateOnly MovementDate,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly? EntryDate,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string? DocumentNo,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<CostAppliedLine> Lines,
    [Label("en", "Cost layers added"), Label("et", "Lisandunud kulukihid")] IReadOnlyList<CostLayer> LayersOpened,
    IReadOnlyList<StockStreamRef> Dependants) : Event, ICostDependants
{
    /// <summary>The cost inboxes (<c>production:{order}</c> or <c>stock:{item}:{location}</c>) this batch sent a notice to.</summary>
    public IReadOnlyList<string> Notified { get; init; } = [];

    /// <summary>A notice run's first notice, or null for a movement batch (costing part C).</summary>
    [Label("en", "From notice"), Label("et", "Alates teatest")]
    public long? FromNotice { get; init; }

    /// <summary>A notice run's last notice, or null.</summary>
    [Label("en", "To notice"), Label("et", "Kuni teateni")]
    public long? ToNotice { get; init; }

    /// <summary>
    /// Part C's change to the value on hand: the revaluations the notices brought (their source already posted them to
    /// this stream's inventory) less the shares forwarded out to takes and plus those forwarded to followers' layers.
    /// </summary>
    [Label("en", "Revaluation"), Label("et", "Ümberhindlus")]
    public decimal Revaluation { get; init; }

    /// <summary>An average stream's part of <see cref="Revaluation"/>: it goes into the pool (average streams keep no R).</summary>
    [Label("en", "Revaluation of the average cost"), Label("et", "Keskmise kulu ümberhindlus")]
    public decimal PoolRevaluation { get; init; }

    /// <summary>An average stream's late part after the batch (<see cref="CostState.PoolLate"/>); null when the batch did not change it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Late cost in the average cost"), Label("et", "Hilinenud kulu keskmises kulus")]
    public decimal? PoolLate { get; init; }

    /// <summary>The layers whose forwarding continues in a later batch (1,000 takes per batch), and an average stream's passes (500 lines per batch), after this one.</summary>
    [Label("en", "Costs still to forward"), Label("et", "Edasikantavad kulud")]
    public IReadOnlyList<CostForwarding> Forwarding { get; init; } = [];

    /// <summary>An average stream: the last movement with a costed line that this batch changed, or null (<see cref="CostState.ChangedTo"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Last movement changed"), Label("et", "Viimane muudetud liikumine")]
    public long? ChangedTo { get; init; }

    /// <summary>An average stream: the new <see cref="CostState.BackListedFrom"/>; null when the batch did not change it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? BackListedFrom { get; init; }

    /// <summary>
    /// What a price difference under late-cost rule 1 added to the base of open layers outside a movement line (quantity 0), or null:
    /// the difference is for goods received before a change of the costing method, and the batch that costed its line had not read all of
    /// what left before the change (#932).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Price difference added to cost layers"), Label("et", "Kulukihtidele lisatud hinnavahe")]
    public IReadOnlyList<CostTake>? LayerValues { get; init; }

    /// <summary>The shares of layer revaluations this batch forwarded to takes, for explain (MF179).</summary>
    [Label("en", "Forwarded revaluation"), Label("et", "Edasikantud ümberhindlus")]
    public IReadOnlyList<CostForwardedShare> Shares { get; init; } = [];
}

/// <summary>A layer revaluation's share forwarded to a take (costing part C), for explain (MF179).</summary>
/// <param name="LayerVersion">The layer's stock version.</param>
/// <param name="LayerLine">The layer's line.</param>
/// <param name="LayerDocumentNo">The document that opened the layer, or null.</param>
/// <param name="Take">The take's stock line.</param>
/// <param name="TakeDocumentNo">The take's document (e.g. the shipment), or null.</param>
/// <param name="TakeDate">The take's posting date, or null.</param>
/// <param name="Amount">The change of the share forwarded.</param>
/// <param name="Source">The notice's note on what revalued the layer (e.g. the order and its shared pool), or null.</param>
public sealed record CostForwardedShare(
    [Label("en", "Movement version of the cost layer"), Label("et", "Kulukihi liikumise versioon")] long LayerVersion,
    [Label("en", "Line of the cost layer"), Label("et", "Kulukihi rida")] int LayerLine,
    [Label("en", "Document of the cost layer"), Label("et", "Kulukihi dokument")] string? LayerDocumentNo,
    [Label("en", "Line that used the layer"), Label("et", "Kihti kasutanud rida")] StockLineRef Take,
    [Label("en", "Document that used the layer"), Label("et", "Kihti kasutanud dokument")] string? TakeDocumentNo,
    [Label("en", "Date the layer was used"), Label("et", "Kihi kasutamise kuupäev")] DateOnly? TakeDate,
    [Label("en", "Forwarded revaluation"), Label("et", "Edasikantud ümberhindlus")] decimal Amount,
    [Label("en", "Source"), Label("et", "Allikas")] string? Source);

/// <summary>
/// A layer whose revaluation is still being forwarded to its takes, page by page; on an average stream the line from which the late
/// part of the costed movements is still to be worked out again (#923), or a late cost on a receipt there that is still being shared
/// out (<see cref="Sharing"/>, #943).
/// </summary>
/// <param name="Version">The layer's stock version; on an average stream the next line's, or the late cost's.</param>
/// <param name="Line">The layer's line; on an average stream the next line, or the late cost's.</param>
/// <param name="Date">The date its forwarding started (the notice's or the late cost's date); a share is dated max(this, the take's date).</param>
public sealed record CostForwarding(
    [Label("en", "Movement version"), Label("et", "Liikumise versioon")] long Version,
    [Label("en", "Line"), Label("et", "Rida")] int Line,
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly Date)
{
    /// <summary>A pass over lines that were costed on average: the line whose late cost it shares, for explain; null for a layer.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Line with the late cost"), Label("et", "Hilinenud kuluga rida")]
    public StockLineRef? Origin { get; init; }

    /// <summary>What brought the late cost (the notice's note, or the document), for explain, or null.</summary>
    [AgentVisible(TrustReasons.CompanyText)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Note"), Label("et", "Märkus")]
    public string? Note { get; init; }

    /// <summary>
    /// A FIFO stream that was average: the late cost of <see cref="Origin"/>, from before the change, goes to the oldest takings after it
    /// (#932), and <see cref="Version"/> is the next movement to read. Null for a layer and for a late part.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Late cost from before the method change"), Label("et", "Hilinenud kulu enne meetodi muutmist")]
    public CostEarlierGoods? Earlier { get; init; }

    /// <summary>An average stream: the quantity on hand before the next line, once it is known (#923).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Quantity on hand before the next line"), Label("et", "Laoseis enne järgmist rida")]
    public decimal? OnHand { get; init; }

    /// <summary>
    /// An average stream whose lines were costed before #923: the search for that quantity is not done. It goes on from here, and the
    /// late part is worked out again only after it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Search for the quantity on hand"), Label("et", "Laoseisu otsing")]
    public CostQuantitySearch? Search { get; init; }

    /// <summary>
    /// An average stream: the entry is a late cost on goods received there, and this is how far it is shared out over what left after
    /// them. No later movement is costed before that is done (#943).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Sharing out of the late cost"), Label("et", "Hilinenud kulu jaotamine")]
    public CostSharing? Sharing { get; init; }
}

/// <summary>How far the sharing of a late cost for goods of before a change of the costing method has come (#932).</summary>
/// <param name="Before">The late cost of the goods that is shared already.</param>
/// <param name="After">The late cost of the goods to be shared; the difference is new.</param>
public sealed record CostEarlierGoods(
    [Label("en", "Late cost shared already"), Label("et", "Juba jaotatud hilinenud kulu")] decimal Before,
    [Label("en", "Late cost to share"), Label("et", "Jaotatav hilinenud kulu")] decimal After)
{
    /// <summary>The revalue line of a late cost on a receipt at this location; null when a notice brought it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Line with the late cost"), Label("et", "Hilinenud kuluga rida")]
    public StockLineRef? Charge { get; init; }

    /// <summary>
    /// How many of the units can have left before the change: all of them, or with the opening value <c>fifo</c> those it did not count.
    /// Null while the movements are still read back from the change to the goods.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Units that can have left before the change"), Label("et", "Kogus, mis võis enne muutmist välja minna")]
    public decimal? Units { get; init; }

    /// <summary>While they are read back: the units that came in after the goods, so far; what came back is no arrival.</summary>
    [Label("en", "Quantity that came in later"), Label("et", "Hiljem saabunud kogus")]
    public decimal Arrived { get; init; }

    /// <summary>While they are read back: the units taken out after the goods and still out at the change, so far.</summary>
    [Label("en", "Quantity taken out later"), Label("et", "Hiljem välja läinud kogus")]
    public decimal Taken { get; init; }

    /// <summary>
    /// While the movements before the goods are read back, for goods that came earlier and left first: what was on hand before the last one
    /// read, counted without what came back later. Null before and after that.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Quantity on hand"), Label("et", "Laoseis")]
    public decimal? OnHand { get; init; }

    /// <summary>Then: the earlier goods less the takings, from the last movement read up to the goods.</summary>
    [Label("en", "Balance of earlier goods"), Label("et", "Varasema kauba jääk")]
    public decimal Balance { get; init; }

    /// <summary>The units of the next takings that are of earlier goods: the most <see cref="Balance"/> was, less those passed.</summary>
    [Label("en", "Earlier goods still to leave first"), Label("et", "Enne välja minev varasem kaup")]
    public decimal Ahead { get; init; }

    /// <summary>How many units the takings read so far had of the goods.</summary>
    [Label("en", "Quantity shared so far"), Label("et", "Seni jaotatud kogus")]
    public decimal Given { get; init; }

    /// <summary>The location's goods that are not these, at the movement to go on with (#1069). Null when they are not counted.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Other goods at the location"), Label("et", "Muu kaup asukohas")]
    public CostOtherGoods? Others { get; init; }
}

/// <summary>
/// How far the quantity on hand before a line was searched for: forward to the next line that recorded it, or to the pool.
/// </summary>
/// <param name="Version">The stock version to go on with.</param>
/// <param name="Line">The line to go on with.</param>
/// <param name="Quantity">The sum of the signed quantities of the lines passed.</param>
public sealed record CostQuantitySearch(
    [Label("en", "Movement version"), Label("et", "Liikumise versioon")] long Version,
    [Label("en", "Line"), Label("et", "Rida")] int Line,
    [Label("en", "Quantity of the lines passed"), Label("et", "Läbitud ridade kogus")] decimal Quantity);

/// <summary>How far a late cost on a receipt of an average item is shared out: first over the goods that left, then over those that customers returned.</summary>
/// <param name="Version">The stock version to go on with.</param>
/// <param name="Line">The line to go on with.</param>
/// <param name="Quantity">Of the quantity received, what has its share.</param>
public sealed record CostSharing(
    [Label("en", "Movement version"), Label("et", "Liikumise versioon")] long Version,
    [Label("en", "Line"), Label("et", "Rida")] int Line,
    [Label("en", "Quantity that has its share"), Label("et", "Oma osa saanud kogus")] decimal Quantity)
{
    /// <summary>The first movement with goods that a customer returned, or null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "First return by a customer"), Label("et", "Esimene kliendi tagastus")]
    public long? ReturnedFrom { get; init; }

    /// <summary>True once everything that left has its share and the returned goods get theirs.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [Label("en", "Returned goods get their share"), Label("et", "Tagastatud kaup saab oma osa")]
    public bool Returned { get; init; }

    /// <summary>
    /// Books of before #911: the next movement to look through for one that undid a line and is not listed with it. The sharing waits
    /// for that (<see cref="CostState.BackListedFrom"/>).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Search for undone lines"), Label("et", "Tühistatud ridade otsing")]
    public long? Listing { get; init; }

    /// <summary>
    /// The location's goods that are not the receipt's, at the line to go on with. Null once everything that left has its share, and in
    /// a sharing begun before #1069, which ends without counting them.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "The location's other goods"), Label("et", "Lao muu kaup")]
    public CostOtherGoods? Others { get; init; }
}

/// <summary>
/// The goods at a location that are not a receipt's, counted in the order of the bookings after it. What a reversed transfer or customer's
/// return takes beyond them are goods of the receipt (#1069).
/// </summary>
/// <param name="Since">What came since the receipt, less what such reversals took of it.</param>
public sealed record CostOtherGoods(
    [Label("en", "Change since the receipt"), Label("et", "Muutus pärast vastuvõttu")] decimal Since)
{
    /// <summary>What is left of the goods that were there before the receipt. Null until a reversal takes more than <see cref="Since"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "On hand before the receipt"), Label("et", "Laos enne vastuvõttu")]
    public decimal? Before { get; init; }

    /// <summary>The search for <see cref="Before"/> is not done: lines costed before #923 do not record the quantity on hand.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Label("en", "Search for the quantity on hand"), Label("et", "Laokoguse otsing")]
    public CostQuantitySearch? Search { get; init; }
}

/// <summary>An event that may have sent cost notices to stock streams: the costing worker wakes those streams.</summary>
public interface ICostDependants
{
    /// <summary>The stock streams to wake.</summary>
    IReadOnlyList<StockStreamRef> Dependants { get; }
}

/// <summary>
/// An item and location's cost (stream <c>inventory.cost</c>): written only by <c>cost.adjust</c>. Average items keep the
/// pool and no layers; FIFO items keep the open layers and a pool of 0.
/// </summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Position">The last stock version costed.</param>
/// <param name="PositionDate">That movement's posting date.</param>
/// <param name="PoolQuantity">An average item's quantity.</param>
/// <param name="PoolValue">An average item's value, its late part (<see cref="PoolLate"/>) included.</param>
/// <param name="Layers">A FIFO item's open layers, oldest first.</param>
/// <param name="AdjustmentTotal">The sum of every adjustment to the value on hand.</param>
/// <param name="Followed">The outbound lines partly or wholly followed back, with what was followed; null when none.</param>
public sealed record CostState(
    string ItemNo,
    string LocationCode,
    long Position,
    DateOnly? PositionDate,
    decimal PoolQuantity,
    decimal PoolValue,
    IReadOnlyList<CostLayer> Layers,
    decimal AdjustmentTotal,
    IReadOnlyList<CostFollowed>? Followed = null)
{
    /// <summary>The layers whose forwarding continues (costing part C), or an average stream's lines to work out again; empty when none.</summary>
    public IReadOnlyList<CostForwarding> Forwarding { get; init; } = [];

    /// <summary>
    /// The late part of <see cref="PoolValue"/>: what notices of late costs brought and the goods that left did not take (#923). The
    /// rest is the base, from the movements only. Null is 0.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PoolLate { get; init; }

    /// <summary>
    /// An average stream: every movement from this stock version on that brought goods back, or took returned goods out again, is
    /// listed with the line it undoes (<see cref="CostLineState.Followers"/>). It is the first version costed since #911, so 1 when all
    /// were; a late cost that had to look through the older movements lists what it finds and moves it down (#911). Null when no
    /// movement was costed since #911. A stream that became FIFO keeps it for the movements before the change (#932).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? BackListedFrom { get; init; }

    /// <summary>
    /// An average stream: the last movement with a line that a late cost changed after it was costed. A cycle's settlement reads the
    /// changed cost (<see cref="CostLineState"/>) of the lines up to it. Null when there was none since #923.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ChangedTo { get; init; }
}

/// <summary>The cost of one movement line (row <c>inventory.cost-movement</c>), written once by the batch that costed it.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Version">The stock version.</param>
/// <param name="Line">The line, from 1.</param>
/// <param name="Kind">The valuation.</param>
/// <param name="Quantity">The signed quantity.</param>
/// <param name="Provisional">The provisional value's magnitude (revalue: signed).</param>
/// <param name="Actual">The actual cost's magnitude (revalue: signed).</param>
/// <param name="Adjustment">The change to the value on hand.</param>
/// <param name="Takes">The takes.</param>
/// <param name="BatchFromVersion">The batch's first version.</param>
/// <param name="BatchToVersion">The batch's last version.</param>
/// <param name="DocumentNo">The movement's document.</param>
public sealed record CostMovementRow(
    string ItemNo,
    string LocationCode,
    long Version,
    int Line,
    StockValuation Kind,
    decimal Quantity,
    decimal Provisional,
    decimal Actual,
    decimal Adjustment,
    IReadOnlyList<CostTake> Takes,
    long BatchFromVersion,
    long BatchToVersion,
    string? DocumentNo)
{
    /// <summary>The part of <see cref="Actual"/> goods brought back of later costs (<see cref="CostAppliedLine.Share"/>), or null.</summary>
    public decimal? Share { get; init; }

    /// <summary>The line's late part (<see cref="CostAppliedLine.Late"/>), or null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? Late { get; init; }

    /// <summary>The location's late part after the line (<see cref="CostAppliedLine.PoolLate"/>), or null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PoolLate { get; init; }

    /// <summary>The quantity on hand after the line (<see cref="CostAppliedLine.OnHand"/>), or null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? OnHand { get; init; }
}

/// <summary>Whether a stock ledger line has its actual cost yet.</summary>
public enum CostStatus
{
    /// <summary>Not costed yet.</summary>
    Pending,

    /// <summary>Costed: the actual cost is known.</summary>
    Costed,
}

/// <summary>An open FIFO layer, or an average item's pool, of one item and location.</summary>
/// <param name="Id">The row's id.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="DocumentNo">The layer's document; null for the pool.</param>
/// <param name="Date">The layer's date; null for the pool.</param>
/// <param name="QuantityIn">The quantity in (the pool: its quantity).</param>
/// <param name="ValueIn">The value in (the pool: its value).</param>
/// <param name="QuantityLeft">The quantity left.</param>
/// <param name="ValueLeft">The value left.</param>
/// <param name="UnitCost">Value left ÷ quantity left at 6 decimals; null at quantity 0.</param>
/// <param name="LaterCostsLeft">What costs that came after the layer opened, or came back with its goods, add to the value left (its R left); null for the pool, whose value holds them.</param>
[Label("en", "Cost layers")]
[Label("et", "Kulukihid")]
public sealed record CostLayerRow(
    [Hidden] string Id,
    [Label("en", "Item no."), Label("et", "Kauba nr"), Filter] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu"), Filter] string LocationCode,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string? DocumentNo,
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly? Date,
    [Label("en", "Quantity in"), Label("et", "Kogus sisse"), Scale(6)] decimal QuantityIn,
    [Label("en", "Value in"), Label("et", "Väärtus sisse"), Money] decimal ValueIn,
    [Label("en", "Quantity left"), Label("et", "Kogus alles"), Scale(6)] decimal QuantityLeft,
    [Label("en", "Value left"), Label("et", "Väärtus alles"), Money] decimal ValueLeft,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6)] decimal? UnitCost,
    [Label("en", "Later costs left"), Label("et", "Hilisemaid kulusid alles"), Money] decimal? LaterCostsLeft = null);

/// <summary>An item and location with cost pending: its first pending movement.</summary>
/// <param name="Id">The row's id.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Version">The first pending stock version (the cost position + 1).</param>
/// <param name="Date">That movement's posting date.</param>
[Label("en", "Cost pending")]
[Label("et", "Kulu arvestamata")]
public sealed record CostPendingRow(
    [Hidden] string Id,
    [Label("en", "Item no."), Label("et", "Kauba nr"), Filter] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu"), Filter] string LocationCode,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly Date);

/// <summary>Explain fact codes for the lines of a cost adjustment (<c>CA</c>) entry (docs/specs/costing.md "Read models").</summary>
public static class CostLineFacts
{
    /// <summary>The batch: item, location and the version range; source: the cost stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Cost batch"), Text("et", "Kulupakett")]
    public const string Batch = "cost.batch";

    /// <summary>A movement of the batch: its document, provisional and actual cost and takes; source: the stock movement row.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Costed movement"), Text("et", "Arvestatud liikumine")]
    public const string Movement = "cost.movement";

    /// <summary>A layer revaluation's share forwarded to a take: the layer, what revalued it and the take; source: the take's movement row.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Forwarded revaluation"), Text("et", "Edasikantud ümberhindlus")]
    public const string Forwarded = "cost.forwarded";

    /// <summary>One earlier hop of what revalued the layer (MF125, erratum E27): a charge, a take, an order's output; source: the take's movement row.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Revaluation source"), Text("et", "Ümberhindluse allikas")]
    public const string Source = "cost.source";
}

/// <summary>
/// The chains of hops a revaluation travelled (explain, docs/specs/manufacturing.md MF125, errata E27 and E42): within a
/// chain the hops are joined by <see cref="Separator"/>, oldest first; independent chains (several charges reaching one
/// order) are joined by <see cref="ChainSeparator"/>. Past <see cref="MaxLength"/> characters whole chains are dropped,
/// oldest first, and a single chain still too long drops its oldest hops.
/// </summary>
public static class CostNotes
{
    /// <summary>Between two hops of one chain.</summary>
    public const string Separator = " ⟶ ";

    /// <summary>Between two independent chains.</summary>
    public const string ChainSeparator = "; ";

    /// <summary>The longest note kept.</summary>
    public const int MaxLength = 2000;

    /// <summary>The note with one more hop on each of its chains.</summary>
    /// <param name="note">The chains so far, or null.</param>
    /// <param name="hop">The next hop.</param>
    /// <returns>The longer chains.</returns>
    public static string Chain(string? note, string hop) =>
        (string.IsNullOrEmpty(note) ? null : Join(Chains(note).Select(chain => chain + Separator + hop))) ?? hop;

    /// <summary>Independent chains as one note: past <see cref="MaxLength"/> the oldest chains, then the oldest hops, are dropped.</summary>
    /// <param name="chains">The chains, oldest first.</param>
    /// <returns>The note, or null when there is no chain.</returns>
    public static string? Join(IEnumerable<string> chains)
    {
        var kept = chains.Where(c => !string.IsNullOrEmpty(c)).Distinct(StringComparer.Ordinal).ToList();
        if (kept.Count == 0)
        {
            return null;
        }

        var note = string.Join(ChainSeparator, kept);
        while (note.Length > MaxLength && kept.Count > 1)
        {
            kept.RemoveAt(0);
            note = string.Join(ChainSeparator, kept);
        }

        while (note.Length > MaxLength && note.IndexOf(Separator, StringComparison.Ordinal) is var at and >= 0)
        {
            note = note[(at + Separator.Length)..];
        }

        return note;
    }

    /// <summary>The independent chains of a note, oldest first.</summary>
    /// <param name="note">The note.</param>
    /// <returns>The chains.</returns>
    public static IReadOnlyList<string> Chains(string note) => note.Split(ChainSeparator, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The hops of one chain, oldest first.</summary>
    /// <param name="chain">The chain.</param>
    /// <returns>The hops.</returns>
    public static IReadOnlyList<string> Hops(string chain) => chain.Split(Separator, StringSplitOptions.RemoveEmptyEntries);
}
