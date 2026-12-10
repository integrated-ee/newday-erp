namespace NewDay.Kernel.Testing;

/// <summary>
/// A state store that counts what a read takes from another one, for the O(page) checks of
/// docs/specs/paged-read-models.md (L10, L24): a list page of 100 must read about 100 states, not the whole category.
/// Thread-safe; <see cref="Reset"/> zeroes the counters.
/// </summary>
/// <param name="inner">The store that answers.</param>
public sealed class CountingStateStore(IStateStore inner) : IStateStore
{
    private int _getCalls;
    private int _categoryRows;
    private int _indexRows;
    private int _indexCalls;

    /// <summary>Calls of <see cref="GetStateAsync"/>.</summary>
    public int GetCalls => Volatile.Read(ref _getCalls);

    /// <summary>Rows returned by <see cref="ListStatesAsync"/> (whole-category scans).</summary>
    public int CategoryRows => Volatile.Read(ref _categoryRows);

    /// <summary>Rows returned by <see cref="ListIndexAsync"/>.</summary>
    public int IndexRows => Volatile.Read(ref _indexRows);

    /// <summary>Calls of <see cref="ListIndexAsync"/>.</summary>
    public int IndexCalls => Volatile.Read(ref _indexCalls);

    /// <summary>Every state the reads took: single reads, category rows and index rows.</summary>
    public int StatesRead => GetCalls + CategoryRows + IndexRows;

    /// <summary>Zeroes the counters.</summary>
    public void Reset()
    {
        Interlocked.Exchange(ref _getCalls, 0);
        Interlocked.Exchange(ref _categoryRows, 0);
        Interlocked.Exchange(ref _indexRows, 0);
        Interlocked.Exchange(ref _indexCalls, 0);
    }

    /// <inheritdoc />
    public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _getCalls);
        return inner.GetStateAsync(tenant, stream, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default)
    {
        var rows = await inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken).ConfigureAwait(false);
        Interlocked.Add(ref _categoryRows, rows.Count);
        return rows;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _indexCalls);
        var rows = await inner.ListIndexAsync(tenant, read, cancellationToken).ConfigureAwait(false);
        Interlocked.Add(ref _indexRows, rows.Count);
        return rows;
    }

    /// <inheritdoc />
    public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _getCalls);
        return inner.LastNumberAsync(tenant, company, series, cancellationToken);
    }
}
