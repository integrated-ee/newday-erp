using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

#pragma warning disable CS1591 // The M2 contracts are documented on the type; their members are self-describing.

/// <summary>Production order status. Wire: draft, released, closed, cancelled.</summary>
public enum ProductionOrderStatus
{
    Draft,
    Released,
    Closed,
    Cancelled,
}

/// <summary>How shared cost is attributed. Wire: planned, equivalent-units.</summary>
public enum ProductionSharing
{
    Planned,
    EquivalentUnits,
}

/// <summary>The six cost elements in their fixed order (the attribution's element split follows it).</summary>
public enum CostElement
{
    Material,
    MaterialOverhead,
    Labour,
    Machine,
    ManufacturingOverhead,
    Subcontracting,
}

/// <summary>The eight variance types.</summary>
public enum VarianceType
{
    MaterialUsage,
    MaterialCost,
    LabourRate,
    LabourEfficiency,
    MachineRate,
    MachineEfficiency,
    Overhead,
    Subcontracting,
}

/// <summary>The kind of a production posting (series MP).</summary>
public enum ProductionPostingKind
{
    Consumption,
    Time,
    Output,
}

/// <summary>The kind of a production movement row (production-movement/{company}:{order}:{version}).</summary>
public enum ProductionMovementKind
{
    Release,
    Change,
    Progress,
    Consumption,
    Time,
    Output,
    Reversal,
    Close,
    Reopen,
    OverheadReduction,

    /// <summary>A subcontract receipt, its reversal (negated) or an invoice or credit memo difference on it (M4).</summary>
    Subcontract,
}

/// <summary>A fixed or variable work-center-hour overhead rule (M2). Wire: variable, fixed.</summary>
public enum OverheadBehaviour
{
    Variable,
    Fixed,
}

/// <summary>A unit a cost line names (<c>forUnit</c>): an output item of the order with a lot or a serial.</summary>
public sealed record ProductionUnit(
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot = null,
    [Label("en", "Serial number"), Label("et", "Seerianumber")] string? Serial = null);

// ---- commands ------------------------------------------------------------------------------------------------------
// Labels, references, options and hints: docs/specs/production-web.md "Labels and pickers on the M2 commands" (#517).

/// <summary>Creates a production order (<c>production.create-order</c>).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ItemNo">The item to produce (a co-product BOM's primary output).</param>
/// <param name="LocationCode">The location.</param>
/// <param name="StartDate">The start date.</param>
/// <param name="Quantity">The quantity; 0 for a co-product order planned in batches.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Sharing">How the order's cost is shared between its units.</param>
/// <param name="BomAlternative">The BOM alternative; null takes the item's default alternative (erratum E25).</param>
/// <param name="Dimensions">The order's dimensions.</param>
/// <param name="Batches">A co-product order's number of batches (erratum E24).</param>
/// <param name="Allocation">The order's override of the BOM's allocation (erratum E24).</param>
/// <param name="PlannedLots">
/// Lots planned for the order's component lines (docs/specs/planning.md "Changes to other specs", P3): release reserves
/// them first. Refused <c>production.planned-lot-invalid</c> (<c>plannedLots[i].lot</c>) when a lot is not of the line's
/// item, has no stock at the line's location, or a line's planned lots add up to more than its expected quantity.
/// </param>
/// <param name="SourceRef">Display text naming where the order came from, e.g. <c>PLN-1/P-2</c> (at most 50 characters); no read trusts it (P3).</param>
[ContractName("production.create-order")]
[Label("en", "Create production order")]
[Label("et", "Loo tootmistellimus")]
public sealed record CreateProductionOrder(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly StartDate,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Due date"), Label("et", "Tähtaeg")] DateOnly? DueDate = null,
    [Label("en", "Cost sharing"), Label("et", "Kulu jagamine"), Option("planned", "en", "Planned share"), Option("planned", "et", "Plaanitud osa"), Option("equivalent-units", "en", "Equivalent units"), Option("equivalent-units", "et", "Ekvivalentühikud")] ProductionSharing Sharing = ProductionSharing.Planned,
    [Label("en", "BOM alternative"), Label("et", "Koosluse alternatiiv")] string? BomAlternative = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null,
    [Label("en", "Batches"), Label("et", "Partiide arv")] decimal? Batches = null,
    [Label("en", "Allocation"), Label("et", "Jaotus")] BomAllocation? Allocation = null,
    [Label("en", "Planned lots"), Label("et", "Plaanitud partiid")] IReadOnlyList<ProductionPlannedLot>? PlannedLots = null,
    [Label("en", "Source"), Label("et", "Allikas"), MaxTextLength(50)] string? SourceRef = null) : Command(CommandId);

/// <summary>
/// A lot planned for a component line of a production order (docs/specs/planning.md P3): release reserves up to
/// min(<paramref name="Quantity"/>, the lot's available) of it before reserving the rest without a lot.
/// </summary>
/// <param name="ComponentLineNo">The component line.</param>
/// <param name="Lot">The lot, of the line's item, with stock at the line's location.</param>
/// <param name="Quantity">The quantity planned from the lot.</param>
public sealed record ProductionPlannedLot(
    [Label("en", "Component line"), Label("et", "Komponendi rida")] int ComponentLineNo,
    [Label("en", "Lot"), Label("et", "Partii")] string Lot,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity);

/// <summary>A component line of <c>production.change-order</c> (the whole new list).</summary>
public sealed record ProductionComponentInput(
    [Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Expected"), Label("et", "Oodatav")] decimal ExpectedQuantity,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string? LocationCode = null);

/// <summary>An operation of <c>production.change-order</c> (the whole new list).</summary>
public sealed record ProductionOperationInput(
    [Label("en", "Operation"), Label("et", "Operatsioon")] int OperationNo,
    [Label("en", "Work center"), Label("et", "Töökeskus"), Reference(ManufacturingReadNames.WorkCenter)] string WorkCenterCode,
    [Label("en", "Expected hours"), Label("et", "Oodatavad tunnid")] decimal ExpectedHours,
    [Label("en", "Crew size"), Label("et", "Meeskonna suurus")] decimal CrewSize = 1m,
    [Label("en", "Subcontract price"), Label("et", "Allhanke hind")] decimal? SubcontractPrice = null);

[ContractName("production.change-order")]
[Label("en", "Change production order")]
[Label("et", "Muuda tootmistellimust")]
public sealed record ChangeProductionOrder(
    Guid CommandId,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Quantity"), Label("et", "Kogus"), Hint("en", "Leave empty to keep the quantity; a new quantity rescales the lines."), Hint("et", "Jäta tühjaks, et kogus jääks samaks; uus kogus skaleerib read.")] decimal? Quantity = null,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly? StartDate = null,
    [Label("en", "Due date"), Label("et", "Tähtaeg")] DateOnly? DueDate = null,
    [Label("en", "Components"), Label("et", "Komponendid"), Hint("en", "Leave empty to keep the lines; fill in to replace them."), Hint("et", "Jäta tühjaks, et read jääksid alles; täida, et need asendada."), KeepWhenEmpty] IReadOnlyList<ProductionComponentInput>? Components = null,
    [Label("en", "Operations"), Label("et", "Operatsioonid"), Hint("en", "Leave empty to keep the lines; fill in to replace them."), Hint("et", "Jäta tühjaks, et read jääksid alles; täida, et need asendada."), KeepWhenEmpty] IReadOnlyList<ProductionOperationInput>? Operations = null,
    [Label("en", "Batches"), Label("et", "Partiide arv")] decimal? Batches = null) : Command(CommandId);

[ContractName("production.release-order")]
[Label("en", "Release production order")]
[Label("et", "Vabasta tootmistellimus")]
public sealed record ReleaseProductionOrder(
    Guid CommandId,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

[ContractName("production.cancel-order")]
[Label("en", "Cancel production order")]
[Label("et", "Tühista tootmistellimus")]
[RequiresReason]
public sealed record CancelProductionOrder(
    Guid CommandId,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo) : Command(CommandId);

[ContractName("production.close-order")]
[Label("en", "Close production order")]
[Label("et", "Sulge tootmistellimus")]
[RequiresReason]
public sealed record CloseProductionOrder(
    Guid CommandId,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

[ContractName("production.reopen-order")]
[Label("en", "Reopen production order")]
[Label("et", "Ava tootmistellimus uuesti")]
[RequiresReason]
public sealed record ReopenProductionOrder(
    Guid CommandId,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

/// <summary>A consumption line (MF191: bin, componentLineNo, forUnit, itemNo, locationCode, lot, quantity, serials).</summary>
public sealed record ProductionConsumptionLine(
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Component line"), Label("et", "Komponendi rida")] int? ComponentLineNo = null,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string? ItemNo = null,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string? LocationCode = null,
    [Label("en", "Bin"), Label("et", "Riiul"), Importance(FieldImportance.Tertiary)] string? Bin = null,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot = null,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials = null,
    [Label("en", "For unit"), Label("et", "Ühikule")] ProductionUnit? ForUnit = null);

[ContractName("production.post-consumption")]
[Label("en", "Post consumption")]
[Label("et", "Konteeri materjalikulu")]
public sealed record PostProductionConsumption(
    Guid CommandId,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<ProductionConsumptionLine> Lines) : Command(CommandId);

/// <summary>A time line: the operation's hours, labour hours (default hours × crew size), units through it, a unit.</summary>
public sealed record ProductionTimeLine(
    [Label("en", "Operation"), Label("et", "Operatsioon")] int OperationNo,
    [Label("en", "Hours"), Label("et", "Tunnid")] decimal Hours,
    [Label("en", "Labour hours"), Label("et", "Töötunnid"), Importance(FieldImportance.Tertiary)] decimal? LabourHours = null,
    [Label("en", "Units through"), Label("et", "Läbitud kogus"), Importance(FieldImportance.Tertiary)] decimal? Quantity = null,
    [Label("en", "For unit"), Label("et", "Ühikule")] ProductionUnit? ForUnit = null);

[ContractName("production.post-time")]
[Label("en", "Post time")]
[Label("et", "Konteeri tööaeg")]
public sealed record PostProductionTime(
    Guid CommandId,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<ProductionTimeLine> Lines) : Command(CommandId);

[ContractName("production.report-progress")]
[Label("en", "Report progress")]
[Label("et", "Teata valmidusastmest")]
public sealed record ReportProductionProgress(
    Guid CommandId,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Progress (0–1)"), Label("et", "Valmidusaste (0–1)")] decimal Progress) : Command(CommandId);

/// <summary>An output line (MF191: bin, lot, lotExpiry, outputLineNo, quantity, serials; I-M7: the attributes of a lot it creates, e.g. a remnant).</summary>
public sealed record ProductionOutputLine(
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Output line"), Label("et", "Toodangu rida")] int? OutputLineNo = null,
    [Label("en", "Bin"), Label("et", "Riiul"), Importance(FieldImportance.Tertiary)] string? Bin = null,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot = null,
    [Label("en", "Lot expiry"), Label("et", "Partii aegumine"), Importance(FieldImportance.Tertiary)] DateOnly? LotExpiry = null,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials = null,
    [Label("en", "Lot dimensions"), Label("et", "Partii mõõtmed")] LotAttributes? LotAttributes = null);

[ContractName("production.post-output")]
[Label("en", "Post output")]
[Label("et", "Konteeri toodang")]
public sealed record PostProductionOutput(
    Guid CommandId,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<ProductionOutputLine> Lines) : Command(CommandId);

[ContractName("production.reverse-posting")]
[Label("en", "Reverse production posting")]
[Label("et", "Tühista tootmiskanne")]
[RequiresReason]
public sealed record ReverseProductionPosting(
    Guid CommandId,
    [Label("en", "Production posting"), Label("et", "Tootmiskanne"), Reference(ProductionReadNames.Posting)] string DocumentNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

[ContractName("production.adjust-cost")]
[Label("en", "Adjust production cost")]
[Label("et", "Korrigeeri tootmiskulu")]
public sealed record AdjustProductionCost(
    Guid CommandId,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "From row"), Label("et", "Alates reast")] long? FromVersion = null,
    [Label("en", "To row"), Label("et", "Kuni reani")] long? ToVersion = null,
    [Label("en", "Notice run"), Label("et", "Teadete vahemik")] CostNoticeRun? Sources = null) : Command(CommandId);

/// <summary>Settles an order's standard-output variances for a period (<paramref name="Period"/> is the period's first day).</summary>
[ContractName("production.settle-variances")]
[Label("en", "Settle production variances")]
[Label("et", "Arvelda tootmise hälbed")]
public sealed record SettleProductionVariances(
    Guid CommandId,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "Period (first day)"), Label("et", "Periood (esimene päev)")] DateOnly Period) : Command(CommandId);

/// <summary>Settles a fixed overhead rule for a month (<paramref name="Period"/> is the month's first day).</summary>
[ContractName("production.settle-fixed-overhead")]
[Label("en", "Settle fixed overhead")]
[Label("et", "Arvelda püsiüldkulud")]
public sealed record SettleFixedOverhead(
    Guid CommandId,
    [Label("en", "Overhead rule"), Label("et", "Üldkulu reegel"), Reference(ManufacturingListNames.OverheadRule)] string RuleCode,
    [Label("en", "Period (first day)"), Label("et", "Periood (esimene päev)")] DateOnly Period,
    [Label("en", "Actual fixed overhead"), Label("et", "Tegelikud püsiüldkulud"), Money] decimal ActualFixedOverhead) : Command(CommandId);

[ContractName("production.reserve")]
[Label("en", "Reserve material")]
[Label("et", "Reserveeri materjal")]
public sealed record ReserveProductionMaterial(
    Guid CommandId,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "Component line"), Label("et", "Komponendi rida")] int ComponentLineNo,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot = null,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials = null) : Command(CommandId);

[ContractName("production.release-reservation")]
[Label("en", "Release reservation")]
[Label("et", "Vabasta reserveering")]
public sealed record ReleaseProductionReservation(
    Guid CommandId,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "Component line"), Label("et", "Komponendi rida")] int ComponentLineNo) : Command(CommandId);

// ---- events --------------------------------------------------------------------------------------------------------

public sealed record ProductionComponent(
    [Label("en", "Line no."), Label("et", "Rea nr")] int LineNo,
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Expected"), Label("et", "Oodatav")] decimal ExpectedQuantity,
    [Label("en", "Consumed"), Label("et", "Kulutatud")] decimal ConsumedQuantity = 0m,
    [Label("en", "Unplanned"), Label("et", "Plaaniväline")] bool Unplanned = false);

public sealed record ProductionOperation(
    [Label("en", "Operation"), Label("et", "Operatsioon")] int OperationNo,
    [Label("en", "Work center"), Label("et", "Töökeskus")] string WorkCenterCode,
    [Label("en", "Expected hours"), Label("et", "Oodatavad tunnid")] decimal ExpectedHours,
    [Label("en", "Crew size"), Label("et", "Meeskonna suurus")] decimal CrewSize,
    [Label("en", "Subcontract price"), Label("et", "Allhanke hind")] decimal? SubcontractPrice,
    [Label("en", "Actual hours"), Label("et", "Tegelikud tunnid")] decimal ActualHours = 0m)
{
    /// <summary>What subcontract receipts did on the operation, net of their reversals (docs/specs/manufacturing.md MF140, MF146).</summary>
    [Label("en", "Received from the subcontractor"), Label("et", "Alltöövõtjalt vastu võetud")]
    public decimal DoneQuantity { get; init; }
}

public sealed record ProductionOutput(
    [Label("en", "Line no."), Label("et", "Rea nr")] int LineNo,
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Planned quantity"), Label("et", "Plaanitud kogus")] decimal PlannedQuantity,
    [Label("en", "Role"), Label("et", "Roll")] BomOutputRole Role,
    [Label("en", "Weight"), Label("et", "Kaal")] decimal Weight,
    [Label("en", "Fixed value"), Label("et", "Fikseeritud väärtus")] decimal? FixedValue,
    [Label("en", "Output"), Label("et", "Toodetud")] decimal OutputQuantity = 0m)
{
    /// <summary>A returned output's component item (M3b), or null.</summary>
    [Label("en", "Returns component"), Label("et", "Tagastab komponendi")]
    public string? ReturnsComponent { get; init; }

    /// <summary>The BOM's provisional unit cost of the output (its own, else the version's; M3b), or null.</summary>
    [Label("en", "Provisional unit cost"), Label("et", "Ühiku esialgne omahind")]
    public decimal? ProvisionalUnitCost { get; init; }
}

[ContractName("production.order-created")]
[Label("et", "Tootmistellimus loodud")]
public sealed record ProductionOrderCreated(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly StartDate,
    [Label("en", "Due date"), Label("et", "Tähtaeg")] DateOnly? DueDate,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Cost sharing"), Label("et", "Kulu jagamine")] ProductionSharing Sharing,
    [Label("en", "BOM version"), Label("et", "Koosluse versioon")] string BomVersion,
    [Label("en", "Routing version"), Label("et", "Marsruudi versioon")] string? RoutingVersion,
    [Label("en", "Components"), Label("et", "Komponendid")] IReadOnlyList<ProductionComponent> Components,
    [Label("en", "Operations"), Label("et", "Operatsioonid")] IReadOnlyList<ProductionOperation> Operations,
    [Label("en", "Outputs"), Label("et", "Toodang")] IReadOnlyList<ProductionOutput> Outputs) : Event
{
    /// <summary>The BOM version's over-output tolerance in percent, copied to the order.</summary>
    [Label("en", "Over-output tolerance %"), Label("et", "Ületoodangu lubatud %")]
    public decimal OverOutputTolerancePercent { get; init; }

    /// <summary>The BOM alternative the order uses; null means <c>1</c> (erratum E25).</summary>
    [Label("en", "BOM alternative"), Label("et", "Koosluse alternatiiv")]
    public string? BomAlternative { get; init; }

    /// <summary>A co-product order's number of batches (erratum E24), or null.</summary>
    [Label("en", "Batches"), Label("et", "Partiide arv")]
    public decimal? Batches { get; init; }

    /// <summary>The order's override of the BOM's allocation (erratum E24), or null.</summary>
    [Label("en", "Allocation"), Label("et", "Jaotus")]
    public BomAllocation? Allocation { get; init; }

    /// <summary>The lots planned for its component lines (planning.md P3); empty for none.</summary>
    [Label("en", "Planned lots"), Label("et", "Plaanitud partiid")]
    public IReadOnlyList<ProductionPlannedLot> PlannedLots { get; init; } = [];

    /// <summary>Display text naming where the order came from (planning.md P3), or null.</summary>
    [Label("en", "Source"), Label("et", "Allikas")]
    public string? SourceRef { get; init; }
}

[ContractName("production.order-changed")]
[Label("et", "Tootmistellimus muudetud")]
public sealed record ProductionOrderChanged(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Components"), Label("et", "Komponendid")] IReadOnlyList<ProductionComponent> Components,
    [Label("en", "Operations"), Label("et", "Operatsioonid")] IReadOnlyList<ProductionOperation> Operations,
    [Label("en", "Outputs"), Label("et", "Toodang")] IReadOnlyList<ProductionOutput> Outputs) : Event
{
    /// <summary>The production movement row version the change wrote, or 0 for a draft order.</summary>
    [Label("en", "Production movement version"), Label("et", "Tootmisliikumise versioon")]
    public long MovementVersion { get; init; }

    /// <summary>A new start date, or null.</summary>
    [Label("en", "Start date"), Label("et", "Alguskuupäev")]
    public DateOnly? StartDate { get; init; }

    /// <summary>A new due date, or null.</summary>
    [Label("en", "Due date"), Label("et", "Tähtaeg")]
    public DateOnly? DueDate { get; init; }

    /// <summary>A co-product order's new number of batches (erratum E39), or null when unchanged.</summary>
    [Label("en", "Batches"), Label("et", "Partiide arv")]
    public decimal? Batches { get; init; }

    /// <summary>
    /// The planned lots the changed order keeps (planning PE50), as the handler decided; null on events written before
    /// PE50, whose fold computes them from the components.
    /// </summary>
    [Label("en", "Planned lots"), Label("et", "Plaanitud partiid")]
    public IReadOnlyList<ProductionPlannedLot>? PlannedLots { get; init; }
}

[ContractName("production.order-released")]
[Label("et", "Tootmistellimus vabastatud")]
public sealed record ProductionOrderReleased(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Standard cost basis"), Label("et", "Standardkulu alus")] CostSheet? CostSheet,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string ProductGroup,
    [Label("en", "Work in progress"), Label("et", "Lõpetamata toodang")] string WipAccount) : Event
{
    /// <summary>The manufacturing posting setup snapshot of the output's product group.</summary>
    [Label("en", "Manufacturing posting setup"), Label("et", "Tootmise konteerimise seadistus")]
    public ManufacturingPostingSetupState? Setup { get; init; }

    /// <summary>The production movement row version the release wrote.</summary>
    [Label("en", "Production movement version"), Label("et", "Tootmisliikumise versioon")]
    public long MovementVersion { get; init; }

    /// <summary>The cost version whose cost sheet the release took (a standard item), or null.</summary>
    [Label("en", "Cost version"), Label("et", "Kuluversioon")]
    public string? CostVersion { get; init; }

    /// <summary>A co-product order's weight per unit of each output line, in line order, as the release took them (M3); null otherwise.</summary>
    [Label("en", "Weights"), Label("et", "Kaalud")]
    public IReadOnlyList<decimal>? OutputWeights { get; init; }
}

[ContractName("production.order-cancelled")]
[Label("et", "Tootmistellimus tühistatud")]
public sealed record ProductionOrderCancelled(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo) : Event;

[ContractName("production.order-closed")]
[Label("et", "Tootmistellimus suletud")]
public sealed record ProductionOrderClosed(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Event
{
    /// <summary>The production movement row version the close wrote.</summary>
    [Label("en", "Production movement version"), Label("et", "Tootmisliikumise versioon")]
    public long MovementVersion { get; init; }
}

[ContractName("production.order-reopened")]
[Label("et", "Tootmistellimus avatud uuesti")]
public sealed record ProductionOrderReopened(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Event
{
    /// <summary>The production movement row version the reopening wrote.</summary>
    [Label("en", "Production movement version"), Label("et", "Tootmisliikumise versioon")]
    public long MovementVersion { get; init; }
}

/// <summary>One line of a production posting as posted.</summary>
public sealed record ProductionPostedLine(
    [Label("en", "Line"), Label("et", "Rida")] int Line,
    [Label("en", "Item"), Label("et", "Kaup")] string? ItemNo,
    [Label("en", "Component line"), Label("et", "Komponendi rida")] int? ComponentLineNo,
    [Label("en", "Operation"), Label("et", "Operatsioon")] int? OperationNo,
    [Label("en", "Output line"), Label("et", "Toodangu rida")] int? OutputLineNo,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Hours"), Label("et", "Tunnid")] decimal Hours,
    [Label("en", "Value"), Label("et", "Väärtus")] CostElements Value,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials,
    [Label("en", "For unit"), Label("et", "Ühikule")] ProductionUnit? ForUnit)
{
    /// <summary>The labour hours of a time line (hours × crew size unless given).</summary>
    [Label("en", "Labour hours"), Label("et", "Töötunnid")]
    public decimal LabourHours { get; init; }

    /// <summary>An output of a production cycle member (M3b): valued at a fixed value until the cycle is settled.</summary>
    [Label("en", "Cycle output"), Label("et", "Tsükli väljund")]
    public bool CycleOutput { get; init; }
}

[ContractName("production.posted")]
[Label("et", "Tootmiskanne tehtud")]
public sealed record ProductionPosted(
    [Label("en", "Posting no."), Label("et", "Kande nr")] string DocumentNo,
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Kind"), Label("et", "Liik")] ProductionPostingKind Kind,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Production movement version"), Label("et", "Tootmisliikumise versioon")] long MovementVersion,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<ProductionPostedLine> Lines) : Event;

[ContractName("production.posting-reversed")]
[Label("et", "Tootmiskanne tühistatud")]
public sealed record ProductionPostingReversed(
    [Label("en", "Posting no."), Label("et", "Kande nr")] string DocumentNo,
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Production movement version"), Label("et", "Tootmisliikumise versioon")] long MovementVersion) : Event
{
    /// <summary>The reversed lines (negated), so the order's totals fold without reading the posting.</summary>
    [Label("en", "Lines"), Label("et", "Read")]
    public IReadOnlyList<ProductionPostedLine> Lines { get; init; } = [];

    /// <summary>The kind of the reversed posting.</summary>
    [Label("en", "Kind"), Label("et", "Liik")]
    public ProductionPostingKind Kind { get; init; }
}

[ContractName("production.progress-reported")]
[Label("et", "Tootmise valmidus teatatud")]
public sealed record ProductionProgressReported(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Progress"), Label("et", "Valmidusaste")] decimal Progress) : Event
{
    /// <summary>The production movement row version the report wrote.</summary>
    [Label("en", "Production movement version"), Label("et", "Tootmisliikumise versioon")]
    public long MovementVersion { get; init; }
}

/// <summary>
/// An order's production cost row changed (stream <c>manufacturing.production-cost-row/{company}:{orderNo}</c>, written only by
/// <c>production.adjust-cost</c>; erratum E87): the row's scalars, and of its lists only the entries that are new or
/// differ, by index, with each list's new length. The row is an internal costing row folded from these events, not
/// versioned master data, so what one batch writes does not grow with the order's earlier batches.
/// </summary>
/// <param name="Header">The row's scalars, with its lists (unit pools, outputs, lines, marks, progress reports) left empty and no detail.</param>
/// <param name="DetailChanged">True when the row's order detail is new or differs; <paramref name="Detail"/> is then the new one.</param>
/// <param name="Detail">The order detail when <paramref name="DetailChanged"/>; null otherwise.</param>
/// <param name="UnitPoolCount">The number of unit pools (serial orders) after the change.</param>
/// <param name="UnitPools">The unit pools that are new or changed.</param>
/// <param name="OutputCount">The number of output lines after the change.</param>
/// <param name="Outputs">The output lines that are new or changed.</param>
/// <param name="LineCount">The number of cost lines after the change.</param>
/// <param name="Lines">The cost lines that are new or changed.</param>
/// <param name="MarkCount">The number of period marks after the change.</param>
/// <param name="Marks">The period marks that are new or changed.</param>
/// <param name="ProgressCount">The number of progress reports after the change.</param>
/// <param name="Progresses">The progress reports that are new or changed.</param>
[ContractName("production.cost-row-changed")]
[Label("et", "Tootmise kulurida muudetud")]
public sealed record ProductionCostRowChanged(
    [Label("en", "Production cost row"), Label("et", "Tootmise kulurida")] ProductionCostState Header,
    [Label("en", "Order details changed"), Label("et", "Tellimuse andmed muudetud")] bool DetailChanged,
    [Label("en", "Order details"), Label("et", "Tellimuse andmed")] ProductionMovementDetail? Detail,
    [Label("en", "Number of units"), Label("et", "Ühikute arv")] int UnitPoolCount,
    [Label("en", "Cost by unit"), Label("et", "Kulu ühikute kaupa")] IReadOnlyList<ProductionUnitPoolAt> UnitPools,
    [Label("en", "Number of output lines"), Label("et", "Toodangu ridade arv")] int OutputCount,
    [Label("en", "Outputs"), Label("et", "Toodang")] IReadOnlyList<ProductionOutputCostAt> Outputs,
    [Label("en", "Number of lines"), Label("et", "Ridade arv")] int LineCount,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<ProductionCostLineAt> Lines,
    [Label("en", "Number of months"), Label("et", "Kuude arv")] int MarkCount,
    [Label("en", "Months"), Label("et", "Kuud")] IReadOnlyList<ProductionPeriodMarkAt> Marks,
    [Label("en", "Number of progress reports"), Label("et", "Teatatud valmidusastmete arv")] int ProgressCount,
    [Label("en", "Progress reported"), Label("et", "Teatatud valmidusastmed")] IReadOnlyList<DatedProgressAt> Progresses) : Event
{
    /// <summary>The change from <paramref name="before"/> (null for a new row: the whole row) to <paramref name="after"/>.</summary>
    /// <param name="before">The row before.</param>
    /// <param name="after">The row after.</param>
    /// <returns>The event.</returns>
    public static ProductionCostRowChanged Between(ProductionCostState? before, ProductionCostState after)
    {
        ArgumentNullException.ThrowIfNull(after);
        var detailChanged = before is null ? after.Detail is not null : !Same(before.Detail, after.Detail);
        return new ProductionCostRowChanged(
            after with { UnitPools = [], Outputs = [], Lines = [], Marks = [], Progresses = [], Detail = null },
            detailChanged,
            detailChanged ? after.Detail : null,
            after.UnitPools.Count,
            [.. Changed(before?.UnitPools, after.UnitPools).Select(x => new ProductionUnitPoolAt(x.Index, x.Value))],
            after.Outputs.Count,
            [.. Changed(before?.Outputs, after.Outputs).Select(x => new ProductionOutputCostAt(x.Index, x.Value))],
            after.Lines.Count,
            [.. Changed(before?.Lines, after.Lines).Select(x => new ProductionCostLineAt(x.Index, x.Value))],
            after.Marks.Count,
            [.. Changed(before?.Marks, after.Marks).Select(x => new ProductionPeriodMarkAt(x.Index, x.Value))],
            after.Progresses.Count,
            [.. Changed(before?.Progresses, after.Progresses).Select(x => new DatedProgressAt(x.Index, x.Value))]);
    }

    /// <summary>The row after this change, from the row before it.</summary>
    /// <param name="before">The row before (null for a new row).</param>
    /// <returns>The row.</returns>
    public ProductionCostState Apply(ProductionCostState? before) => Header with
    {
        Detail = DetailChanged ? Detail : before?.Detail,
        UnitPools = Merge(before?.UnitPools, UnitPoolCount, UnitPools.Select(u => (u.Index, u.Pool))),
        Outputs = Merge(before?.Outputs, OutputCount, Outputs.Select(o => (o.Index, o.Output))),
        Lines = Merge(before?.Lines, LineCount, Lines.Select(l => (l.Index, l.Line))),
        Marks = Merge(before?.Marks, MarkCount, Marks.Select(m => (m.Index, m.Mark))),
        Progresses = Merge(before?.Progresses, ProgressCount, Progresses.Select(p => (p.Index, p.Progress))),
    };

    private static IEnumerable<(int Index, T Value)> Changed<T>(IReadOnlyList<T>? before, IReadOnlyList<T> after)
    {
        for (var i = 0; i < after.Count; i++)
        {
            if (before is null || i >= before.Count || !Same(before[i], after[i]))
            {
                yield return (i, after[i]);
            }
        }
    }

    private static bool Same<T>(T a, T b) =>
        ReferenceEquals(a, b) || System.Text.Json.JsonSerializer.Serialize(a) == System.Text.Json.JsonSerializer.Serialize(b);

    private static T[] Merge<T>(IReadOnlyList<T>? before, int count, IEnumerable<(int Index, T Value)> changes)
    {
        var list = new T[count];
        for (var i = 0; i < count && before is not null && i < before.Count; i++)
        {
            list[i] = before[i];
        }

        foreach (var (index, value) in changes)
        {
            list[index] = value;
        }

        return list;
    }
}

/// <summary>A unit pool of a production cost row at its index (<see cref="ProductionCostRowChanged"/>).</summary>
/// <param name="Index">The index, from 0.</param>
/// <param name="Pool">The unit pool.</param>
public sealed record ProductionUnitPoolAt(
    int Index,
    [Label("en", "Cost by unit"), Label("et", "Kulu ühikute kaupa")] ProductionUnitPool Pool);

/// <summary>An output line of a production cost row at its index (<see cref="ProductionCostRowChanged"/>).</summary>
/// <param name="Index">The index, from 0.</param>
/// <param name="Output">The output line.</param>
public sealed record ProductionOutputCostAt(
    int Index,
    [Label("en", "Output line"), Label("et", "Toodangu rida")] ProductionOutputCost Output);

/// <summary>A cost line of a production cost row at its index (<see cref="ProductionCostRowChanged"/>).</summary>
/// <param name="Index">The index, from 0.</param>
/// <param name="Line">The cost line.</param>
public sealed record ProductionCostLineAt(
    int Index,
    [Label("en", "Line"), Label("et", "Rida")] ProductionCostLine Line);

/// <summary>A period mark of a production cost row at its index (<see cref="ProductionCostRowChanged"/>).</summary>
/// <param name="Index">The index, from 0.</param>
/// <param name="Mark">The mark.</param>
public sealed record ProductionPeriodMarkAt(
    int Index,
    [Label("en", "Month"), Label("et", "Kuu")] ProductionPeriodMark Mark);

/// <summary>A progress report of a production cost row at its index (<see cref="ProductionCostRowChanged"/>).</summary>
/// <param name="Index">The index, from 0.</param>
/// <param name="Progress">The progress report.</param>
public sealed record DatedProgressAt(
    int Index,
    [Label("en", "Progress"), Label("et", "Valmidusaste")] DatedProgress Progress);

/// <summary>The change of one output line's attributed value in a batch.</summary>
public sealed record ProductionOutputChange(
    [Label("en", "Production movement version"), Label("et", "Tootmisliikumise versioon")] long Version,
    [Label("en", "Posting line"), Label("et", "Kande rida")] int Line,
    [Label("en", "Attributed to output"), Label("et", "Toodangule jaotatud")] CostElements Attributed,
    [Label("en", "Change"), Label("et", "Muutus")] decimal Change,
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly Date);

[ContractName("production.cost-applied")]
[Label("et", "Tootmise kulu korrigeeritud")]
public sealed record ProductionCostApplied(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "From row"), Label("et", "Alates reast")] long FromVersion,
    [Label("en", "To row"), Label("et", "Kuni reani")] long ToVersion,
    [Label("en", "From notice"), Label("et", "Alates teatest")] long? FromNotice,
    [Label("en", "To notice"), Label("et", "Kuni teateni")] long? ToNotice,
    [Label("en", "Cost batch date"), Label("et", "Kulupaketi kuupäev")] DateOnly BatchDate,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string? DocumentNo,
    [Label("en", "Outputs"), Label("et", "Toodang")] IReadOnlyList<ProductionOutputChange> Outputs,
    [Label("en", "Abnormal loss"), Label("et", "Ebatavalised tootmiskaod")] decimal AbnormalLoss,
    IReadOnlyList<StockStreamRef> Dependants) : Event, ICostDependants
{
    /// <summary>The change of the reversal difference the batch posted to the cost difference account (#910).</summary>
    [Label("en", "Reversal difference"), Label("et", "Tühistamise kuluvahe")]
    public decimal ReversalDifference { get; init; }

    /// <summary>What the order has on the cost difference account after the batch.</summary>
    [Label("en", "Reversal difference posted"), Label("et", "Konteeritud tühistamise kuluvahe")]
    public decimal ReversalDifferencePosted { get; init; }

    /// <summary>What <see cref="ReversalDifference"/> comes from, for explain; empty when the batch posted none.</summary>
    [Label("en", "Reversed outputs"), Label("et", "Tühistatud toodang")]
    public IReadOnlyList<ProductionReversalCost> Reversals { get; init; } = [];
}

/// <summary>What a reversed output leaves on its order (docs/specs/manufacturing.md, "Reversal difference", #910).</summary>
/// <param name="DocumentNo">The reversed output posting.</param>
/// <param name="ItemNo">The output item.</param>
/// <param name="ReversedOn">The date of the reversal.</param>
/// <param name="Posted">The value the output was posted at.</param>
/// <param name="Actual">What the units the reversal took cost now.</param>
public sealed record ProductionReversalCost(
    [Label("en", "Posting no."), Label("et", "Kande nr")] string DocumentNo,
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Reversed on"), Label("et", "Tühistatud kuupäeval")] DateOnly ReversedOn,
    [Label("en", "Posted value"), Label("et", "Konteeritud väärtus")] decimal Posted,
    [Label("en", "Actual cost"), Label("et", "Tegelik kulu")] decimal Actual);

public sealed record VarianceAmount(
    [Label("en", "Type"), Label("et", "Liik")] VarianceType Type,
    [Label("en", "Amount"), Label("et", "Summa")] decimal Amount);

/// <summary>A co-product's variance of one type a settlement posted (erratum E37).</summary>
/// <param name="ItemNo">The co-product.</param>
/// <param name="Type">The variance type.</param>
/// <param name="Amount">The amount posted.</param>
public sealed record ItemVarianceAmount(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Type"), Label("et", "Liik")] VarianceType Type,
    [Label("en", "Amount"), Label("et", "Summa")] decimal Amount);

[ContractName("production.variances-settled")]
[Label("et", "Tootmise hälbed kantud")]
public sealed record ProductionVariancesSettled(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Month"), Label("et", "Kuu")] DateOnly Period,
    string Fingerprint,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string? DocumentNo,
    [Label("en", "Variances by type"), Label("et", "Hälbed liikide kaupa")] IReadOnlyList<VarianceAmount> Posted) : Event
{
    /// <summary>
    /// A co-product order's settlement (docs/specs/manufacturing.md MF130, erratum E37): what it posted per co-product and
    /// type, on that item's group's variance accounts; null on any other order and on settlements before M3 (one line per type).
    /// </summary>
    [Label("en", "Variances by item and type"), Label("et", "Hälbed kaupade ja liikide kaupa")]
    public IReadOnlyList<ItemVarianceAmount>? ItemDeltas { get; init; }

    /// <summary>What the variances were computed from, for explain (MF178): the outputs, the cost sheet and the operations.</summary>
    [Label("en", "Basis"), Label("et", "Alus")]
    public VarianceBasis? Basis { get; init; }
}

/// <summary>The basis of a variance settlement: the standard outputs, the cost version of the sheet and its operations.</summary>
/// <param name="Outputs">The documents of the standard outputs the variances come from.</param>
/// <param name="CostVersion">The cost version of the order's cost sheet, or null.</param>
/// <param name="Operations">Per operation of the sheet: actual hours and rates against the standard.</param>
public sealed record VarianceBasis(
    [Label("en", "Output postings"), Label("et", "Toodangu kanded")] IReadOnlyList<string> Outputs,
    [Label("en", "Cost version"), Label("et", "Kuluversioon")] string? CostVersion,
    [Label("en", "Operations"), Label("et", "Operatsioonid")] IReadOnlyList<VarianceOperationBasis> Operations);

/// <summary>An operation's actual hours and rates against the cost sheet's.</summary>
/// <param name="OperationNo">The operation.</param>
/// <param name="WorkCenterCode">The work center.</param>
/// <param name="LabourHours">The labour hours charged.</param>
/// <param name="LabourRate">The actual labour rate: labour charged ÷ labour hours.</param>
/// <param name="StandardLabourRate">The sheet's labour rate.</param>
/// <param name="MachineHours">The machine hours charged.</param>
/// <param name="MachineRate">The actual machine rate.</param>
/// <param name="StandardMachineRate">The sheet's machine rate.</param>
public sealed record VarianceOperationBasis(
    [Label("en", "Operation"), Label("et", "Operatsioon")] int OperationNo,
    [Label("en", "Work center"), Label("et", "Töökeskus")] string WorkCenterCode,
    [Label("en", "Labour hours"), Label("et", "Töötunnid")] decimal LabourHours,
    [Label("en", "Labour rate"), Label("et", "Tööjõu tunnihind")] decimal? LabourRate,
    [Label("en", "Standard labour rate"), Label("et", "Standardne tööjõu tunnihind")] decimal StandardLabourRate,
    [Label("en", "Machine hours"), Label("et", "Masinatöö tunnid")] decimal MachineHours,
    [Label("en", "Machine rate"), Label("et", "Masinatöö tunnihind")] decimal? MachineRate,
    [Label("en", "Standard machine rate"), Label("et", "Standardne masinatöö tunnihind")] decimal StandardMachineRate);

/// <summary>An order's share of the excess taken back by a fixed overhead settlement.</summary>
public sealed record FixedOverheadReduction(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Hours"), Label("et", "Tunnid")] decimal Hours,
    [Label("en", "Amount"), Label("et", "Summa")] decimal Amount);

/// <summary>
/// A reversal, in a later month, of fixed overhead hours posted in an earlier month (#623, decision 97): kept on the
/// reversal month's hours row apart from its own hours, per order and original month.
/// </summary>
/// <param name="OrderNo">The order.</param>
/// <param name="OriginalPeriod">The first day of the month of the reversed posting.</param>
/// <param name="Hours">The hours reversed (positive).</param>
/// <param name="Amount">The overhead reversed at the rule's rate (positive).</param>
public sealed record FixedOverheadCorrection(string OrderNo, DateOnly OriginalPeriod, decimal Hours, decimal Amount);

/// <summary>
/// What a settlement gives back of the original month's reduction for an order's corrected hours (#623, decision 97):
/// round(R × C / h_o) less what earlier months' settlements already returned for the same order and original month.
/// </summary>
/// <param name="OrderNo">The order.</param>
/// <param name="OriginalPeriod">The first day of the month whose reduction is returned.</param>
/// <param name="CorrectedHours">The settled month's corrected hours of that order and original month.</param>
/// <param name="Amount">The settled month's return.</param>
public sealed record FixedOverheadReturn(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Original month"), Label("et", "Algkuu")] DateOnly OriginalPeriod,
    [Label("en", "Corrected hours"), Label("et", "Korrigeeritud tunnid")] decimal CorrectedHours,
    [Label("en", "Amount"), Label("et", "Summa")] decimal Amount);

[ContractName("production.fixed-overhead-settled")]
[Label("et", "Püsiüldkulu tasandatud")]
public sealed record FixedOverheadSettled(
    [Label("en", "Overhead rule"), Label("et", "Üldkulu reegel")] string RuleCode,
    [Label("en", "Month"), Label("et", "Kuu")] DateOnly Period,
    [Label("en", "Hours"), Label("et", "Tunnid")] decimal Hours,
    [Label("en", "Normal capacity hours"), Label("et", "Normaalvõimsuse tunnid")] decimal NormalCapacityHours,
    [Label("en", "Actual fixed overhead"), Label("et", "Tegelikud püsiüldkulud")] decimal ActualFixedOverhead,
    [Label("en", "Capitalised"), Label("et", "Kapitaliseeritud")] decimal Absorbed,
    [Label("en", "Excess"), Label("et", "Ülejääk")] decimal Excess,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string? DocumentNo,
    [Label("en", "Reductions by order"), Label("et", "Vähendused tellimuste kaupa")] IReadOnlyList<FixedOverheadReduction> Reductions,
    [Label("en", "Returned reductions"), Label("et", "Tagastatud vähendused")] IReadOnlyList<FixedOverheadReturn>? Returns = null,
    [Label("en", "Absorption account"), Label("et", "Kapitaliseerimise konto")] string? AbsorptionAccount = null) : Event;

[ContractName("production.material-reserved")]
[Label("et", "Tootmise materjal reserveeritud")]
public sealed record ProductionMaterialReserved(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Component line"), Label("et", "Komponendi rida")] int ComponentLineNo,
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Shortage"), Label("et", "Puudujääk")] decimal Shortage) : Event
{
    /// <summary>
    /// The provider of <c>manufacturing.reserve-material</c> that decided the reservation when the company's binding names
    /// one other than <c>built-in</c> (docs/specs/reservation-due-date-numbering-rules.md decision 11); null for the
    /// built-in rule, when the rule was not asked, and on <c>production.reserve</c>.
    /// </summary>
    [Label("en", "Rule"), Label("et", "Reegel")]
    public string? Rule { get; init; }
}

[ContractName("production.reservation-released")]
[Label("et", "Tootmise reserveering vabastatud")]
public sealed record ProductionReservationReleased(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Component line"), Label("et", "Komponendi rida")] int ComponentLineNo) : Event;

// ---- states and rows -----------------------------------------------------------------------------------------------

/// <summary>production-order/{company}:{no}.</summary>
public sealed record ProductionOrderState(
    string No,
    string ItemNo,
    string LocationCode,
    ProductionOrderStatus Status,
    DateOnly StartDate,
    DateOnly? DueDate,
    decimal Quantity,
    ProductionSharing Sharing,
    string BomVersion,
    string? RoutingVersion,
    IReadOnlyList<ProductionComponent> Components,
    IReadOnlyList<ProductionOperation> Operations,
    IReadOnlyList<ProductionOutput> Outputs,
    CostSheet? CostSheet,
    DateOnly? LastDate,
    decimal OverOutputTolerancePercent)
{
    /// <summary>The manufacturing posting setup snapshot taken at release.</summary>
    public ManufacturingPostingSetupState? Setup { get; init; }

    /// <summary>The product posting group of the output item at release.</summary>
    public string? ProductGroup { get; init; }

    /// <summary>The production movement rows written so far (the last row's version).</summary>
    public long Movements { get; init; }

    /// <summary>True once any posting was made.</summary>
    public bool HasPostings { get; init; }

    /// <summary>The order's dimensions.</summary>
    public IReadOnlyList<DimensionValueRef>? Dimensions { get; init; }

    /// <summary>The last reported progress (equivalent units), or null.</summary>
    public decimal? Progress { get; init; }

    /// <summary>The posted values of cost lines that name no unit (for the provisional value of an output).</summary>
    public CostElements PostedShared { get; init; } = new();

    /// <summary>The posted values of cost lines per named unit.</summary>
    public IReadOnlyList<ProductionUnitPool> PostedUnits { get; init; } = [];

    /// <summary>The posted provisional values of actual-cost outputs so far, net of reversals.</summary>
    public decimal PostedOutputs { get; init; }

    /// <summary>The output weight posted so far, net of reversals (S_n for the next output's provisional value).</summary>
    public decimal PostedWeight { get; init; }

    /// <summary>The units output so far (lot or serial), with their quantity, for the unit pools.</summary>
    public IReadOnlyList<ProductionUnitPool> OutputUnits { get; init; } = [];

    /// <summary>The reservations made for the order's component lines.</summary>
    public IReadOnlyList<ProductionReservationLine> Reservations { get; init; } = [];

    /// <summary>The cost version whose cost sheet the release took (a standard item), or null.</summary>
    public string? CostVersion { get; init; }

    /// <summary>The BOM alternative the order uses; null means <c>1</c> (erratum E25).</summary>
    public string? BomAlternative { get; init; }

    /// <summary>A co-product order's number of batches (erratum E24), or null.</summary>
    public decimal? Batches { get; init; }

    /// <summary>The order's override of the BOM's allocation (erratum E24), or null.</summary>
    public BomAllocation? Allocation { get; init; }

    /// <summary>The fixed value of the by-product and returned outputs posted so far, net of reversals (M3): credited to the shared material pool.</summary>
    public decimal PostedByProducts { get; init; }

    /// <summary>The quantity and posted value consumed so far per component item, net of reversals (M3b: a returned output's unit value).</summary>
    public IReadOnlyList<ProductionItemTotal> PostedComponents { get; init; } = [];

    /// <summary>The quantity and posted value of the returned outputs so far per component item, net of reversals (M3b).</summary>
    public IReadOnlyList<ProductionItemTotal> PostedReturned { get; init; } = [];

    /// <summary>
    /// The lots planned for the component lines (docs/specs/planning.md P3): kept by a change that keeps a line's number
    /// and item, trimmed from the last backwards when its expected quantity falls, dropped when the line is removed or its
    /// item changes; release and reopen reserve them first. Empty for none.
    /// </summary>
    public IReadOnlyList<ProductionPlannedLot> PlannedLots { get; init; } = [];

    /// <summary>Display text naming where the order came from, e.g. <c>PLN-1/P-2</c> (P3); no read looks orders up by it.</summary>
    public string? SourceRef { get; init; }
}

/// <summary>A quantity and value per item.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Quantity">The quantity.</param>
/// <param name="Value">The value.</param>
public sealed record ProductionItemTotal(string ItemNo, decimal Quantity, decimal Value);

/// <summary>A reservation of an order's component line.</summary>
/// <param name="ComponentLineNo">The component line.</param>
/// <param name="Quantity">The quantity reserved.</param>
/// <param name="Shortage">What could not be reserved.</param>
/// <param name="Rule">The bound provider that reserved the line, from its last <c>production.material-reserved</c>; null when none (#626).</param>
public sealed record ProductionReservationLine(int ComponentLineNo, decimal Quantity, decimal Shortage, string? Rule = null);

/// <summary>
/// A journal line of a production posting other than inventory, kept on the posting so its reversal is exact. The amount
/// is in the accounting currency (a <see cref="Money"/> does not read back from a stored record).
/// </summary>
/// <param name="Account">The account.</param>
/// <param name="Amount">The amount in the accounting currency.</param>
/// <param name="Dimensions">The dimensions.</param>
/// <param name="Description">The description.</param>
/// <param name="CostObject">The production reference on a WIP line.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProductionEntryLine(string Account, decimal Amount, Dimensions Dimensions, string? Description, CostObjectRef? CostObject)
{
    /// <summary>The line as posted.</summary>
    public static ProductionEntryLine Of(JournalLine line) => new(line.Account, line.Amount.Amount, line.Dimensions, line.Description, line.CostObject);

    /// <summary>The line in <paramref name="currency"/>, with its amount times <paramref name="sign"/>.</summary>
    public JournalLine Line(Currency currency, decimal sign) =>
        new(Account, new Money(Amount * sign, currency), Dimensions, Description: Description, CostObject: CostObject);
}

/// <summary>production-posting/{company}:{no}.</summary>
public sealed record ProductionPostingState(string DocumentNo, string OrderNo, ProductionPostingKind Kind, DateOnly PostingDate, DateOnly? ReversedOn, IReadOnlyList<ProductionPostedLine> Lines)
{
    /// <summary>Where the lines moved stock.</summary>
    public IReadOnlyList<ProductionStockLine> Stock { get; init; } = [];

    /// <summary>The posting's journal lines other than inventory, reversed exactly by a reversal.</summary>
    public IReadOnlyList<ProductionEntryLine> Entry { get; init; } = [];

    /// <summary>The production movement row version the posting wrote.</summary>
    public long MovementVersion { get; init; }

    /// <summary>The fixed overhead rules and their hours (a time posting), for the monthly settlement.</summary>
    public IReadOnlyList<FixedOverheadHours> FixedHours { get; init; } = [];
}

/// <summary>production-movement/{company}:{order}:{version}: what production.adjust-cost reads.</summary>
[Label("en", "Production order movement"), Label("et", "Tootmistellimuse liikumine")]
public sealed record ProductionMovementRow(string OrderNo, long Version, ProductionMovementKind Kind, DateOnly PostingDate, string? DocumentNo, IReadOnlyList<ProductionPostedLine> Lines)
{
    /// <summary>The order's data the cost stream needs (release, change, progress, close and reopen rows).</summary>
    public ProductionMovementDetail? Detail { get; init; }

    /// <summary>A consumption's stock lines, per posted line, so notices find their cost line.</summary>
    public IReadOnlyList<StockLineRef?> StockLines { get; init; } = [];

    /// <summary>
    /// What each stock line of an output reversal took out of stock, per posted line, as far as the order's WIP carries it
    /// (erratum E18): a standard item's line has the reversed value, for its rounding is not the order's. Empty on other rows
    /// and on those written before #910.
    /// </summary>
    public IReadOnlyList<decimal> StockValues { get; init; } = [];

    /// <summary>The row a reversal row reverses, or 0.</summary>
    public long Reverses { get; init; }

    /// <summary>The kind of the posting a reversal row reverses.</summary>
    public ProductionPostingKind? ReversedKind { get; init; }
}

/// <summary>An output line as the production cost stream keeps it.</summary>
public sealed record ProductionOutputCost(
    [Label("en", "Production movement version"), Label("et", "Tootmisliikumise versioon")] long Version,
    [Label("en", "Posting line"), Label("et", "Kande rida")] int Line,
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serial number"), Label("et", "Seerianumber")] string? Serial,
    [Label("en", "Direct cost"), Label("et", "Otsekulu")] CostElements Direct,
    [Label("en", "Shared cost"), Label("et", "Jagatud kulu")] CostElements Shared,
    [Label("en", "Attributed to output"), Label("et", "Toodangule jaotatud")] CostElements Attributed,
    [Label("en", "Recognised"), Label("et", "Kajastatud")] decimal Recognised,
    [Label("en", "Standard cost"), Label("et", "Standardkulu")] CostElements? StandardCredit,
    [Label("en", "Variances by type"), Label("et", "Hälbed liikide kaupa")] IReadOnlyList<VarianceAmount> Variances,
    bool Frozen,
    [Label("en", "Reversed"), Label("et", "Tühistatud")] bool Reversed)
{
    /// <summary>The stock line the output put into stock, so its differences reach the output's layer.</summary>
    [Label("en", "Stock movement line"), Label("et", "Laoliikumise rida")]
    public StockLineRef? Stock { get; init; }

    /// <summary>The value the output posted (its provisional value, or standard).</summary>
    [Label("en", "Posted value"), Label("et", "Konteeritud väärtus")]
    public decimal Posted { get; init; }

    /// <summary>The output's posting date.</summary>
    [Label("en", "Date"), Label("et", "Kuupäev")]
    public DateOnly? Date { get; init; }

    /// <summary>The date its posting was reversed, or null.</summary>
    [Label("en", "Reversed on"), Label("et", "Tühistatud kuupäeval")]
    public DateOnly? ReversedOn { get; init; }

    /// <summary>A cycle output (M3b): kept at its fixed value, which only the cycle settlement changes.</summary>
    [Label("en", "Cycle output"), Label("et", "Tsükli väljund")]
    public bool Cycle { get; init; }

    /// <summary>
    /// What the units its reversal took cost beyond the value it was posted at, as of the last batch (#910); 0 for an output
    /// that is not reversed, for a cycle or standard output, and when the order is closed with no good output (all of it is
    /// abnormal loss then, erratum E1).
    /// </summary>
    [Label("en", "Reversal difference"), Label("et", "Tühistamise kuluvahe")]
    public decimal ReversalDifference { get; init; }
}

/// <summary>The cost pool of one named unit.</summary>
public sealed record ProductionUnitPool(
    [Label("en", "Unit"), Label("et", "Ühik")] ProductionUnit Unit,
    [Label("en", "Cost per unit"), Label("et", "Ühiku kulu")] CostElements Pool);

/// <summary>production-cost-row/{company}:{orderNo}, written only by production.adjust-cost.</summary>
[Label("en", "Production order cost"), Label("et", "Tootmistellimuse kulu")]
public sealed record ProductionCostState(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Last movement costed"), Label("et", "Viimane arvestatud liikumine")] long Position,
    [Label("en", "Last notice costed"), Label("et", "Viimane arvestatud teade")] long NoticesApplied,
    [Label("en", "Shared cost"), Label("et", "Jagatud kulu")] CostElements SharedPool,
    [Label("en", "Cost by unit"), Label("et", "Kulu ühikute kaupa")] IReadOnlyList<ProductionUnitPool> UnitPools,
    [Label("en", "Outputs"), Label("et", "Toodang")] IReadOnlyList<ProductionOutputCost> Outputs,
    [Label("en", "Charged"), Label("et", "Kantud kulu")] decimal Charged,
    [Label("en", "Abnormal loss"), Label("et", "Ebatavalised tootmiskaod")] decimal AbnormalLoss,
    [Label("en", "Progress"), Label("et", "Valmidusaste")] decimal Progress,
    [Label("en", "Closed"), Label("et", "Suletud")] bool Closed)
{
    /// <summary>The cost lines and their current actual values.</summary>
    [Label("en", "Lines"), Label("et", "Read")]
    public IReadOnlyList<ProductionCostLine> Lines { get; init; } = [];

    /// <summary>The latest order data from the movement rows.</summary>
    [Label("en", "Order details"), Label("et", "Tellimuse andmed")]
    public ProductionMovementDetail? Detail { get; init; }

    /// <summary>The date of the last processed row or notice.</summary>
    [Label("en", "Last date"), Label("et", "Viimane kuupäev")]
    public DateOnly? LastDate { get; init; }

    /// <summary>Per month, the last row and notice processed with dates in it (the fingerprints).</summary>
    [Label("en", "Months"), Label("et", "Kuud")]
    public IReadOnlyList<ProductionPeriodMark> Marks { get; init; } = [];

    /// <summary>The date of the close row while the order is closed; null when open.</summary>
    [Label("en", "Closed on"), Label("et", "Suletud kuupäeval")]
    public DateOnly? ClosedOn { get; init; }

    /// <summary>The progress reports, oldest first.</summary>
    [Label("en", "Progress reported"), Label("et", "Teatatud valmidusastmed")]
    public IReadOnlyList<DatedProgress> Progresses { get; init; } = [];

    /// <summary>The reversal difference posted to the cost difference account; 0 while the order is open (#910).</summary>
    [Label("en", "Reversal difference posted"), Label("et", "Konteeritud tühistamise kuluvahe")]
    public decimal ReversalDifferencePosted { get; init; }
}

// ---- reads: ProductionWebContracts.cs (docs/specs/production-web.md) ------------------------------------------------


/// <summary>
/// The production read names. Record entities follow the kernel's entity rule (lowercase letters, digits and '-'), so
/// the spec's <c>production.order</c> and <c>production.posting</c> records are <c>production-order</c> and
/// <c>production-posting</c>.
/// </summary>
public static class ProductionReadNames
{
    public const string Order = "production-order";
    public const string OrderList = "production.order-list";
    public const string Posting = "production-posting";
    public const string PostingList = "production.posting-list";
    public const string Wip = "production.wip";
    public const string UnitCosts = "production.unit-costs";
    public const string Variances = "production.variances";
    public const string Absorption = "production.absorption";
    public const string WipReconciliation = "production.wip-reconciliation";
    public const string FixedOverheadActual = "production.fixed-overhead-actual";

    /// <summary>The subcontract operations of released orders not yet on a purchase order line (MF148, erratum E49).</summary>
    public const string SubcontractProposals = "production.subcontract-proposals";
}

public static class ProductionNumberSeries
{
    public const string Order = "MO";
    public const string Posting = "MP";

    /// <summary>The document kind of a production order in <c>numbering.series</c> (docs/specs/reservation-due-date-numbering-rules.md Model §3).</summary>
    public const string OrderKind = "production.order";

    /// <summary>The document kind of a production posting in <c>numbering.series</c>.</summary>
    public const string PostingKind = "production.posting";
}

/// <summary>The streams and rows of production orders. Keys are {company:D}:{parts}.</summary>
public static class ProductionStreams
{
    /// <summary>
    /// The list index of open component lines over <see cref="OrderCategory"/> (docs/specs/planning.md, "Changes to other
    /// specs"): one entry per component line of a draft or released order with expected − consumed &gt; 0, partition
    /// <see cref="OpenLinePartition"/> of the line's item and location, by start date, order no., line.
    /// </summary>
    public const string OpenComponentIndex = "manufacturing.production-open-components";

    /// <summary>
    /// The list index of open output lines over <see cref="OrderCategory"/>: one entry per output line of a draft or
    /// released order with planned − output &gt; 0, partition <see cref="OpenLinePartition"/> of the output's item and the
    /// order's location, by due date (else start date), order no., line.
    /// </summary>
    public const string OpenOutputIndex = "manufacturing.production-open-outputs";

    /// <summary>The partition of <see cref="OpenComponentIndex"/> and <see cref="OpenOutputIndex"/>: <c>{company:D}|{item}|{location}</c>.</summary>
    /// <param name="company">The company partition (<c>{company:D}</c>).</param>
    /// <param name="itemNo">The item.</param>
    /// <param name="locationCode">The location.</param>
    public static string OpenLinePartition(string company, string itemNo, string locationCode) => company + "|" + itemNo + "|" + locationCode;

    public const string OrderCategory = "manufacturing.production-order";
    public const string PostingCategory = "manufacturing.production-posting";
    /// <summary>
    /// The production cost rows: an event stream per order (<see cref="ProductionCostRowChanged"/>, #515 E87). Read through
    /// <see cref="ProductionCostRows"/>, which falls back to the row an order saved before #515 under <see cref="LegacyCostCategory"/>.
    /// </summary>
    public const string CostCategory = "manufacturing.production-cost-row";

    /// <summary>
    /// The production cost rows saved before #515 as versioned records (docs/adr/0038-internal-records.md). Read-only: nothing
    /// writes them any more; an order's first costing batch after the upgrade starts its event stream with the whole row.
    /// </summary>
    public const string LegacyCostCategory = "manufacturing.production-cost";
    public const string MovementCategory = "manufacturing.production-movement";
    public const string PendingCategory = "manufacturing.production-pending";
    public const string VariancePendingCategory = "manufacturing.production-variance-pending";

    public static StreamId Order(CompanyId company, string orderNo) => StreamId.For(OrderCategory, $"{company.Value:D}:{orderNo}");

    public static StreamId Posting(CompanyId company, string documentNo) => StreamId.For(PostingCategory, $"{company.Value:D}:{documentNo}");

    public static StreamId Cost(CompanyId company, string orderNo) => StreamId.For(CostCategory, $"{company.Value:D}:{orderNo}");

    /// <summary>The order's production cost row saved before #515 (<see cref="LegacyCostCategory"/>).</summary>
    public static StreamId LegacyCost(CompanyId company, string orderNo) => StreamId.For(LegacyCostCategory, $"{company.Value:D}:{orderNo}");

    public static StreamId Movement(CompanyId company, string orderNo, long version) => StreamId.For(MovementCategory, $"{company.Value:D}:{orderNo}:{version}");

    public static StreamId Pending(CompanyId company, string orderNo) => StreamId.For(PendingCategory, $"{company.Value:D}:{orderNo}");

    public static StreamId VariancePending(CompanyId company, string orderNo) => StreamId.For(VariancePendingCategory, $"{company.Value:D}:{orderNo}");
}
