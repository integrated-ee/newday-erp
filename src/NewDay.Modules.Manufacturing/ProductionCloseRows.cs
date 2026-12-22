using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// The rows the period close reads to find the production orders that can still block it (#809, #772,
/// docs/adr/0046-production-close-rows.md): every other order is finished and is not read. Each category has
/// <see cref="Buckets"/> rows per company, <c>{company}:{bucket}</c>, the bucket being the unsigned 64-bit FNV-1a hash of
/// the order number's UTF-16 code units (offset basis 14695981039346656037, prime 1099511628211) modulo 16, written as two
/// digits <c>00</c> to <c>15</c>. Only the kernel writes them, from the events and the record saves they follow; a key
/// function names no row when the event or save changes nothing a row stores, so a posting on an open order touches none.
/// </summary>
public static class ProductionCloseRows
{
    /// <summary>The number of rows of a category per company.</summary>
    public const int Buckets = 16;

    /// <summary>
    /// <c>manufacturing.production-open/{company}:{bucket}</c> (<see cref="ProductionOpenRow"/>): the released orders, and the
    /// closed and cancelled ones with a movement row that is not costed yet.
    /// </summary>
    public const string OpenCategory = "manufacturing.production-open";

    /// <summary><c>manufacturing.production-notified/{company}:{bucket}</c> (<see cref="ProductionOrdersRow"/>): the orders with an unapplied cost notice.</summary>
    public const string NotifiedCategory = "manufacturing.production-notified";

    /// <summary><c>manufacturing.production-unsettled/{company}:{bucket}</c> (<see cref="ProductionOrdersRow"/>): the standard orders with variances pending.</summary>
    public const string UnsettledCategory = "manufacturing.production-unsettled";

    /// <summary>
    /// The order events that can change <see cref="OpenCategory"/>. Of the events that add a movement row, only a
    /// subcontract invoice difference reaches a closed order; the others are refused there, so they are not folded.
    /// </summary>
    internal static readonly Type[] OpenEvents =
    [
        typeof(ProductionOrderReleased), typeof(ProductionOrderCancelled), typeof(ProductionOrderClosed), typeof(ProductionOrderReopened),
        typeof(ProductionSubcontractInvoiced), typeof(ProductionCostRowChanged),
    ];

    private static readonly string ProductionTargetPrefix = InventoryM2Streams.ProductionTarget("");

    /// <summary>The bucket of an order number, as the rows' keys write it. Changing it is a refold.</summary>
    /// <param name="orderNo">The order.</param>
    internal static string Bucket(string orderNo)
    {
        var hash = 14695981039346656037UL;
        foreach (var ch in orderNo)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }

        return Text((int)(hash % Buckets));
    }

    private static string Text(int bucket) => bucket.ToString("D2", CultureInfo.InvariantCulture);

    private static string Key(StreamId stream, string orderNo) => MasterDataHandlers.CompanyPart(stream) + ":" + Bucket(orderNo);

    // ---- what the close reads -------------------------------------------------------------------------------------------

    /// <summary>The orders that can be cost-pending: open, not costed to the end, or with an unapplied notice; in ordinal order.</summary>
    /// <param name="company">The company.</param>
    /// <param name="reads">The read context.</param>
    internal static IReadOnlyCollection<string> CostCandidates(CompanyId company, IReadContext reads)
    {
        var orders = new SortedSet<string>(StringComparer.Ordinal);
        for (var bucket = 0; bucket < Buckets; bucket++)
        {
            orders.UnionWith((reads.Get<ProductionOpenRow>(Row(OpenCategory, company, bucket))?.Orders ?? []).Select(o => o.OrderNo));
            orders.UnionWith(reads.Get<ProductionOrdersRow>(Row(NotifiedCategory, company, bucket))?.Orders ?? []);
        }

        return orders;
    }

    /// <summary>The orders whose variances are pending, in ordinal order.</summary>
    /// <param name="company">The company.</param>
    /// <param name="reads">The read context.</param>
    internal static IReadOnlyCollection<string> Unsettled(CompanyId company, IReadContext reads) => Listed(UnsettledCategory, company, reads);

    /// <summary>The orders with an unapplied cost notice, in ordinal order.</summary>
    /// <param name="company">The company.</param>
    /// <param name="reads">The read context.</param>
    internal static IReadOnlyCollection<string> Notified(CompanyId company, IReadContext reads) => Listed(NotifiedCategory, company, reads);

    private static SortedSet<string> Listed(string category, CompanyId company, IReadContext reads)
    {
        var orders = new SortedSet<string>(StringComparer.Ordinal);
        for (var bucket = 0; bucket < Buckets; bucket++)
        {
            orders.UnionWith(reads.Get<ProductionOrdersRow>(Row(category, company, bucket))?.Orders ?? []);
        }

        return orders;
    }

    private static StreamId Row(string category, CompanyId company, int bucket) => StreamId.For(category, $"{company.Value:D}:{Text(bucket)}");

    // ---- manufacturing.production-open ---------------------------------------------------------------------------------

    /// <summary>
    /// The open row an event changes, or none. An order event does when it changes the order's status from or to released, or
    /// adds a movement row to a closed order. A cost batch does when it processed movement rows and the order was closed
    /// before or after it, or has no cost line: an order that can still be cancelled has none, and its cancel must know
    /// whether an earlier close and reopen are costed. A batch on any other open order changes nothing here.
    /// </summary>
    internal static IReadOnlyList<string> OpenKeys(SyncFoldInput input)
    {
        switch (input.Event)
        {
            case ProductionCostRowChanged:
                var (was, now) = (input.Before as ProductionCostState, input.After as ProductionCostState);
                return now is not null && now.Position != was?.Position && (now.Closed || was is { Closed: true } || now.Lines.Count == 0)
                    ? [Key(input.Stream, now.OrderNo)]
                    : [];

            default:
                var (before, after) = (input.Before as ProductionOrderState, input.After as ProductionOrderState);
                var changes = after is not null && (after.Status == before?.Status
                    ? after.Status == ProductionOrderStatus.Closed && after.Movements != before.Movements
                    : after.Status == ProductionOrderStatus.Released || before?.Status is ProductionOrderStatus.Released or ProductionOrderStatus.Closed);
                return changes ? [Key(input.Stream, after!.No)] : [];
        }
    }

    /// <summary>
    /// Folds an open row. A close, a reopen and a movement row added to a closed order set the entry's
    /// <see cref="ProductionOpenOrder.Uncosted"/> to that row's version, a cost batch that reaches it sets it to 0, and an
    /// order that is not open leaves the row at 0. A batch and an order event of the same order give the same row in either
    /// order.
    /// </summary>
    internal static ProductionOpenRow? FoldOpen(string key, ProductionOpenRow? row, SyncFoldInput input)
    {
        switch (input.Event)
        {
            case ProductionCostRowChanged:
                return input.After is ProductionCostState cost
                    && row?.Orders.FirstOrDefault(o => o.OrderNo == cost.OrderNo) is { Uncosted: > 0 } listed && cost.Position >= listed.Uncosted
                        ? Put(row, listed with { Uncosted = 0 })
                        : row;

            default:
                if (input.After is not ProductionOrderState order)
                {
                    return row;
                }

                // A release row carries no cost, so a release leaves nothing to cost; a cancel adds no row.
                var before = row?.Orders.FirstOrDefault(o => o.OrderNo == order.No)?.Uncosted ?? 0;
                var uncosted = input.Event is ProductionOrderReleased or ProductionOrderCancelled ? before : order.Movements;
                return Put(row, new ProductionOpenOrder(order.No, order.Status == ProductionOrderStatus.Released, uncosted));
        }
    }

    private static ProductionOpenRow Put(ProductionOpenRow? row, ProductionOpenOrder order)
    {
        var others = (row?.Orders ?? []).Where(o => o.OrderNo != order.OrderNo);
        return new ProductionOpenRow([.. (order.Open || order.Uncosted > 0 ? others.Append(order) : others).OrderBy(o => o.OrderNo, StringComparer.Ordinal)]);
    }

    // ---- manufacturing.production-notified and manufacturing.production-unsettled --------------------------------------

    /// <summary>The order whose inbox it is when the inbox has an unapplied notice.</summary>
    private static bool Waits(CostInboxState? inbox) => inbox is not null && inbox.Applied < inbox.Counter;

    /// <summary>The notified row a save of a cost inbox changes: an order's, when it gets its first unapplied notice or its last one is applied.</summary>
    internal static IReadOnlyList<string> NotifiedKeys(StreamId record, CostInboxState? before, CostInboxState after) =>
        after.Target.StartsWith(ProductionTargetPrefix, StringComparison.Ordinal) && Waits(before) != Waits(after)
            ? [Key(record, after.Target[ProductionTargetPrefix.Length..])]
            : [];

    internal static ProductionOrdersRow? FoldNotified(string key, ProductionOrdersRow? row, StreamId record, CostInboxState? before, CostInboxState after) =>
        List(row, after.Target[ProductionTargetPrefix.Length..], Waits(after));

    /// <summary>The unsettled row a save of an order's variance-pending row changes: none when it was pending already, or was not and is not.</summary>
    internal static IReadOnlyList<string> UnsettledKeys(StreamId record, ProductionVariancePendingRow? before, ProductionVariancePendingRow after) =>
        (before?.Pending ?? false) != after.Pending ? [Key(record, after.OrderNo)] : [];

    internal static ProductionOrdersRow? FoldUnsettled(string key, ProductionOrdersRow? row, StreamId record, ProductionVariancePendingRow? before, ProductionVariancePendingRow after) =>
        List(row, after.OrderNo, after.Pending);

    private static ProductionOrdersRow List(ProductionOrdersRow? row, string orderNo, bool listed)
    {
        var others = (row?.Orders ?? []).Where(o => o != orderNo);
        return new ProductionOrdersRow([.. (listed ? others.Append(orderNo) : others).Order(StringComparer.Ordinal)]);
    }
}

/// <summary>A row of <see cref="ProductionCloseRows.OpenCategory"/>: the bucket's orders that are open or not costed to the end.</summary>
/// <param name="Orders">The orders listed, in ordinal order of the number.</param>
public sealed record ProductionOpenRow(IReadOnlyList<ProductionOpenOrder> Orders);

/// <summary>An order in a <see cref="ProductionOpenRow"/>.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="Open">True while the order is released; false once it is closed or cancelled.</param>
/// <param name="Uncosted">
/// The movement row the costing must reach before the order may leave once it is not open: the version of its last close,
/// reopen or later subcontract difference; 0 when that is costed. Postings on an open order do not change it. On an open
/// order with cost lines it may stay set after a batch that took a close and its reopen together; the next close replaces it.
/// </param>
public sealed record ProductionOpenOrder(string OrderNo, bool Open, long Uncosted);

/// <summary>A row of <see cref="ProductionCloseRows.NotifiedCategory"/> or <see cref="ProductionCloseRows.UnsettledCategory"/>: the bucket's orders.</summary>
/// <param name="Orders">The order numbers, in ordinal order.</param>
public sealed record ProductionOrdersRow(IReadOnlyList<string> Orders);
