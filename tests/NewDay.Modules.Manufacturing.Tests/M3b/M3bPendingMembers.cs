using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// M3b PENDING MEMBERS (test-first, #522). M3b adds members to records that already exist in src (MF192, C-M5):
/// <c>bom.save-version</c> outputs gain <c>provisionalUnitCost</c>, and a <c>standard</c> kind version has it on the
/// version; the costing worker gains its period-end pass that sends <c>cost.settle-cycle</c>. The tests reach them only
/// through these helpers. Each body throws until the member exists; the message carries the expression that replaces it.
/// The new types are in Stubs/ and listed in M3b/SIGNATURES.md.
/// </summary>
public static class M3bPendingMembers
{
    /// <summary>A co-product BOM output's provisional unit cost (≥ 0, 6 decimals; used only when the output is in a cycle).</summary>
    public static BomOutput WithProvisionalUnitCost(this BomOutput output, decimal cost) =>
        output with { ProvisionalUnitCost = cost };

    /// <summary>A <c>standard</c> kind BOM version's provisional unit cost of its item.</summary>
    public static SaveBomVersion WithProvisionalUnitCost(this SaveBomVersion version, decimal cost) =>
        version with { ProvisionalUnitCost = cost };

    /// <summary>
    /// The costing worker's period-end pass on <paramref name="today"/>: for every cycle with cycle activity in a period
    /// whose last day has passed and that is caught up, oldest period first, it sends <c>cost.settle-cycle</c> when the
    /// settlement is missing, stale or has a page left (one command per call per cycle), with the current basis, except
    /// that a <c>fixed</c> basis with <c>fixedReason: previous</c> returns to <c>solved</c> once the earlier period is
    /// settled. The command id is derived (company, cycle key, period, fingerprint, cursor, the
    /// number of times the period was settled so far), so a repeated pass is a duplicate.
    /// </summary>
    public static Task<IReadOnlyList<CycleSettlementAttempt>> SettleCyclesAsync(this CostingWorker worker, DateOnly today, CancellationToken cancellationToken) =>
        worker.SettleCyclesAsync(today, cancellationToken);
}
