using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Orders;

/// <summary>
/// Answers <see cref="InventorySlots.DocumentRecords"/> (docs/specs/operations-web.md "[Link] on the stock ledger"): a
/// reversal opens the first of purchase receipt, sales shipment, purchase return and sales return whose stream exists for
/// the number (inventory's stock document is asked before); a price difference opens the purchase invoice, else the
/// purchase credit memo, of that number. Pure: reads committed state only.
/// </summary>
internal sealed class LedgerDocumentRecords : IChainedProvider<StockDocumentRecordRequest, string?>
{
    public string? Provide(StockDocumentRecordRequest request, string? previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        if (previous is not null || string.IsNullOrWhiteSpace(request.DocumentNo))
        {
            return previous;
        }

        var company = request.Company;
        var no = request.DocumentNo;
        return request.Kind switch
        {
            StockMovementKind.Reversal =>
                reads.Use<PurchaseReceiptState, bool>(OrderStreams.PurchaseReceipt(company, no), s => s is not null) ? OrderReadNames.PurchaseReceipt
                : reads.Use<SalesShipmentState, bool>(OrderStreams.SalesShipment(company, no), s => s is not null) ? OrderReadNames.SalesShipment
                : reads.Use<PurchaseReturnState, bool>(OrderStreams.PurchaseReturn(company, no), s => s is not null) ? OrderReadNames.PurchaseReturn
                : reads.Use<SalesReturnState, bool>(OrderStreams.SalesReturn(company, no), s => s is not null) ? OrderReadNames.SalesReturn
                : null,
            StockMovementKind.PriceDifference or StockMovementKind.LandedCost =>
                reads.Use<PurchaseInvoiceState, bool>(PurchaseStreams.Invoice(company, no), s => s is not null) ? PurchaseReadNames.Invoice
                : reads.Use<PurchaseCreditMemoState, bool>(PurchaseStreams.CreditMemo(company, no), s => s is not null) ? PurchaseReadNames.CreditMemo
                : null,
            _ => null,
        };
    }
}
