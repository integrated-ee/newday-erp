using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using NewDay.Kernel;

namespace NewDay.Modules.Planning;

/// <summary>The scopes of the module (spec "Module").</summary>
public static class PlanningScopes
{
    /// <summary>The item parameters, sourcing and (P2) cut patterns.</summary>
    public const string Setup = "planning.setup";

    /// <summary>Saving and discarding proposal sets (P3).</summary>
    public const string Propose = "planning.propose";

    /// <summary>Accepting proposal sets (P3).</summary>
    public const string Approve = "planning.approve";
}

/// <summary>The read names of P1.</summary>
public static class PlanningReadNames
{
    /// <summary><c>planning.requirements</c>: one row per demand (spec "Result").</summary>
    public const string Requirements = "planning.requirements";

    /// <summary><c>planning.proposals</c>: one row per proposal, in id order.</summary>
    public const string Proposals = "planning.proposals";

    /// <summary><c>planning.plan</c>: one row, the plan's header (erratum PE13).</summary>
    public const string Plan = "planning.plan";

    /// <summary>The list of item planning parameters (the current version of each record).</summary>
    public const string ItemParameterList = "planning.item-parameter-list";

    /// <summary>The list of sourcing versions, one row per version.</summary>
    public const string SourcingList = "planning.sourcing-list";

    /// <summary>The record entity of item planning parameters.</summary>
    public const string ItemParameters = "planning-item";

    /// <summary>The record entity of a sourcing.</summary>
    public const string Sourcing = "planning-sourcing";

    /// <summary>The list of cut patterns (P2): the current version of each record.</summary>
    public const string CutPatternList = "planning.cut-pattern-list";

    /// <summary>The record entity of a cut pattern (P2).</summary>
    public const string CutPattern = "planning-cut-pattern";

    /// <summary>The list of proposal sets (P3), newest first.</summary>
    public const string ProposalSetList = "planning.proposal-set-list";

    /// <summary>The record entity of a proposal set (P3); its id is the set id.</summary>
    public const string ProposalSet = "planning-proposal-set";

    /// <summary>The asynchronous read model of an acceptance's created orders (P3), keyed by the follow-up command id.</summary>
    public const string AcceptedOrders = "planning.accepted-orders";
}

/// <summary>The streams (records) of P1.</summary>
public static class PlanningStreams
{
    /// <summary>The category of item planning parameter records: <c>planning-item/{company:D}:{item}:{location}</c>.</summary>
    public const string ItemCategory = "planning-item";

    /// <summary>The category of sourcing records: <c>planning-sourcing/{company:D}:{item}:{vendor:D}</c>.</summary>
    public const string SourcingCategory = "planning-sourcing";

    /// <summary>The item planning parameters of an item at a location.</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The item.</param>
    /// <param name="locationCode">The location.</param>
    public static StreamId Item(CompanyId company, string itemNo, string locationCode) =>
        StreamId.For(ItemCategory, company.Value.ToString("D") + ":" + itemNo + ":" + locationCode);

    /// <summary>The sourcing of an item from a vendor.</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The item.</param>
    /// <param name="vendorId">The vendor.</param>
    public static StreamId Sourcing(CompanyId company, string itemNo, Guid vendorId) =>
        StreamId.For(SourcingCategory, company.Value.ToString("D") + ":" + itemNo + ":" + vendorId.ToString("D"));

    /// <summary>The category of cut pattern records (P2): <c>planning-cut-pattern/{company:D}:{item}:{alternative}</c>.</summary>
    public const string CutPatternCategory = "planning-cut-pattern";

    /// <summary>The cut pattern of an item's BOM alternative (P2).</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The planned item.</param>
    /// <param name="alternative">The BOM alternative.</param>
    public static StreamId CutPattern(CompanyId company, string itemNo, string alternative) =>
        StreamId.For(CutPatternCategory, CutPatternPrefix(company, itemNo) + alternative);

    /// <summary>The key prefix of every cut pattern of an item (<c>{company:D}:{item}:</c>).</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The planned item.</param>
    public static string CutPatternPrefix(CompanyId company, string itemNo) => company.Value.ToString("D") + ":" + itemNo + ":";

    /// <summary>The category of the cut pattern directory (P3): one row per company listing its cut pattern keys.</summary>
    public const string CutPatternDirectoryCategory = "planning.cut-pattern-directory";

    /// <summary>The cut pattern directory of a company (P3): the keys of every cut pattern saved there.</summary>
    /// <param name="company">The company.</param>
    public static StreamId CutPatternDirectory(CompanyId company) => StreamId.For(CutPatternDirectoryCategory, company.Value.ToString("D"));

    /// <summary>The category of proposal sets (P3): <c>planning-proposal-set/{company:D}:{setId}</c>.</summary>
    public const string ProposalSetCategory = "planning-proposal-set";

    /// <summary>The category of a location's acceptance stream (P3): <c>planning-acceptance/{company:D}:{location}</c>.</summary>
    public const string AcceptanceCategory = "planning-acceptance";

    /// <summary>A proposal set (P3).</summary>
    /// <param name="company">The company.</param>
    /// <param name="setId">The set id.</param>
    public static StreamId ProposalSet(CompanyId company, string setId) => StreamId.For(ProposalSetCategory, company.Value.ToString("D") + ":" + setId);

    /// <summary>The acceptance stream of a location (P3): one event per accepted set, so acceptances there serialise.</summary>
    /// <param name="company">The company.</param>
    /// <param name="locationCode">The location.</param>
    public static StreamId Acceptance(CompanyId company, string locationCode) => StreamId.For(AcceptanceCategory, company.Value.ToString("D") + ":" + locationCode);

    /// <summary>
    /// C1 (#610, #680): the category of the synchronous rows that record the orders an acceptance created,
    /// <c>planning.acceptance-orders/{company:D}:{sha256(setNo)}</c> (<see cref="AcceptanceOrders"/>).
    /// The set number is hashed with SHA-256 so free-text <c>sourceRef</c> values on hand-made orders never enter stream
    /// keys, advisory locks or audit reads.
    /// </summary>
    public const string AcceptanceOrdersCategory = "planning.acceptance-orders";

    /// <summary>C1: the row of the orders the acceptance of set number <paramref name="setNo"/> created.</summary>
    /// <param name="company">The company.</param>
    /// <param name="setNo">The set's number (<c>PLN-n</c>).</param>
    public static StreamId AcceptanceOrders(CompanyId company, string setNo) =>
        StreamId.For(AcceptanceOrdersCategory, AcceptanceOrdersKey(company.Value.ToString("D"), setNo));

    /// <summary>The hashed row key <c>{company:D}:{sha256(setNo)}</c> of <see cref="AcceptanceOrdersCategory"/> (#680).</summary>
    /// <param name="companyPart">The company id in <c>D</c> format.</param>
    /// <param name="setNo">The set number (or free-text prefix from an order's <c>sourceRef</c>).</param>
    internal static string AcceptanceOrdersKey(string companyPart, string setNo) =>
        companyPart + ":" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(setNo)));

    /// <summary>The company part of a stream key (<c>{company:D}:…</c>).</summary>
    /// <param name="stream">The stream.</param>
    internal static string CompanyPart(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? stream.Key : stream.Key[..colon];
    }
}

/// <summary>How an item is replenished (wire values <c>purchase</c>, <c>production</c>, <c>none</c>).</summary>
public enum PlanningReplenishment
{
    /// <summary>Purchased from the best sourcing.</summary>
    Purchase,
    /// <summary>Produced with the default BOM alternative.</summary>
    Production,
    /// <summary>Not replenished by planning.</summary>
    None,
}

/// <summary>
/// <c>planning.set-item-parameters</c> (scope <c>planning.setup</c>): writes <c>planning-item/{company}:{item}:{location}</c> as a
/// new version (a record, <c>Decision.Save</c>; no event, no entry). <paramref name="Replenishment"/> null means the
/// default: <c>production</c> when the item has a certified BOM, else <c>purchase</c>. <paramref name="JoinDraftOrders"/>
/// (C1, #610) lets a requirement raise a draft order a planning acceptance created instead of proposing a new one.
/// </summary>
[ContractName("planning.set-item-parameters")]
[Label("en", "Set planning parameters")]
[Label("et", "Määra planeerimise parameetrid")]
public sealed record SetItemPlanningParameters(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference("item")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu"), Reference("location")] string LocationCode,
    [Label("en", "Replenishment"), Label("et", "Täiendamine"), Option("purchase", "en", "Purchase"), Option("purchase", "et", "Ost"), Option("production", "en", "Production"), Option("production", "et", "Tootmine"), Option("none", "en", "None"), Option("none", "et", "Puudub")] PlanningReplenishment? Replenishment = null,
    [Label("en", "Lead time (days)"), Label("et", "Tarneaeg (päeva)")] int LeadTimeDays = 0,
    [Label("en", "Safety stock"), Label("et", "Kindlustusvaru")] decimal SafetyStock = 0m,
    [Label("en", "Minimum quantity"), Label("et", "Minimaalne kogus")] decimal MinimumQuantity = 0m,
    [Label("en", "Order multiple"), Label("et", "Tellimuse kordsus")] decimal OrderMultiple = 0m,
    [Label("en", "Batching window (days)"), Label("et", "Koondamise aken (päeva)")] int BatchWindowDays = 0,
    [Label("en", "Nominal length"), Label("et", "Nominaalpikkus")] decimal? NominalLength = null,
    [Label("en", "Nominal width (mm)"), Label("et", "Nominaallaius (mm)")] decimal? NominalWidth = null,
    [Label("en", "Remnant below length"), Label("et", "Jääk alla pikkuse")] decimal? RemnantLength = null,
    [Label("en", "Change draft orders"), Label("et", "Muuda mustandtellimusi")] bool JoinDraftOrders = false) : Command(CommandId);

/// <summary>
/// <c>planning.set-sourcing</c> (scope <c>planning.setup</c>): appends a version to
/// <c>planning-sourcing/{company}:{item}:{vendor}</c> (a record whose state lists every version, oldest first).
/// </summary>
[ContractName("planning.set-sourcing")]
[ConsequenceClass(ConsequenceClass.Price)]
[Label("en", "Set sourcing")]
[Label("et", "Määra hankeallikas")]
public sealed record SetSourcing(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference("item")] string ItemNo,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference("vendor")] Guid VendorId,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Unit price"), Label("et", "Ühiku hind")] decimal UnitPrice,
    [Label("en", "Currency"), Label("et", "Valuuta"), Reference("currency")] string Currency,
    [Label("en", "Lead time (days)"), Label("et", "Tarneaeg (päeva)")] int LeadTimeDays = 0,
    [Label("en", "Minimum quantity"), Label("et", "Minimaalne kogus")] decimal MinimumQuantity = 0m,
    [Label("en", "Order multiple"), Label("et", "Tellimuse kordsus")] decimal OrderMultiple = 0m,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked = false) : Command(CommandId);

/// <summary>The state of a <c>planning-item</c> record (each save is a version; earlier versions are kept).</summary>
[Label("en", "Planning parameters"), Label("et", "Planeerimise parameetrid")]
public sealed record ItemPlanningParametersState(
    string ItemNo,
    string LocationCode,
    PlanningReplenishment? Replenishment,
    int LeadTimeDays,
    decimal SafetyStock,
    decimal MinimumQuantity,
    decimal OrderMultiple,
    int BatchWindowDays,
    decimal? NominalLength,
    decimal? NominalWidth,
    decimal? RemnantLength,
    bool JoinDraftOrders = false);

/// <summary>One version of a sourcing.</summary>
public sealed record SourcingVersion(
    DateOnly ValidFrom,
    decimal UnitPrice,
    string Currency,
    int LeadTimeDays,
    decimal MinimumQuantity,
    decimal OrderMultiple,
    bool Blocked);

/// <summary>The state of a <c>planning-sourcing</c> record: every version, by <c>validFrom</c> ascending.</summary>
[Label("en", "Sourcing"), Label("et", "Hankeallikas")]
public sealed record SourcingState(string ItemNo, Guid VendorId, IReadOnlyList<SourcingVersion> Versions);

/// <summary>A row of <c>planning.item-parameter-list</c> (filters <c>itemNo</c>, <c>locationCode</c>): the current version of a record.</summary>
[Label("en", "Planning parameters")]
[Label("et", "Planeerimise parameetrid")]
public sealed record ItemPlanningParameterListRow(
    [Hidden, Label("en", "Id"), Label("et", "Tunnus")] string Id,
    [Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = "item")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu"), Filter(Lookup = "location")] string LocationCode,
    [Label("en", "Replenishment"), Label("et", "Täiendamine"), Option("purchase", "en", "Purchase"), Option("purchase", "et", "Ost"), Option("production", "en", "Production"), Option("production", "et", "Tootmine"), Option("none", "en", "None"), Option("none", "et", "Puudub")] PlanningReplenishment? Replenishment,
    [Label("en", "Lead time (days)"), Label("et", "Tarneaeg (päeva)")] int LeadTimeDays,
    [Label("en", "Safety stock"), Label("et", "Kindlustusvaru")] decimal SafetyStock,
    [Label("en", "Minimum quantity"), Label("et", "Minimaalne kogus")] decimal MinimumQuantity,
    [Label("en", "Order multiple"), Label("et", "Tellimuse kordsus")] decimal OrderMultiple,
    [Label("en", "Batching window (days)"), Label("et", "Koondamise aken (päeva)")] int BatchWindowDays,
    [Label("en", "Nominal length"), Label("et", "Nominaalpikkus")] decimal? NominalLength,
    [Label("en", "Nominal width (mm)"), Label("et", "Nominaallaius (mm)")] decimal? NominalWidth,
    [Label("en", "Remnant below length"), Label("et", "Jääk alla pikkuse")] decimal? RemnantLength,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Change draft orders"), Label("et", "Muuda mustandtellimusi")] bool JoinDraftOrders = false);

/// <summary>A row of <c>planning.sourcing-list</c> (filters <c>itemNo</c>, <c>vendorId</c>): one version of a sourcing, with the vendor's name.</summary>
[Label("en", "Sourcing")]
[Label("et", "Hankeallikad")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SourcingListRow(
    [Hidden, Label("en", "Id"), Label("et", "Tunnus")] string Id,
    [Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = "item")] string ItemNo,
    [Hidden, Label("en", "Vendor"), Label("et", "Hankija"), Filter(Lookup = "vendor")] Guid VendorId,
    [Label("en", "Vendor"), Label("et", "Hankija")] string VendorName,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Unit price"), Label("et", "Ühiku hind")] decimal UnitPrice,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Lead time (days)"), Label("et", "Tarneaeg (päeva)")] int LeadTimeDays,
    [Label("en", "Minimum quantity"), Label("et", "Minimaalne kogus")] decimal MinimumQuantity,
    [Label("en", "Order multiple"), Label("et", "Tellimuse kordsus")] decimal OrderMultiple,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked);

/// <summary>
/// The parameters of a plan read: <c>planning.requirements</c> and <c>planning.proposals</c> take them as
/// <c>?locationCode&amp;itemNo=A,B&amp;asOf=yyyy-MM-dd&amp;horizonDays</c> (itemNo comma-separated, 1–20 items).
/// </summary>
/// <param name="LocationCode">The location planned.</param>
/// <param name="ItemNos">The top items, 1–20.</param>
/// <param name="AsOf">The planning date; null for <see cref="ReadScope.Today"/>.</param>
/// <param name="HorizonDays">1–366; null for 90.</param>
public sealed record PlanRequest(string LocationCode, IReadOnlyList<string> ItemNos, DateOnly? AsOf = null, int? HorizonDays = null);

/// <summary>
/// The whole plan of a scope, computed once (O(scope), decision 14): the header, every requirement row (in the order
/// level, item number, demand order) and every proposal (in id order). The queries page over it.
/// </summary>
/// <param name="Header">The response header (spec "Result"; erratum PE1).</param>
/// <param name="Requirements">The rows of <c>planning.requirements</c>.</param>
/// <param name="Proposals">The rows of <c>planning.proposals</c>.</param>
public sealed record PlanResult(PlanHeader Header, IReadOnlyList<RequirementRow> Requirements, IReadOnlyList<ProposalRow> Proposals);

/// <summary>The header of a plan.</summary>
/// <param name="AsOf">The planning date used (echoed, also when it defaulted to today).</param>
/// <param name="HorizonEnd"><c>asOf + horizonDays</c>.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Scope">The scope items with their levels, in planning order.</param>
/// <param name="Warnings">The plan's warnings (<c>planning.partial-scope</c>, …), list args comma-joined (erratum PE2).</param>
/// <param name="Basis">Lowercase hex SHA-256 (64 characters) of the read's canonical parameters, the planner version and every state read.</param>
public sealed record PlanHeader(DateOnly AsOf, DateOnly HorizonEnd, string LocationCode, IReadOnlyList<PlanScopeItem> Scope, IReadOnlyList<TypedError> Warnings, string Basis);

/// <summary>An item of the scope.</summary>
public sealed record PlanScopeItem(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "BOM level"), Label("et", "Koosluse tase")] int Level);

/// <summary>A demand's kind (rank 1–4; wire <c>production-component</c>, <c>sales-line</c>, <c>planned-component</c>, <c>safety-stock</c>).</summary>
public enum RequirementKind
{
    /// <summary>A component line of a draft or released production order (rank 1).</summary>
    ProductionComponent,
    /// <summary>A line of a released sales order (rank 2).</summary>
    SalesLine,
    /// <summary>An input of a proposal of the plan (rank 3).</summary>
    PlannedComponent,
    /// <summary>The item's safety stock (rank 4).</summary>
    SafetyStock,
}

/// <summary>A requirement's status, the worst that applies (wire <c>covered</c>, <c>late</c>, <c>proposed</c>, <c>uncovered</c>).</summary>
public enum CoverageStatus
{
    /// <summary>Covered in full, on time, by reservations, stock or incoming orders.</summary>
    Covered,
    /// <summary>Covered, but part of it arrives after the date.</summary>
    Late,
    /// <summary>Part of it is covered by a proposal.</summary>
    Proposed,
    /// <summary>Part of it is not covered.</summary>
    Uncovered,
}

/// <summary>Where a part of the coverage comes from (wire <c>reserved</c>, <c>stock</c>, <c>incoming</c>, <c>proposed</c>).</summary>
public enum CoverageSource
{
    /// <summary>Reserved for it.</summary>
    Reserved,
    /// <summary>From stock on hand.</summary>
    Stock,
    /// <summary>From an open purchase or production order.</summary>
    Incoming,
    /// <summary>From a proposal of the plan.</summary>
    Proposed,
}

/// <summary>
/// One row of <c>planning.requirements</c>: one demand. reserved + stock + incoming + proposed + uncovered = quantity, and
/// the coverage parts of each source add up to that source's column. Filters: <c>itemNo</c> (several, required),
/// <c>locationCode</c> (required), <c>asOf</c> and <c>horizonDays</c>.
/// </summary>
[Label("en", "Material requirements")]
[Label("et", "Materjalivajadus")]
public sealed record RequirementRow(
    [Hidden, Label("en", "Id"), Label("et", "Tunnus")] string Id,
    [Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = "item", Multiple = true, Required = true)] string ItemNo,
    [Label("en", "BOM level"), Label("et", "Koosluse tase")] int Level,
    [Label("en", "Kind"), Label("et", "Liik"),
        Option("production-component", "en", "Production component"), Option("production-component", "et", "Tootmise komponent"),
        Option("sales-line", "en", "Sales order line"), Option("sales-line", "et", "Müügitellimuse rida"),
        Option("planned-component", "en", "Planned component"), Option("planned-component", "et", "Planeeritud komponent"),
        Option("safety-stock", "en", "Safety stock"), Option("safety-stock", "et", "Kindlustusvaru")] RequirementKind Kind,
    [Label("en", "Document"), Label("et", "Dokument")] string? Document,
    [Label("en", "Needed on"), Label("et", "Vajalik kuupäeval")] DateOnly Date,
    [Label("en", "Past due"), Label("et", "Tähtaeg möödas")] bool PastDue,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Reserved"), Label("et", "Reserveeritud")] decimal Reserved,
    [Label("en", "From stock"), Label("et", "Laost")] decimal Stock,
    [Label("en", "Incoming"), Label("et", "Saabuv")] decimal Incoming,
    [Label("en", "Proposed"), Label("et", "Ettepanekuga")] decimal Proposed,
    [Label("en", "Uncovered"), Label("et", "Katmata")] decimal Uncovered,
    [Label("en", "Status"), Label("et", "Olek"),
        Option("covered", "en", "Covered"), Option("covered", "et", "Kaetud"),
        Option("late", "en", "Late"), Option("late", "et", "Hilineb"),
        Option("proposed", "en", "Proposed"), Option("proposed", "et", "Ettepanekuga"),
        Option("uncovered", "en", "Uncovered"), Option("uncovered", "et", "Katmata")] CoverageStatus Status,
    [Label("en", "Coverage"), Label("et", "Katmine")] IReadOnlyList<CoveragePart> Coverage,
    [Hidden, Label("en", "Location"), Label("et", "Ladu"), Filter(Lookup = "location", Required = true)] string LocationCode,
    [Label("en", "Planning date"), Label("et", "Planeerimise kuupäev"), Filter] DateOnly AsOf,
    [Hidden, Label("en", "Horizon (days)"), Label("et", "Horisont (päeva)"), Filter] int HorizonDays,
    [Hidden, Label("en", "Plan basis"), Label("et", "Plaani alus")] string Basis);

/// <summary>
/// One part of a requirement's coverage. A reserved or stock part names its lot or serials; an incoming part the order
/// (<c>PO-2</c>, <c>MO-1</c>) and line and its date; a proposed part the proposal (<c>P-2</c>) and its due date.
/// </summary>
public sealed record CoveragePart(
    [Label("en", "Source"), Label("et", "Allikas"),
        Option("reserved", "en", "Reserved"), Option("reserved", "et", "Reserveeritud"),
        Option("stock", "en", "From stock"), Option("stock", "et", "Laost"),
        Option("incoming", "en", "Incoming"), Option("incoming", "et", "Saabuv"),
        Option("proposed", "en", "Proposed"), Option("proposed", "et", "Ettepanekuga")] CoverageSource Source,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serials"), Label("et", "Seerianumbrid")] IReadOnlyList<string>? Serials,
    [Label("en", "Order"), Label("et", "Tellimus")] string? OrderNo,
    [Label("en", "Line"), Label("et", "Rida")] int? LineNo,
    [Label("en", "Proposal"), Label("et", "Ettepanek")] string? ProposalId,
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly? Date,
    [Label("en", "Late"), Label("et", "Hilineb")] bool Late,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Lot class"), Label("et", "Partii klass"),
        Option("remnant", "en", "Remnant"), Option("remnant", "et", "Jääk"),
        Option("opened", "en", "Opened coil"), Option("opened", "et", "Avatud rull"),
        Option("new", "en", "New coil"), Option("new", "et", "Uus rull"),
        Option("incoming", "en", "Incoming"), Option("incoming", "et", "Saabuv"),
        Option("purchase", "en", "Planned supply"), Option("purchase", "et", "Planeeritud varu")] LotClass? Class = null,
    [Label("en", "Planned lot"), Label("et", "Plaanitud partii")] bool PlannedLot = false);

/// <summary>
/// The class of a cut step's candidate coil (P2, decision 8; wire <c>remnant</c>, <c>opened</c>, <c>new</c>, <c>incoming</c>,
/// <c>purchase</c>): it orders the candidates of the cut step and nothing else.
/// </summary>
public enum LotClass
{
    /// <summary>Rank 1: shorter than the remnant length, or narrower than the nominal width.</summary>
    Remnant,
    /// <summary>Rank 2: not a remnant, and shorter than its received length.</summary>
    Opened,
    /// <summary>Rank 3: not a remnant, at its received length.</summary>
    New,
    /// <summary>Rank 4: a virtual coil of an open receipt.</summary>
    Incoming,
    /// <summary>Rank 5: a virtual coil of supply the plan proposes, a purchase or a production proposal (label "Planned supply"; wire <c>purchase</c>).</summary>
    Purchase,
}

/// <summary>
/// One cut of a cut proposal (P2, erratum PE23): one source (a lot, a receipt line or a purchase proposal), its batches
/// summed over the source's virtual coils, the length used and left, the end piece, and the areas (m², 3 decimals) and
/// percentages (2 decimals) of the cut.
/// </summary>
public sealed record ProposalCut(
    [Label("en", "Source"), Label("et", "Allikas")] string Source,
    [Label("en", "Lot class"), Label("et", "Partii klass"),
        Option("remnant", "en", "Remnant"), Option("remnant", "et", "Jääk"),
        Option("opened", "en", "Opened coil"), Option("opened", "et", "Avatud rull"),
        Option("new", "en", "New coil"), Option("new", "et", "Uus rull"),
        Option("incoming", "en", "Incoming"), Option("incoming", "et", "Saabuv"),
        Option("purchase", "en", "Planned supply"), Option("purchase", "et", "Planeeritud varu")] LotClass Class,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Order"), Label("et", "Tellimus")] string? OrderNo,
    [Label("en", "Line"), Label("et", "Rida")] int? LineNo,
    [Label("en", "Proposal"), Label("et", "Ettepanek")] string? ProposalId,
    [Label("en", "Batches"), Label("et", "Partiide arv")] decimal Batches,
    [Label("en", "Length used"), Label("et", "Kasutatud pikkus")] decimal LengthUsed,
    [Label("en", "Length left"), Label("et", "Järelejäänud pikkus")] decimal LengthLeft,
    [Label("en", "End piece"), Label("et", "Otstükk")] bool? EndPiece,
    [Label("en", "Input area (m²)"), Label("et", "Sisendi pindala (m²)")] decimal InputArea,
    [Label("en", "Item area (m²)"), Label("et", "Toote pindala (m²)")] decimal ItemArea,
    [Label("en", "Other outputs (m²)"), Label("et", "Muud väljundid (m²)")] decimal OtherArea,
    [Label("en", "Width scrap (m²)"), Label("et", "Servajääk (m²)")] decimal ScrapArea,
    [Label("en", "Yield %"), Label("et", "Väljatulek %")] decimal YieldPercent,
    [Label("en", "Scrap %"), Label("et", "Jääk %")] decimal ScrapPercent);

/// <summary>Pieces of another item that a cut proposal makes and no requirement takes (P2, decision 10).</summary>
public sealed record ExcessPiece(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Pieces"), Label("et", "Tükid")] decimal Count);

/// <summary>A proposal's kind (wire <c>production</c>, <c>purchase</c>).</summary>
public enum ProposalKind
{
    /// <summary>A production order to propose.</summary>
    Production,
    /// <summary>A purchase order to propose.</summary>
    Purchase,
}

/// <summary>
/// One row of <c>planning.proposals</c>. quantity = Σ pegging + excess. A production proposal has
/// <see cref="StartDate"/> and <see cref="Alternative"/> (and <see cref="Batches"/> for a co-product BOM); a purchase
/// proposal has <see cref="OrderDate"/> and, when a sourcing was chosen, the vendor, currency and unit price. A change
/// proposal (C1, #610) raises a draft order an acceptance created: it names <see cref="ChangesOrder"/> (and
/// <see cref="ChangesLine"/> for a purchase), <see cref="OrderVersion"/> and <see cref="QuantityBefore"/>, its quantity is
/// the new total (quantity = quantityBefore + Σ pegging + excess) and its dates, vendor and price are the order's. The four
/// members are null on every other proposal and then not written.
/// </summary>
[Label("en", "Planned orders")]
[Label("et", "Planeeritud tellimused")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProposalRow(
    [Label("en", "Proposal"), Label("et", "Ettepanek")] string Id,
    [Label("en", "Kind"), Label("et", "Liik"),
        Option("production", "en", "Production"), Option("production", "et", "Tootmine"),
        Option("purchase", "en", "Purchase"), Option("purchase", "et", "Ost")] ProposalKind Kind,
    [Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = "item", Multiple = true, Required = true)] string ItemNo,
    [Label("en", "BOM alternative"), Label("et", "Koosluse alternatiiv")] string? Alternative,
    [Hidden, Label("en", "Vendor"), Label("et", "Hankija")] Guid? VendorId,
    [Label("en", "Vendor"), Label("et", "Hankija")] string? VendorName,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency,
    [Label("en", "Unit price"), Label("et", "Ühiku hind")] decimal? UnitPrice,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Batches"), Label("et", "Partiide arv")] decimal? Batches,
    [Label("en", "Excess"), Label("et", "Ülejääk")] decimal Excess,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly? StartDate,
    [Label("en", "Order date"), Label("et", "Tellimuse kuupäev")] DateOnly? OrderDate,
    [Label("en", "Due date"), Label("et", "Tähtaeg")] DateOnly DueDate,
    [Label("en", "Late"), Label("et", "Hilineb")] bool Late,
    [Label("en", "For demand"), Label("et", "Vajaduse jaoks")] IReadOnlyList<ProposalPegging> Pegging,
    [Label("en", "Excess pieces"), Label("et", "Üleliigsed tükid")] IReadOnlyList<ExcessPiece> ExcessPieces,
    [Label("en", "Cuts"), Label("et", "Lõiked")] IReadOnlyList<ProposalCut> Cuts,
    [Label("en", "Material"), Label("et", "Materjal")] decimal? MaterialCost,
    [Label("en", "By-products"), Label("et", "Kõrvalsaadused")] decimal? ByProductValue,
    [Label("en", "Operations"), Label("et", "Operatsioonid")] decimal? OperationCost,
    [Label("en", "Total cost"), Label("et", "Kogukulu")] decimal? TotalCost,
    [Label("en", "Cost per unit"), Label("et", "Ühiku kulu")] decimal? CostPerUnit,
    [Hidden, Label("en", "Location"), Label("et", "Ladu"), Filter(Lookup = "location", Required = true)] string LocationCode,
    [Label("en", "Planning date"), Label("et", "Planeerimise kuupäev"), Filter] DateOnly AsOf,
    [Hidden, Label("en", "Horizon (days)"), Label("et", "Horisont (päeva)"), Filter] int HorizonDays,
    [Hidden, Label("en", "Plan basis"), Label("et", "Plaani alus")] string Basis,
    [Label("en", "Changes order"), Label("et", "Muudab tellimust")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChangesOrder = null,
    [Label("en", "Order line"), Label("et", "Tellimuse rida")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ChangesLine = null,
    [Label("en", "Order version"), Label("et", "Tellimuse versioon")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? OrderVersion = null,
    [Label("en", "Quantity before"), Label("et", "Kogus enne")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? QuantityBefore = null);

/// <summary>
/// The one row of <c>planning.plan</c> (erratum PE13): the plan's header, under the same filters, refusals and read bounds
/// as <c>planning.requirements</c>. It equals <see cref="PlanResult.Header"/> of the same read, with the plan's status.
/// </summary>
[Label("en", "Plan")]
[Label("et", "Plaan")]
public sealed record PlanRow(
    [Hidden, Label("en", "Id"), Label("et", "Tunnus")] string Id,
    [Hidden, Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = "item", Multiple = true, Required = true)] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu"), Filter(Lookup = "location", Required = true)] string LocationCode,
    [Label("en", "Planning date"), Label("et", "Planeerimise kuupäev"), Filter] DateOnly AsOf,
    [Label("en", "Horizon (days)"), Label("et", "Horisont (päeva)"), Filter] int HorizonDays,
    [Label("en", "Horizon end"), Label("et", "Horisondi lõpp")] DateOnly HorizonEnd,
    [Label("en", "Plan scope"), Label("et", "Plaani ulatus")] IReadOnlyList<PlanScopeItem> Scope,
    [Label("en", "Status"), Label("et", "Olek"),
        Option("covered", "en", "Covered"), Option("covered", "et", "Kaetud"),
        Option("late", "en", "Late"), Option("late", "et", "Hilineb"),
        Option("proposed", "en", "Proposed"), Option("proposed", "et", "Ettepanekuga"),
        Option("uncovered", "en", "Uncovered"), Option("uncovered", "et", "Katmata")] CoverageStatus Status,
    [Label("en", "Warnings"), Label("et", "Hoiatused")] IReadOnlyList<PlanWarning> Warnings,
    [Hidden, Label("en", "Plan basis"), Label("et", "Plaani alus")] string Basis);

/// <summary>A warning of <c>planning.plan</c>: the header warning's code, field and args (list args comma-joined, erratum PE2).</summary>
public sealed record PlanWarning(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Field"), Label("et", "Väli")] string? Field,
    [Label("en", "Details"), Label("et", "Üksikasjad")] IReadOnlyDictionary<string, string> Args);

/// <summary>A demand a proposal serves: the document (<c>SO-1/1</c>, <c>P-1/1</c>; null for safety stock) and the quantity.</summary>
public sealed record ProposalPegging(
    [Label("en", "Document"), Label("et", "Dokument")] string? Document,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity);

/// <summary>
/// <c>planning.set-cut-pattern</c> (scope <c>planning.setup</c>; docs/specs/planning.md "Planning records", P2): writes
/// <c>planning-cut-pattern/{company:D}:{item}:{alternative}</c> as a new version. The BOM alternative's latest certified
/// version that is not closed must be a co-product BOM with exactly one input, a lot-tracked length item with the width
/// attribute (<c>planning.pattern-input-invalid</c>, arg <c>reason</c> <c>kind</c>, <c>inputs</c>, <c>not-length</c> or
/// <c>no-width</c>); every piece item an output of that version and the planned item one of the pieces
/// (<c>planning.pattern-output-unknown</c>); widths &gt; 0 with 3 decimals and counts ≥ 1
/// (<c>planning.parameter-invalid</c>). Reads no date.
/// </summary>
[ContractName("planning.set-cut-pattern")]
[Label("en", "Set cutting pattern")]
[Label("et", "Määra lõikemuster")]
public sealed record SetCutPattern(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference("item")] string ItemNo,
    [Label("en", "BOM alternative"), Label("et", "Koosluse alternatiiv")] string Alternative,
    [Label("en", "Pieces"), Label("et", "Tükid")] IReadOnlyList<CutPatternPiece> Pieces,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked = false) : Command(CommandId);

/// <summary>A piece across the coil: an output item of the BOM version, its width in mm (3 decimals, &gt; 0) and how many across (≥ 1).</summary>
public sealed record CutPatternPiece(
    [Label("en", "Item"), Label("et", "Kaup"), Reference("item")] string ItemNo,
    [Label("en", "Width (mm)"), Label("et", "Laius (mm)")] decimal Width,
    [Label("en", "Pieces across"), Label("et", "Tükke laiuses")] int Count);

/// <summary>
/// The state of a <c>planning-cut-pattern</c> record (P2): the pieces, the used width u = Σ width × count, and the input
/// item, piece length ℓ (the input's quantity per batch) and BOM version code of the version it was checked against
/// (erratum PE26). Blocking or unblocking is a new version.
/// </summary>
[Label("en", "Cutting pattern"), Label("et", "Lõikemuster")]
public sealed record CutPatternState(
    string ItemNo,
    string Alternative,
    IReadOnlyList<CutPatternPiece> Pieces,
    bool Blocked,
    decimal UsedWidth,
    decimal PieceLength,
    string InputItemNo,
    string VersionCode);

/// <summary>A row of <c>planning.cut-pattern-list</c> (filter <c>itemNo</c>): the current version of a cut pattern.</summary>
[Label("en", "Cutting patterns")]
[Label("et", "Lõikemustrid")]
public sealed record CutPatternListRow(
    [Hidden, Label("en", "Id"), Label("et", "Tunnus")] string Id,
    [Label("en", "Item"), Label("et", "Kaup"), Filter(Lookup = "item")] string ItemNo,
    [Label("en", "BOM alternative"), Label("et", "Koosluse alternatiiv")] string Alternative,
    [Label("en", "Pieces"), Label("et", "Tükid")] string Pieces,
    [Label("en", "Used width (mm)"), Label("et", "Kasutatud laius (mm)")] decimal UsedWidth,
    [Label("en", "Piece length"), Label("et", "Tüki pikkus")] decimal PieceLength,
    [Label("en", "Input item"), Label("et", "Sisendkaup")] string InputItemNo,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked,
    [Label("en", "Version"), Label("et", "Versioon")] long Version);
