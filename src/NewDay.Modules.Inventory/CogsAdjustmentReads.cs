using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// <c>cogs.adjustments</c> (docs/specs/manufacturing.md, "Read models", MF185): the CA lines on cost of goods sold
/// accounts that forward a revaluation to a sale, with the shipment each adjusts and whether that sale is of an earlier
/// month than the line (<c>earlierSale</c>, as the journal line carries it). A list index by posting date: O(page).
/// </summary>
internal static class CogsAdjustmentReads
{
    private const string DateIndex = "inventory.cogs-adjustment-date";

    internal static IModuleBuilder Register(IModuleBuilder builder) => builder
        .ListIndex<CogsAdjustmentState>(DateIndex, InventoryM2Streams.CogsAdjustmentCategory, (s, a) =>
            [new ListIndexEntry(ListKeys.Company(s), ListKeys.Join(ListKeys.Date(a.PostingDate), ListKeys.Number(a.DocumentNo), a.N.ToString("D6", CultureInfo.InvariantCulture)))])
        .Query(QueryDefinition.For<CogsAdjustmentRow>(InventoryM2ReadNames.CogsAdjustments, InventoryReadNames.Item, AdjustmentsAsync));

    private static async Task<QueryPage> AdjustmentsAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var from = Date(request, "from");
        var to = Date(request, "to");
        var item = request.Filters.GetValueOrDefault("itemNo");
        var customer = request.Filters.GetValueOrDefault("customerId") is { Length: > 0 } text
            ? Guid.TryParse(text, out var id) ? id : throw new QueryRefusedException(new TypedError("query.parameter-invalid", "customerId is a customer's id.", "customerId", "cogs-customer-id"))
            : (Guid?)null;
        var scan = new ListIndexScan(ListKeys.Company(scope.Company), false)
        {
            Low = from is { } f ? ListKeys.Date(f) : null,
            High = to is { } t ? ListKeys.RangeEnd(ListKeys.Date(t)) : null,
            Keep = item is null && customer is null ? null : r => r.State is CogsAdjustmentState a && (item is null || a.ItemNo == item) && (customer is null || a.CustomerId == customer),
        };
        var page = await scope.PageAsync(request, DateIndex, scan, ct).ConfigureAwait(false);
        return page.ToQueryPage(r =>
        {
            var a = (CogsAdjustmentState)r.State;
            return new CogsAdjustmentRow(r.Stream.Key, a.PostingDate, a.DocumentNo, a.Account, a.Amount, a.ItemNo, a.ShipmentNo, a.ShipmentDate, a.CustomerId, a.EarlierSale);
        });
    }

    private static DateOnly? Date(QueryRequest request, string name) =>
        request.Filters.GetValueOrDefault(name) is not { Length: > 0 } text ? null
        : DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date
        : throw new QueryRefusedException(new TypedError("query.parameter-invalid", $"{name} is a date, yyyy-MM-dd.", name, "cogs-date-filter"));
}
