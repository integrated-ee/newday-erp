using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// M2 PENDING MEMBERS (test-first, #151). M2 adds members to commands and values that already exist in src (MF192):
/// <c>item.create</c>/<c>item.update</c> gain <c>lotAttributes</c> and <c>lengthIsQuantity</c>; inbound lines gain
/// <c>lotAttributes</c>; <c>inventory.set-posting-setup</c> gains <c>productionConsumptionAccount</c>;
/// <c>manufacturing.set-settings</c> gains <c>capitalisationAccount</c>; BOM lines and routing operations gain
/// <c>abnormalTolerancePercent</c>; <c>bom.save-version</c> gains <c>overOutputTolerancePercent</c>; <c>overhead-rule.set</c>
/// gains <c>behaviour</c>, <c>normalCapacityHours</c>, <c>expenseAccounts</c> (with a dimension filter). A test project
/// cannot add a constructor parameter to a src record, so the tests set them through these helpers. Each body throws
/// until the member exists; THE IMPLEMENTATION REPLACES EACH BODY WITH THE <c>with</c> EXPRESSION IN ITS COMMENT, and
/// changes nothing else in the tests.
/// </summary>
public static class PendingMembers
{
    private static NotImplementedException Pending(string member) => new($"M2 pending member: {member} (#151).");

    /// <summary><c>item with { LotAttributes = attributes, LengthIsQuantity = lengthIsQuantity }</c></summary>
    public static CreateItem WithLotAttributes(this CreateItem item, IReadOnlyList<LotAttribute> attributes, bool lengthIsQuantity = false) =>
        item with { LotAttributes = attributes, LengthIsQuantity = lengthIsQuantity };

    /// <summary><c>item with { LotAttributes = attributes }</c></summary>
    public static UpdateItem WithLotAttributes(this UpdateItem item, IReadOnlyList<LotAttribute> attributes) =>
        item with { LotAttributes = attributes };

    /// <summary><c>line with { LotAttributes = attributes }</c></summary>
    public static StockReceiptLine WithLotAttributes(this StockReceiptLine line, LotAttributes attributes) =>
        line with { LotAttributes = attributes };

    /// <summary><c>line with { LotAttributes = attributes }</c></summary>
    public static PurchaseReceiptLineInput WithLotAttributes(this PurchaseReceiptLineInput line, LotAttributes attributes) =>
        line with { LotAttributes = attributes };

    /// <summary><c>setup with { ProductionConsumptionAccount = account }</c></summary>
    public static SetInventoryPostingSetup WithProductionConsumptionAccount(this SetInventoryPostingSetup setup, string? account) =>
        setup with { ProductionConsumptionAccount = account };

    /// <summary><c>settings with { CapitalisationAccount = account }</c></summary>
    public static SetManufacturingSettings WithCapitalisationAccount(this SetManufacturingSettings settings, string? account) =>
        settings with { CapitalisationAccount = account };

    /// <summary><c>line with { AbnormalTolerancePercent = percent }</c></summary>
    public static BomLine WithAbnormalTolerance(this BomLine line, decimal percent) =>
        line with { AbnormalTolerancePercent = percent };

    /// <summary><c>version with { OverOutputTolerancePercent = percent }</c></summary>
    public static SaveBomVersion WithOverOutputTolerance(this SaveBomVersion version, decimal percent) =>
        version with { OverOutputTolerancePercent = percent };

    /// <summary><c>operation with { AbnormalTolerancePercent = percent }</c></summary>
    public static RoutingOperation WithAbnormalTolerance(this RoutingOperation operation, decimal percent) =>
        operation with { AbnormalTolerancePercent = percent };

    /// <summary>
    /// <c>rule with { Behaviour = OverheadBehaviour.Fixed, NormalCapacityHours = normalCapacityHours, ExpenseAccounts =
    /// expenseAccounts, ExpenseFilter = filter }</c>
    /// </summary>
    public static SetOverheadRule AsFixed(this SetOverheadRule rule, decimal normalCapacityHours, IReadOnlyList<string> expenseAccounts, DimensionValueRef? filter = null) =>
        rule with { Behaviour = OverheadBehaviour.Fixed, NormalCapacityHours = normalCapacityHours, ExpenseAccounts = expenseAccounts, ExpenseFilter = filter };
}
