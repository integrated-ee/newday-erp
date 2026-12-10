namespace NewDay.Kernel;

/// <summary>Which side of the ledger a journal line is on.</summary>
public enum JournalSide
{
    /// <summary>Amount above zero.</summary>
    Debit,

    /// <summary>Amount below zero.</summary>
    Credit,
}

/// <summary>The order of <see cref="IExplainService.FindJournalLinesAsync"/>.</summary>
public enum JournalLineOrder
{
    /// <summary>Journal order: entry sequence, then line index.</summary>
    Journal,

    /// <summary>Account (ordinal), then posting date, then entry sequence, then line index: what a G/L detail lists.</summary>
    AccountDate,
}

/// <summary>Which journal entries a read counts by their closing mark (docs/specs/year-end-close.md, #71).</summary>
public enum ClosingEntries
{
    /// <summary>Every line (the default).</summary>
    Include,

    /// <summary>No line of a closing entry.</summary>
    Exclude,

    /// <summary>Only lines of closing entries.</summary>
    Only,
}

/// <summary>How a <see cref="ClosingEntries"/> mode decides which entries count.</summary>
public static class ClosingEntriesModes
{
    /// <summary>True when an entry with the closing mark <paramref name="closing"/> counts in <paramref name="mode"/>.</summary>
    /// <param name="mode">The mode.</param>
    /// <param name="closing">The entry's <see cref="JournalEntry.Closing"/>.</param>
    public static bool Counts(this ClosingEntries mode, bool closing) => mode switch
    {
        ClosingEntries.Exclude => !closing,
        ClosingEntries.Only => closing,
        _ => true,
    };
}

/// <summary>A filter on one global dimension slot of journal lines.</summary>
/// <param name="Slot">The slot, 1 to 4 (<see cref="Dimensions.Global1"/> … <see cref="Dimensions.Global4"/>).</param>
/// <param name="Value">The value code the line must carry in that slot.</param>
public sealed record GlobalDimensionValue(int Slot, string Value);

/// <summary>
/// A read of a company's primary-ledger journal lines for reports (spec docs/specs/slice-4/reporting.md): lines on the
/// given accounts, posted within the dates, whose command committed by <see cref="KnownAt"/> (the "as known at" axis,
/// inclusive, compared as instants), with every given global dimension value, on one side when asked. Null members do
/// not filter. Lines of a parallel ledger (<see cref="JournalLine.Ledger"/> set) never match.
/// </summary>
/// <param name="Accounts">Only lines on these accounts; null for every account.</param>
/// <param name="From">Only entries posted on or after this date.</param>
/// <param name="To">Only entries posted on or before this date.</param>
/// <param name="KnownAt">Only entries whose command committed at or before this instant.</param>
/// <param name="Dimensions">Only lines with all of these global dimension values; two different values in one slot match nothing.</param>
/// <param name="Side">Only debit or only credit lines; null for both.</param>
/// <param name="ClosingEntries">Which entries count by their closing mark (docs/specs/year-end-close.md); every entry by default.</param>
public sealed record JournalLineQuery(
    IReadOnlyCollection<string>? Accounts = null,
    DateOnly? From = null,
    DateOnly? To = null,
    DateTimeOffset? KnownAt = null,
    IReadOnlyList<GlobalDimensionValue>? Dimensions = null,
    JournalSide? Side = null,
    ClosingEntries ClosingEntries = ClosingEntries.Include)
{
    /// <summary>
    /// The value each global dimension slot must have (index 0 is slot 1), or null when the filters contradict each
    /// other (two values in one slot), so nothing matches.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A slot is not 1 to 4.</exception>
    public string?[]? SlotValues()
    {
        var slots = new string?[4];
        foreach (var filter in Dimensions ?? [])
        {
            ArgumentNullException.ThrowIfNull(filter);
            ArgumentOutOfRangeException.ThrowIfLessThan(filter.Slot, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(filter.Slot, 4);
            ArgumentNullException.ThrowIfNull(filter.Value);
            var current = slots[filter.Slot - 1];
            if (current is not null && !string.Equals(current, filter.Value, StringComparison.Ordinal))
            {
                return null;
            }

            slots[filter.Slot - 1] = filter.Value;
        }

        return slots;
    }

    /// <summary>True when the entry passes the date and commit-time filters.</summary>
    /// <param name="entry">A posted entry.</param>
    /// <param name="committedAt">When its command committed.</param>
    public bool MatchesEntry(PostedEntry entry, DateTimeOffset committedAt)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return (From is null || entry.Entry.PostingDate >= From)
            && (To is null || entry.Entry.PostingDate <= To)
            && (KnownAt is null || committedAt <= KnownAt)
            && ClosingEntries.Counts(entry.Entry.Closing);
    }

    /// <summary>True when the line is on the primary ledger and passes the account, dimension and side filters.</summary>
    /// <param name="line">A journal line.</param>
    /// <param name="slots">The slot values of <see cref="SlotValues"/> (not null).</param>
    public bool MatchesLine(JournalLine line, string?[] slots)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(slots);
        return line.Ledger is null
            && (Accounts is null || Accounts.Contains(line.Account, StringComparer.Ordinal))
            && Slot(slots[0], line.Dimensions.Global1)
            && Slot(slots[1], line.Dimensions.Global2)
            && Slot(slots[2], line.Dimensions.Global3)
            && Slot(slots[3], line.Dimensions.Global4)
            && Side switch
            {
                JournalSide.Debit => line.Amount.Amount > 0m,
                JournalSide.Credit => line.Amount.Amount < 0m,
                _ => true,
            };
    }

    private static bool Slot(string? wanted, string? actual) => wanted is null || string.Equals(wanted, actual, StringComparison.Ordinal);
}

/// <summary>The totals of one account's matching lines.</summary>
/// <param name="Account">The account number.</param>
/// <param name="Net">The sum of the lines, debit positive.</param>
/// <param name="Debit">The sum of the debit lines.</param>
/// <param name="Credit">Minus the sum of the credit lines (a positive number).</param>
public sealed record JournalAccountTotals(string Account, decimal Net, decimal Debit, decimal Credit);

/// <summary>One matching journal line, with its entry's facts.</summary>
/// <param name="Sequence">The entry's sequence; <c>(Sequence, Index)</c> is a <see cref="JournalLineTarget"/>.</param>
/// <param name="Index">The line's index within its entry, from 0.</param>
/// <param name="PostingDate">The entry's posting date.</param>
/// <param name="DocumentNo">The entry's document number, or null.</param>
/// <param name="EntryDescription">The entry's text, or null.</param>
/// <param name="CommittedAt">When the command that posted the entry committed.</param>
/// <param name="Line">The line.</param>
/// <param name="Closing">True when the line's entry is a closing entry (docs/specs/year-end-close.md).</param>
public sealed record JournalLineRow(long Sequence, int Index, DateOnly PostingDate, string? DocumentNo, string? EntryDescription, DateTimeOffset CommittedAt, JournalLine Line, bool Closing = false);

/// <summary>Where a page of <see cref="IExplainService.FindJournalLinesAsync"/> ended: the last line listed.</summary>
/// <param name="Account">Its account (used by <see cref="JournalLineOrder.AccountDate"/>).</param>
/// <param name="PostingDate">Its posting date (used by <see cref="JournalLineOrder.AccountDate"/>).</param>
/// <param name="Sequence">Its entry's sequence.</param>
/// <param name="Index">Its index within the entry.</param>
public sealed record JournalLineCursor(string Account, DateOnly PostingDate, long Sequence, int Index)
{
    /// <summary>The cursor after a line.</summary>
    /// <param name="row">The line.</param>
    public static JournalLineCursor After(JournalLineRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Line.Account, row.PostingDate, row.Sequence, row.Index);
    }

    /// <summary>True when <paramref name="row"/> comes after this cursor in <paramref name="order"/>.</summary>
    /// <param name="row">A line.</param>
    /// <param name="order">The order.</param>
    public bool Precedes(JournalLineRow row, JournalLineOrder order)
    {
        ArgumentNullException.ThrowIfNull(row);
        return JournalLineRows.Compare(order, row.Line.Account, row.PostingDate, row.Sequence, row.Index, Account, PostingDate, Sequence, Index) > 0;
    }
}

/// <summary>Reference implementations of the journal reads, for stores that read in memory.</summary>
public static class JournalLineRows
{
    /// <summary>Sorts lines in <paramref name="order"/>.</summary>
    /// <param name="rows">The lines.</param>
    /// <param name="order">The order.</param>
    public static IEnumerable<JournalLineRow> Sort(IEnumerable<JournalLineRow> rows, JournalLineOrder order)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var list = rows.ToList();
        list.Sort((a, b) => Compare(order, a.Line.Account, a.PostingDate, a.Sequence, a.Index, b.Line.Account, b.PostingDate, b.Sequence, b.Index));
        return list;
    }

    /// <summary>The totals per account of <paramref name="rows"/>, in ordinal account order.</summary>
    /// <param name="rows">Matching lines.</param>
    public static IReadOnlyList<JournalAccountTotals> Totals(IEnumerable<JournalLineRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return [.. rows
            .GroupBy(r => r.Line.Account, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new JournalAccountTotals(
                g.Key,
                g.Sum(r => r.Line.Amount.Amount),
                g.Where(r => r.Line.Amount.Amount > 0m).Sum(r => r.Line.Amount.Amount),
                -g.Where(r => r.Line.Amount.Amount < 0m).Sum(r => r.Line.Amount.Amount)))];
    }

    /// <summary>Compares two line positions in <paramref name="order"/>.</summary>
    internal static int Compare(JournalLineOrder order, string accountA, DateOnly dateA, long sequenceA, int indexA, string accountB, DateOnly dateB, long sequenceB, int indexB)
    {
        if (order == JournalLineOrder.AccountDate)
        {
            var byAccount = string.CompareOrdinal(accountA, accountB);
            if (byAccount != 0)
            {
                return byAccount;
            }

            var byDate = dateA.CompareTo(dateB);
            if (byDate != 0)
            {
                return byDate;
            }
        }

        var bySequence = sequenceA.CompareTo(sequenceB);
        return bySequence != 0 ? bySequence : indexA.CompareTo(indexB);
    }
}

/// <summary>A page of journal lines to read in a <see cref="JournalReadBatch"/>.</summary>
/// <param name="Query">The filters.</param>
/// <param name="Order">The order of the lines and of the cursor.</param>
/// <param name="Limit">The most lines; at least 1.</param>
/// <param name="After">The last line of the previous page, or null for the first page.</param>
public sealed record JournalLinePage(JournalLineQuery Query, JournalLineOrder Order, int Limit, JournalLineCursor? After = null);

/// <summary>
/// Several journal reads that must see the same committed data (one report run): totals for each query, optionally a
/// page of lines and the journal position. PostgreSQL reads them in one REPEATABLE READ transaction.
/// </summary>
/// <param name="Totals">The queries to total per account.</param>
/// <param name="Lines">A page of lines to read, or null.</param>
/// <param name="Position">True to read the journal position at <paramref name="PositionAt"/>.</param>
/// <param name="PositionAt">The instant of the position, or null for every entry.</param>
public sealed record JournalReadBatch(IReadOnlyList<JournalLineQuery> Totals, JournalLinePage? Lines = null, bool Position = false, DateTimeOffset? PositionAt = null);

/// <summary>The answers of a <see cref="JournalReadBatch"/>.</summary>
/// <param name="Totals">The totals per account of each query, in the batch's order.</param>
/// <param name="Lines">The page of lines; empty when none was asked for.</param>
/// <param name="Position">The journal position; 0 when it was not asked for or there is none.</param>
public sealed record JournalReadResult(IReadOnlyList<IReadOnlyList<JournalAccountTotals>> Totals, IReadOnlyList<JournalLineRow> Lines, long Position);

/// <summary>
/// One row of the balance projection (spec docs/specs/balance-projection.md, #303): the movements of one account, one
/// combination of global dimension values and one calendar month of a company's primary ledger. The kernel keeps the
/// rows in the commit transaction of every posting; a row is the sum of the lines with its key, so a balance at any date
/// is the rows of the months before it plus the lines of its own month.
/// </summary>
/// <param name="Account">The account number.</param>
/// <param name="Period">The first day of the calendar month.</param>
/// <param name="Global1">Global dimension 1 of the lines, or null.</param>
/// <param name="Global2">Global dimension 2 of the lines, or null.</param>
/// <param name="Global3">Global dimension 3 of the lines, or null.</param>
/// <param name="Global4">Global dimension 4 of the lines, or null.</param>
/// <param name="Debit">The sum of the debit (positive) lines.</param>
/// <param name="Credit">Minus the sum of the credit (negative) lines (a positive number).</param>
/// <param name="Closing">
/// The key's closing mark (docs/specs/year-end-close.md decision 18): true for the row of closing entries' lines; a
/// key and month has at most one row of each. Rows of one key and month come with <c>false</c> first.
/// </param>
public sealed record PeriodBalance(string Account, DateOnly Period, string? Global1, string? Global2, string? Global3, string? Global4, decimal Debit, decimal Credit, bool Closing = false)
{
    /// <summary>Debit minus credit: the month's net movement, debit positive.</summary>
    public decimal Net => Debit - Credit;
}

/// <summary>
/// A read of the balance projection (<see cref="PeriodBalance"/>): the rows on the given accounts whose month lies in
/// [<see cref="FromPeriod"/>, <see cref="ToPeriod"/>] with every given global dimension value. Null members do not
/// filter. Rows come in ordinal account order, then month, then the four slot values (ordinal, null first), then the
/// closing mark (false first).
/// </summary>
/// <param name="Accounts">Only rows of these accounts; null for every account.</param>
/// <param name="FromPeriod">Only months starting on or after this date (pass the first day of a month).</param>
/// <param name="ToPeriod">Only months starting on or before this date (pass the first day of a month).</param>
/// <param name="Dimensions">Only rows with all of these global dimension values; two values in one slot match nothing.</param>
/// <param name="ClosingEntries">
/// Which rows by their closing mark (docs/specs/year-end-close.md decision 18): both by default, only
/// <c>closing = false</c> with <see cref="ClosingEntries.Exclude"/>, only <c>closing = true</c> with <see cref="ClosingEntries.Only"/>.
/// </param>
public sealed record PeriodBalanceQuery(
    IReadOnlyCollection<string>? Accounts = null,
    DateOnly? FromPeriod = null,
    DateOnly? ToPeriod = null,
    IReadOnlyList<GlobalDimensionValue>? Dimensions = null,
    ClosingEntries ClosingEntries = ClosingEntries.Include);
