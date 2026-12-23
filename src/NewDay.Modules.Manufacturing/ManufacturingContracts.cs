using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

// Increment M1 of docs/specs/manufacturing.md: the commands, events, states and names of work centers, overhead rules,
// the manufacturing posting setup and settings, BOMs, routings, the production graph and the standard cost roll-up.

/// <summary>Whether a work center is the company's own or a subcontractor's. Wire values: <c>internal</c>, <c>subcontract</c>.</summary>
public enum WorkCenterKind
{
    /// <summary>The company's own work center, with labour and machine rates.</summary>
    Internal,

    /// <summary>A subcontractor's work center: a vendor and no rates.</summary>
    Subcontract,
}

/// <summary>One rate version of a work center.</summary>
/// <param name="ValidFrom">The first day the rates apply.</param>
/// <param name="LabourRate">Per labour hour, ≥ 0, 6 decimals, accounting currency.</param>
/// <param name="MachineRate">Per machine hour, ≥ 0, 6 decimals, accounting currency.</param>
public sealed record WorkCenterRate(
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Labour rate"), Label("et", "Tööjõu tunnihind")] decimal LabourRate,
    [Label("en", "Machine rate"), Label("et", "Masinatöö tunnihind")] decimal MachineRate = 0m);

/// <summary>Creates a work center (<c>work-center.create</c>), record <c>work-center/{company}:{code}</c>, versioned.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The item alphabet, at most 20 characters.</param>
/// <param name="Name">Required, at most 100 characters.</param>
/// <param name="Kind">Internal (default) or subcontract; fixed at creation.</param>
/// <param name="VendorId">The subcontractor (subcontract work centers only).</param>
/// <param name="Rates">The rate versions, oldest first (internal work centers only).</param>
/// <param name="Dimensions">The work center's dimension values, put on its absorption lines.</param>
/// <param name="Blocked">A blocked work center takes no new routing operation or time.</param>
[ContractName("work-center.create")]
[Label("en", "Create work center")]
[Label("et", "Loo töökeskus")]
[Keywords("en", "new", "work center", "machine", "subcontractor")]
[Keywords("et", "uus", "töökeskus", "masin", "alltöövõtja")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateWorkCenter(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimetus")] string Name,
    [Label("en", "Kind"), Label("et", "Liik")] WorkCenterKind Kind = WorkCenterKind.Internal,
    [Label("en", "Subcontractor"), Label("et", "Alltöövõtja")] Guid? VendorId = null,
    [Label("en", "Rates"), Label("et", "Määrad")] IReadOnlyList<WorkCenterRate>? Rates = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked = false) : Command(CommandId);

/// <summary>
/// Changes a work center (<c>work-center.update</c>); a null field is left as it is. <paramref name="Rates"/> is the whole
/// list of rate versions: the versions already stored are repeated unchanged and a new version is appended with a later
/// <c>validFrom</c> (<c>work-center.rate-version-past</c> on the first entry that changes or precedes a stored version).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The work center.</param>
/// <param name="Name">A new name.</param>
/// <param name="Rates">The whole list of rate versions.</param>
/// <param name="Dimensions">New dimension values.</param>
/// <param name="Blocked">Blocks or unblocks the work center.</param>
[ContractName("work-center.update")]
[Label("en", "Update work center")]
[Label("et", "Muuda töökeskust")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateWorkCenter(
    Guid CommandId,
    [Label("en", "Work center"), Label("et", "Töökeskus"), Reference(ManufacturingReadNames.WorkCenter)] string Code,
    [Label("en", "Name"), Label("et", "Nimetus")] string? Name = null,
    [Label("en", "Rates"), Label("et", "Määrad")] IReadOnlyList<WorkCenterRate>? Rates = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool? Blocked = null) : Command(CommandId);

/// <summary>A work center (record <c>work-center/{company}:{code}</c>).</summary>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="Kind">Internal or subcontract.</param>
/// <param name="VendorId">The subcontractor, for a subcontract work center.</param>
/// <param name="Rates">The rate versions, oldest first.</param>
/// <param name="Dimensions">The dimension values of its absorption lines.</param>
/// <param name="Blocked">True when blocked.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record WorkCenterState(
    string Code,
    string Name,
    WorkCenterKind Kind,
    Guid? VendorId,
    IReadOnlyList<WorkCenterRate> Rates,
    IReadOnlyList<DimensionValueRef> Dimensions,
    bool Blocked);

/// <summary>The rate rule of a work center.</summary>
public static class WorkCenterRates
{
    /// <summary>The version with the greatest <c>validFrom</c> on or before <paramref name="date"/>; null when there is none.</summary>
    /// <param name="rates">The rate versions.</param>
    /// <param name="date">The date.</param>
    /// <returns>The rate valid on the date, or null.</returns>
    public static WorkCenterRate? On(IReadOnlyList<WorkCenterRate> rates, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(rates);
        WorkCenterRate? found = null;
        foreach (var rate in rates)
        {
            if (rate.ValidFrom <= date && (found is null || rate.ValidFrom > found.ValidFrom))
            {
                found = rate;
            }
        }

        return found;
    }
}

/// <summary>The basis of an overhead rule. Wire values: <c>work-center-hour</c>, <c>material-percent</c>, <c>per-unit</c>.</summary>
public enum OverheadBasis
{
    /// <summary>A rate per hour of an operation's time at the rule's work center (element manufacturing-overhead).</summary>
    WorkCenterHour,

    /// <summary>A percentage of the provisional value of the material consumed (element material-overhead).</summary>
    MaterialPercent,

    /// <summary>A rate per unit of good output (element manufacturing-overhead).</summary>
    PerUnit,
}

/// <summary>The scope of a <c>material-percent</c> or <c>per-unit</c> rule: the primary output's item or product group.</summary>
/// <param name="ItemNo">The item of the order's primary output.</param>
/// <param name="ProductGroup">The product posting group of the order's primary output.</param>
public sealed record OverheadRuleScope(
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string? ItemNo = null,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string? ProductGroup = null);

/// <summary>Sets a version of an overhead rule (<c>overhead-rule.set</c>), record <c>overhead-rule/{company}:{code}</c>.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The rule's code.</param>
/// <param name="ValidFrom">The first day this version applies.</param>
/// <param name="Basis">The basis.</param>
/// <param name="Rate">Per hour, percent or per unit, ≥ 0, 6 decimals.</param>
/// <param name="AbsorptionAccount">The account the absorbed overhead is credited to: exists, not blocked, direct posting allowed.</param>
/// <param name="WorkCenterCode">The work center (<c>work-center-hour</c> only).</param>
/// <param name="Scope">The item or product group (<c>material-percent</c> and <c>per-unit</c>).</param>
/// <param name="Description">An optional description.</param>
/// <param name="Behaviour">Variable (default) or fixed (M2, work-center-hour only): a fixed rule's absorption is capped by the month's actual fixed overhead.</param>
/// <param name="NormalCapacityHours">A fixed rule's normal capacity hours per month, above 0.</param>
/// <param name="ExpenseAccounts">A fixed rule's expense accounts, whose debits are the month's actual fixed overhead.</param>
/// <param name="ExpenseFilter">A dimension value the expense lines must carry, or null for all.</param>
[ContractName("overhead-rule.set")]
[Label("en", "Set overhead rule")]
[Label("et", "Määra üldkulu reegel")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SetOverheadRule(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Basis"), Label("et", "Alus")] OverheadBasis Basis,
    [Label("en", "Rate"), Label("et", "Määr")] decimal Rate,
    [Label("en", "Absorption account"), Label("et", "Kapitaliseerimise konto"), Reference(FinanceReadNames.PostingAccount)] string AbsorptionAccount,
    [Label("en", "Work center"), Label("et", "Töökeskus"), Reference(ManufacturingReadNames.WorkCenter)] string? WorkCenterCode = null,
    [Label("en", "Scope"), Label("et", "Ulatus")] OverheadRuleScope? Scope = null,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null,
    [Label("en", "Behaviour"), Label("et", "Käitumine")] OverheadBehaviour Behaviour = OverheadBehaviour.Variable,
    [Label("en", "Normal capacity hours"), Label("et", "Normaalvõimsuse tunnid"), Scale(6)] decimal? NormalCapacityHours = null,
    [Label("en", "Expense accounts"), Label("et", "Kulukontod")] IReadOnlyList<string>? ExpenseAccounts = null,
    [Label("en", "Expense filter"), Label("et", "Kulude filter")] DimensionValueRef? ExpenseFilter = null) : Command(CommandId);

/// <summary>One version of an overhead rule.</summary>
/// <param name="ValidFrom">The first day it applies.</param>
/// <param name="Basis">The basis.</param>
/// <param name="Rate">The rate.</param>
/// <param name="AbsorptionAccount">The absorption account.</param>
/// <param name="WorkCenterCode">The work center, for <c>work-center-hour</c>.</param>
/// <param name="Scope">The scope, for <c>material-percent</c> and <c>per-unit</c>.</param>
/// <param name="Behaviour">Variable or fixed (M2, work-center-hour only).</param>
/// <param name="NormalCapacityHours">A fixed rule's normal capacity hours per month.</param>
/// <param name="ExpenseAccounts">A fixed rule's expense accounts (the actual fixed overhead).</param>
/// <param name="ExpenseFilter">A dimension value the expense lines must carry, or null for all.</param>
public sealed record OverheadRuleVersion(
    DateOnly ValidFrom,
    OverheadBasis Basis,
    decimal Rate,
    string AbsorptionAccount,
    string? WorkCenterCode,
    OverheadRuleScope? Scope,
    OverheadBehaviour Behaviour = OverheadBehaviour.Variable,
    decimal? NormalCapacityHours = null,
    IReadOnlyList<string>? ExpenseAccounts = null,
    DimensionValueRef? ExpenseFilter = null);

/// <summary>An overhead rule (record <c>overhead-rule/{company}:{code}</c>).</summary>
/// <param name="Code">The code.</param>
/// <param name="Versions">Its versions, oldest first.</param>
public sealed record OverheadRuleState(string Code, IReadOnlyList<OverheadRuleVersion> Versions);

/// <summary>
/// Sets the manufacturing posting setup of a product group (<c>manufacturing.set-posting-setup</c>), record
/// <c>manufacturing-posting-setup/{company}:{productGroup}</c>, versioned. WIP allows no direct posting, has no use other
/// than <c>wip</c> and is locked once set; the other accounts exist, are not blocked and allow direct posting.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ProductGroup">The product posting group of the order's output item.</param>
/// <param name="WipAccount">Work in progress.</param>
/// <param name="MaterialUsageVarianceAccount">Material usage variance.</param>
/// <param name="MaterialCostVarianceAccount">Material cost variance.</param>
/// <param name="LabourRateVarianceAccount">Labour rate variance.</param>
/// <param name="LabourEfficiencyVarianceAccount">Labour efficiency variance.</param>
/// <param name="MachineRateVarianceAccount">Machine rate variance.</param>
/// <param name="MachineEfficiencyVarianceAccount">Machine efficiency variance.</param>
/// <param name="OverheadVarianceAccount">Overhead variance.</param>
/// <param name="SubcontractingVarianceAccount">Subcontracting variance.</param>
/// <param name="CostDifferenceAccount">The reversal difference of a closed actual-cost order, and what a cycle settlement on fixed values leaves.</param>
/// <param name="AbnormalLossAccount">Abnormal scrap, labour and overhead above the tolerance (IAS 2.16).</param>
[ContractName("manufacturing.set-posting-setup")]
[Label("en", "Set manufacturing posting setup")]
[Label("et", "Määra tootmise konteerimine")]
public sealed record SetManufacturingPostingSetup(
    Guid CommandId,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string ProductGroup,
    [Label("en", "Work in progress"), Label("et", "Lõpetamata toodang"), Reference(FinanceReadNames.PostingAccount)] string WipAccount,
    [Label("en", "Material usage variance"), Label("et", "Materjali kasutuse hälve"), Reference(FinanceReadNames.PostingAccount)] string MaterialUsageVarianceAccount,
    [Label("en", "Material cost variance"), Label("et", "Materjali hinna hälve"), Reference(FinanceReadNames.PostingAccount)] string MaterialCostVarianceAccount,
    [Label("en", "Labour rate variance"), Label("et", "Tööjõu määra hälve"), Reference(FinanceReadNames.PostingAccount)] string LabourRateVarianceAccount,
    [Label("en", "Labour efficiency variance"), Label("et", "Tööjõu efektiivsuse hälve"), Reference(FinanceReadNames.PostingAccount)] string LabourEfficiencyVarianceAccount,
    [Label("en", "Machine rate variance"), Label("et", "Masinatöö määra hälve"), Reference(FinanceReadNames.PostingAccount)] string MachineRateVarianceAccount,
    [Label("en", "Machine efficiency variance"), Label("et", "Masinatöö efektiivsuse hälve"), Reference(FinanceReadNames.PostingAccount)] string MachineEfficiencyVarianceAccount,
    [Label("en", "Overhead variance"), Label("et", "Üldkulude hälve"), Reference(FinanceReadNames.PostingAccount)] string OverheadVarianceAccount,
    [Label("en", "Subcontracting variance"), Label("et", "Allhanke hälve"), Reference(FinanceReadNames.PostingAccount)] string SubcontractingVarianceAccount,
    [Label("en", "Cost difference"), Label("et", "Kuluvahe"), Reference(FinanceReadNames.PostingAccount)] string CostDifferenceAccount,
    [Label("en", "Abnormal loss"), Label("et", "Ebatavalised tootmiskaod"), Reference(FinanceReadNames.PostingAccount)] string AbnormalLossAccount) : Command(CommandId);

/// <summary>A manufacturing posting setup (record <c>manufacturing-posting-setup/{company}:{productGroup}</c>).</summary>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="WipAccount">Work in progress.</param>
/// <param name="MaterialUsageVarianceAccount">Material usage variance.</param>
/// <param name="MaterialCostVarianceAccount">Material cost variance.</param>
/// <param name="LabourRateVarianceAccount">Labour rate variance.</param>
/// <param name="LabourEfficiencyVarianceAccount">Labour efficiency variance.</param>
/// <param name="MachineRateVarianceAccount">Machine rate variance.</param>
/// <param name="MachineEfficiencyVarianceAccount">Machine efficiency variance.</param>
/// <param name="OverheadVarianceAccount">Overhead variance.</param>
/// <param name="SubcontractingVarianceAccount">Subcontracting variance.</param>
/// <param name="CostDifferenceAccount">Cost difference.</param>
/// <param name="AbnormalLossAccount">Abnormal loss.</param>
[Label("en", "Manufacturing posting setup"), Label("et", "Tootmise konteerimisseadistus")]
public sealed record ManufacturingPostingSetupState(
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string ProductGroup,
    [Label("en", "Work in progress"), Label("et", "Lõpetamata toodang")] string WipAccount,
    [Label("en", "Material usage variance"), Label("et", "Materjali kasutuse hälve")] string MaterialUsageVarianceAccount,
    [Label("en", "Material cost variance"), Label("et", "Materjali hinna hälve")] string MaterialCostVarianceAccount,
    [Label("en", "Labour rate variance"), Label("et", "Tööjõu määra hälve")] string LabourRateVarianceAccount,
    [Label("en", "Labour efficiency variance"), Label("et", "Tööjõu efektiivsuse hälve")] string LabourEfficiencyVarianceAccount,
    [Label("en", "Machine rate variance"), Label("et", "Masinatöö määra hälve")] string MachineRateVarianceAccount,
    [Label("en", "Machine efficiency variance"), Label("et", "Masinatöö efektiivsuse hälve")] string MachineEfficiencyVarianceAccount,
    [Label("en", "Overhead variance"), Label("et", "Üldkulude hälve")] string OverheadVarianceAccount,
    [Label("en", "Subcontracting variance"), Label("et", "Allhanke hälve")] string SubcontractingVarianceAccount,
    [Label("en", "Cost difference"), Label("et", "Kuluvahe")] string CostDifferenceAccount,
    [Label("en", "Abnormal loss"), Label("et", "Ebatavalised tootmiskaod")] string AbnormalLossAccount);

/// <summary>Sets the company's manufacturing settings (<c>manufacturing.set-settings</c>), one record per company.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="AppliedLabourAccount">The absorption account time postings credit for labour.</param>
/// <param name="AppliedMachineAccount">The absorption account time postings credit for machine time.</param>
/// <param name="CapitalisationAccount">The income account output credits for consumption booked by nature (I-M9), or null.</param>
[ContractName("manufacturing.set-settings")]
[Label("en", "Set manufacturing settings")]
[Label("et", "Määra tootmise seaded")]
public sealed record SetManufacturingSettings(
    Guid CommandId,
    [Label("en", "Applied labour account"), Label("et", "Kapitaliseeritud tööjõu konto"), Reference(FinanceReadNames.PostingAccount)] string AppliedLabourAccount,
    [Label("en", "Applied machine account"), Label("et", "Kapitaliseeritud masinatöö konto"), Reference(FinanceReadNames.PostingAccount)] string AppliedMachineAccount,
    [Label("en", "Capitalisation account"), Label("et", "Kapitaliseerimise konto"), Reference(FinanceReadNames.PostingAccount)] string? CapitalisationAccount = null) : Command(CommandId);

/// <summary>The manufacturing settings (record <c>manufacturing-settings/{company}</c>).</summary>
/// <param name="AppliedLabourAccount">Applied labour.</param>
/// <param name="AppliedMachineAccount">Applied machine.</param>
/// <param name="CapitalisationAccount">The income account of the by-nature pair: output credits it for consumption booked by nature (I-M9).</param>
[Label("en", "Manufacturing settings"), Label("et", "Tootmise seaded")]
public sealed record ManufacturingSettingsState(string AppliedLabourAccount, string AppliedMachineAccount, string? CapitalisationAccount = null);

/// <summary>The kind of a BOM version. Wire values: <c>standard</c>, <c>co-product</c>.</summary>
public enum BomKind
{
    /// <summary>Quantities per one unit of the item; one output.</summary>
    Standard,

    /// <summary>Quantities per batch; inputs and several outputs.</summary>
    CoProduct,
}

/// <summary>The role of an output of a co-product BOM. Wire values: <c>co-product</c>, <c>by-product</c>, <c>returned</c>.</summary>
public enum BomOutputRole
{
    /// <summary>Shares the joint cost by its allocation weight.</summary>
    CoProduct,

    /// <summary>Valued at a fixed value per unit, credited to the joint cost.</summary>
    ByProduct,

    /// <summary>Gives back part of a consumed component in another form (M3b).</summary>
    Returned,
}

/// <summary>The status of a BOM or routing version. Wire values: <c>draft</c>, <c>certified</c>, <c>closed</c>.</summary>
public enum VersionStatus
{
    /// <summary>Saved, may be replaced, not usable.</summary>
    Draft,

    /// <summary>Immutable and usable.</summary>
    Certified,

    /// <summary>Certified, no longer chosen for new orders or roll-ups.</summary>
    Closed,
}

/// <summary>A component line of a BOM version (a standard BOM's line, or an input of a co-product BOM).</summary>
/// <param name="ComponentItemNo">The component.</param>
/// <param name="QuantityPer">Per unit (standard) or per batch (co-product), > 0, 6 decimals.</param>
/// <param name="ScrapPercent">The normal scrap, 0–100, 2 decimals; part of the unit cost.</param>
/// <param name="LocationCode">An optional component location.</param>
/// <param name="AbnormalTolerancePercent">Consumption above the plan by more than this percent is abnormal loss (M2); null for none.</param>
public sealed record BomLine(
    [Label("en", "Component"), Label("et", "Komponent"), Reference(InventoryReadNames.Item)] string ComponentItemNo,
    [Label("en", "Quantity per"), Label("et", "Kogus ühiku kohta")] decimal QuantityPer,
    [Label("en", "Scrap %"), Label("et", "Praak %")] decimal ScrapPercent = 0m,
    [Label("en", "Location"), Label("et", "Ladu"), Reference(InventoryReadNames.Location)] string? LocationCode = null,
    [Label("en", "Abnormal tolerance %"), Label("et", "Ebatavalise kao lubatud %")] decimal? AbnormalTolerancePercent = null);

/// <summary>An output of a co-product BOM version.</summary>
/// <param name="ItemNo">The output item; the first output is the BOM's own item.</param>
/// <param name="QuantityPerBatch">The quantity per batch.</param>
/// <param name="Role">Co-product, by-product or returned.</param>
/// <param name="Weight">The allocation weight per unit (default 1).</param>
/// <param name="FixedValue">A by-product's fixed value per unit, ≥ 0.</param>
/// <param name="ReturnsComponent">A returned output's component: the item of one of the BOM's input lines.</param>
/// <param name="ProvisionalUnitCost">The unit cost a cycle output enters stock at until its stream has a settled period (M3b), ≥ 0, 6 decimals; used only in a cycle.</param>
public sealed record BomOutput(
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Quantity per batch"), Label("et", "Kogus partii kohta")] decimal QuantityPerBatch,
    [Label("en", "Role"), Label("et", "Roll")] BomOutputRole Role = BomOutputRole.CoProduct,
    [Label("en", "Weight"), Label("et", "Kaal")] decimal? Weight = null,
    [Label("en", "Fixed value"), Label("et", "Fikseeritud väärtus")] decimal? FixedValue = null,
    [Label("en", "Returns component"), Label("et", "Tagastab komponendi"), Reference(InventoryReadNames.Item)] string? ReturnsComponent = null,
    [Label("en", "Provisional unit cost"), Label("et", "Ühiku esialgne omahind")] decimal? ProvisionalUnitCost = null);

/// <summary>Creates or replaces a draft BOM version (<c>bom.save-version</c>) of <c>bom/{company}:{itemNo}:1</c>.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ItemNo">The output item.</param>
/// <param name="VersionCode">The item alphabet, at most 20 characters.</param>
/// <param name="ValidFrom">The first day the version may be used.</param>
/// <param name="Lines">The component lines of a standard BOM, or the inputs of a co-product BOM.</param>
/// <param name="Kind">Standard (default) or co-product.</param>
/// <param name="Outputs">The outputs of a co-product BOM; the first is the primary output.</param>
/// <param name="OverOutputTolerancePercent">How far above the planned quantity an order's output may go, in percent (M2).</param>
/// <param name="Alternative">The BOM alternative (default <c>1</c>; erratum E25).</param>
/// <param name="Allocation">A co-product BOM's allocation method, weights source and price list (M3, erratum E24).</param>
/// <param name="ProvisionalUnitCost">A <c>standard</c> version's provisional unit cost of its item (M3b): what the order's output enters stock at while the item is in a cycle and has no settled period, ≥ 0, 6 decimals.</param>
[ContractName("bom.save-version")]
[Label("en", "Save BOM version")]
[Label("et", "Salvesta koosluse versioon")]
public sealed record SaveBomVersion(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Version"), Label("et", "Versioon")] string VersionCode,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<BomLine> Lines,
    [Label("en", "Kind"), Label("et", "Liik")] BomKind Kind = BomKind.Standard,
    [Label("en", "Outputs"), Label("et", "Väljundid")] IReadOnlyList<BomOutput>? Outputs = null,
    [Label("en", "Over-output tolerance %"), Label("et", "Ületoodangu lubatud %")] decimal OverOutputTolerancePercent = 0m,
    [Label("en", "Alternative"), Label("et", "Alternatiiv")] string? Alternative = null,
    [Label("en", "Allocation"), Label("et", "Jaotus")] BomAllocation? Allocation = null,
    [Label("en", "Provisional unit cost"), Label("et", "Ühiku esialgne omahind")] decimal? ProvisionalUnitCost = null) : Command(CommandId);

/// <summary>Certifies a draft BOM version (<c>bom.certify</c>): immutable and usable from then on.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ItemNo">The output item.</param>
/// <param name="VersionCode">The version.</param>
/// <param name="Alternative">The BOM alternative (default <c>1</c>; erratum E25).</param>
[ContractName("bom.certify")]
[Label("en", "Certify BOM version")]
[Label("et", "Kinnita koosluse versioon")]
public sealed record CertifyBomVersion(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Version"), Label("et", "Versioon")] string VersionCode,
    [Label("en", "Alternative"), Label("et", "Alternatiiv")] string? Alternative = null) : Command(CommandId);

/// <summary>Closes a certified BOM version (<c>bom.close-version</c>): no longer chosen for new orders or roll-ups.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ItemNo">The output item.</param>
/// <param name="VersionCode">The version.</param>
/// <param name="Alternative">The BOM alternative (default <c>1</c>; erratum E25).</param>
[ContractName("bom.close-version")]
[Label("en", "Close BOM version")]
[Label("et", "Sulge koosluse versioon")]
public sealed record CloseBomVersion(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Version"), Label("et", "Versioon")] string VersionCode,
    [Label("en", "Alternative"), Label("et", "Alternatiiv")] string? Alternative = null) : Command(CommandId);

/// <summary>A BOM version was saved as a draft.</summary>
/// <param name="ItemNo">The output item.</param>
/// <param name="VersionCode">The version.</param>
/// <param name="ValidFrom">Valid from.</param>
/// <param name="Kind">Standard or co-product.</param>
/// <param name="Lines">The lines or inputs.</param>
/// <param name="Outputs">The outputs (co-product).</param>
/// <param name="OverOutputTolerancePercent">How far above the planned quantity output may go (M2).</param>
[ContractName("bom.version-saved")]
[Label("en", "BOM version saved")]
[Label("et", "Koosluse versioon salvestatud")]
public sealed record BomVersionSaved(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "BOM version"), Label("et", "Koosluse versioon")] string VersionCode,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Kind"), Label("et", "Liik")] BomKind Kind,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<BomLine> Lines,
    [Label("en", "Outputs"), Label("et", "Väljundid")] IReadOnlyList<BomOutput> Outputs,
    [Label("en", "Over-output tolerance %"), Label("et", "Ületoodangu lubatud %")] decimal OverOutputTolerancePercent = 0m) : Event
{
    /// <summary>The BOM alternative; null means <c>1</c> (erratum E25).</summary>
    [Label("en", "Alternative"), Label("et", "Alternatiiv")]
    public string? Alternative { get; init; }

    /// <summary>A co-product BOM's allocation (M3), or null.</summary>
    [Label("en", "Allocation"), Label("et", "Jaotus")]
    public BomAllocation? Allocation { get; init; }

    /// <summary>A standard version's provisional unit cost of its item (M3b), or null.</summary>
    [Label("en", "Provisional unit cost"), Label("et", "Ühiku esialgne omahind")]
    public decimal? ProvisionalUnitCost { get; init; }
}

/// <summary>A BOM version was certified.</summary>
/// <param name="ItemNo">The output item.</param>
/// <param name="VersionCode">The version.</param>
/// <param name="CertifiedBy">The actor id.</param>
[ContractName("bom.version-certified")]
[Label("en", "BOM version certified")]
[Label("et", "Koosluse versioon kinnitatud")]
public sealed record BomVersionCertified(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "BOM version"), Label("et", "Koosluse versioon")] string VersionCode,
    [Label("en", "Certified by"), Label("et", "Kinnitaja")] string CertifiedBy) : Event;

/// <summary>A BOM version was closed.</summary>
/// <param name="ItemNo">The output item.</param>
/// <param name="VersionCode">The version.</param>
[ContractName("bom.version-closed")]
[Label("en", "BOM version closed")]
[Label("et", "Koosluse versioon suletud")]
public sealed record BomVersionClosed(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "BOM version"), Label("et", "Koosluse versioon")] string VersionCode) : Event;

/// <summary>One version of a BOM.</summary>
/// <param name="VersionCode">The version.</param>
/// <param name="ValidFrom">Valid from.</param>
/// <param name="Kind">Standard or co-product.</param>
/// <param name="Status">Draft, certified or closed.</param>
/// <param name="Lines">The lines or inputs.</param>
/// <param name="Outputs">The outputs (co-product).</param>
/// <param name="CertifiedBy">Who certified it.</param>
/// <param name="OverOutputTolerancePercent">How far above the planned quantity output may go (M2).</param>
/// <param name="Allocation">A co-product BOM's allocation (M3), or null.</param>
public sealed record BomVersionState(
    [Label("en", "Version"), Label("et", "Versioon")] string VersionCode,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Kind"), Label("et", "Liik")] BomKind Kind,
    [Label("en", "Status"), Label("et", "Olek")] VersionStatus Status,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<BomLine> Lines,
    [Label("en", "Outputs"), Label("et", "Väljundid")] IReadOnlyList<BomOutput> Outputs,
    [Label("en", "Certified by"), Label("et", "Kinnitaja")] string? CertifiedBy,
    [Label("en", "Over-output tolerance %"), Label("et", "Ületoodangu lubatud %")] decimal OverOutputTolerancePercent = 0m,
    [Label("en", "Allocation"), Label("et", "Jaotus")] BomAllocation? Allocation = null)
{
    /// <summary>A standard version's provisional unit cost of its item (M3b), or null.</summary>
    [Label("en", "Provisional unit cost"), Label("et", "Ühiku esialgne omahind")]
    public decimal? ProvisionalUnitCost { get; init; }

    /// <summary>The alternative the version belongs to, set on the <c>bom</c> record read (null in the stream's state).</summary>
    [Label("en", "Alternative"), Label("et", "Alternatiiv")]
    public string? Alternative { get; init; }
}

/// <summary>The BOM stream <c>bom/{company}:{itemNo}:{alternative}</c>.</summary>
/// <param name="ItemNo">The output item.</param>
/// <param name="Alternative">The alternative (default 1).</param>
/// <param name="Versions">Its versions in the order they were first saved.</param>
public sealed record BomState(string ItemNo, string Alternative, IReadOnlyList<BomVersionState> Versions);

/// <summary>An operation of a routing version.</summary>
/// <param name="OperationNo">1–9999, unique in the version.</param>
/// <param name="WorkCenterCode">The work center.</param>
/// <param name="Description">An optional description.</param>
/// <param name="SetupHours">Setup hours per standard lot (internal work centers), ≥ 0, 6 decimals.</param>
/// <param name="RunHours">Run hours per unit (internal work centers), ≥ 0, 6 decimals.</param>
/// <param name="CrewSize">People on the operation (internal), ≥ 0, default 1.</param>
/// <param name="SubcontractPrice">Price per unit (subcontract work centers only).</param>
/// <param name="AbnormalTolerancePercent">Hours above the plan by more than this percent are abnormal loss (M2); null for none.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record RoutingOperation(
    [Label("en", "Operation no."), Label("et", "Operatsiooni nr")] int OperationNo,
    [Label("en", "Work center"), Label("et", "Töökeskus"), Reference(ManufacturingReadNames.WorkCenter)] string WorkCenterCode,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null,
    [Label("en", "Setup hours"), Label("et", "Seadistustunnid")] decimal SetupHours = 0m,
    [Label("en", "Run hours"), Label("et", "Töötunnid")] decimal RunHours = 0m,
    [Label("en", "Crew size"), Label("et", "Meeskonna suurus")] decimal CrewSize = 1m,
    [Label("en", "Subcontract price"), Label("et", "Allhanke hind")] decimal? SubcontractPrice = null,
    [Label("en", "Abnormal tolerance %"), Label("et", "Ebatavalise kao lubatud %")] decimal? AbnormalTolerancePercent = null);

/// <summary>Creates or replaces a draft routing version (<c>routing.save-version</c>) of <c>routing/{company}:{itemNo}</c>.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="VersionCode">The version.</param>
/// <param name="ValidFrom">The first day it may be used.</param>
/// <param name="Operations">The operations.</param>
/// <param name="StandardLotSize">The lot the setup hours are spread over, > 0, default 1.</param>
[ContractName("routing.save-version")]
[Label("en", "Save routing version")]
[Label("et", "Salvesta marsruudi versioon")]
public sealed record SaveRoutingVersion(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Version"), Label("et", "Versioon")] string VersionCode,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Operations"), Label("et", "Operatsioonid")] IReadOnlyList<RoutingOperation> Operations,
    [Label("en", "Standard lot size"), Label("et", "Standardpartii suurus")] decimal StandardLotSize = 1m) : Command(CommandId);

/// <summary>Certifies a draft routing version (<c>routing.certify</c>).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="VersionCode">The version.</param>
[ContractName("routing.certify")]
[Label("en", "Certify routing version")]
[Label("et", "Kinnita marsruudi versioon")]
public sealed record CertifyRoutingVersion(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Version"), Label("et", "Versioon")] string VersionCode) : Command(CommandId);

/// <summary>Closes a certified routing version (<c>routing.close-version</c>).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="VersionCode">The version.</param>
[ContractName("routing.close-version")]
[Label("en", "Close routing version")]
[Label("et", "Sulge marsruudi versioon")]
public sealed record CloseRoutingVersion(
    Guid CommandId,
    [Label("en", "Item"), Label("et", "Kaup"), Reference(InventoryReadNames.Item)] string ItemNo,
    [Label("en", "Version"), Label("et", "Versioon")] string VersionCode) : Command(CommandId);

/// <summary>A routing version was saved as a draft.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="VersionCode">The version.</param>
/// <param name="ValidFrom">Valid from.</param>
/// <param name="StandardLotSize">The standard lot size.</param>
/// <param name="Operations">The operations.</param>
[ContractName("routing.version-saved")]
[Label("et", "Marsruudi versioon salvestatud")]
public sealed record RoutingVersionSaved(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Routing version"), Label("et", "Marsruudi versioon")] string VersionCode,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Standard lot size"), Label("et", "Standardpartii suurus")] decimal StandardLotSize,
    [Label("en", "Operations"), Label("et", "Operatsioonid")] IReadOnlyList<RoutingOperation> Operations) : Event;

/// <summary>A routing version was certified.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="VersionCode">The version.</param>
/// <param name="CertifiedBy">The actor id.</param>
[ContractName("routing.version-certified")]
[Label("et", "Marsruudi versioon kinnitatud")]
public sealed record RoutingVersionCertified(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Routing version"), Label("et", "Marsruudi versioon")] string VersionCode,
    [Label("en", "Certified by"), Label("et", "Kinnitaja")] string CertifiedBy) : Event;

/// <summary>A routing version was closed.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="VersionCode">The version.</param>
[ContractName("routing.version-closed")]
[Label("et", "Marsruudi versioon suletud")]
public sealed record RoutingVersionClosed(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Routing version"), Label("et", "Marsruudi versioon")] string VersionCode) : Event;

/// <summary>One version of a routing.</summary>
/// <param name="VersionCode">The version.</param>
/// <param name="ValidFrom">Valid from.</param>
/// <param name="Status">Draft, certified or closed.</param>
/// <param name="StandardLotSize">The standard lot size.</param>
/// <param name="Operations">The operations.</param>
/// <param name="CertifiedBy">Who certified it.</param>
public sealed record RoutingVersionState(
    [Label("en", "Version"), Label("et", "Versioon")] string VersionCode,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Status"), Label("et", "Olek")] VersionStatus Status,
    [Label("en", "Standard lot size"), Label("et", "Standardpartii suurus"), Scale(6)] decimal StandardLotSize,
    [Label("en", "Operations"), Label("et", "Operatsioonid")] IReadOnlyList<RoutingOperation> Operations,
    [Label("en", "Certified by"), Label("et", "Kinnitaja")] string? CertifiedBy);

/// <summary>The routing stream <c>routing/{company}:{itemNo}</c>.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Versions">Its versions in the order they were first saved.</param>
public sealed record RoutingState(string ItemNo, IReadOnlyList<RoutingVersionState> Versions);

/// <summary>A cycle of the production graph: a strongly connected component of non-standard items.</summary>
/// <param name="Key">The lowest item no. of its members.</param>
/// <param name="Members">Its member items, ordinal order.</param>
/// <param name="FormedOn">The date of the edge that closed the loop (a BOM version's valid-from or a consumption's date).</param>
public sealed record ProductionCycle(string Key, IReadOnlyList<string> Members, DateOnly FormedOn);

/// <summary>The production graph row of one item, <c>production-graph-item/{company}:{item}</c>.</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="MadeFrom">The items it is made from (edges "made from"), ordinal order.</param>
/// <param name="UsedIn">The items it is used in (edges "used in"), ordinal order.</param>
/// <param name="Cycle">The cycle it is a member of, or null.</param>
[Label("en", "Item in the production structure"), Label("et", "Kaup tootmise struktuuris")]
public sealed record ProductionGraphItemRow(string ItemNo, IReadOnlyList<string> MadeFrom, IReadOnlyList<string> UsedIn, ProductionCycle? Cycle);

/// <summary>Rolls up standard costs (<c>standard-cost.roll-up</c>): every made item in the BOM trees of the named items, components first.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="VersionCode">The cost version.</param>
/// <param name="ItemNos">1–500 items.</param>
[ContractName("standard-cost.roll-up")]
[Label("en", "Roll up standard cost")]
[Label("et", "Arvuta standardkulu")]
public sealed record RollUpStandardCost(
    Guid CommandId,
    [Label("en", "Cost version"), Label("et", "Kuluversioon"), Reference(StandardCostReadNames.CostVersion)] string VersionCode,
    [Label("en", "Items"), Label("et", "Kaubad"), Reference(InventoryReadNames.Item)] IReadOnlyList<string> ItemNos) : Command(CommandId);

/// <summary>A row of <c>bom.where-used</c>: one certified BOM version line that uses the component.</summary>
/// <param name="Id">The row id.</param>
/// <param name="ComponentItemNo">The component.</param>
/// <param name="ItemNo">The BOM's item.</param>
/// <param name="VersionCode">The BOM version.</param>
/// <param name="QuantityPer">The line's quantity.</param>
[Label("en", "Where used")]
[Label("et", "Kasutuskohad")]
public sealed record BomWhereUsedRow(
    [Hidden] string Id,
    [Label("en", "Component"), Label("et", "Komponent"), Filter(Lookup = InventoryReadNames.Item)] string ComponentItemNo,
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "BOM version"), Label("et", "Koosluse versioon")] string VersionCode,
    [Label("en", "Quantity per"), Label("et", "Kogus ühiku kohta"), Scale(6)] decimal QuantityPer);

/// <summary>
/// The where-used record of a component in a BOM version (<c>manufacturing.bom-where-used</c>): saved when the version is
/// certified and again, no longer <paramref name="Certified"/>, when it is closed.
/// </summary>
/// <param name="ComponentItemNo">The component.</param>
/// <param name="ItemNo">The BOM's item.</param>
/// <param name="VersionCode">The BOM version.</param>
/// <param name="QuantityPer">The component's quantity in the version (lines of the same component added).</param>
/// <param name="Certified">False once the version is closed.</param>
[Label("en", "BOM component use"), Label("et", "Koosluse komponendi kasutus")]
public sealed record BomWhereUsedState(string ComponentItemNo, string ItemNo, string VersionCode, decimal QuantityPer, bool Certified);

/// <summary>The <c>bom</c> record view (id = item no.).</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Versions">The versions with status, valid-from, lines and who certified them.</param>
/// <param name="HasDraft">"true" while a version is a draft (offers Certify; operations-web.md).</param>
/// <param name="HasCertified">"true" while a version is certified (offers Close version; operations-web.md).</param>
[Label("en", "BOM"), Label("et", "Kooslus")]
public sealed record BomView(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Versions"), Label("et", "Versioonid")] IReadOnlyList<BomVersionState> Versions,
    [Hidden] string HasDraft = "false",
    [Hidden] string HasCertified = "false");

/// <summary>The <c>routing</c> record view (id = item no.).</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="Versions">The versions with status, valid-from, operations and who certified them.</param>
/// <param name="HasDraft">"true" while a version is a draft (offers Certify; operations-web.md).</param>
/// <param name="HasCertified">"true" while a version is certified (offers Close version; operations-web.md).</param>
[Label("en", "Routing"), Label("et", "Marsruut")]
public sealed record RoutingView(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Versions"), Label("et", "Versioonid")] IReadOnlyList<RoutingVersionState> Versions,
    [Hidden] string HasDraft = "false",
    [Hidden] string HasCertified = "false");

/// <summary>The names of the manufacturing reads.</summary>
public static class ManufacturingReadNames
{
    /// <summary>The work center lookup and record.</summary>
    public const string WorkCenter = "work-center";

    /// <summary>The BOM record (id = item no.).</summary>
    public const string Bom = "bom";

    /// <summary>The routing record (id = item no.).</summary>
    public const string Routing = "routing";

    /// <summary>Where a component is used (filter <c>componentItemNo</c>).</summary>
    public const string BomWhereUsed = "bom.where-used";
}

/// <summary>The streams and rows of the manufacturing module. Keys are <c>{company:D}:{parts}</c>.</summary>
public static class ManufacturingStreams
{
    /// <summary>Work center records.</summary>
    public const string WorkCenterCategory = "manufacturing.work-center";

    /// <summary>Overhead rule records.</summary>
    public const string OverheadRuleCategory = "manufacturing.overhead-rule";

    /// <summary>BOM streams.</summary>
    public const string BomCategory = "manufacturing.bom";

    /// <summary>Routing streams.</summary>
    public const string RoutingCategory = "manufacturing.routing";

    /// <summary>Manufacturing posting setup records.</summary>
    public const string PostingSetupCategory = "manufacturing.posting-setup";

    /// <summary>Manufacturing settings records.</summary>
    public const string SettingsCategory = "manufacturing.settings";

    /// <summary>Production graph rows.</summary>
    public const string GraphItemCategory = "manufacturing.production-graph-item";

    /// <summary>The row of WIP accounts the setups named, per company (<c>manufacturing-account-uses/{company}</c>).</summary>
    public const string AccountUsesCategory = "manufacturing.account-uses";

    /// <summary>The record directory of the overhead rules, per company.</summary>
    public const string OverheadRuleDirectoryCategory = "manufacturing.overhead-rule-directory";

    /// <summary>The where-used records: one per component of a certified BOM version (<c>bom.where-used</c>).</summary>
    public const string WhereUsedCategory = "manufacturing.bom-where-used";

    /// <summary>The where-used record of a component in a BOM version.</summary>
    /// <param name="company">The company.</param>
    /// <param name="componentItemNo">The component.</param>
    /// <param name="itemNo">The BOM's item.</param>
    /// <param name="versionCode">The BOM version.</param>
    /// <returns>The stream.</returns>
    public static StreamId WhereUsed(CompanyId company, string componentItemNo, string itemNo, string versionCode) =>
        StreamId.For(WhereUsedCategory, Key(company, componentItemNo, itemNo, versionCode));

    /// <summary>The account uses row of a company.</summary>
    /// <param name="company">The company.</param>
    /// <returns>The stream.</returns>
    public static StreamId AccountUses(CompanyId company) => StreamId.For(AccountUsesCategory, CompanyKey(company));

    /// <summary>The overhead rule directory of a company (its rules' record keys).</summary>
    /// <param name="company">The company.</param>
    /// <returns>The stream.</returns>
    public static StreamId OverheadRuleDirectory(CompanyId company) => StreamId.For(OverheadRuleDirectoryCategory, CompanyKey(company));

    /// <summary>The work center record.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The work center.</param>
    /// <returns>The stream.</returns>
    public static StreamId WorkCenter(CompanyId company, string code) => StreamId.For(WorkCenterCategory, Key(company, code));

    /// <summary>The overhead rule record.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The rule.</param>
    /// <returns>The stream.</returns>
    public static StreamId OverheadRule(CompanyId company, string code) => StreamId.For(OverheadRuleCategory, Key(company, code));

    /// <summary>The BOM stream <c>{company}:{item}:{alternative}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The item.</param>
    /// <param name="alternative">The alternative.</param>
    /// <returns>The stream.</returns>
    public static StreamId Bom(CompanyId company, string itemNo, string alternative = "1") => StreamId.For(BomCategory, Key(company, itemNo, alternative));

    /// <summary>The key prefix of every BOM alternative of an item (<c>{company}:{itemNo}:</c>).</summary>
    public static string BomAlternativesPrefix(CompanyId company, string itemNo) => Key(company, itemNo, string.Empty);

    /// <summary>The routing stream.</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The item.</param>
    /// <returns>The stream.</returns>
    public static StreamId Routing(CompanyId company, string itemNo) => StreamId.For(RoutingCategory, Key(company, itemNo));

    /// <summary>The manufacturing posting setup record.</summary>
    /// <param name="company">The company.</param>
    /// <param name="productGroup">The product posting group.</param>
    /// <returns>The stream.</returns>
    public static StreamId PostingSetup(CompanyId company, string productGroup) => StreamId.For(PostingSetupCategory, Key(company, productGroup));

    /// <summary>The company's manufacturing settings record.</summary>
    /// <param name="company">The company.</param>
    /// <returns>The stream.</returns>
    public static StreamId Settings(CompanyId company) => StreamId.For(SettingsCategory, CompanyKey(company));

    /// <summary>The production graph row of an item.</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The item.</param>
    /// <returns>The stream.</returns>
    public static StreamId GraphItem(CompanyId company, string itemNo) => StreamId.For(GraphItemCategory, Key(company, itemNo));

    private static string CompanyKey(CompanyId company) => company.Value.ToString("D", System.Globalization.CultureInfo.InvariantCulture);

    private static string Key(CompanyId company, params string[] parts) => CompanyKey(company) + ":" + string.Join(':', parts);
}
