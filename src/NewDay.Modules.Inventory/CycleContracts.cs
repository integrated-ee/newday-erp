using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

// Cyclic production (M3b, #522): docs/specs/manufacturing.md "Cyclic production (M3b)", "Read models" and C-M5. The
// contract lives in Inventory (the cost commands are inventory's); the settlement's handler, reads and close blocker are
// registered by the manufacturing module, which knows the production graph.

/// <summary>
/// Settles a production cycle for a period (<c>cost.settle-cycle</c>, scope <c>cost.adjust</c>): solves the member
/// streams' periodic unit costs exactly and posts the differences in a <c>CA</c> entry dated the period's last day.
/// </summary>
/// <param name="CommandId">The idempotency key (the worker derives it from company, key, period, fingerprint, cursor and settlements so far).</param>
/// <param name="CycleKey">The cycle's key: its lowest member item no.</param>
/// <param name="Period">The month's first day, as <c>production.settle-variances</c> (erratum E60).</param>
/// <param name="UseFixedValues">The fallback; absent = the basis of the current settlement (<c>false</c> if there is none).</param>
[ContractName("cost.settle-cycle")]
[Label("en", "Settle production cycle")]
[Label("et", "Arvelda tootmistsükkel")]
public sealed record SettleCostCycle(
    Guid CommandId,
    [Label("en", "Cycle"), Label("et", "Tsükkel")] string CycleKey,
    [Label("en", "Period"), Label("et", "Periood")] DateOnly Period,
    [Label("en", "Use fixed values"), Label("et", "Kasuta fikseeritud väärtusi")] bool? UseFixedValues = null) : Command(CommandId);

/// <summary>How a settlement was made. Wire values: <c>solved</c>, <c>fixed</c>.</summary>
public enum CycleBasis
{
    /// <summary>The exact solution of the period's system.</summary>
    Solved,

    /// <summary>The fallback: cycle outputs at fixed values.</summary>
    Fixed,
}

/// <summary>Why a settlement has the <c>fixed</c> basis. Wire values: <c>singular</c>, <c>negative</c>, <c>previous</c>,
/// <c>requested</c> (a person's fallback on a regular, non-negative system with no earlier period left; erratum E62).</summary>
public enum CycleFixedReason
{
    /// <summary>The system has no single solution.</summary>
    Singular,

    /// <summary>A member's unit cost was negative.</summary>
    Negative,

    /// <summary>An earlier period was unsettled.</summary>
    Previous,

    /// <summary>A person or agent asked for it on a regular system.</summary>
    Requested,
}

/// <summary>A cycle's status in a period (<c>cost.cycles</c>). Wire values: <c>settled</c>, <c>stale</c>, <c>not-run</c>, <c>singular</c>, <c>negative</c>, <c>previous</c>, <c>posting</c>.</summary>
public enum CycleStatus
{
    /// <summary>Settled on the current inputs.</summary>
    Settled,

    /// <summary>Settled, but the inputs changed since.</summary>
    Stale,

    /// <summary>Not settled yet.</summary>
    NotRun,

    /// <summary>The last run found no single solution.</summary>
    Singular,

    /// <summary>The last run found a negative unit cost.</summary>
    Negative,

    /// <summary>Waiting for an earlier period.</summary>
    Previous,

    /// <summary>A page of the settlement is left to post.</summary>
    Posting,
}

/// <summary>One member stream's solved unit cost.</summary>
/// <param name="ItemNo">The member item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="UnitCostFraction">c_s as a reduced fraction <c>n/d</c> (d &gt; 0; an integer as <c>n/1</c>).</param>
/// <param name="UnitCost">round6(c_s).</param>
public sealed record CostCycleSolution(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Unit cost (fraction)"), Label("et", "Ühiku omahind (murd)")] string UnitCostFraction,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind")] decimal UnitCost);

/// <summary>A cycle was settled for a period (or one more page of it was posted).</summary>
/// <param name="CycleKey">The cycle.</param>
/// <param name="Period">The month's first day (erratum E60).</param>
/// <param name="Members">The member items, ordinal order.</param>
/// <param name="Basis">Solved or fixed.</param>
/// <param name="FixedReason">With the fixed basis: why.</param>
/// <param name="Fingerprint">The input fingerprint the settlement was made on.</param>
/// <param name="Solution">The member streams' unit costs, streams in ordinal (item, location) order; dropped-out streams are absent.</param>
/// <param name="Cursor">The number of valued lines the pages covered so far (the 0-based position of the next one in the rounding order, decision 99); equal to the number of valued lines while only the final block is left; null when the settlement is complete.</param>
/// <param name="DocumentNo">The <c>CA</c> entry of this run, or null when nothing changed.</param>
[ContractName("cost.cycle-settled")]
[Label("et", "Tootmistsükkel arveldatud")]
public sealed record CostCycleSettled(
    [Label("en", "Cycle"), Label("et", "Tsükkel")] string CycleKey,
    [Label("en", "Month"), Label("et", "Kuu")] DateOnly Period,
    [Label("en", "Members"), Label("et", "Liikmed")] IReadOnlyList<string> Members,
    [Label("en", "Basis"), Label("et", "Alus")] CycleBasis Basis,
    [Label("en", "Reason for the fixed values"), Label("et", "Fikseeritud väärtuste põhjus")] CycleFixedReason? FixedReason,
    string Fingerprint,
    [Label("en", "Cycle unit costs"), Label("et", "Tsükli ühikute omahinnad")] IReadOnlyList<CostCycleSolution> Solution,
    long? Cursor,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string? DocumentNo) : Event
{
    /// <summary>
    /// The equations the settlement solved, for explain: each member stream's (Q_s and its terms) and each cycle order
    /// output's (its share of the order's pool); empty on a page that continues an earlier run.
    /// </summary>
    [Label("en", "Equations"), Label("et", "Võrrandid")]
    public IReadOnlyList<CostCycleEquation> Equations { get; init; } = [];
}

/// <summary>One equation of a settled cycle, as text for explain.</summary>
/// <param name="ItemNo">The member item (a stream) or the output item (an order output).</param>
/// <param name="LocationCode">The stream's location, or the output's.</param>
/// <param name="OrderNo">The cycle order of an output's equation; null for a stream's.</param>
/// <param name="Quantity">Q_s for a stream; the output quantity for an order output.</param>
/// <param name="Terms">The known value and the terms, e.g. <c>80 c(SPENT/PLANT) + 30.00</c>.</param>
public sealed record CostCycleEquation(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string? OrderNo,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Terms"), Label("et", "Liikmed võrrandis")] string Terms);

/// <summary>The record <c>cost-cycle/{company}:{key}:{period}</c>: the current settlement of a cycle in a period.</summary>
/// <param name="CycleKey">The cycle.</param>
/// <param name="Period">The month, <c>yyyy-MM</c>.</param>
/// <param name="Members">The member items, ordinal order.</param>
/// <param name="Basis">Solved or fixed.</param>
/// <param name="FixedReason">With the fixed basis: why.</param>
/// <param name="Fingerprint">The input fingerprint.</param>
/// <param name="Solution">The stored fractions (solved once per fingerprint).</param>
/// <param name="Cursor">The number of valued lines the pages covered so far (the 0-based position of the next one in the rounding order, decision 99); equal to the number of valued lines while only the final block is left; null when no page is left.</param>
/// <param name="Entries">The <c>CA</c> entries the settlement posted, oldest first.</param>
[Label("en", "Production cycle"), Label("et", "Tootmistsükkel")]
public sealed record CostCycleState(
    string CycleKey,
    string Period,
    IReadOnlyList<string> Members,
    CycleBasis Basis,
    CycleFixedReason? FixedReason,
    string Fingerprint,
    IReadOnlyList<CostCycleSolution> Solution,
    long? Cursor,
    IReadOnlyList<string> Entries);

/// <summary>The record <c>cost-cycle-stream/{company}:{item}:{location}:{period}</c>: a member stream's settled period.</summary>
/// <param name="ItemNo">The member item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Period">The month, <c>yyyy-MM</c>.</param>
/// <param name="CycleKey">The cycle it was settled in.</param>
/// <param name="UnitCostFraction">c_s as a reduced fraction <c>n/d</c>.</param>
/// <param name="UnitCost">round6(c_s).</param>
/// <param name="Quantity">Q_s.</param>
/// <param name="StartValue">The value at the period's start.</param>
/// <param name="ClosingQuantity">The quantity on hand at the period's end.</param>
/// <param name="ClosingValue">round(c_s × closing quantity), or 0 when floored.</param>
/// <param name="Rest">The rest posted to the stream's inventory adjustment account (step 3; floor rests included).</param>
/// <param name="Floored">True when the fallback floored c_s at 0.</param>
[Label("en", "Item in a production cycle"), Label("et", "Kaup tootmistsüklis")]
public sealed record CostCycleStreamState(
    string ItemNo,
    string LocationCode,
    string Period,
    string CycleKey,
    string UnitCostFraction,
    decimal UnitCost,
    decimal Quantity,
    decimal StartValue,
    decimal ClosingQuantity,
    decimal ClosingValue,
    decimal Rest,
    bool Floored)
{
    /// <summary>
    /// The highest movement version of the stream its run read, the last one existing then (decision 100, C3); null on a
    /// row written before #788 (no marks).
    /// </summary>
    public long? ScanVersion { get; init; }

    /// <summary>The versions up to <see cref="ScanVersion"/> of the movement rows dated after the period's end, ascending; null without marks.</summary>
    public IReadOnlyList<long>? LaterVersions { get; init; }

    /// <summary>The highest number of the stream's applied cost notices its run read (decision 100); null without marks.</summary>
    public long? ScanNotice { get; init; }

    /// <summary>The numbers up to <see cref="ScanNotice"/> of the applied notices dated after the period's end, ascending; null without marks.</summary>
    public IReadOnlyList<long>? LaterNotices { get; init; }
}

/// <summary>The index row <c>cost-cycle-order/{company}:{memberItem}:{period}:{order}</c> (decisions 61 and 80).</summary>
/// <param name="MemberItemNo">The member item the order consumed or output.</param>
/// <param name="Period">The month, <c>yyyy-MM</c>.</param>
/// <param name="OrderNo">The cycle order.</param>
[Label("en", "Order in a production cycle"), Label("et", "Tellimus tootmistsüklis")]
public sealed record CostCycleOrderRow(string MemberItemNo, string Period, string OrderNo);

/// <summary>A row of <c>cost.cycles</c> (<c>?period</c>): one cycle with activity in the period.</summary>
[Label("en", "Production cycles")]
[Label("et", "Tootmistsüklid")]
public sealed record CostCycleRow(
    [Hidden] string Id,
    [Label("en", "Cycle"), Label("et", "Tsükkel")] string CycleKey,
    [Label("en", "Members"), Label("et", "Liikmed")] string Members,
    [Label("en", "Status"), Label("et", "Olek")] CycleStatus Status,
    [Label("en", "Basis"), Label("et", "Alus")] CycleBasis? Basis,
    [Hidden, Label("en", "Period"), Label("et", "Periood"), Filter] string? Period = null);

/// <summary>
/// A row of <c>cost.cycle-changed-members</c> (#983): a member of a production cycle that is FIFO, at one location. An earlier version let the
/// costing method of a member be changed. A cycle settled after such a change writes to an average pool the item no longer has, so the
/// value of its layers can differ from its inventory account. The row does not tell whether a period was settled after the change. While the
/// item has not moved since the change, <c>item.reverse-costing-method-change</c> puts it right; the next movement takes that way out away.
/// </summary>
/// <param name="Id">Item and location.</param>
/// <param name="ItemNo">The member.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="CycleKey">The cycle it is in today.</param>
/// <param name="ChangedOn">The date of the method change.</param>
/// <param name="AccountValue">The value on the inventory account.</param>
/// <param name="LayerValue">The value of the cost layers, as far as the item is costed.</param>
/// <param name="Difference">Account less layers; empty while cost is pending, because the account has a movement at once and the layers only when it is costed.</param>
/// <param name="CostPending">True while a movement, a cost notice or a forwarding is not costed yet.</param>
[Label("en", "Cycle members with a changed costing method")]
[Label("et", "Muudetud kulumeetodiga tsükliliikmed")]
public sealed record CycleChangedMemberRow(
    [Hidden] string Id,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Location"), Label("et", "Asukoht"), Reference(InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Cycle"), Label("et", "Tsükkel")] string CycleKey,
    [Label("en", "Changed on"), Label("et", "Muudetud")] DateOnly ChangedOn,
    [Label("en", "Value on account"), Label("et", "Väärtus kontol"), Money] decimal AccountValue,
    [Label("en", "Value of layers"), Label("et", "Kihtide väärtus"), Money] decimal LayerValue,
    [Label("en", "Difference"), Label("et", "Vahe"), Money] decimal? Difference,
    [Label("en", "Cost pending"), Label("et", "Kulu arvestamata")] bool CostPending);

/// <summary>
/// A row of <c>cost.cycle</c> (<c>?key&amp;period</c>). Kind <c>stream</c>: a member stream's equation (Q_s, K_s, the
/// terms as text), its solution and settled start and closing values, or <c>DroppedOut</c>; kind <c>order</c>: a cycle
/// order's settled cycle-output value; kind <c>loop</c>: a loop cut by a standard item, with the information-only actual
/// unit cost of the standard item, its standard and the loop's variance (decision 40).
/// </summary>
[Label("en", "Production cycle")]
[Label("et", "Tootmistsükkel")]
public sealed record CostCycleSystemRow(
    [Hidden] string Id,
    [Label("en", "Kind"), Label("et", "Liik")] string Kind,
    [Label("en", "Item no."), Label("et", "Kauba nr")] string? ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string? LocationCode,
    [Label("en", "Order no."), Label("et", "Tellimuse nr")] string? OrderNo,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal? Quantity,
    [Label("en", "Known value"), Label("et", "Teadaolev väärtus"), Money] decimal? KnownValue,
    [Label("en", "Terms"), Label("et", "Liikmed võrrandis")] string? Terms,
    [Label("en", "Unit cost (fraction)"), Label("et", "Ühiku omahind (murd)")] string? UnitCostFraction,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6)] decimal? UnitCost,
    [Label("en", "Start value"), Label("et", "Algväärtus"), Money] decimal? StartValue,
    [Label("en", "Closing value"), Label("et", "Lõppväärtus"), Money] decimal? ClosingValue,
    [Label("en", "Dropped out"), Label("et", "Välja jäetud")] bool DroppedOut,
    [Label("en", "Value"), Label("et", "Väärtus"), Money] decimal? Value,
    [Label("en", "Standard unit cost"), Label("et", "Ühiku standardne omahind"), Scale(6)] decimal? StandardUnitCost,
    [Label("en", "Variance"), Label("et", "Hälve"), Money] decimal? Variance,
    [Hidden, Label("en", "Cycle"), Label("et", "Tsükkel"), Filter] string? Key = null,
    [Hidden, Label("en", "Period"), Label("et", "Periood"), Filter] string? Period = null);

/// <summary>What the costing worker's period-end pass did for one cycle and period.</summary>
/// <param name="Company">The company.</param>
/// <param name="CycleKey">The cycle.</param>
/// <param name="Period">The month, <c>yyyy-MM</c>.</param>
/// <param name="CommandId">The derived command id (company, key, period, fingerprint, cursor, settlements so far).</param>
/// <param name="Outcome">Committed, duplicate, up to date or refused.</param>
/// <param name="Error">The refusal, if any.</param>
public sealed record CycleSettlementAttempt(CompanyId Company, string CycleKey, string Period, Guid CommandId, CostBatchOutcome Outcome, TypedError? Error = null);

/// <summary>The M3b reads.</summary>
public static class InventoryM3bReadNames
{
    /// <summary><c>cost.cycles</c> (<c>?period</c>).</summary>
    public const string Cycles = "cost.cycles";

    /// <summary><c>cost.cycle</c> (<c>?key&amp;period</c>).</summary>
    public const string Cycle = "cost.cycle";

    /// <summary><c>cost.cycle-changed-members</c>.</summary>
    public const string CycleChangedMembers = "cost.cycle-changed-members";
}

/// <summary>The M3b inventory rows.</summary>
public static class InventoryM3bStreams
{
    /// <summary>The settlement of a cycle in a period.</summary>
    public const string CostCycleCategory = "inventory.cost-cycle";

    /// <summary>A member stream's settled period.</summary>
    public const string CostCycleStreamCategory = "inventory.cost-cycle-stream";

    /// <summary>The index of cycle orders per member item and period.</summary>
    public const string CostCycleOrderCategory = "inventory.cost-cycle-order";

    /// <summary>The source of the cost notices a cycle settlement sends: <c>cycle:{key}:{period}</c>.</summary>
    public const string SourcePrefix = "cycle:";

    /// <summary>The note of a notice line that changes a cycle output's fixed value (the settlement posted it).</summary>
    public const string OutputNote = "cycle-output";

    /// <summary>The note of a notice line that sends what a cycle order's period pool leaves to the cost difference account (the fallback posted it).</summary>
    public const string DifferenceNote = "cycle-difference";

    /// <summary>The note of a notice line that changes a member consumption's value (the settlement posted it).</summary>
    public const string ConsumptionNote = "cycle-consumption";

    /// <summary>A settlement notice line's note: <c>{kind}@{item}|{location}</c>.</summary>
    public static string Note(string kind, string itemNo, string locationCode) => kind + "@" + itemNo + "|" + locationCode;

    /// <summary>The kind, item and location of a settlement notice line's note.</summary>
    public static (string Kind, string Item, string Location) ParseNote(string? note)
    {
        var text = note ?? "";
        var at = text.IndexOf('@', StringComparison.Ordinal);
        if (at < 0)
        {
            return (text, "", "");
        }

        var bar = text.IndexOf('|', at);
        return bar < 0 ? (text[..at], text[(at + 1)..], "") : (text[..at], text[(at + 1)..bar], text[(bar + 1)..]);
    }

    /// <summary>The source of a settlement's notices.</summary>
    public static string Source(string cycleKey, string period) => SourcePrefix + cycleKey + ":" + period;

    /// <summary><c>cost-cycle/{company}:{key}:{period}</c>.</summary>
    public static StreamId CostCycle(CompanyId company, string cycleKey, string period) =>
        StreamId.For(CostCycleCategory, $"{company.Value:D}:{cycleKey}:{period}");

    /// <summary><c>cost-cycle-stream/{company}:{item}:{location}:{period}</c>.</summary>
    public static StreamId CostCycleStream(CompanyId company, string itemNo, string locationCode, string period) =>
        StreamId.For(CostCycleStreamCategory, $"{company.Value:D}:{itemNo}:{locationCode}:{period}");

    /// <summary><c>cost-cycle-order/{company}:{memberItem}:{period}:{order}</c>.</summary>
    public static StreamId CostCycleOrder(CompanyId company, string memberItemNo, string period, string orderNo) =>
        StreamId.For(CostCycleOrderCategory, $"{company.Value:D}:{memberItemNo}:{period}:{orderNo}");
}

/// <summary>The stable error codes of cyclic production (docs/specs/manufacturing.md §18).</summary>
public static class CycleErrors
{
    /// <summary>The key is not a current cycle (field <c>cycleKey</c>).</summary>
    [Text("en", "There is no production cycle {cycle}.")]
    [Text("et", "Tootmistsüklit {cycle} ei ole.")]
    [NextStep("en", "Look up the cycles in cost.cycles.")]
    [NextStep("et", "Vaata tsükleid päringust cost.cycles.")]
    public const string NotFound = "cost.cycle-not-found";

    /// <summary>A member stream or cycle order is not caught up through the period's end (field <c>cycleKey</c>, args <c>stream</c>).</summary>
    [Text("en", "The costs of {stream} are not adjusted through the end of the period yet.")]
    [Text("et", "Voo {stream} kulud ei ole perioodi lõpuni veel korrigeeritud.")]
    [NextStep("en", "Run cost.adjust or production.adjust-cost first.")]
    [NextStep("et", "Käivita kõigepealt kulu korrigeerimine või tootmise kulu korrigeerimine.")]
    public const string Pending = "cost.cycle-pending";

    /// <summary>The inputs did not change since the last settlement and no page is left.</summary>
    [Text("en", "The cycle is settled on its current inputs.")]
    [Text("et", "Tsükkel on praeguste sisendite põhjal arveldatud.")]
    [NextStep("en", "Nothing to do.")]
    [NextStep("et", "Midagi pole vaja teha.")]
    public const string UpToDate = "cost.cycle-up-to-date";

    /// <summary>The system has no single solution (field <c>cycleKey</c>, args <c>items</c>, <c>period</c>).</summary>
    [Text("en", "The costs of the cycle {items} have no single solution for {period}: no cost leaves the cycle.")]
    [Text("et", "Tsükli {items} kuludel ei ole perioodil {period} ühest lahendit: ükski kulu ei välju tsüklist.")]
    [NextStep("en", "Settle the cycle with useFixedValues.")]
    [NextStep("et", "Arvelda tsükkel fikseeritud väärtustega.")]
    public const string Singular = "cost.cycle-singular";

    /// <summary>A member's unit cost is negative (field <c>cycleKey</c>, args <c>item</c>, <c>location</c>, <c>unitCost</c>).</summary>
    [Text("en", "The unit cost of {item} at {location} would be negative ({unitCost}).")]
    [Text("et", "Kauba {item} ühiku omahind laos {location} oleks negatiivne ({unitCost}).")]
    [NextStep("en", "Settle the cycle with useFixedValues.")]
    [NextStep("et", "Arvelda tsükkel fikseeritud väärtustega.")]
    public const string NegativeCost = "cost.cycle-negative-cost";

    /// <summary>A cycle output has neither a settled unit cost nor a provisional unit cost (field <c>cycleKey</c>, args <c>item</c>, <c>location</c>).</summary>
    [Text("en", "{item} at {location} has no settled or provisional unit cost to value its cycle outputs with.")]
    [Text("et", "Kaubal {item} laos {location} ei ole arveldatud ega esialgset ühiku omahinda tsükli väljundite hindamiseks.")]
    [NextStep("en", "Give the BOM output a provisionalUnitCost (bom.save-version).")]
    [NextStep("et", "Anna koosluse väljundile ühiku esialgne omahind (bom.save-version).")]
    public const string FixedValueMissing = "cost.cycle-fixed-value-missing";

    /// <summary>An earlier period of the cycle is not settled (field <c>period</c>, args <c>period</c>).</summary>
    [Text("en", "Settle the cycle for {period} first.")]
    [Text("et", "Arvelda tsükkel kõigepealt perioodiks {period}.")]
    [NextStep("en", "Run cost.settle-cycle for that period.")]
    [NextStep("et", "Käivita tsükli arveldus selle perioodi kohta.")]
    public const string PreviousUnsettled = "cost.cycle-previous-unsettled";

    /// <summary>
    /// More than 24 open periods of the cycle lie before the period (field <c>period</c>, args <c>months</c>, <c>period</c>;
    /// erratum E79): the settlement refuses rather than settle as if the older periods did not exist.
    /// </summary>
    [Text("en", "The cycle has more than {months} open periods before {period}; settle and close the earlier periods first.")]
    [Text("et", "Tsüklil on enne perioodi {period} üle {months} avatud perioodi; arvelda ja sulge kõigepealt varasemad perioodid.")]
    [NextStep("en", "Settle and close the earliest open periods, then settle this one.")]
    [NextStep("et", "Arvelda ja sulge kõige varasemad avatud perioodid, seejärel arvelda see.")]
    public const string HistoryTooLong = "cost.cycle-history-too-long";

    /// <summary>The close blocker: a cycle with activity in the period is not settled (args <c>cycle</c>, <c>items</c>, <c>period</c>, <c>reason</c>).</summary>
    [Text("en", "The production cycle {cycle} ({items}) is not settled for {period}.")]
    [Text("et", "Tootmistsükkel {cycle} ({items}) ei ole perioodiks {period} arveldatud.")]
    [NextStep("en", "Run cost.settle-cycle for the cycle and period.")]
    [NextStep("et", "Käivita tsükli arveldus selle tsükli ja perioodi kohta.")]
    public const string Unsettled = "cost.cycle-unsettled";
}

/// <summary>
/// Inventory's events for a cycle settlement (manufacturing M3b), built here so the module that settles cycles never
/// hand-builds Inventory's <c>cost.applied</c>.
/// </summary>
public static class CycleCostEvents
{
    /// <summary>
    /// The <c>cost.applied</c> of a cycle settlement on a member stream: no lines, the position unchanged, the change of the
    /// average pool's value as <see cref="CostApplied.PoolRevaluation"/> and <see cref="CostApplied.Revaluation"/>, the
    /// pending forwarding kept.
    /// </summary>
    /// <param name="itemNo">The item.</param>
    /// <param name="locationCode">The location.</param>
    /// <param name="state">The stream's current cost state, or null.</param>
    /// <param name="date">The settlement entry's date (the period's last day).</param>
    /// <param name="documentNo">The <c>CA</c> entry.</param>
    /// <param name="delta">The change of the pool's value.</param>
    public static CostApplied PoolRevaluation(string itemNo, string locationCode, CostState? state, DateOnly date, string documentNo, decimal delta)
    {
        var position = state?.Position ?? 0;
        return new CostApplied(itemNo, locationCode, position + 1, position, date, date, documentNo, [], [], [])
        {
            PoolRevaluation = delta,
            Revaluation = delta,
            Forwarding = state?.Forwarding ?? [],
        };
    }
}
