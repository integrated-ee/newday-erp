namespace NewDay.Kernel.Testing;

/// <summary>
/// A kernel history that counts what the balance reads take from another one, for the read bounds of
/// docs/specs/balance-projection.md (BP13–BP15, BP20–BP24): a balance as of any date may read at most one projection row
/// per month and key, and journal entries only of the partial months at the ends of its range (and those committed after
/// its "known at" instant).
/// <para>
/// It forwards only the primitive reads (entries, audit records, events, record versions and the balance projection)
/// and counts them; the composed reads (<see cref="IKernelHistory.SummarizeAccountBalancesAsync"/>,
/// <see cref="IKernelHistory.SummarizeJournalAsync"/>, <see cref="IKernelHistory.FindJournalLinesAsync"/>,
/// <see cref="IKernelHistory.JournalPositionAsync"/>, <see cref="IKernelHistory.ReadJournalBatchAsync"/>) run as the
/// interface defaults over this wrapper, so the counters see every entry they touch. An aggregate
/// (<see cref="SummarizeEntriesAsync"/>) counts every entry it covers. Thread-safe; <see cref="Reset"/> zeroes it.
/// </para>
/// </summary>
/// <param name="inner">The history that answers.</param>
public sealed class CountingKernelHistory(IKernelHistory inner) : IKernelHistory
{
    private readonly Lock _gate = new();
    private readonly List<PostedEntry> _entries = [];
    private int _projectionRows;
    private int _projectionCalls;
    private int _auditIds;

    /// <summary>This wrapper as the interface, to call the composed reads (interface defaults) on it.</summary>
    public IKernelHistory History => this;

    /// <summary>Rows returned by <see cref="ReadPeriodBalancesAsync"/>.</summary>
    public int ProjectionRows => Volatile.Read(ref _projectionRows);

    /// <summary>Calls of <see cref="ReadPeriodBalancesAsync"/>.</summary>
    public int ProjectionCalls => Volatile.Read(ref _projectionCalls);

    /// <summary>Command ids asked of <see cref="FindAuditAsync"/>.</summary>
    public int AuditIdsRead => Volatile.Read(ref _auditIds);

    /// <summary>Every journal entry a read returned or covered, once per read that touched it.</summary>
    public IReadOnlyList<PostedEntry> EntriesRead
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    /// <summary>Zeroes the counters.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _entries.Clear();
        }

        Interlocked.Exchange(ref _projectionRows, 0);
        Interlocked.Exchange(ref _projectionCalls, 0);
        Interlocked.Exchange(ref _auditIds, 0);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PeriodBalance>> ReadPeriodBalancesAsync(TenantId tenant, CompanyId company, PeriodBalanceQuery query, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _projectionCalls);
        var rows = await inner.ReadPeriodBalancesAsync(tenant, company, query, cancellationToken).ConfigureAwait(false);
        Interlocked.Add(ref _projectionRows, rows.Count);
        return rows;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, AccountCostObjectBalance>> SummarizeCostObjectBalancesAsync(
        TenantId tenant, CompanyId company, IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _projectionCalls);
        var rows = await inner.SummarizeCostObjectBalancesAsync(tenant, company, accounts, cancellationToken).ConfigureAwait(false);
        Interlocked.Add(ref _projectionRows, rows.Count);
        return rows;
    }

    /// <inheritdoc />
    public async Task<EntryTotals> SummarizeEntriesAsync(TenantId tenant, CompanyId company, EntryQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var totals = await inner.SummarizeEntriesAsync(tenant, company, query, cancellationToken).ConfigureAwait(false);

        // What the aggregate covered, learnt from the inner store without counting this listing as a read.
        var covered = new List<PostedEntry>();
        long? after = null;
        while (true)
        {
            var page = await inner.FindEntriesAsync(tenant, company, query, 1000, after, cancellationToken).ConfigureAwait(false);
            covered.AddRange(page);
            if (page.Count < 1000)
            {
                break;
            }

            after = page[^1].Sequence;
        }

        Touch(covered);
        return totals;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PostedEntry>> FindEntriesAsync(TenantId tenant, CompanyId company, EntryQuery query, int limit, long? after = null, CancellationToken cancellationToken = default)
    {
        var rows = await inner.FindEntriesAsync(tenant, company, query, limit, after, cancellationToken).ConfigureAwait(false);
        Touch(rows);
        return rows;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PostedEntry>> FindEntriesNewestFirstAsync(
        TenantId tenant, CompanyId company, EntryQuery query, int limit, long? before = null, CancellationToken cancellationToken = default)
    {
        var rows = await inner.FindEntriesNewestFirstAsync(tenant, company, query, limit, before, cancellationToken).ConfigureAwait(false);
        Touch(rows);
        return rows;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<AuditRecord>> FindAuditAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commandIds);
        Interlocked.Add(ref _auditIds, commandIds.Count);
        return inner.FindAuditAsync(tenant, commandIds, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<RecordedEvent>> FindEventsAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default) =>
        inner.FindEventsAsync(tenant, commandIds, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Guid, PlanLogPositions>> FindPlanLogPositionsAsync(
        TenantId tenant, IReadOnlyCollection<Guid> planIds, IReadOnlyCollection<StreamId>? streams = null, CancellationToken cancellationToken = default) =>
        inner.FindPlanLogPositionsAsync(tenant, planIds, streams, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<RecordedEvent>> ReadStreamAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
        inner.ReadStreamAsync(tenant, stream, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<RecordedEvent>> ReadStreamsAsync(TenantId tenant, IReadOnlyCollection<StreamId> streams, CancellationToken cancellationToken = default) =>
        inner.ReadStreamsAsync(tenant, streams, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<StoredRecordVersion>> ReadRecordVersionsAsync(TenantId tenant, StreamId record, CancellationToken cancellationToken = default) =>
        inner.ReadRecordVersionsAsync(tenant, record, cancellationToken);

    /// <inheritdoc />
    public Task<long> ReadLatestRecordVersionAsync(TenantId tenant, StreamId record, CancellationToken cancellationToken = default) =>
        inner.ReadLatestRecordVersionAsync(tenant, record, cancellationToken);

    private void Touch(IEnumerable<PostedEntry> entries)
    {
        lock (_gate)
        {
            _entries.AddRange(entries);
        }
    }
}
