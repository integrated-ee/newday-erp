using System.Data.Common;
using System.Runtime.ExceptionServices;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <content>
/// The pass over the items and locations that are listed as pending, and how the failure of one of several is kept from the
/// others (docs/specs/costing.md, erratum of 22 Dec 2026, #924, #927).
/// </content>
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
    public async Task CostPendingAsync(IReadOnlyCollection<CompanyId> companies, ICollection<CostBatchAttempt> attempts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(companies);
        ArgumentNullException.ThrowIfNull(attempts);
        var failures = new Failures(DatabaseAnswersAsync, cancellationToken);
        foreach (var company in companies)
        {
            StockStreamRef[] pending = [];
            await failures.KeepAsync(async () => pending = await PendingAsync(company, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            await RunEachAsync(company, pending, attempts, failures, cancellationToken).ConfigureAwait(false);
        }

        failures.ThrowIfAny();
    }

    /// <summary>The items and locations of a company with costing work left, on whatever date, in the order they first moved in.</summary>
    private Task<StockStreamRef[]> PendingAsync(CompanyId company, CancellationToken cancellationToken) =>
        _reads.ReadCommittedAsync(
            Context(company),
            reads => CostCloseBlockers.Pending(company, null, reads).Select(p => new StockStreamRef(p.Entry.ItemNo, p.Entry.LocationCode)).ToArray(),
            cancellationToken);

    /// <summary>Runs the loop for each item and location; one that fails does not hold the others.</summary>
    private async Task RunEachAsync(CompanyId company, IEnumerable<StockStreamRef> stock, ICollection<CostBatchAttempt> attempts, Failures failures, CancellationToken cancellationToken)
    {
        foreach (var one in stock)
        {
            await failures.KeepAsync(() => RunAsync(company, one, null, attempts, cancellationToken)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The failures of work that reaches several items and locations (#927, as for production orders since #879): none keeps
    /// the others from their turn and none is lost, they are thrown together when the work is done. Only a database that cannot
    /// be reached ends the work at once, as a cancellation does: every other item would meet that too. A command or a lock that
    /// timed out is that item's own failure, but the database's client calls it transient all the same, as it calls a lost
    /// connection. So after a transient error the database is asked: while it answers, the work goes on.
    /// </summary>
    private sealed class Failures(Func<CancellationToken, Task<bool>> databaseAnswers, CancellationToken cancellationToken)
    {
        private readonly List<Exception> _failures = [];

        /// <summary>Does the work and keeps its failure. Throws what was kept so far when the database is away.</summary>
        public async Task KeepAsync(Func<Task> work)
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                _failures.Add(e);
                if (MayBeAway(e) && !await databaseAnswers(cancellationToken).ConfigureAwait(false))
                {
                    ThrowIfAny();
                }
            }
        }

        /// <summary>Throws what was kept: one failure as it is, several together.</summary>
        public void ThrowIfAny()
        {
            if (_failures.Count == 1)
            {
                ExceptionDispatchInfo.Throw(_failures[0]);
            }

            if (_failures.Count > 1)
            {
                throw new AggregateException("Costing failed for more than one item and location.", _failures);
            }
        }

        private static bool MayBeAway(Exception? e) => e is not null && (e is DbException { IsTransient: true } || MayBeAway(e.InnerException));
    }

    /// <summary>Whether the database can be reached: asked for nothing, it answers.</summary>
    private async Task<bool> DatabaseAnswersAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _reads.ReadCommittedAsync(Context(default), _ => true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
