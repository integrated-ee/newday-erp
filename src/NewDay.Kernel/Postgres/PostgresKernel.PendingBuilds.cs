namespace NewDay.Kernel.Postgres;

// stub for tests (#826): the release asks the new server, before it starts, whether its first start would build a
// projection, so that a server of the version before it never commits beside it once the rows are built (ADR 0022
// "Rolling deploys", ADR 0023 item 7, ADR 0015 item 4). The tests are PendingProjectionBuildTests and OldServerGapTests
// (NewDay.Kernel.Postgres.Tests) and ProjectionReleaseModesTests (NewDay.Host.Tests).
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
    /// </summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The names of the categories and list indexes, in ordinal order.</returns>
    /// <exception cref="InvalidOperationException">
    /// The kernel schema is missing or not at <see cref="KernelSchema.CurrentVersion"/> (run the migration first); nothing
    /// is created.
    /// </exception>
    public Task<IReadOnlyList<string>> PendingProjectionBuildsAsync(CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("stub for tests (#826)");
}
