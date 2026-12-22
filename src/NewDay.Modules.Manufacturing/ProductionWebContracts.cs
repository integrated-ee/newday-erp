using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

#pragma warning disable CS1591 // The read contracts are documented on the type; their members are self-describing and labelled.

// The read contracts of production orders in the web (docs/specs/production-web.md): the production-order and
// production-posting records, the lists' rows and their en/et labels and option labels.

/// <summary>A component line of the production-order record, named as <c>production.change-order</c>'s component lines.</summary>
public sealed record ProductionOrderComponentView(
    [Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Expected"), Label("et", "Oodatav"), Scale(6)] decimal ExpectedQuantity,
    [Label("en", "Consumed"), Label("et", "Kulutatud"), Scale(6)] decimal ConsumedQuantity,
    [Label("en", "Open"), Label("et", "Kulutamata"), Scale(6)] decimal OpenQuantity,
    [Label("en", "Reserved"), Label("et", "Reserveeritud"), Scale(6)] decimal Reserved,
    [Label("en", "Shortage"), Label("et", "Puudujääk"), Scale(6)] decimal Shortage,
    [Label("en", "Value"), Label("et", "Väärtus"), Money] decimal Value,
    [Label("en", "Unplanned"), Label("et", "Plaaniväline")] bool Unplanned,
    [Label("en", "Reserved by rule"), Label("et", "Reserveeris reegel"), Hidden] string? ReservedByRule = null);

/// <summary>An operation of the production-order record, named as <c>production.change-order</c>'s operations.</summary>
public sealed record ProductionOrderOperationView(
    [Label("en", "Operation"), Label("et", "Operatsioon")] int OperationNo,
    [Label("en", "Work center"), Label("et", "Töökeskus"), Reference(ManufacturingReadNames.WorkCenter)] string WorkCenterCode,
    [Label("en", "Expected hours"), Label("et", "Oodatavad tunnid"), Scale(6)] decimal ExpectedHours,
    [Label("en", "Actual hours"), Label("et", "Tegelikud tunnid"), Scale(6)] decimal ActualHours,
    [Label("en", "Crew size"), Label("et", "Meeskonna suurus"), Scale(6)] decimal CrewSize,
    [Label("en", "Subcontract price"), Label("et", "Allhanke hind"), Scale(6)] decimal? SubcontractPrice);

/// <summary>An output line of the production-order record.</summary>
public sealed record ProductionOrderOutputView(
    [Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Role"), Label("et", "Roll"),
     Option("main", "en", "Main product"), Option("main", "et", "Põhitoode"),
     Option("co-product", "en", "Co-product"), Option("co-product", "et", "Ühistoode"),
     Option("by-product", "en", "By-product"), Option("by-product", "et", "Kõrvalsaadus"),
     Option("returned", "en", "Returned component"), Option("returned", "et", "Tagastatav komponent")] string Role,
    [Label("en", "Planned quantity"), Label("et", "Plaanitud kogus"), Scale(6)] decimal PlannedQuantity,
    [Label("en", "Output"), Label("et", "Toodetud"), Scale(6)] decimal OutputQuantity);

/// <summary>A cost element's charge, what the outputs carry of it and the rest (the production-order record).</summary>
public sealed record ProductionCostElementView(
    [Label("en", "Element"), Label("et", "Element"),
     Option("material", "en", "Material"), Option("material", "et", "Materjal"),
     Option("material-overhead", "en", "Material overhead"), Option("material-overhead", "et", "Materjali üldkulu"),
     Option("labour", "en", "Labour"), Option("labour", "et", "Tööjõud"),
     Option("machine", "en", "Machine"), Option("machine", "et", "Masinatöö"),
     Option("manufacturing-overhead", "en", "Manufacturing overhead"), Option("manufacturing-overhead", "et", "Tootmise üldkulu"),
     Option("subcontracting", "en", "Subcontracting"), Option("subcontracting", "et", "Allhange")] CostElement Element,
    [Label("en", "Charged"), Label("et", "Kantud kulu"), Money] decimal Charged,
    [Label("en", "Attributed to output"), Label("et", "Toodangule jaotatud"), Money] decimal Attributed,
    [Label("en", "Remaining"), Label("et", "Jääk"), Money] decimal Remaining);

/// <summary>A variance type's cumulative amount, settled and unsettled part (a standard order's record).</summary>
public sealed record ProductionVarianceView(
    [Label("en", "Type"), Label("et", "Liik"),
     Option("material-usage", "en", "Material usage"), Option("material-usage", "et", "Materjali kasutuse hälve"),
     Option("material-cost", "en", "Material cost"), Option("material-cost", "et", "Materjali hinna hälve"),
     Option("labour-rate", "en", "Labour rate"), Option("labour-rate", "et", "Tööjõu määra hälve"),
     Option("labour-efficiency", "en", "Labour efficiency"), Option("labour-efficiency", "et", "Tööjõu efektiivsuse hälve"),
     Option("machine-rate", "en", "Machine rate"), Option("machine-rate", "et", "Masinatöö määra hälve"),
     Option("machine-efficiency", "en", "Machine efficiency"), Option("machine-efficiency", "et", "Masinatöö efektiivsuse hälve"),
     Option("overhead", "en", "Overhead"), Option("overhead", "et", "Üldkulude hälve"),
     Option("subcontracting", "en", "Subcontracting"), Option("subcontracting", "et", "Allhanke hälve")] VarianceType Type,
    [Label("en", "Amount"), Label("et", "Summa"), Money] decimal Amount,
    [Label("en", "Settled"), Label("et", "Arveldatud"), Money] decimal Settled,
    [Label("en", "Unsettled"), Label("et", "Arveldamata"), Money] decimal Unsettled);

/// <summary>An item, lot and serial that went into or came out of an order, net of reversals.</summary>
public sealed record ProductionGenealogyEntry(
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serial number"), Label("et", "Seerianumber")] string? Serial,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity);

/// <summary>A line of <c>production.post-consumption</c> the record prefills: an open planned component line.</summary>
public sealed record ProductionConsumptionPrefill(int ComponentLineNo, decimal Quantity, string LocationCode, string? Lot);

/// <summary>A line of <c>production.post-time</c> the record prefills: an internal operation's remaining hours.</summary>
public sealed record ProductionTimePrefill(int OperationNo, decimal Hours);

/// <summary>A line of <c>production.post-output</c> the record prefills: an output line's remaining planned quantity.</summary>
public sealed record ProductionOutputPrefill(int OutputLineNo, decimal Quantity);

/// <summary>
/// The production-order record (id = order no.; docs/specs/production-web.md, "The production order record"). The hidden
/// flags and prefill members drive the record's actions; the flags are computed by the handlers' own predicates.
/// </summary>
[Label("en", "Production order"), Label("et", "Tootmistellimus")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProductionOrderView(
    [Label("en", "Order no."), Label("et", "Tellimuse nr")] string No,
    [Label("en", "Status"), Label("et", "Olek"),
     Option("draft", "en", "Draft"), Option("draft", "et", "Mustand"),
     Option("released", "en", "Released"), Option("released", "et", "Vabastatud"),
     Option("closed", "en", "Closed"), Option("closed", "et", "Suletud"),
     Option("cancelled", "en", "Cancelled"), Option("cancelled", "et", "Tühistatud")] ProductionOrderStatus Status,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal? Quantity,
    [Label("en", "Output"), Label("et", "Toodetud"), Scale(6)] decimal? OutputQuantity,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly StartDate,
    [Label("en", "Due date"), Label("et", "Tähtaeg")] DateOnly? DueDate,
    [Label("en", "Source"), Label("et", "Allikas")] string? SourceRef,
    [Label("en", "Cost sharing"), Label("et", "Kulu jagamine"),
     Option("planned", "en", "Planned share"), Option("planned", "et", "Plaanitud osa"),
     Option("equivalent-units", "en", "Equivalent units"), Option("equivalent-units", "et", "Ekvivalentühikud")] ProductionSharing Sharing,
    [Label("en", "Progress"), Label("et", "Valmidusaste"), Scale(6)] decimal? Progress,
    [Label("en", "BOM version"), Label("et", "Koosluse versioon")] string BomVersion,
    [Label("en", "Routing version"), Label("et", "Marsruudi versioon")] string? RoutingVersion,
    [Label("en", "Cost version"), Label("et", "Kuluversioon")] string? CostVersion,
    [Label("en", "Standard cost"), Label("et", "Standardkulu"), Scale(6)] decimal? StandardCost,
    [Label("en", "Charged"), Label("et", "Kantud kulu"), Money] decimal Charged,
    [Label("en", "Cleared from WIP"), Label("et", "Lõpetamata toodangust maha kantud"), Money] decimal Attributed,
    [Label("en", "Work in progress"), Label("et", "Lõpetamata toodang"), Money] decimal Wip,
    [Label("en", "Abnormal loss"), Label("et", "Ebatavalised tootmiskaod"), Money] decimal AbnormalLoss,
    [Label("en", "Reversal difference"), Label("et", "Tühistamise kuluvahe"), Money] decimal ReversalDifference,
    [Label("en", "Unsettled variance"), Label("et", "Arveldamata hälve"), Money] decimal? UnsettledVariance,
    [Label("en", "Cost pending"), Label("et", "Kulu ootel")] bool CostPending,
    [Label("en", "Variances to settle from"), Label("et", "Hälbed arveldamata alates")] DateOnly? VariancesUnsettledFrom,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef> Dimensions,
    [Label("en", "Components"), Label("et", "Komponendid")] IReadOnlyList<ProductionOrderComponentView> Components,
    [Label("en", "Planned lots"), Label("et", "Plaanitud partiid")] IReadOnlyList<ProductionPlannedLot> PlannedLots,
    [Label("en", "Operations"), Label("et", "Operatsioonid")] IReadOnlyList<ProductionOrderOperationView> Operations,
    [Label("en", "Outputs"), Label("et", "Toodang")] IReadOnlyList<ProductionOrderOutputView> Outputs,
    [Label("en", "Cost by element"), Label("et", "Kulu elementide kaupa")] IReadOnlyList<ProductionCostElementView> CostByElement,
    [Label("en", "Variances by type"), Label("et", "Hälbed liikide kaupa")] IReadOnlyList<ProductionVarianceView> Variances,
    [Label("en", "Consumed lots and serials"), Label("et", "Kulutatud partiid ja seerianumbrid")] IReadOnlyList<ProductionGenealogyEntry> Inputs,
    [Label("en", "Produced lots and serials"), Label("et", "Toodetud partiid ja seerianumbrid")] IReadOnlyList<ProductionGenealogyEntry> Produced,
    [Hidden, Warnings, Label("en", "Warnings"), Label("et", "Hoiatused")] IReadOnlyList<TypedError> Warnings,
    [Hidden] string CanChange,
    [Hidden] string CanCancel,
    [Hidden] string CanReportProgress,
    [Hidden] string CanUpdateCost,
    [Hidden] string HasReservations,
    [Hidden] IReadOnlyList<ProductionConsumptionPrefill> ConsumptionLines,
    [Hidden] IReadOnlyList<ProductionTimePrefill> TimeLines,
    [Hidden] IReadOnlyList<ProductionOutputPrefill> OutputLines,
    [Hidden] decimal? ProgressPrefill,
    [Hidden] long? NextFromVersion,
    [Hidden] CostNoticeRun? NextSources);

/// <summary>A row of production.order-list (docs/specs/production-web.md, "The lists").</summary>
[Label("en", "Production orders"), Label("et", "Tootmistellimused")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProductionOrderListRow(
    [Hidden] string Id,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Searchable, Sortable(SortOrder.Descending)] string OrderNo,
    [Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = InventoryReadNames.Item), Searchable] string ItemNo,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string? Description,
    [Label("en", "Location"), Label("et", "Ladu"), Filter(Lookup = InventoryReadNames.Location)] string LocationCode,
    [Label("en", "Status"), Label("et", "Olek"), Filter,
     Option("draft", "en", "Draft"), Option("draft", "et", "Mustand"),
     Option("released", "en", "Released"), Option("released", "et", "Vabastatud"),
     Option("closed", "en", "Closed"), Option("closed", "et", "Suletud"),
     Option("cancelled", "en", "Cancelled"), Option("cancelled", "et", "Tühistatud")] ProductionOrderStatus Status,
    [Label("en", "Start date"), Label("et", "Alguskuupäev"), RangeFilter] DateOnly StartDate,
    [Label("en", "Due date"), Label("et", "Tähtaeg")] DateOnly? DueDate,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Output"), Label("et", "Toodetud"), Scale(6)] decimal OutputQuantity);

/// <summary>A row of production.posting-list: a production posting (series MP) with its value as posted.</summary>
[Label("en", "Production postings"), Label("et", "Tootmiskanded")]
public sealed record ProductionPostingListRow(
    [Hidden] string Id,
    [Label("en", "Posting no."), Label("et", "Kande nr"), Searchable] string No,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), RangeFilter, Sortable(SortOrder.Descending)] DateOnly PostingDate,
    [Label("en", "Kind"), Label("et", "Liik"), Filter,
     Option("consumption", "en", "Consumption"), Option("consumption", "et", "Materjalikulu"),
     Option("time", "en", "Time"), Option("time", "et", "Tööaeg"),
     Option("output", "en", "Output"), Option("output", "et", "Toodang")] ProductionPostingKind Kind,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Filter(Lookup = ProductionReadNames.Order), Searchable] string OrderNo,
    [Label("en", "Value"), Label("et", "Väärtus"), Money] decimal Value,
    [Label("en", "Reversed"), Label("et", "Tühistatud"), Filter] bool Reversed,
    [Hidden, Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = InventoryReadNames.Item)] string? ItemNo = null);

/// <summary>A line of the production-posting record, as posted.</summary>
public sealed record ProductionPostingLineView(
    [Label("en", "Line"), Label("et", "Rida")] int Line,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string? ItemNo,
    [Label("en", "Order line"), Label("et", "Tellimuse rida")] int? OrderLine,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Hours"), Label("et", "Tunnid"), Scale(6)] decimal Hours,
    [Label("en", "Labour hours"), Label("et", "Töötunnid"), Scale(6)] decimal LabourHours,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] IReadOnlyList<string> Serials,
    [Label("en", "For unit"), Label("et", "Ühikule")] string? ForUnit,
    [Label("en", "Value"), Label("et", "Väärtus"), Money] decimal Value);

/// <summary>The production-posting record (id = MP no.).</summary>
[Label("en", "Production posting"), Label("et", "Tootmiskanne")]
public sealed record ProductionPostingView(
    [Label("en", "Posting no."), Label("et", "Kande nr")] string No,
    [Label("en", "Status"), Label("et", "Olek"),
     Option("posted", "en", "Posted"), Option("posted", "et", "Konteeritud"),
     Option("reversed", "en", "Reversed"), Option("reversed", "et", "Tühistatud")] string Status,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "Kind"), Label("et", "Liik"),
     Option("consumption", "en", "Consumption"), Option("consumption", "et", "Materjalikulu"),
     Option("time", "en", "Time"), Option("time", "et", "Tööaeg"),
     Option("output", "en", "Output"), Option("output", "et", "Toodang")] ProductionPostingKind Kind,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Reversed on"), Label("et", "Tühistatud kuupäeval")] DateOnly? ReversedOn,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<ProductionPostingLineView> Lines,
    [Hidden] string OrderOpen);

/// <summary>A row of production.wip: an order's WIP from its cost stream (open orders unless <c>closed=true</c>).</summary>
[Label("en", "Work in progress"), Label("et", "Lõpetamata toodang")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProductionWipRow(
    [Hidden] string Id,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Searchable, Filter] string OrderNo,
    [Label("en", "Item"), Label("et", "Kaup"), Searchable] string ItemNo,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description,
    [Label("en", "Status"), Label("et", "Olek"),
     Option("draft", "en", "Draft"), Option("draft", "et", "Mustand"),
     Option("released", "en", "Released"), Option("released", "et", "Vabastatud"),
     Option("closed", "en", "Closed"), Option("closed", "et", "Suletud"),
     Option("cancelled", "en", "Cancelled"), Option("cancelled", "et", "Tühistatud")] ProductionOrderStatus Status,
    [Label("en", "Charged"), Label("et", "Kantud kulu"), Money] decimal Charged,
    [Label("en", "Cleared from WIP"), Label("et", "Lõpetamata toodangust maha kantud"), Money] decimal Attributed,
    [Label("en", "Work in progress"), Label("et", "Lõpetamata toodang"), Money] decimal Wip,
    [Label("en", "Reversal difference"), Label("et", "Tühistamise kuluvahe"), Money] decimal ReversalDifference,
    [Label("en", "Cost pending"), Label("et", "Kulu ootel")] bool CostPending,
    [Hidden, Label("en", "Closed orders"), Label("et", "Suletud tellimused"), Filter] bool? Closed = null);

/// <summary>A row of production.unit-costs: an output unit's cost (one order, <c>orderNo</c> required).</summary>
[Label("en", "Unit costs"), Label("et", "Ühikute omahind")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProductionUnitCostRow(
    [Hidden] string Id,
    [Hidden, Label("en", "Production order"), Label("et", "Tootmistellimus"), Filter] string OrderNo,
    [Hidden] long Version,
    [Hidden] int Line,
    [Label("en", "Posting no."), Label("et", "Kande nr")] string DocumentNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly? PostingDate,
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serial number"), Label("et", "Seerianumber")] string? Serial,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Direct cost"), Label("et", "Otsekulu"), Money] decimal Direct,
    [Label("en", "Shared cost"), Label("et", "Jagatud kulu"), Money] decimal Shared,
    [Label("en", "Actual cost"), Label("et", "Tegelik omahind"), Money] decimal Attributed,
    [Label("en", "Standard"), Label("et", "Standard"), Money] decimal? Standard,
    [Label("en", "Variance"), Label("et", "Hälve"), Money] decimal? Variance,
    [Hidden] IReadOnlyList<VarianceAmount>? Variances,
    [Label("en", "Recognised"), Label("et", "Kajastatud"), Money] decimal Recognised,
    [Label("en", "Reversal difference"), Label("et", "Tühistamise kuluvahe"), Money] decimal? ReversalDifference,
    [Label("en", "Reversed on"), Label("et", "Tühistatud kuupäeval")] DateOnly? ReversedOn,
    [Label("en", "On hand"), Label("et", "Laos")] bool OnHand,
    [Label("en", "Shipment"), Label("et", "Lähetus"), Link("shipmentEntity", "shipmentNo")] string? ShipmentNo,
    [Hidden] string? ShipmentEntity,
    [Label("en", "Customer"), Label("et", "Klient")] string? CustomerName,
    [Hidden] Guid? CustomerId);

/// <summary>Fixed overhead return in one month grouped by the original month whose reduction is returned (#646).</summary>
public sealed record FixedOverheadAbsorptionReturn(
    [Label("en", "Original month"), Label("et", "Algkuu")] DateOnly OriginalPeriod,
    [Label("en", "Corrected hours"), Label("et", "Korrigeeritud tunnid"), Scale(6)] decimal CorrectedHours,
    [Label("en", "Returned amount"), Label("et", "Tagastatud summa"), Money] decimal Amount);

/// <summary>
/// A row of production.absorption: per month and work center, and per month and fixed overhead rule with its volume
/// variance, corrections, returns and settlement state.
/// </summary>
[Label("en", "Absorption"), Label("et", "Kapitaliseerimine")]
public sealed record ProductionAbsorptionRow(
    [Hidden] string Id,
    [Label("en", "Month"), Label("et", "Kuu"), RangeFilter] DateOnly Period,
    [Label("en", "Work center"), Label("et", "Töökeskus"), Filter(Lookup = ManufacturingReadNames.WorkCenter)] string? WorkCenterCode,
    [Label("en", "Overhead rule"), Label("et", "Üldkulu reegel"), Filter(Lookup = ManufacturingListNames.OverheadRule)] string? RuleCode,
    [Label("en", "Hours"), Label("et", "Tunnid"), Scale(6)] decimal Hours,
    [Label("en", "Labour"), Label("et", "Tööjõud"), Money] decimal Labour,
    [Label("en", "Machine"), Label("et", "Masinatöö"), Money] decimal Machine,
    [Label("en", "Overhead"), Label("et", "Üldkulu"), Money] decimal Overhead,
    [Label("en", "Normal capacity (h)"), Label("et", "Normaalvõimsus (h)"), Scale(6)] decimal? NormalCapacityHours,
    [Label("en", "Actual fixed overhead"), Label("et", "Tegelikud püsiüldkulud"), Money] decimal? ActualFixedOverhead,
    [Label("en", "Volume variance"), Label("et", "Mahuhälve"), Money] decimal? VolumeVariance,
    [Label("en", "Settlement"), Label("et", "Arveldus"),
     Option("not-settled", "en", "Not settled"), Option("not-settled", "et", "Arveldamata"),
     Option("settled", "en", "Settled"), Option("settled", "et", "Arveldatud"),
     Option("stale", "en", "Stale"), Option("stale", "et", "Aegunud"),
     Option("actual-changed", "en", "Actual changed"), Option("actual-changed", "et", "Tegelik muutunud")] string? Settlement,
    [Hidden, Warnings, Label("en", "Warnings"), Label("et", "Hoiatused")] IReadOnlyList<TypedError>? Warnings,
    [Label("en", "Corrected hours"), Label("et", "Korrigeeritud tunnid"), Scale(6)] decimal? CorrectedHours = null,
    [Label("en", "Corrected overhead"), Label("et", "Korrigeeritud üldkulu"), Money] decimal? CorrectedOverhead = null,
    [Label("en", "Returned reduction"), Label("et", "Tagastatud vähendus"), Money] decimal? ReturnedReduction = null,
    [Hidden, Label("en", "Returns"), Label("et", "Tagastused")] IReadOnlyList<FixedOverheadAbsorptionReturn>? Returns = null);

/// <summary>A row of production.wip-reconciliation: an order's WIP in the ledger against its cost stream.</summary>
[Label("en", "WIP reconciliation"), Label("et", "Lõpetamata toodangu võrdlus")]
public sealed record WipReconciliationRow(
    [Hidden] string Id,
    [Label("en", "Order no."), Label("et", "Tellimuse nr"), Searchable, Filter] string OrderNo,
    [Label("en", "WIP in the ledger"), Label("et", "Pearaamatu lõpetamata toodang"), Money] decimal LedgerWip,
    [Label("en", "Charged"), Label("et", "Kantud kulu"), Money] decimal Charged,
    [Label("en", "Cleared from WIP"), Label("et", "Lõpetamata toodangust maha kantud"), Money] decimal Attributed,
    [Label("en", "Difference"), Label("et", "Vahe"), Money] decimal Difference,
    [Hidden, Label("en", "Differences only"), Label("et", "Ainult vahed"), Filter] bool? DifferenceOnly = null);

/// <summary>
/// Per-account figures in <see cref="WipReconciliationSummary"/> (#538): total WIP account balance from the O(1)
/// balance source, Σ referenced ledger WIP (lines with a cost object), the unreferenced difference, and the explain
/// target filtered to lines without a cost object.
/// </summary>
public sealed record WipReconciliationAccountSummary(
    string Account,
    decimal AccountBalance,
    decimal ReferencedLedgerWip,
    decimal UnreferencedDifference,
    ExplainTarget ExplainUnreferenced);

/// <summary>
/// Summary returned alongside <c>production.wip-reconciliation</c> (#538): compares the WIP accounts' ledger balance
/// with Σ referenced ledger WIP so lines without a production reference (e.g. manual journals) cannot hide behind zero
/// per-order differences.
/// </summary>
public sealed record WipReconciliationSummary(
    decimal AccountBalance,
    decimal ReferencedLedgerWip,
    decimal UnreferencedDifference,
    IReadOnlyList<WipReconciliationAccountSummary> Accounts,
    IReadOnlyList<TypedError> Warnings);

/// <summary>A row of production.fixed-overhead-actual: an expense account's net movement in the month.</summary>
[Label("en", "Actual fixed overhead"), Label("et", "Tegelikud püsiüldkulud")]
public sealed record FixedOverheadActualRow(
    [Hidden] string Id,
    [Label("en", "Overhead rule"), Label("et", "Üldkulu reegel"), Filter] string RuleCode,
    [Label("en", "Month"), Label("et", "Kuu"), Filter] DateOnly Period,
    [Label("en", "Account"), Label("et", "Konto")] string Account,
    [Label("en", "Amount"), Label("et", "Summa"), Money] decimal Amount,
    [Label("en", "Settled"), Label("et", "Arveldatud"), Money] decimal? Settled);

/// <summary>The production lookups (docs/specs/production-web.md, "Lookups").</summary>
public static class ProductionLookupNames
{
    public const string ComponentLine = "production-component-line";
    public const string Operation = "production-operation";
    public const string OutputLine = "production-output-line";
    public const string ComponentLot = "production-component-lot";
}
