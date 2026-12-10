using System.Globalization;

namespace NewDay.Kernel.Postgres;

/// <summary>
/// The advisory locks a plan takes in phase 2: shared for every stream it read, exclusive for every
/// stream it writes (events, record versions, synchronous projection rows) and every number series it draws from, shared on the company's period calendar
/// when it posts, exclusive on it when it read ledger balances (<see cref="LedgerBalanceRead"/>). Keys are taken in ascending order so plans never deadlock on each other.
/// <para>
/// Advisory locks, not row locks: a row lock is a write and would give the transaction its id before
/// it holds every lock, which breaks the subscribers' commit order (see <see cref="EventSubscriber"/>).
/// They protect rows only because nothing but the kernel writes them (design rule 1).
/// </para>
/// </summary>
internal sealed class LockSet
{
    private readonly SortedDictionary<long, bool> _locks;

    private LockSet(SortedDictionary<long, bool> locks) => _locks = locks;

    /// <summary>Each key with true when exclusive, in ascending key order.</summary>
    public IEnumerable<KeyValuePair<long, bool>> Locks => _locks;

    public int Count => _locks.Count;

    /// <summary>The locks an outcome needs.</summary>
    public static LockSet For(PlanOutcome outcome, CommandContext context)
    {
        var locks = new SortedDictionary<long, bool>();
        void Add(long key, bool exclusive) => locks[key] = exclusive || (locks.TryGetValue(key, out var held) && held);

        foreach (var read in outcome.Steps.SelectMany(s => s.Reads))
        {
            switch (read)
            {
                case NumberRead number:
                    Add(SeriesKey(context.Company, number.Series), exclusive: true);
                    break;
                case LedgerBalanceRead:
                    // The read is queried again in phase 2 with the company's period calendar held exclusively: every posting
                    // takes it shared, so none of the company's postings commits between that query and this commit
                    // (docs/specs/year-end-close.md decision 18).
                    Add(StreamKey(read.Stream), exclusive: true);
                    break;
                default:
                    Add(StreamKey(read.Stream), exclusive: false);
                    break;
            }
        }

        foreach (var pending in outcome.Events)
        {
            Add(StreamKey(pending.Stream), exclusive: true);
        }

        foreach (var saved in outcome.Records)
        {
            Add(StreamKey(saved.Record), exclusive: true);
        }

        foreach (var row in outcome.Projections)
        {
            Add(StreamKey(row.Row), exclusive: true);
        }

        if (outcome.Steps.Any(s => s.JournalEntries.Count > 0))
        {
            Add(StreamKey(Periods.Calendar(context.Company)), exclusive: false);
        }

        return new LockSet(locks);
    }

    /// <summary>The lock of a stream.</summary>
    public static long StreamKey(StreamId stream) => Hash("s:" + stream);

    /// <summary>The lock of a company's number series.</summary>
    public static long SeriesKey(CompanyId company, string series) => Hash(string.Create(CultureInfo.InvariantCulture, $"n:{company}/{series}"));

    /// <summary>The lock that serialises the runs of one read model.</summary>
    public static long ReadModelKey(string name) => Hash("r:" + name);

    /// <summary>The locks of <paramref name="needed"/> this set does not hold in at least the needed mode.</summary>
    public LockSet Missing(LockSet needed) =>
        new(new SortedDictionary<long, bool>(needed._locks
            .Where(l => !_locks.TryGetValue(l.Key, out var exclusive) || (l.Value && !exclusive))
            .ToDictionary(l => l.Key, l => l.Value)));

    /// <summary>Both sets together, each key in the stronger mode.</summary>
    public LockSet Union(LockSet other)
    {
        var locks = new SortedDictionary<long, bool>(_locks);
        foreach (var (key, exclusive) in other._locks)
        {
            locks[key] = exclusive || (locks.TryGetValue(key, out var held) && held);
        }

        return new LockSet(locks);
    }

    /// <summary>FNV-1a, stable across processes. A collision only makes two names share a lock.</summary>
    private static long Hash(string name)
    {
        var hash = 14695981039346656037UL;
        foreach (var ch in name)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }

        return unchecked((long)hash);
    }
}
