using NewDay.Kernel;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// An order's production cost row (#515 E87, docs/adr/0038-internal-records.md): the event stream
/// <see cref="ProductionStreams.Cost"/> once the order has had a costing batch since #515, else the row it saved before as a
/// versioned record (<see cref="ProductionStreams.LegacyCost"/>), which nothing writes any more. Every reader goes through here.
/// </summary>
internal static class ProductionCostRows
{
    /// <summary>The order's cost row, or null before its first costing batch.</summary>
    /// <param name="reads">The read context.</param>
    /// <param name="company">The company.</param>
    /// <param name="order">The production order.</param>
    /// <returns>The row.</returns>
    public static ProductionCostState? Get(IReadContext reads, CompanyId company, string order) =>
        reads.Get<ProductionCostState>(ProductionStreams.Cost(company, order))
        ?? reads.Get<ProductionCostState>(ProductionStreams.LegacyCost(company, order));

    /// <summary>As <see cref="Get(IReadContext, CompanyId, string)"/>, from a read scope.</summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="order">The production order.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The row.</returns>
    public static async Task<ProductionCostState?> GetAsync(ReadScope scope, string order, CancellationToken ct) =>
        (await scope.State.GetStateAsync(scope.Tenant, ProductionStreams.Cost(scope.Company, order), ct).ConfigureAwait(false))?.State as ProductionCostState
        ?? (await scope.State.GetStateAsync(scope.Tenant, ProductionStreams.LegacyCost(scope.Company, order), ct).ConfigureAwait(false))?.State as ProductionCostState;
}
