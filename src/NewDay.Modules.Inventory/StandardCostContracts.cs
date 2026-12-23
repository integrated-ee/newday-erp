using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

// Increment M1 of docs/specs/manufacturing.md ("Standard cost (Inventory)", I-M1 to I-M3, decision 2): cost versions, the
// standard cost streams and their commands and events. Inventory owns them, so a reseller without Manufacturing still
// values standard items; Manufacturing's roll-up writes its entries through StandardCosts.RolledUp.

/// <summary>The six manufacturing cost elements of a standard, 6 decimals each; the total is their sum.</summary>
/// <param name="Material">Material.</param>
/// <param name="MaterialOverhead">Material overhead.</param>
/// <param name="Labour">Labour.</param>
/// <param name="Machine">Machine.</param>
/// <param name="ManufacturingOverhead">Manufacturing overhead.</param>
/// <param name="Subcontracting">Subcontracting.</param>
public sealed record CostElements(
    [Label("en", "Material"), Label("et", "Materjal")] decimal Material = 0m,
    [Label("en", "Material overhead"), Label("et", "Materjali üldkulu")] decimal MaterialOverhead = 0m,
    [Label("en", "Labour"), Label("et", "Tööjõud")] decimal Labour = 0m,
    [Label("en", "Machine"), Label("et", "Masinatöö")] decimal Machine = 0m,
    [Label("en", "Manufacturing overhead"), Label("et", "Tootmise üldkulu")] decimal ManufacturingOverhead = 0m,
    [Label("en", "Subcontracting"), Label("et", "Allhange")] decimal Subcontracting = 0m)
{
    /// <summary>The sum of the elements.</summary>
    [Label("en", "Total")]
    [Label("et", "Kokku")]
    public decimal Total => Material + MaterialOverhead + Labour + Machine + ManufacturingOverhead + Subcontracting;
}

/// <summary>Where a standard cost entry came from. Wire values: <c>set</c>, <c>roll-up</c>.</summary>
public enum StandardCostSource
{
    /// <summary>Set by hand with <c>standard-cost.set</c>.</summary>
    Set,

    /// <summary>Computed by <c>standard-cost.roll-up</c>.</summary>
    RollUp,
}

/// <summary>A component of a cost sheet: quantity per unit with scrap, and the unit cost the roll-up used.</summary>
/// <param name="ItemNo">The component.</param>
/// <param name="QuantityPer">quantityPer × (1 + scrap% / 100).</param>
/// <param name="UnitCost">The component's cost in the version (its entry, else its active standard).</param>
public sealed record CostSheetComponent(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Quantity per"), Label("et", "Kogus ühiku kohta")] decimal QuantityPer,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind")] decimal UnitCost);

/// <summary>An operation of a cost sheet.</summary>
/// <param name="OperationNo">The operation.</param>
/// <param name="WorkCenterCode">The work center.</param>
/// <param name="Hours">h = setupHours / standardLotSize + runHours (exact, before rounding); 0 for subcontract.</param>
/// <param name="CrewSize">The crew size.</param>
/// <param name="LabourRate">The labour rate valid on the effective date.</param>
/// <param name="MachineRate">The machine rate valid on the effective date.</param>
/// <param name="OverheadRate">Σ <c>work-center-hour</c> rates of the work center valid on the effective date.</param>
/// <param name="SubcontractPrice">The subcontract price, for a subcontract operation.</param>
public sealed record CostSheetOperation(
    [Label("en", "Operation"), Label("et", "Operatsioon")] int OperationNo,
    [Label("en", "Work center"), Label("et", "Töökeskus")] string WorkCenterCode,
    [Label("en", "Hours"), Label("et", "Tunnid")] decimal Hours,
    [Label("en", "Crew size"), Label("et", "Meeskonna suurus")] decimal CrewSize,
    [Label("en", "Labour rate"), Label("et", "Tööjõu tunnihind")] decimal LabourRate,
    [Label("en", "Machine rate"), Label("et", "Masinatöö tunnihind")] decimal MachineRate,
    [Label("en", "Overhead rate"), Label("et", "Üldkulu määr")] decimal OverheadRate,
    [Label("en", "Subcontract price"), Label("et", "Allhanke hind")] decimal? SubcontractPrice);

/// <summary>What a rolled-up standard was built from; the variances are computed from it.</summary>
/// <param name="Components">Per component, in BOM line order.</param>
/// <param name="Operations">Per operation, in operation order.</param>
public sealed record CostSheet(
    [Label("en", "Components"), Label("et", "Komponendid")] IReadOnlyList<CostSheetComponent> Components,
    [Label("en", "Operations"), Label("et", "Operatsioonid")] IReadOnlyList<CostSheetOperation> Operations);

/// <summary>An item's entry in one cost version.</summary>
/// <param name="VersionCode">The cost version.</param>
/// <param name="Elements">The single-level elements (a component's whole cost is material); the value standard.</param>
/// <param name="RolledUp">The rolled-up elements (a component's elements kept by kind); equals <paramref name="Elements"/> for a set entry.</param>
/// <param name="Source">Set or roll-up.</param>
/// <param name="Sheet">The cost sheet of a rolled-up entry; null for a set entry.</param>
public sealed record StandardCostEntry(string VersionCode, CostElements Elements, CostElements RolledUp, StandardCostSource Source, CostSheet? Sheet);

/// <summary>The standard cost stream of an item, <c>standard-cost/{company}:{itemNo}</c>.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Entries">Its entry per cost version, in the order first written.</param>
/// <param name="ActiveVersion">The active version, or null.</param>
/// <param name="ActiveFrom">The posting date of the activation, or null.</param>
public sealed record StandardCostState(string ItemNo, IReadOnlyList<StandardCostEntry> Entries, string? ActiveVersion, DateOnly? ActiveFrom);

/// <summary>A cost version (record <c>cost-version/{company}:{code}</c>).</summary>
/// <param name="Code">The code.</param>
/// <param name="Description">The description.</param>
/// <param name="EffectiveDate">The date its BOMs, routings, rates and overhead rules are taken on, and the earliest activation.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CostVersionState(string Code, string Description, DateOnly EffectiveDate);

/// <summary>Creates a cost version (<c>standard-cost.create-version</c>), company-wide.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The code.</param>
/// <param name="Description">The description.</param>
/// <param name="EffectiveDate">The effective date.</param>
[ContractName("standard-cost.create-version")]
[Label("en", "Create cost version")]
[Label("et", "Loo kuluversioon")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateCostVersion(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Effective date"), Label("et", "Kehtivuse kuupäev")] DateOnly EffectiveDate) : Command(CommandId);

/// <summary>
/// Sets an item's entry in a cost version (<c>standard-cost.set</c>). For an item that is not <c>standard</c> it is a
/// planned cost, which roll-ups use for components. An entry of an active version cannot change.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VersionCode">The cost version.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="Elements">The elements, 6 decimals each.</param>
[ContractName("standard-cost.set")]
[Label("en", "Set standard cost")]
[Label("et", "Määra standardkulu")]
public sealed record SetStandardCost(
    Guid CommandId,
    [Label("en", "Cost version"), Label("et", "Kuluversioon"), Reference(StandardCostReadNames.CostVersion)] string VersionCode,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Cost elements"), Label("et", "Kuluelemendid")] CostElements Elements) : Command(CommandId);

/// <summary>
/// Makes a version's entry the item's active standard from <paramref name="PostingDate"/> (<c>standard-cost.activate</c>),
/// revaluing every stock stream of the item to round(Q × new) with a <c>standard-revaluation</c> movement, entry numbered
/// from series <c>SV</c>. Activating an earlier version again is the compensating command.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ItemNo">A standard item.</param>
/// <param name="VersionCode">The cost version.</param>
/// <param name="PostingDate">Not before the version's effective date nor the item's latest stock movement; an open period.</param>
[ContractName("standard-cost.activate")]
[Label("en", "Activate standard cost")]
[Label("et", "Aktiveeri standardkulu")]
public sealed record ActivateStandardCost(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Cost version"), Label("et", "Kuluversioon"), Reference(StandardCostReadNames.CostVersion)] string VersionCode,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

/// <summary>A cost version was created.</summary>
/// <param name="Code">The code.</param>
/// <param name="Description">The description.</param>
/// <param name="EffectiveDate">The effective date.</param>
[ContractName("cost-version.created")]
[Label("et", "Kuluversioon loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CostVersionCreated(
    [Label("en", "Cost version"), Label("et", "Kuluversioon")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Effective date"), Label("et", "Kehtivuse kuupäev")] DateOnly EffectiveDate) : Event;

/// <summary>An item's entry in a cost version was set by hand.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="VersionCode">The version.</param>
/// <param name="Elements">The elements.</param>
[ContractName("standard-cost.set")]
[Label("et", "Standardkulu määratud")]
public sealed record StandardCostSet(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Cost version"), Label("et", "Kuluversioon")] string VersionCode,
    [Label("en", "Cost elements"), Label("et", "Kuluelemendid")] CostElements Elements) : Event;

/// <summary>An item's entry in a cost version was rolled up (in <c>standard-cost/{company}:{itemNo}</c>).</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="VersionCode">The version.</param>
/// <param name="Elements">The single-level elements.</param>
/// <param name="RolledUp">The rolled-up elements.</param>
/// <param name="Sheet">The cost sheet.</param>
/// <param name="Unchanged">True when the entry is the same as before the roll-up.</param>
[ContractName("standard-cost.rolled-up")]
[Label("et", "Standardkulu arvutatud")]
public sealed record StandardCostRolledUp(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Cost version"), Label("et", "Kuluversioon")] string VersionCode,
    [Label("en", "Cost elements"), Label("et", "Kuluelemendid")] CostElements Elements,
    [Label("en", "Cost elements, rolled up"), Label("et", "Kuluelemendid, kokku")] CostElements RolledUp,
    [Label("en", "Standard cost basis"), Label("et", "Standardkulu alus")] CostSheet Sheet,
    [Label("en", "Not changed"), Label("et", "Ei muutunud")] bool Unchanged) : Event;

/// <summary>A version became the item's active standard.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="VersionCode">The version now active.</param>
/// <param name="PreviousVersion">The version active before, or null.</param>
/// <param name="PostingDate">The activation date.</param>
/// <param name="DocumentNo">The <c>SV</c> number, or null when nothing was revalued.</param>
/// <param name="Revaluations">Per stock stream with a non-zero revaluation.</param>
[ContractName("standard-cost.activated")]
[Label("et", "Standardkulu aktiveeritud")]
public sealed record StandardCostActivated(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Cost version"), Label("et", "Kuluversioon")] string VersionCode,
    [Label("en", "Previous version"), Label("et", "Eelmine versioon")] string? PreviousVersion,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string? DocumentNo,
    [Label("en", "Revaluations"), Label("et", "Ümberhindlused")] IReadOnlyList<StandardRevaluationLine> Revaluations) : Event;

/// <summary>The revaluation of one stock stream by an activation.</summary>
/// <param name="LocationCode">The location.</param>
/// <param name="Quantity">Q on hand.</param>
/// <param name="ValueBefore">V before.</param>
/// <param name="Value">round(Q × new) − V.</param>
public sealed record StandardRevaluationLine(
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Value before"), Label("et", "Väärtus enne muudatust")] decimal ValueBefore,
    [Label("en", "Revaluation"), Label("et", "Ümberhindlus")] decimal Value);

/// <summary>The standard cost streams and records of the inventory module.</summary>
public static class StandardCostStreams
{
    /// <summary>Cost version records.</summary>
    public const string CostVersionCategory = "inventory.cost-version";

    /// <summary>Standard cost streams.</summary>
    public const string StandardCostCategory = "inventory.standard-cost";

    /// <summary>The cost version record <c>{company}:{code}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The version.</param>
    /// <returns>The stream.</returns>
    public static StreamId CostVersion(CompanyId company, string code) => StreamId.For(CostVersionCategory, Key(company, code));

    /// <summary>The standard cost stream <c>{company}:{itemNo}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The item.</param>
    /// <returns>The stream.</returns>
    public static StreamId StandardCost(CompanyId company, string itemNo) => StreamId.For(StandardCostCategory, Key(company, itemNo));

    private static string Key(CompanyId company, string part) => company.Value.ToString("D", CultureInfo.InvariantCulture) + ":" + part;
}

/// <summary>The standard cost series.</summary>
public static class StandardCostNumberSeries
{
    /// <summary>Standard revaluations: SV-1, SV-2, ….</summary>
    public const string StandardRevaluation = "SV";
}

/// <summary>The names of the standard cost reads.</summary>
public static class StandardCostReadNames
{
    /// <summary>The cost version lookup and record.</summary>
    public const string CostVersion = "cost-version";
}

/// <summary>The stable error codes of standard cost (docs/specs/manufacturing.md §18). Never rename or reuse a shipped code.</summary>
public static class StandardCostErrors
{
    /// <summary>The cost version code is not 1–20 characters of the code alphabet.</summary>
    [Text("en", "The cost version code must be 1–20 characters: uppercase letters, digits, '.', '-' or '_'.")]
    [Text("et", "Kuluversiooni kood peab olema 1–20 märki: suurtähed, numbrid, '.', '-' või '_'.")]
    public const string VersionCodeInvalid = "standard-cost.version-code-invalid";

    /// <summary>The description is blank or longer than 100 characters.</summary>
    [Text("en", "The cost version needs a description of at most 100 characters.")]
    [Text("et", "Kuluversioonil peab olema kirjeldus, kuni 100 märki.")]
    public const string DescriptionRequired = "standard-cost.description-required";

    /// <summary>Another cost version has the code (arg <c>version</c>).</summary>
    [Text("en", "Cost version {version} already exists.")]
    [Text("et", "Kuluversioon {version} on juba olemas.")]
    public const string VersionExists = "standard-cost.version-exists";

    /// <summary>No cost version has the code (arg <c>version</c>).</summary>
    [Text("en", "There is no cost version {version}.")]
    [Text("et", "Kuluversiooni {version} pole.")]
    [NextStep("en", "Create the cost version first.")]
    [NextStep("et", "Loo esmalt kuluversioon.")]
    public const string VersionNotFound = "standard-cost.version-not-found";

    /// <summary>A cost element is negative or has more than 6 decimals.</summary>
    [Text("en", "A cost element must be at least 0 with at most 6 decimals.")]
    [Text("et", "Kuluelement peab olema vähemalt 0 ja kuni 6 komakohaga.")]
    public const string ElementsInvalid = "standard-cost.elements-invalid";

    /// <summary>The version is the item's active standard, so its entry cannot change (args <c>item</c>, <c>version</c>).</summary>
    [Text("en", "{version} is the active standard of {item}; its entry cannot change.")]
    [Text("et", "{version} on kauba {item} kehtiv standard; selle kirjet ei saa muuta.")]
    [NextStep("en", "Create a new cost version, set or roll up the item in it and activate it.")]
    [NextStep("et", "Loo uus kuluversioon, määra või arvuta kaup selles ja aktiveeri see.")]
    public const string VersionActive = "standard-cost.version-active";

    /// <summary>A component of the roll-up has no entry in the version and no active standard (args <c>item</c>, <c>version</c>).</summary>
    [Text("en", "Component {item} has no cost in {version} and no active standard.")]
    [Text("et", "Komponendil {item} pole versioonis {version} kulu ega kehtivat standardit.")]
    [NextStep("en", "Set the cost of {item} in {version} first.")]
    [NextStep("et", "Määra esmalt komponendi {item} kulu versioonis {version}.")]
    public const string ComponentCostMissing = "standard-cost.component-cost-missing";

    /// <summary>A roll-up meets a loop of made items none of which has an entry set in the version (arg <c>path</c>; manufacturing review ruling R7).</summary>
    [Text("en", "The roll-up goes round the loop {path}; set one of its items' cost in the version by hand.")]
    [Text("et", "Arvutus läheb ringi {path}; määra mõne selle kauba kulu versioonis käsitsi.")]
    [NextStep("en", "Set the standard cost of one item of the loop in the version.")]
    [NextStep("et", "Määra ühe ringi kauba standardkulu versioonis.")]
    public const string RollupLoop = "standard-cost.rollup-loop";

    /// <summary>A roll-up names more than 500 items (arg <c>max</c>).</summary>
    [Text("en", "A roll-up takes at most {max} items.")]
    [Text("et", "Ühes arvutuses saab olla kuni {max} kaupa.")]
    public const string TooManyItems = "standard-cost.too-many-items";

    /// <summary>The item is not valued at standard cost (arg <c>item</c>).</summary>
    [Text("en", "Item {item} is not valued at standard cost.")]
    [Text("et", "Kaupa {item} ei hinnata standardkulus.")]
    public const string NotStandardItem = "standard-cost.not-standard-item";

    /// <summary>The item has no entry in the version (args <c>item</c>, <c>version</c>).</summary>
    [Text("en", "Item {item} has no entry in {version}.")]
    [Text("et", "Kaubal {item} pole versioonis {version} kirjet.")]
    [NextStep("en", "Set or roll up the item in {version} first.")]
    [NextStep("et", "Määra või arvuta kaup esmalt versioonis {version}.")]
    public const string EntryMissing = "standard-cost.entry-missing";

    /// <summary>The activation is dated before the version's effective date (arg <c>effectiveDate</c>).</summary>
    [Text("en", "The cost version is effective from {effectiveDate}; activate it on that date or later.")]
    [Text("et", "Kuluversioon kehtib alates {effectiveDate}; aktiveeri see sel kuupäeval või hiljem.")]
    public const string BeforeEffective = "standard-cost.before-effective";

    /// <summary>The version is already the item's active standard (args <c>item</c>, <c>version</c>).</summary>
    [Text("en", "{version} is already the active standard of {item}.")]
    [Text("et", "{version} on juba kauba {item} kehtiv standard.")]
    public const string AlreadyActive = "standard-cost.already-active";
}

/// <summary>
/// Inventory's standard cost API for other modules (decision 2): the active standard of an item, an item's entry in a
/// version, and the event a roll-up writes into the item's standard cost stream. Pure.
/// </summary>
public static class StandardCosts
{
    /// <summary>The most decimals of a cost element.</summary>
    public const int ElementDecimals = 6;

    /// <summary>The cost version, by a value read; null when it does not exist.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The version code.</param>
    /// <param name="reads">The reads.</param>
    /// <returns>The version or null.</returns>
    public static CostVersionState? Version(CompanyId company, string code, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return InventoryRules.IsCode(code) ? reads.Use<CostVersionState, CostVersionState?>(StandardCostStreams.CostVersion(company, code), v => v) : null;
    }

    /// <summary>The item's standard cost stream with a version read (a writer of the stream reads it so).</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The item.</param>
    /// <param name="reads">The reads.</param>
    /// <returns>The state or null.</returns>
    public static StandardCostState? State(CompanyId company, string itemNo, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return InventoryRules.IsCode(itemNo) ? reads.Get<StandardCostState>(StandardCostStreams.StandardCost(company, itemNo)) : null;
    }

    /// <summary>
    /// The item's entry in <paramref name="versionCode"/> as (single-level, rolled-up) elements, by a value read; null when
    /// it has none.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The item.</param>
    /// <param name="versionCode">The version.</param>
    /// <param name="reads">The reads.</param>
    /// <returns>The entry's elements or null.</returns>
    public static (CostElements Elements, CostElements RolledUp)? Entry(CompanyId company, string itemNo, string versionCode, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return InventoryRules.IsCode(itemNo)
            ? reads.Use<StandardCostState, (CostElements, CostElements)?>(
                StandardCostStreams.StandardCost(company, itemNo),
                s => s?.Entries.FirstOrDefault(e => e.VersionCode == versionCode) is { } e ? (e.Elements, e.RolledUp) : null)
            : null;
    }

    /// <summary>The item's active entry as (single-level, rolled-up) elements, by a value read; null when none is active.</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The item.</param>
    /// <param name="reads">The reads.</param>
    /// <returns>The active entry's elements or null.</returns>
    public static (CostElements Elements, CostElements RolledUp)? Active(CompanyId company, string itemNo, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return InventoryRules.IsCode(itemNo)
            ? reads.Use<StandardCostState, (CostElements, CostElements)?>(
                StandardCostStreams.StandardCost(company, itemNo),
                s => s?.ActiveVersion is { } active && s.Entries.FirstOrDefault(e => e.VersionCode == active) is { } e ? (e.Elements, e.RolledUp) : null)
            : null;
    }

    /// <summary>The item's value standard s (the active entry's single-level total), by a value read; null when none is active.</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The item.</param>
    /// <param name="reads">The reads.</param>
    /// <returns>s or null.</returns>
    public static decimal? Standard(CompanyId company, string itemNo, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return InventoryRules.IsCode(itemNo)
            ? reads.Use<StandardCostState, decimal?>(
                StandardCostStreams.StandardCost(company, itemNo),
                s => s?.ActiveVersion is { } active && s.Entries.FirstOrDefault(e => e.VersionCode == active) is { } e ? e.Elements.Total : null)
            : null;
    }

    /// <summary>The event a roll-up writes into the item's standard cost stream.</summary>
    /// <param name="company">The company.</param>
    /// <param name="rolled">The rolled-up entry.</param>
    /// <returns>The event with its stream.</returns>
    public static EmittedEvent RolledUp(CompanyId company, StandardCostRolledUp rolled)
    {
        ArgumentNullException.ThrowIfNull(rolled);
        return new EmittedEvent(StandardCostStreams.StandardCost(company, rolled.ItemNo), rolled);
    }

    /// <summary>Rounds every element to 6 decimals, half away from zero.</summary>
    /// <param name="elements">The elements.</param>
    /// <returns>The rounded elements.</returns>
    public static CostElements Round(CostElements elements)
    {
        ArgumentNullException.ThrowIfNull(elements);
        return new CostElements(R(elements.Material), R(elements.MaterialOverhead), R(elements.Labour), R(elements.Machine), R(elements.ManufacturingOverhead), R(elements.Subcontracting));
    }

    /// <summary>round6: 6 decimals, half away from zero, always with 6 decimals of scale.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The rounded value.</returns>
    public static decimal R(decimal value) => decimal.Round(value, ElementDecimals, MidpointRounding.AwayFromZero) + 0.000000m;
}
