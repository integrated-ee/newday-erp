using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// A read context that counts the distinct names (streams and rows) a command has read and passes every read on to the kernel's
/// context, which records it as usual. A command whose work is cut into pages ends a page by it: <c>cost.adjust</c> (#1005) and
/// <c>cost.settle-cycle</c> (docs/specs/manufacturing.md, decision 99).
/// </summary>
/// <param name="inner">The kernel's read context.</param>
public sealed class CountingReads(IReadContext inner) : IReadContext
{
    /// <summary>Throwaway: the place that is broken on purpose, or 0.</summary>
    public static int Mutant { get; set; }

    private readonly HashSet<StreamId> _names = [];

    /// <summary>The distinct names read so far.</summary>
    public int Count => _names.Count;

    /// <inheritdoc />
    public CommandContext Context => inner.Context;

    /// <inheritdoc />
    public string PeriodOpenerCommand => inner.PeriodOpenerCommand;

    /// <inheritdoc />
    public bool RecentSignIn => inner.RecentSignIn;

    /// <summary>True when <paramref name="name"/> was read already.</summary>
    /// <param name="name">A stream or row.</param>
    public bool Holds(StreamId name) => _names.Contains(name);

    /// <inheritdoc />
    public TState? Get<TState>(StreamId stream)
        where TState : class
    {
        _names.Add(stream);
        return inner.Get<TState>(stream);
    }

    /// <inheritdoc />
    /// <remarks>A hint is no read, so it counts nothing.</remarks>
    public void Prefetch(IReadOnlyCollection<StreamId> streams) => inner.Prefetch(streams);

    /// <inheritdoc />
    public (TState? State, long Version) GetWithVersion<TState>(StreamId stream)
        where TState : class
    {
        _names.Add(stream);
        return inner.GetWithVersion<TState>(stream);
    }

    /// <inheritdoc />
    public TState? GetVersion<TState>(StreamId record, long version)
        where TState : class
    {
        _names.Add(record);
        return inner.GetVersion<TState>(record, version);
    }

    /// <inheritdoc />
    public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
        where TState : class
    {
        _names.Add(stream);
        return inner.Use(stream, select);
    }

    /// <inheritdoc />
    public bool Exists(StreamId stream)
    {
        _names.Add(stream);
        return inner.Exists(stream);
    }

    /// <inheritdoc />
    public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) => inner.Provide(slot, request);

    /// <inheritdoc />
    public SlotDescription? DescribeSlot(string name) => inner.DescribeSlot(name);

    /// <inheritdoc />
    public bool TakesAttachments(string category) => inner.TakesAttachments(category);

    /// <inheritdoc />
    public LedgerBalanceRows LedgerBalances(DateOnly from, DateOnly to, ClosingEntries closingEntries)
    {
        _names.Add(Periods.Calendar(Context.Company));
        return inner.LedgerBalances(from, to, closingEntries);
    }
}
