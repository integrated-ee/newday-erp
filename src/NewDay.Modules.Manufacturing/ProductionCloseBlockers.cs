using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// The period close blockers of production (docs/specs/manufacturing.md, "Pending cost and the period close"):
/// <c>production.cost-pending</c> for an order whose next unprocessed movement row, or earliest unapplied notice, is dated
/// on or before the period's end.
/// </summary>
internal sealed class ProductionCloseBlockers : IChainedProvider<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>
{
    public IReadOnlyList<CloseBlocker> Provide(CloseBlockersRequest request, IReadOnlyList<CloseBlocker> previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(reads);
        var blockers = previous.ToList();
        foreach (var (order, date) in Pending(request.Company, request.End, reads))
        {
            var day = ManufacturingRules.Day(date);
            blockers.Add(new CloseBlocker(
                CloseBlockerSeverity.Hard,
                order,
                new TypedError(
                    ProductionErrors.CostPending,
                    $"Cost of production order {order} is pending from {day}.",
                    "start",
                    "production-cost-adjusted",
                    new SuggestedCommand(ManufacturingRules.Name<AdjustProductionCost>(), $"Adjust the cost of {order} (orderNo {order})."),
                    ErrorArgs.Of(("order", order), ("date", day)))));
        }

        foreach (var (order, period) in ProductionVariances.UnsettledOrders(request.Company, request.End, reads))
        {
            var month = FixedOverhead.Text(period);
            blockers.Add(new CloseBlocker(
                CloseBlockerSeverity.Hard,
                order,
                new TypedError(
                    ProductionErrors.VarianceUnsettled,
                    $"The variances of production order {order} for {month} are not settled on its current cost.",
                    "start",
                    "production-variances-settled",
                    new SuggestedCommand(ManufacturingRules.Name<SettleProductionVariances>(), $"Settle {order} for {month} (orderNo {order}, period {ManufacturingRules.Day(period)})."),
                    ErrorArgs.Of(("order", order), ("period", month)))));
        }

        foreach (var (rule, period) in FixedOverhead.Unsettled(request.Company, request.Start, request.End, reads))
        {
            var month = FixedOverhead.Text(period);
            blockers.Add(new CloseBlocker(
                CloseBlockerSeverity.Hard,
                rule,
                new TypedError(
                    ProductionErrors.OverheadUnsettled,
                    $"The fixed overhead rule {rule} is not settled on its current hours for {month}.",
                    "start",
                    "fixed-overhead-settled",
                    new SuggestedCommand(ManufacturingRules.Name<SettleFixedOverhead>(), $"Settle {rule} for {month} (ruleCode {rule}, period {ManufacturingRules.Day(period)})."),
                    ErrorArgs.Of(("rule", rule), ("period", month)))));
        }

        return blockers;
    }

    /// <summary>Every order with a movement row or notice not yet costed, dated on or before <paramref name="end"/> (all when null).</summary>
    internal static IEnumerable<(string Order, DateOnly Date)> Pending(CompanyId company, DateOnly? end, IReadContext reads)
    {
        var keys = reads.Get<RecordKeys>(ProductionStreamsM2.PendingDirectory(company))?.Keys ?? [];
        foreach (var key in keys)
        {
            var row = reads.Get<ProductionPendingRow>(StreamId.For(ProductionStreams.PendingCategory, key));
            if (row is null)
            {
                continue;
            }

            var date = PendingDate(company, row.OrderNo, reads);
            if (date is { } pending && (end is null || pending <= end))
            {
                yield return (row.OrderNo, pending);
            }
        }
    }

    /// <summary>
    /// The date an order's cost is pending from: its first unprocessed movement row that carries cost, or its inbox's
    /// earliest unapplied notice when earlier; null when the order is caught up. <c>production.cost-pending</c> and the
    /// period-end variance pass (#597) use the same rule.
    /// </summary>
    internal static DateOnly? PendingDate(CompanyId company, string orderNo, IReadContext reads)
    {
        var position = ProductionCostRows.Get(reads, company, orderNo)?.Position ?? 0;
        // The first unprocessed row that carries cost; release, change and progress rows alone post nothing.
        DateOnly? date = null;
        for (var version = position + 1; version <= position + 1000; version++)
        {
            var movement = reads.Get<ProductionMovementRow>(ProductionStreams.Movement(company, orderNo, version));
            if (movement is null)
            {
                break;
            }

            if (movement.Kind is not (ProductionMovementKind.Release or ProductionMovementKind.Change or ProductionMovementKind.Progress))
            {
                date = movement.PostingDate;
                break;
            }
        }

        var inbox = reads.Get<CostInboxState>(InventoryM2Streams.CostInbox(company, InventoryM2Streams.ProductionTarget(orderNo)));
        if (inbox is { PendingMinDate: { } notice } && inbox.Applied < inbox.Counter && (date is null || notice < date))
        {
            date = notice;
        }

        return date;
    }
}
