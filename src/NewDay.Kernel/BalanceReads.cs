namespace NewDay.Kernel;

/// <summary>
/// The split of a journal read's posting-date range into whole calendar months, which the balance projection answers,
/// and the partial months at its ends, which only journal lines answer (spec docs/specs/balance-projection.md, #303).
/// A range that starts on the first or ends on the last day of a month has no partial month at that end.
/// </summary>
/// <param name="HasWhole">True when at least one whole month lies in the range.</param>
/// <param name="WholeFrom">The first whole month (its first day), or null for every month from the start.</param>
/// <param name="WholeTo">The last whole month (its first day), or null for every month to the end.</param>
/// <param name="Partials">The partial months' date ranges, inclusive: none, one or two.</param>
internal sealed record MonthSplit(bool HasWhole, DateOnly? WholeFrom, DateOnly? WholeTo, IReadOnlyList<(DateOnly From, DateOnly To)> Partials)
{
    private static readonly DateOnly LastMonth = new(9999, 12, 1);

    /// <summary>The first day of <paramref name="date"/>'s calendar month.</summary>
    public static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>The last day of <paramref name="date"/>'s calendar month.</summary>
    public static DateOnly EndOfMonth(DateOnly date) => new(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));

    /// <summary>The day after the last whole month, or null when the whole months run to the end (or to year 9999).</summary>
    public DateOnly? WholeEndExclusive => WholeTo is { } to && to < LastMonth ? to.AddMonths(1) : null;

    /// <summary>The split of [<paramref name="from"/>, <paramref name="to"/>] (null ends are open); null when the range is empty.</summary>
    public static MonthSplit? Of(DateOnly? from, DateOnly? to)
    {
        if (from is { } f && to is { } t)
        {
            if (f > t)
            {
                return null;
            }

            if (MonthOf(f) == MonthOf(t) && !(f.Day == 1 && t == EndOfMonth(t)))
            {
                return new MonthSplit(false, null, null, [(f, t)]);
            }
        }

        var partials = new List<(DateOnly From, DateOnly To)>();
        DateOnly? wholeFrom = null;
        DateOnly? wholeTo = null;
        var hasWhole = true;
        if (from is { } start)
        {
            if (start.Day == 1)
            {
                wholeFrom = start;
            }
            else
            {
                partials.Add((start, EndOfMonth(start)));
                if (MonthOf(start) == LastMonth)
                {
                    hasWhole = false;
                }
                else
                {
                    wholeFrom = MonthOf(start).AddMonths(1);
                }
            }
        }

        if (to is { } end)
        {
            if (end == EndOfMonth(end))
            {
                wholeTo = MonthOf(end);
            }
            else
            {
                partials.Add((MonthOf(end), end));
                if (MonthOf(end) == DateOnly.MinValue)
                {
                    hasWhole = false;
                }
                else
                {
                    wholeTo = MonthOf(end).AddMonths(-1);
                }
            }
        }

        hasWhole &= wholeFrom is null || wholeTo is null || wholeFrom <= wholeTo;
        return hasWhole ? new MonthSplit(true, wholeFrom, wholeTo, partials) : new MonthSplit(false, null, null, partials);
    }

    /// <summary>True when <paramref name="date"/> lies in one of the whole months.</summary>
    public bool InWhole(DateOnly date) =>
        HasWhole && (WholeFrom is null || date >= WholeFrom) && (WholeEndExclusive is not { } end || date < end);
}

/// <summary>
/// The entries a "known at" read takes out of the projection: those committed after the instant, newest first, and the
/// journal position at the instant (the sequence of the newest entry committed by it; 0 when none).
/// </summary>
/// <param name="Entries">The entries committed after the instant.</param>
/// <param name="Position">The sequence of the newest entry committed at or before the instant.</param>
internal sealed record LateEntries(IReadOnlyList<PostedEntry> Entries, long Position);

/// <summary>
/// The balance reads of <see cref="IKernelHistory"/>'s defaults (the in-memory kernel's path): whole months from the
/// balance projection (<see cref="IKernelHistory.ReadPeriodBalancesAsync"/>), journal entries only for the partial
/// months at the ends of a range, and with "known at" the entries committed after the instant taken out again (spec
/// docs/specs/balance-projection.md). They read entries through the history's primitive reads, so a counting wrapper
/// sees every one they touch.
/// </summary>
internal static class BalanceReads
{
    /// <summary>The largest page of entries one primitive read asks for.</summary>
    private const int PageSize = 1000;

    /// <summary>
    /// The totals per account of the lines that match <paramref name="query"/>, in ordinal account order (as
    /// <see cref="JournalLineRows.Totals"/> over the lines). <paramref name="lateAt"/> gives the entries committed after an
    /// instant (shared by the reads of one batch).
    /// </summary>
    public static async Task<IReadOnlyList<JournalAccountTotals>> TotalsAsync(
        IKernelHistory history,
        TenantId tenant,
        CompanyId company,
        JournalLineQuery query,
        Func<DateTimeOffset, Task<LateEntries>> lateAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.SlotValues() is not { } slots || query.Accounts is { Count: 0 } || MonthSplit.Of(query.From, query.To) is not { } split)
        {
            return [];
        }

        var sums = new SortedDictionary<string, AccountSums>(StringComparer.Ordinal);
        AccountSums Of(string account) => sums.TryGetValue(account, out var found) ? found : sums[account] = new AccountSums();

        if (split.HasWhole)
        {
            var rows = await history.ReadPeriodBalancesAsync(
                tenant, company, new PeriodBalanceQuery(query.Accounts, split.WholeFrom, split.WholeTo, query.Dimensions, query.ClosingEntries), cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
            {
                var account = Of(row.Account);
                account.Debit += row.Debit;
                account.Credit += row.Credit;
                account.ZeroRow |= row.Debit == 0m && row.Credit == 0m;
            }

            if (query.KnownAt is { } knownAt && rows.Count > 0)
            {
                // The projection has no commit-time axis: the lines in the whole months committed after the instant are
                // taken out again (spec open question 4).
                foreach (var entry in (await lateAt(knownAt).ConfigureAwait(false)).Entries.Where(e => split.InWhole(e.Entry.PostingDate) && query.ClosingEntries.Counts(e.Entry.Closing)))
                {
                    foreach (var line in entry.Entry.Lines.Where(l => query.MatchesLine(l, slots)))
                    {
                        Add(Of(line.Account), line.Amount.Amount, -1m);
                    }
                }
            }
        }

        foreach (var (from, to) in split.Partials)
        {
            var account = query.Accounts is { Count: 1 } one ? one.First() : null;
            var entries = await EntriesAsync(history, tenant, company, new EntryQuery(Account: account, From: from, To: to, ClosingEntries: query.ClosingEntries), cancellationToken).ConfigureAwait(false);
            var committed = query.KnownAt is null ? null : await CommitTimesAsync(history, tenant, entries, cancellationToken).ConfigureAwait(false);
            foreach (var entry in entries.Where(e => committed is null || query.MatchesEntry(e, committed[e.CommandId])))
            {
                foreach (var line in entry.Entry.Lines.Where(l => query.MatchesLine(l, slots)))
                {
                    var sums1 = Of(line.Account);
                    Add(sums1, line.Amount.Amount, 1m);
                    sums1.Lines++;
                }
            }
        }

        return [.. sums.Select(s => Total(s.Key, s.Value.Debit, s.Value.Credit, s.Value.Lines, s.Value.ZeroRow, query.Side)).OfType<JournalAccountTotals>()];
    }

    /// <summary>
    /// One account's totals from what its rows and lines add up to, or null when no matching line is left: a debit or
    /// credit line is never zero, so a positive side means a line of it is there, and a row whose sides are both zero holds
    /// zero-amount lines. Both kernels decide with this.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="debit">The debit of its rows (less what committed after "known at") and partial-month lines.</param>
    /// <param name="credit">The credit, likewise.</param>
    /// <param name="lines">How many partial-month lines matched.</param>
    /// <param name="zeroRow">True when one of its rows has both sides zero.</param>
    /// <param name="side">The query's side filter.</param>
    public static JournalAccountTotals? Total(string account, decimal debit, decimal credit, int lines, bool zeroRow, JournalSide? side) => side switch
    {
        JournalSide.Debit => debit > 0m ? new JournalAccountTotals(account, debit, debit, 0m) : null,
        JournalSide.Credit => credit > 0m ? new JournalAccountTotals(account, -credit, 0m, credit) : null,
        _ => debit > 0m || credit > 0m || lines > 0 || zeroRow ? new JournalAccountTotals(account, debit - credit, debit, credit) : null,
    };

    /// <summary>
    /// The entries committed after <paramref name="knownAt"/> and the position at it, read newest first in growing pages
    /// until an entry committed by the instant. Entry sequences must follow commit order; an entry read that committed
    /// after a newer one throws <see cref="InvalidOperationException"/> rather than give a wrong total.
    /// </summary>
    public static async Task<LateEntries> LateAsync(IKernelHistory history, TenantId tenant, CompanyId company, DateTimeOffset knownAt, CancellationToken cancellationToken)
    {
        var late = new List<PostedEntry>();
        long? before = null;
        var size = 1;
        DateTimeOffset? newer = null;
        var newerSequence = 0L;
        while (true)
        {
            var page = await history.FindEntriesNewestFirstAsync(tenant, company, new EntryQuery(), size, before, cancellationToken).ConfigureAwait(false);
            if (page.Count == 0)
            {
                return new LateEntries(late, 0);
            }

            var committed = await CommitTimesAsync(history, tenant, page, cancellationToken).ConfigureAwait(false);
            foreach (var entry in page)
            {
                var at = committed[entry.CommandId];
                if (newer is { } next && at > next)
                {
                    throw new InvalidOperationException(
                        $"Journal entry {entry.Sequence} committed at {at:O}, after the newer entry {newerSequence} ({next:O}); the history's sequences must follow commit order for \"known at\" reads.");
                }

                if (at <= knownAt)
                {
                    return new LateEntries(late, entry.Sequence);
                }

                late.Add(entry);
                (newer, newerSequence) = (at, entry.Sequence);
            }

            if (page.Count < size)
            {
                return new LateEntries(late, 0);
            }

            before = page[^1].Sequence;
            size = Math.Min(size * 2, PageSize);
        }
    }

    /// <summary>The sequence of the newest entry (committed by <paramref name="knownAt"/> when given); 0 when none.</summary>
    public static async Task<long> PositionAsync(IKernelHistory history, TenantId tenant, CompanyId company, DateTimeOffset? knownAt, CancellationToken cancellationToken)
    {
        if (knownAt is { } at)
        {
            return (await LateAsync(history, tenant, company, at, cancellationToken).ConfigureAwait(false)).Position;
        }

        var newest = await history.FindEntriesNewestFirstAsync(tenant, company, new EntryQuery(), 1, null, cancellationToken).ConfigureAwait(false);
        return newest.Count == 0 ? 0L : newest[0].Sequence;
    }

    /// <summary>
    /// The projection rows that match <paramref name="query"/>, summed from every matching entry: the reference for a
    /// history that keeps no projection of its own.
    /// </summary>
    public static async Task<IReadOnlyList<PeriodBalance>> RowsFromEntriesAsync(
        IKernelHistory history, TenantId tenant, CompanyId company, PeriodBalanceQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var to = query.ToPeriod is { } last ? MonthSplit.EndOfMonth(last) : (DateOnly?)null;
        var entries = await EntriesAsync(history, tenant, company, new EntryQuery(From: query.FromPeriod, To: to, ClosingEntries: query.ClosingEntries), cancellationToken).ConfigureAwait(false);
        return Rows(entries.Select(e => e.Entry), query);
    }

    /// <summary>The projection rows of <paramref name="entries"/> that match <paramref name="query"/>, in the read order.</summary>
    public static IReadOnlyList<PeriodBalance> Rows(IEnumerable<JournalEntry> entries, PeriodBalanceQuery query)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(query);
        var rows = new Dictionary<BalanceKey, (decimal Debit, decimal Credit)>();
        foreach (var entry in entries)
        {
            foreach (var line in entry.Lines)
            {
                if (line.Ledger is null)
                {
                    var key = BalanceKey.Of(entry, line);
                    rows[key] = Add(rows.GetValueOrDefault(key), line.Amount.Amount);
                }
            }
        }

        return Select(rows, query);
    }

    /// <summary>The matching rows of a kept projection, in ordinal account order, then month, then slot values (null first).</summary>
    public static IReadOnlyList<PeriodBalance> Select(IEnumerable<KeyValuePair<BalanceKey, (decimal Debit, decimal Credit)>> rows, PeriodBalanceQuery query)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(query);
        if (new JournalLineQuery(Dimensions: query.Dimensions).SlotValues() is not { } slots || query.Accounts is { Count: 0 })
        {
            return [];
        }

        var accounts = query.Accounts?.ToHashSet(StringComparer.Ordinal);
        return [.. rows
            .Where(r => (accounts is null || accounts.Contains(r.Key.Account))
                && (query.FromPeriod is null || r.Key.Period >= query.FromPeriod)
                && (query.ToPeriod is null || r.Key.Period <= query.ToPeriod)
                && Slot(slots[0], r.Key.Global1) && Slot(slots[1], r.Key.Global2) && Slot(slots[2], r.Key.Global3) && Slot(slots[3], r.Key.Global4)
                && query.ClosingEntries.Counts(r.Key.Closing))
            .OrderBy(r => r.Key, BalanceKey.Order)
            .Select(r => new PeriodBalance(r.Key.Account, r.Key.Period, r.Key.Global1, r.Key.Global2, r.Key.Global3, r.Key.Global4, r.Value.Debit, r.Value.Credit, r.Key.Closing))];
    }

    /// <summary>A row's sides after adding one line: a positive amount to the debit, a negative one (negated) to the credit.</summary>
    public static (decimal Debit, decimal Credit) Add((decimal Debit, decimal Credit) row, decimal amount) =>
        amount > 0m ? (row.Debit + amount, row.Credit) : amount < 0m ? (row.Debit, row.Credit - amount) : row;

    private static void Add(AccountSums sums, decimal amount, decimal sign)
    {
        if (amount > 0m)
        {
            sums.Debit += sign * amount;
        }
        else if (amount < 0m)
        {
            sums.Credit -= sign * amount;
        }
    }

    private static bool Slot(string? wanted, string? actual) => wanted is null || string.Equals(wanted, actual, StringComparison.Ordinal);

    private static async Task<IReadOnlyList<PostedEntry>> EntriesAsync(IKernelHistory history, TenantId tenant, CompanyId company, EntryQuery query, CancellationToken cancellationToken)
    {
        var entries = new List<PostedEntry>();
        long? after = null;
        while (true)
        {
            var page = await history.FindEntriesAsync(tenant, company, query, PageSize, after, cancellationToken).ConfigureAwait(false);
            entries.AddRange(page);
            if (page.Count < PageSize)
            {
                return entries;
            }

            after = page[^1].Sequence;
        }
    }

    private static async Task<Dictionary<Guid, DateTimeOffset>> CommitTimesAsync(
        IKernelHistory history, TenantId tenant, IReadOnlyList<PostedEntry> entries, CancellationToken cancellationToken)
    {
        var committed = new Dictionary<Guid, DateTimeOffset>();
        if (entries.Count == 0)
        {
            return committed;
        }

        foreach (var audit in await history.FindAuditAsync(tenant, [.. entries.Select(e => e.CommandId).Distinct()], cancellationToken).ConfigureAwait(false))
        {
            committed.TryAdd(audit.CommandId, audit.CommittedAt);
        }

        foreach (var entry in entries)
        {
            if (!committed.ContainsKey(entry.CommandId))
            {
                throw new InvalidOperationException($"Journal entry {entry.Sequence} has no audit record for command {entry.CommandId}; every committed command must have one.");
            }
        }

        return committed;
    }

    /// <summary>What one account's matching rows and lines add up to.</summary>
    private sealed class AccountSums
    {
        public decimal Debit { get; set; }

        public decimal Credit { get; set; }

        public int Lines { get; set; }

        public bool ZeroRow { get; set; }
    }
}

/// <summary>The key of a balance projection row: account, month, the four global dimension values and the closing mark.</summary>
/// <param name="Account">The account number.</param>
/// <param name="Period">The first day of the calendar month.</param>
/// <param name="Global1">Global dimension 1, or null.</param>
/// <param name="Global2">Global dimension 2, or null.</param>
/// <param name="Global3">Global dimension 3, or null.</param>
/// <param name="Global4">Global dimension 4, or null.</param>
/// <param name="Closing">True for the lines of closing entries (docs/specs/year-end-close.md decision 18).</param>
internal readonly record struct BalanceKey(string Account, DateOnly Period, string? Global1, string? Global2, string? Global3, string? Global4, bool Closing = false)
{
    /// <summary>
    /// Account, then month, then the slot values (null first), texts compared as UTF-8 bytes like PostgreSQL's "C"
    /// collation (the same as ordinal outside the supplementary planes), then the closing mark (false first): the order of
    /// the projection reads, and the order commits lock projection rows in (ADR 0029, amended by ADR 0040).
    /// </summary>
    public static IComparer<BalanceKey> Order { get; } = Comparer<BalanceKey>.Create(Compare);

    /// <summary>The key of a primary-ledger line of <paramref name="entry"/>.</summary>
    /// <param name="entry">The entry: its posting date and closing mark.</param>
    /// <param name="line">The line.</param>
    public static BalanceKey Of(JournalEntry entry, JournalLine line)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(line);
        return new(line.Account, MonthSplit.MonthOf(entry.PostingDate), line.Dimensions.Global1, line.Dimensions.Global2, line.Dimensions.Global3, line.Dimensions.Global4, entry.Closing);
    }

    private static int Compare(BalanceKey x, BalanceKey y)
    {
        var c = CompareUtf8(x.Account, y.Account);
        c = c != 0 ? c : x.Period.CompareTo(y.Period);
        c = c != 0 ? c : CompareSlot(x.Global1, y.Global1);
        c = c != 0 ? c : CompareSlot(x.Global2, y.Global2);
        c = c != 0 ? c : CompareSlot(x.Global3, y.Global3);
        c = c != 0 ? c : CompareSlot(x.Global4, y.Global4);
        return c != 0 ? c : x.Closing.CompareTo(y.Closing);
    }

    private static int CompareSlot(string? a, string? b) => (a, b) switch
    {
        (null, null) => 0,
        (null, _) => -1,
        (_, null) => 1,
        _ => CompareUtf8(a, b),
    };

    private static int CompareUtf8(string a, string b)
    {
        var x = System.Text.Encoding.UTF8.GetBytes(a);
        var y = System.Text.Encoding.UTF8.GetBytes(b);
        return x.AsSpan().SequenceCompareTo(y);
    }
}
