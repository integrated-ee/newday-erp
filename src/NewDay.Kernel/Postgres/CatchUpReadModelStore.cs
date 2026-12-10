namespace NewDay.Kernel.Postgres;

/// <summary>
/// The read models of a PostgreSQL kernel, caught up to the last commit before every read, so a read
/// right after a command sees it (read your writes). Catching up is the projector's ordinary step: it
/// folds only events not yet applied, under the model's advisory lock, so concurrent readers and a
/// background projector never apply an event twice.
/// </summary>
/// <param name="projector">The kernel's projector (<see cref="PostgresKernel.ReadModels"/>).</param>
public sealed class CatchUpReadModelStore(ReadModelProjector projector) : IReadModelStore
{
    private readonly ReadModelProjector _projector = projector ?? throw new ArgumentNullException(nameof(projector));

    /// <inheritdoc />
    public async Task<TRow?> GetAsync<TRow>(string model, string key, CancellationToken cancellationToken = default)
        where TRow : class
    {
        await _projector.CatchUpAsync(model, cancellationToken).ConfigureAwait(false);
        return await _projector.GetAsync<TRow>(model, key, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReadModelRow<TRow>>> ListAsync<TRow>(string model, string? after = null, int limit = 100, CancellationToken cancellationToken = default)
        where TRow : class
    {
        await _projector.CatchUpAsync(model, cancellationToken).ConfigureAwait(false);
        return await _projector.ListAsync<TRow>(model, after, limit, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<ReadModelStatus> StatusAsync(string model, CancellationToken cancellationToken = default) =>
        _projector.StatusAsync(model, cancellationToken);
}
