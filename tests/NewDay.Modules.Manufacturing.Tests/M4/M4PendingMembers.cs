using NewDay.Modules.Orders;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// M4 PENDING MEMBERS (test-first, #523). M4 adds members to records that already exist in src (MF192 and errata E43,
/// E47): <c>purchase.create-order</c> and <c>purchase.change-order</c> lines gain <c>kind</c>, <c>productionOrderNo</c> and
/// <c>operationNo</c>, and <c>itemNo</c> becomes required only for <c>item</c> lines (so <c>PurchaseOrderLineInput.ItemNo</c>
/// becomes <c>string?</c>); the order's line (<c>PurchaseOrderLine</c>) carries them; <c>purchase.post-receipt</c> lines
/// gain <c>forUnit</c>; a production order's operation counts what subcontract receipts did (<c>DoneQuantity</c>). The tests
/// touch them only through these helpers, so the shapes live in one place. Each body throws until the member exists; the
/// message carries the expression that replaces the body, and nothing else in the tests should need to change. The new
/// types are in <c>Stubs/</c> and listed in M4/SIGNATURES.md.
/// </summary>
public static class M4PendingMembers
{
    /// <summary>A <c>subcontract</c> purchase order line: no item, no location (MF192).</summary>
    public static PurchaseOrderLineInput SubcontractLine(string productionOrderNo, int operationNo, decimal quantity, decimal? unitPrice) =>
        new PurchaseOrderLineInput(ItemNo: null, quantity, unitPrice, Kind: PurchaseOrderLineKind.Subcontract, ProductionOrderNo: productionOrderNo, OperationNo: operationNo);

    /// <summary>An <c>item</c> line that names no item (MF192: <c>itemNo</c> is required only for item lines).</summary>
    public static PurchaseOrderLineInput ItemLineWithoutItem(decimal quantity, decimal unitPrice) =>
        new PurchaseOrderLineInput(ItemNo: null, quantity, unitPrice, Kind: PurchaseOrderLineKind.Item);

    /// <summary>A <c>subcontract</c> line that also names an item and a location, which a subcontract line has not.</summary>
    public static PurchaseOrderLineInput SubcontractLineWithItem(string productionOrderNo, int operationNo, string itemNo, decimal quantity, decimal unitPrice) =>
        new PurchaseOrderLineInput(itemNo, quantity, unitPrice, LocationCode: "PLANT", Kind: PurchaseOrderLineKind.Subcontract, ProductionOrderNo: productionOrderNo, OperationNo: operationNo);

    /// <summary>A <c>subcontract</c> line without the production order it works on.</summary>
    public static PurchaseOrderLineInput SubcontractLineWithoutOrder(int operationNo, decimal quantity, decimal unitPrice) =>
        new PurchaseOrderLineInput(ItemNo: null, quantity, unitPrice, Kind: PurchaseOrderLineKind.Subcontract, OperationNo: operationNo);

    /// <summary>The same line as a line of a change (<c>purchase.change-order</c> names existing lines by number).</summary>
    public static PurchaseOrderLineInput AsLine(this PurchaseOrderLineInput line, int lineNo) => line with { LineNo = lineNo };

    /// <summary>The unit a subcontract receipt line's cost goes to (erratum E43).</summary>
    public static PurchaseReceiptLineInput WithForUnit(this PurchaseReceiptLineInput line, SubcontractUnit unit) =>
        line with { ForUnit = unit };

    /// <summary>The line's kind as the order keeps it.</summary>
    public static PurchaseOrderLineKind KindOf(this PurchaseOrderLine line) =>
        line.Kind;

    /// <summary>The production order a subcontract line works on (null on an item line).</summary>
    public static string? ProductionOrderNoOf(this PurchaseOrderLine line) =>
        line.ProductionOrderNo;

    /// <summary>The operation a subcontract line works on (null on an item line).</summary>
    public static int? OperationNoOf(this PurchaseOrderLine line) =>
        line.OperationNo;

    /// <summary>What subcontract receipts did on the operation, net of their reversals (MF140 "op 10 done 5", MF146 "done 0").</summary>
    public static decimal DoneOf(this ProductionOperation operation) =>
        operation.DoneQuantity;

    /// <summary>The production order of a subcontract receipt line's row in <c>purchase.received-not-invoiced</c> (erratum E52; null on item lines).</summary>
    public static string? ProductionOrderNoOf(this ReceivedNotInvoicedRow row) =>
        row.ProductionOrderNo;

    /// <summary>The operation of a subcontract receipt line's row in <c>purchase.received-not-invoiced</c> (erratum E52; null on item lines).</summary>
    public static int? OperationNoOf(this ReceivedNotInvoicedRow row) =>
        row.OperationNo;
}
