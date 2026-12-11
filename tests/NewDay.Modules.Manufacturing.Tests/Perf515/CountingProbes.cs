using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Modules.Manufacturing.Tests.Perf515;

/// <summary>
/// Read-counting wrappers for #515's bounds, over the public interfaces a worker or a query is given: the committed reads
/// (every <see cref="IReadContext"/> read a worker makes), the explain service (every call), the kernel (every command
/// sent) and the read-model store (every row). With <see cref="CountingStateStore"/> and <see cref="CountingKernelHistory"/>
/// of NewDay.Kernel.Testing they cover every channel through which a worker or a query can read. Thread-safe;
/// <c>Reset</c> zeroes them.
/// </summary>
public sealed class CountingCommittedReads(ICommittedReads inner) : ICommittedReads
{
    private int _calls;
    private int _reads;

    /// <summary>Calls of <see cref="ReadCommittedAsync{T}"/>.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>Reads made through the read contexts: Get, GetVersion, Use and Provide calls.</summary>
    public int Reads => Volatile.Read(ref _reads);

    public void Reset()
    {
        Interlocked.Exchange(ref _calls, 0);
        Interlocked.Exchange(ref _reads, 0);
    }

    /// <inheritdoc />
    public Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(read);
        Interlocked.Increment(ref _calls);
        return inner.ReadCommittedAsync(context, r => read(new Counted(r, this)), cancellationToken);
    }

    private void Count() => Interlocked.Increment(ref _reads);

    private sealed class Counted(IReadContext inner, CountingCommittedReads owner) : IReadContext
    {
        public CommandContext Context => inner.Context;

        string IReadContext.PeriodOpenerCommand => inner.PeriodOpenerCommand;

        bool IReadContext.RecentSignIn => inner.RecentSignIn;

        public TState? Get<TState>(StreamId stream)
            where TState : class
        {
            owner.Count();
            return inner.Get<TState>(stream);
        }

        public TState? GetVersion<TState>(StreamId record, long version)
            where TState : class
        {
            owner.Count();
            return inner.GetVersion<TState>(record, version);
        }

        public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
            where TState : class
        {
            owner.Count();
            return inner.Use(stream, select);
        }

        public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request)
        {
            owner.Count();
            return inner.Provide(slot, request);
        }
    }
}

/// <summary>
/// Counts the calls of an explain service and the journal entries its answers carry. Every member is forwarded to the
/// inner service (its own efficient forms kept); a member added to <see cref="IExplainService"/> later must be forwarded
/// here too.
/// </summary>
public sealed class CountingExplain(IExplainService inner) : IExplainService
{
    private int _calls;
    private int _entries;

    /// <summary>Calls of any member.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>Journal entries returned by <see cref="ExplainAsync"/>.</summary>
    public int EntriesReturned => Volatile.Read(ref _entries);

    public void Reset()
    {
        Interlocked.Exchange(ref _calls, 0);
        Interlocked.Exchange(ref _entries, 0);
    }

    /// <inheritdoc />
    public async Task<Explanation?> ExplainAsync(CommandContext context, ExplainRequest request, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        var explanation = await inner.ExplainAsync(context, request, cancellationToken).ConfigureAwait(false);
        Interlocked.Add(ref _entries, explanation?.Entries.Count ?? 0);
        return explanation;
    }

    Task<IReadOnlyDictionary<PartyRef, decimal>> IExplainService.PartyBalancesAsync(CommandContext context, IReadOnlyCollection<PartyRef> parties, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        return inner.PartyBalancesAsync(context, parties, cancellationToken);
    }

    Task<StockBalances> IExplainService.StockBalancesAsync(CommandContext context, string account, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        return inner.StockBalancesAsync(context, account, cancellationToken);
    }

    Task<IReadOnlyDictionary<string, decimal>> IExplainService.AccountBalancesAsync(CommandContext context, IReadOnlyCollection<string> accounts, DateOnly? asOf, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        return inner.AccountBalancesAsync(context, accounts, asOf, cancellationToken);
    }

    Task<IReadOnlyDictionary<string, AccountCostObjectBalance>> IExplainService.AccountCostObjectBalancesAsync(CommandContext context, IReadOnlyCollection<string> accounts, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        return inner.AccountCostObjectBalancesAsync(context, accounts, cancellationToken);
    }

    Task<IReadOnlyList<AccountLine>> IExplainService.AccountLinesAsync(CommandContext context, string account, int limit, AccountLineCursor? after, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        return inner.AccountLinesAsync(context, account, limit, after, cancellationToken);
    }
}

/// <summary>Counts the commands a worker sends (simulated or executed).</summary>
public sealed class CountingKernel(IKernel inner) : IKernel
{
    private int _sent;

    /// <summary>Plans simulated or executed.</summary>
    public int Sent => Volatile.Read(ref _sent);

    public void Reset() => Interlocked.Exchange(ref _sent, 0);

    /// <inheritdoc />
    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _sent);
        return inner.SimulateAsync(context, plan, cancellationToken);
    }

    /// <inheritdoc />
    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _sent);
        return inner.ExecuteAsync(context, plan, cancellationToken);
    }
}

/// <summary>Counts what a read takes from the read models: single rows and listed rows.</summary>
public sealed class CountingReadModelStore(IReadModelStore inner) : IReadModelStore
{
    private int _rows;

    /// <summary>Rows read (a get counts one).</summary>
    public int RowsRead => Volatile.Read(ref _rows);

    public void Reset() => Interlocked.Exchange(ref _rows, 0);

    /// <inheritdoc />
    public Task<TRow?> GetAsync<TRow>(string model, string key, CancellationToken cancellationToken = default)
        where TRow : class
    {
        Interlocked.Increment(ref _rows);
        return inner.GetAsync<TRow>(model, key, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReadModelRow<TRow>>> ListAsync<TRow>(string model, string? after = null, int limit = 100, CancellationToken cancellationToken = default)
        where TRow : class
    {
        var rows = await inner.ListAsync<TRow>(model, after, limit, cancellationToken).ConfigureAwait(false);
        Interlocked.Add(ref _rows, rows.Count);
        return rows;
    }

    /// <inheritdoc />
    public Task<ReadModelStatus> StatusAsync(string model, CancellationToken cancellationToken = default) => inner.StatusAsync(model, cancellationToken);
}

/// <summary>
/// A production costing worker over counting wrappers of everything it reads through: the kernel's committed reads, an
/// explain service over a <see cref="CountingKernelHistory"/> of the kernel, and the kernel it sends commands to.
/// </summary>
public sealed class CountedWorker
{
    public CountedWorker(InMemoryKernel kernel)
    {
        History = new CountingKernelHistory(kernel);
        Explain = new CountingExplain(new ExplainService(kernel.Catalog, History));
        Reads = new CountingCommittedReads(kernel);
        Kernel = new CountingKernel(kernel);
        Worker = new ProductionCostingWorker(Kernel, Reads, TestContexts.Default.Tenant) { Explain = Explain };
    }

    public CountingKernelHistory History { get; }

    public CountingExplain Explain { get; }

    public CountingCommittedReads Reads { get; }

    public CountingKernel Kernel { get; }

    public ProductionCostingWorker Worker { get; }

    public void Reset()
    {
        History.Reset();
        Explain.Reset();
        Reads.Reset();
        Kernel.Reset();
    }

    /// <summary>What the worker read and sent since the last reset.</summary>
    public WorkerReads Snapshot() => new(Explain.Calls, History.EntriesRead.Count, History.ProjectionRows, Reads.Calls, Reads.Reads, Kernel.Sent);
}

/// <summary>A production costing worker's reads over one step.</summary>
/// <param name="ExplainCalls">Calls of the explain service.</param>
/// <param name="EntriesRead">Journal entries the explain service read for it (once per read that touched them).</param>
/// <param name="ProjectionRows">Balance projection rows read for it.</param>
/// <param name="CommittedReadCalls">Committed-read snapshots taken.</param>
/// <param name="StatesRead">States read through those snapshots.</param>
/// <param name="CommandsSent">Commands simulated or executed.</param>
public sealed record WorkerReads(int ExplainCalls, int EntriesRead, int ProjectionRows, int CommittedReadCalls, int StatesRead, int CommandsSent);
