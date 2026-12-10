using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders;

/// <summary>
/// Answers <see cref="InventorySlots.PartyNames"/> (docs/specs/manufacturing.md, "Lot traceability (M5)"): the name of the
/// customer or vendor an order document's stock movement line names, as the party's record holds it now. Display only.
/// </summary>
internal sealed class TracePartyNames : IChainedProvider<StockPartyNameRequest, string?>
{
    public string? Provide(StockPartyNameRequest request, string? previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        if (previous is not null || !Guid.TryParse(request.Party.Id, out var id))
        {
            return previous;
        }

        return request.Party.Kind switch
        {
            SalesStreams.CustomerPartyKind => reads.Use<CustomerState, string?>(SalesStreams.Customer(request.Company, id), c => c?.Name),
            PurchaseStreams.VendorPartyKind => reads.Use<VendorState, string?>(PurchaseStreams.Vendor(request.Company, id), v => v?.Name),
            _ => null,
        };
    }
}
