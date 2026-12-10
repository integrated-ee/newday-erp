using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// M3 PENDING MEMBERS (test-first, #516). M3 adds members to records that already exist in src (MF192 and errata
/// E23–E25): <c>bom.save-version</c> gains <c>alternative</c> and <c>allocation</c>; <c>bom.certify</c> and
/// <c>bom.close-version</c> gain <c>alternative</c>; <c>production.create-order</c> gains <c>batches</c> and
/// <c>allocation</c>; <c>item.create</c> and <c>item.update</c> gain <c>defaultBomAlternative</c>; the purchase line gains
/// <c>chargeReceiptNo</c> and <c>chargeReceiptLineNo</c>; the stock movement row gains the late-cost <c>rule</c> (I-M5). The tests set them only through these helpers, so the shapes
/// live in one place. Each body throws until the member exists; the message carries the expression that replaces it, and
/// nothing else in the tests should need to change. The new types are listed in M3/SIGNATURES.md.
/// </summary>
public static class M3PendingMembers
{
    /// <summary>
    /// <c>stock-movement kind landed-cost</c> (I-M5): <c>StockMovementKind.LandedCost</c> once it exists. Parsed by name so the
    /// tests compile before it does; replace the body with <c>StockMovementKind.LandedCost</c>.
    /// </summary>
    public static StockMovementKind LandedCost => StockMovementKind.LandedCost;

    /// <summary>A version of BOM alternative <paramref name="alternative"/> (<c>bom/{company}:{item}:{alternative}</c>).</summary>
    public static SaveBomVersion WithAlternative(this SaveBomVersion version, string alternative) =>
        version with { Alternative = alternative };

    /// <summary>The co-product allocation of the version: method, weights on the outputs, and the price list for sales value.</summary>
    public static SaveBomVersion WithAllocation(this SaveBomVersion version, BomAllocation allocation) =>
        version with { Allocation = allocation };

    /// <summary>Certifies a version of alternative <paramref name="alternative"/> (erratum E25).</summary>
    public static CertifyBomVersion WithAlternative(this CertifyBomVersion certify, string alternative) =>
        certify with { Alternative = alternative };

    /// <summary>Closes a version of alternative <paramref name="alternative"/> (erratum E25).</summary>
    public static CloseBomVersion WithAlternative(this CloseBomVersion close, string alternative) =>
        close with { Alternative = alternative };

    /// <summary>A co-product order of <paramref name="batches"/> batches (erratum E24).</summary>
    public static CreateProductionOrder WithBatches(this CreateProductionOrder order, decimal batches) =>
        order with { Batches = batches };

    /// <summary>A change of a co-product order's batches (erratum E39: <c>production.change-order</c> gains <c>batches</c>).</summary>
    public static ChangeProductionOrder WithBatches(this ChangeProductionOrder change, decimal batches) =>
        change with { Batches = batches };

    /// <summary>The order's override of the BOM's allocation (erratum E24).</summary>
    public static CreateProductionOrder WithAllocation(this CreateProductionOrder order, BomAllocation allocation) =>
        order with { Allocation = allocation };

    /// <summary>The BOM alternative the roll-up and orders without one use (default <c>1</c>; erratum E25).</summary>
    public static CreateItem WithDefaultBomAlternative(this CreateItem item, string alternative) =>
        item with { DefaultBomAlternative = alternative };

    /// <summary>A landed-cost charge on a receipt line instead of a receipt match (O-M2; erratum E23).</summary>
    public static PurchaseLine WithCharge(this PurchaseLine line, string receiptNo, int receiptLineNo) =>
        line with { ChargeReceiptNo = receiptNo, ChargeReceiptLineNo = receiptLineNo };

    /// <summary>The late-cost rule a <c>price-difference</c> or <c>landed-cost</c> row records (I-M5; null on rows before M3 = 1).</summary>
    public static int? RuleOf(this StockMovementRow row) =>
        row.Rule;
}
