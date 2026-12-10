using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

/// <summary>
/// <c>item.costing-method-change-effect</c> (docs/specs/manufacturing.md, I-M6, decision 88): per stock stream of the
/// item, the quantity, carrying amount and FIFO value at the date, the same figures <c>item.change-costing-method</c>
/// restates with <c>openingValue</c> <c>fifo</c>. Reads the item's streams from the stock directory.
/// </summary>
internal static class MethodChangeReads
{
    internal static IModuleBuilder Register(IModuleBuilder builder) => builder
        .Query(QueryDefinition.For<CostingMethodChangeEffectRow>(InventoryM2ReadNames.CostingMethodChangeEffect, InventoryReadNames.Item, EffectAsync));

    private static async Task<QueryPage> EffectAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        if (request.Filters.GetValueOrDefault("itemNo") is not { Length: > 0 } item)
        {
            throw new QueryRefusedException(new TypedError(
                "query.parameter-required", "item.costing-method-change-effect names its item: give itemNo.", "itemNo", "effect-names-item"));
        }

        var text = request.Filters.GetValueOrDefault("date");
        if (text is not { Length: > 0 } || !DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            throw new QueryRefusedException(new TypedError(
                "query.parameter-required", "item.costing-method-change-effect needs the date of the change: give date as yyyy-MM-dd.", "date", "effect-names-date"));
        }

        async ValueTask<object?> Get(StreamId stream) => (await scope.State.GetStateAsync(scope.Tenant, stream, ct).ConfigureAwait(false))?.State;

        var company = await Get(FinanceStreams.Company(scope.Company)).ConfigureAwait(false) as CompanyState;
        var decimals = company?.BaseCurrencyDecimals ?? 2;
        var directory = await Get(InventoryStreams.Directory(scope.Company)).ConfigureAwait(false) as StockDirectoryRow;
        var locations = (directory?.Entries ?? []).Where(e => e.ItemNo == item).Select(e => e.LocationCode).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var rows = new List<object>();
        foreach (var location in locations)
        {
            var values = await MethodChangeValues.At(scope.Company, item, location, date, decimals, Get).ConfigureAwait(false);
            rows.Add(new CostingMethodChangeEffectRow(
                ListKeys.Join(item, location), item, location, values.Quantity, values.Carrying, values.Fifo, values.Fifo - values.Carrying));
        }

        return new QueryPage(rows, null);
    }
}
