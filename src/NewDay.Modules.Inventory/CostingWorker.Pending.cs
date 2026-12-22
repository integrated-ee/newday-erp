using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <content>The pass over the items and locations that are listed as pending (docs/specs/costing.md, erratum of 22 Dec 2026, #924).</content>
public sealed partial class CostingWorker
{
    /// <summary>
    /// Tries every item and location of the companies that is listed as pending (ADR 0064), without an event. One that fails
    /// does not keep the others from their turn; what failed is thrown at the end.
    /// </summary>
    /// <param name="companies">The companies.</param>
    /// <param name="attempts">Gets every <c>cost.adjust</c> sent, in order, also when the pass throws.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <exception cref="CostingFailedException">One item and location failed.</exception>
    /// <exception cref="AggregateException">Several failed: a <see cref="CostingFailedException"/> for each.</exception>
    public Task CostPendingAsync(IReadOnlyCollection<CompanyId> companies, ICollection<CostBatchAttempt> attempts, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("#924");

    /// <summary>As <see cref="HandleAsync(RecordedEvent, CancellationToken)"/>; the caller has what was sent also when it throws.</summary>
    /// <param name="recorded">The event as committed.</param>
    /// <param name="attempts">Gets every <c>cost.adjust</c> sent, in order.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    public Task HandleAsync(RecordedEvent recorded, ICollection<CostBatchAttempt> attempts, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("#927");
}
