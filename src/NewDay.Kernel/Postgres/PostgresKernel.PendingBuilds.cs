using System.Data;

namespace NewDay.Kernel.Postgres;

/// <summary>
/// What a start would build, asked before it (#826): a release stops the old server first when it names anything, so that
/// no server of the version before commits beside the new one once the rows are built (ADR 0022 "Rolling deploys", ADR 0023
/// item 7, ADR 0015 item 4).
/// </summary>
public sealed partial class PostgresKernel
{
    /// <summary>
    /// What the first start of a kernel with this catalog would build on its database (#826), in ordinal order, each name
    /// once: every synchronous projection category the catalog registers (folded from events, a record projection or a
    /// record directory) that the database has not recorded as folded or that a migration marked for a refold, and every
    /// list index the catalog registers that the database has not built at its definition. A category of event streams
    /// (<c>Projection</c>) is never in it. Empty means a start builds nothing, so a server of the previous version may keep
    /// committing beside this one; otherwise whatever such a server commits after this kernel's first start is missing from
    /// those rows until <see cref="RebuildProjectionsAsync"/>, and the release stops the old server first.
    /// <para>
    /// It only reads, and it does not start the kernel: it does not migrate (whatever
    /// <see cref="PostgresKernelOptions.MigrateOnFirstUse"/> says), build, record or forget anything, creates no key
    /// database, and takes no lock that makes a commit wait, so it can run while the old server works.
    /// </para>
    /// <para>
    /// It takes no tenant and needs none: it returns only the names of projection categories and list indexes, which come
    /// from the installed modules, for the whole database. No stream, record, event or other tenant data is read or returned.
    /// </para>
    /// <para>
    /// Not in it (#877): a category or index the database has and the catalog no longer registers, which a start forgets
    /// and whose rows it deletes; and a projection whose fold changed without a mark for a refold, which nothing in the
    /// database shows.
    /// </para>
    /// </summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The names of the categories and list indexes, in ordinal order.</returns>
    /// <exception cref="InvalidOperationException">
    /// The kernel schema is missing or not at <see cref="KernelSchema.CurrentVersion"/> (run the migration first); nothing
    /// is created.
    /// </exception>
    public async Task<IReadOnlyList<string>> PendingProjectionBuildsAsync(CancellationToken cancellationToken = default)
    {
        // Never EnsureMigratedAsync: it would migrate, build and start what this only asks about.
        await KernelSchema.EnsureCurrentAsync(_db, cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        // One snapshot of both tables, so another kernel's build is seen whole or not at all; and READ ONLY, so
        // PostgreSQL itself refuses a write.
        await using var snapshot = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        await Sql.ExecuteAsync(connection, snapshot, "SET TRANSACTION READ ONLY", cancellationToken).ConfigureAwait(false);
        var pending = await PendingBuildAsync(connection, snapshot, cancellationToken).ConfigureAwait(false);
        return [.. pending.SyncProjections.Concat(pending.ListIndexes).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Refuses what <see cref="PostgresKernelOptions.ForgettableProjections"/> does not let this kernel forget. Called in the
    /// transaction that would delete it, once that transaction holds the locks that keep another kernel's build out.
    /// </summary>
    /// <exception cref="UnknownProjectionsException">The database records a category or index that is neither in the catalog nor named by the option.</exception>
    private void EnsureMayForget(PendingBuild pending)
    {
        if (_options.ForgettableProjections is not { } forgettable)
        {
            return;
        }

        string[] unknown = [.. pending.RemovedSyncProjections.Concat(pending.RemovedListIndexes).Except(forgettable, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        if (unknown.Length > 0)
        {
            throw new UnknownProjectionsException(unknown);
        }
    }
}
