using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Orders.Tests.PriceRules;

/// <summary>
/// PRICE RULES PENDING MEMBERS (test-first, #549). docs/specs/price-rules.md adds members to Orders types that already
/// exist: the slots <c>OrderSlots.SalesPrice</c> and <c>OrderSlots.PurchasePrice</c>, the optional sales
/// <c>UnitPrice</c> (<c>decimal?</c>, default null) and the hidden <c>PriceRule</c> of both line inputs, and
/// <c>PriceRule</c> on the line records and read rows. A test project cannot add them, so the tests reach them through
/// these helpers. Each body throws (or takes today's constructor where today's type can express the call) until the
/// member exists. THE IMPLEMENTATION REPLACES EACH BODY WITH THE EXPRESSION IN ITS COMMENT, and changes nothing else in
/// the tests. Planning.Tests links this file (and PendingPlanningPrice.cs there covers <c>SavedProposal.PriceDefaulted</c>).
/// </summary>
public static class PendingPrice
{
    private static NotImplementedException Pending(string member) => new($"Price rules pending member: {member} (#549).");

    /// <summary><c>OrderSlots.SalesPrice</c></summary>
    public static ProviderSlot<SalesPriceRequest, SalesPriceAnswer> SalesPrice => OrderSlots.SalesPrice;

    /// <summary><c>OrderSlots.PurchasePrice</c></summary>
    public static ProviderSlot<PurchasePriceRequest, PurchasePriceAnswer> PurchasePrice => OrderSlots.PurchasePrice;

    /// <summary>
    /// <c>new SalesOrderLineInput(item, quantity, unitPrice, location, description, taxCategory, dimensions, lineNo, priceRule)</c>.
    /// Until then a line with a price and no marker uses today's constructor.
    /// </summary>
    public static SalesOrderLineInput SoLine(
        string item,
        decimal quantity,
        decimal? unitPrice,
        string? location = null,
        IReadOnlyList<DimensionValueRef>? dimensions = null,
        int? lineNo = null,
        string? description = null,
        string? taxCategory = null,
        string? priceRule = null) =>
        new(item, quantity, unitPrice, location, description, taxCategory, dimensions, lineNo, priceRule);

    /// <summary>
    /// <c>new PurchaseOrderLineInput(item, quantity, unitPrice, location, description, expectedDate, dimensions, lineNo, PriceRule: priceRule)</c>.
    /// Until then a line without a marker uses today's constructor.
    /// </summary>
    public static PurchaseOrderLineInput PoLine(
        string item,
        decimal quantity,
        decimal? unitPrice,
        string? location = null,
        IReadOnlyList<DimensionValueRef>? dimensions = null,
        int? lineNo = null,
        string? description = null,
        DateOnly? expectedDate = null,
        string? priceRule = null) =>
        new(item, quantity, unitPrice, location, description, expectedDate, dimensions, lineNo, PriceRule: priceRule);

    /// <summary><c>line.UnitPrice</c> (a <c>decimal?</c> once the sales price is optional; today a <c>decimal</c>).</summary>
    public static decimal? UnitPriceOf(SalesOrderLineInput line) => line.UnitPrice;

    /// <summary><c>line.PriceRule</c></summary>
    public static string? PriceRuleOf(SalesOrderLineInput line) => line.PriceRule;

    /// <summary><c>line.PriceRule</c></summary>
    public static string? PriceRuleOf(PurchaseOrderLineInput line) => line.PriceRule;

    /// <summary><c>line.PriceRule</c></summary>
    public static string? PriceRuleOf(SalesOrderLine line) => line.PriceRule;

    /// <summary><c>line.PriceRule</c></summary>
    public static string? PriceRuleOf(PurchaseOrderLine line) => line.PriceRule;

    /// <summary><c>row.PriceRule</c></summary>
    public static string? PriceRuleOf(SalesOrderLineView row) => row.PriceRule;

    /// <summary><c>row.PriceRule</c></summary>
    public static string? PriceRuleOf(PurchaseOrderLineView row) => row.PriceRule;

    /// <summary><c>row.PriceRule</c></summary>
    public static string? PriceRuleOf(SalesOrderVersionLineView row) => row.PriceRule;

    /// <summary><c>row.PriceRule</c></summary>
    public static string? PriceRuleOf(PurchaseOrderVersionLineView row) => row.PriceRule;
}
