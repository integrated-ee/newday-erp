using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>A clock the test moves; each command commits at <see cref="Now"/>.</summary>
/// <param name="start">The first instant.</param>
public sealed class MovableClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();

    /// <summary>Moves the clock on by one second (or <paramref name="by"/>).</summary>
    public DateTimeOffset Tick(TimeSpan? by = null) => Now += by ?? TimeSpan.FromSeconds(1);
}

/// <summary>A committed journal entry as the test saw it commit: its company and commit instant.</summary>
public sealed record BookedEntry(CompanyId Company, DateTimeOffset CommittedAt, JournalEntry Entry);

/// <summary>
/// The reference model of docs/specs/balance-projection.md: what the kernel committed, recorded from the execution
/// results, and every balance read computed from it by summing journal lines (the definition the projection must equal).
/// </summary>
public sealed class BalanceBooks
{
    private readonly List<BookedEntry> _entries = [];

    public IReadOnlyList<BookedEntry> Entries => _entries;

    public static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>Records the entries of a committed, first-time execution; simulations, refusals and duplicates add none.</summary>
    public void Record(CommandContext context, ExecutionResult result, DateTimeOffset committedAt)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(result);
        if (result.Mode == ExecutionMode.Execute && result.Committed && !result.Duplicate)
        {
            _entries.AddRange(result.JournalEntries.Select(e => new BookedEntry(context.Company, committedAt, e)));
        }
    }

    /// <summary>Records an entry written another way (e.g. straight into an old schema's tables, BP32).</summary>
    public void Add(BookedEntry entry) => _entries.Add(entry);

    private IEnumerable<(BookedEntry Booked, JournalLine Line)> PrimaryLines(CompanyId company) =>
        _entries.Where(e => e.Company == company).SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null).Select(l => (e, l)));

    /// <summary>True when an entry counts in <paramref name="mode"/> (docs/specs/year-end-close.md decision 18).</summary>
    public static bool Counts(JournalEntry entry, ClosingEntries mode) => mode switch
    {
        ClosingEntries.Exclude => !entry.Closing,
        ClosingEntries.Only => entry.Closing,
        _ => true,
    };

    /// <summary>
    /// What <see cref="IReadContext.LedgerBalances"/> must return: the net per (account, slots 1–4) of the company's
    /// primary lines dated in [<paramref name="from"/>, <paramref name="to"/>] counted by <paramref name="mode"/>,
    /// non-zero only, sorted by account, then slots (null first, then ordinal).
    /// </summary>
    public IReadOnlyList<LedgerBalanceRow> LedgerBalances(CompanyId company, DateOnly from, DateOnly to, ClosingEntries mode) =>
        [.. PrimaryLines(company)
            .Where(x => x.Booked.Entry.PostingDate >= from && x.Booked.Entry.PostingDate <= to && Counts(x.Booked.Entry, mode))
            .GroupBy(x => (x.Line.Account, x.Line.Dimensions.Global1, x.Line.Dimensions.Global2, x.Line.Dimensions.Global3, x.Line.Dimensions.Global4))
            .Select(g => new LedgerBalanceRow(g.Key.Account, g.Key.Global1, g.Key.Global2, g.Key.Global3, g.Key.Global4, g.Sum(x => x.Line.Amount.Amount)))
            .Where(r => r.Net != 0m)
            .Order(LedgerRowOrder.Instance)];

    /// <summary>The projection rows the company must have: the sums of its primary lines per key (closing mark included), in the read order.</summary>
    public IReadOnlyList<PeriodBalance> Rows(CompanyId company, PeriodBalanceQuery? query = null)
    {
        query ??= new PeriodBalanceQuery();
        var slots = Slots(query.Dimensions);
        if (slots is null)
        {
            return [];
        }

        return [.. PrimaryLines(company)
            .GroupBy(x => (x.Line.Account, Period: MonthOf(x.Booked.Entry.PostingDate), x.Line.Dimensions.Global1, x.Line.Dimensions.Global2, x.Line.Dimensions.Global3, x.Line.Dimensions.Global4, x.Booked.Entry.Closing))
            .Select(g => new PeriodBalance(
                g.Key.Account, g.Key.Period, g.Key.Global1, g.Key.Global2, g.Key.Global3, g.Key.Global4,
                g.Where(x => x.Line.Amount.Amount > 0m).Sum(x => x.Line.Amount.Amount),
                -g.Where(x => x.Line.Amount.Amount < 0m).Sum(x => x.Line.Amount.Amount),
                g.Key.Closing))
            .Where(r => (query.Accounts is null || query.Accounts.Contains(r.Account, StringComparer.Ordinal))
                && (query.FromPeriod is null || r.Period >= query.FromPeriod)
                && (query.ToPeriod is null || r.Period <= query.ToPeriod)
                && Matches(slots, r.Global1, r.Global2, r.Global3, r.Global4))
            .Order(RowOrder.Instance)];
    }

    /// <summary>Per account with at least one primary line on or before <paramref name="asOf"/>, the sum of those lines (counted by <paramref name="mode"/>).</summary>
    public IReadOnlyDictionary<string, decimal> Balances(CompanyId company, IEnumerable<string> accounts, DateOnly? asOf, ClosingEntries mode = ClosingEntries.Include)
    {
        var wanted = accounts.ToHashSet(StringComparer.Ordinal);
        return PrimaryLines(company)
            .Where(x => wanted.Contains(x.Line.Account) && (asOf is null || x.Booked.Entry.PostingDate <= asOf) && Counts(x.Booked.Entry, mode))
            .GroupBy(x => x.Line.Account, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Line.Amount.Amount), StringComparer.Ordinal);
    }

    /// <summary>What <see cref="IKernelHistory.SummarizeJournalAsync"/> must return: the totals of the matching lines.</summary>
    public IReadOnlyList<JournalAccountTotals> Totals(CompanyId company, JournalLineQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.SlotValues() is not { } slots)
        {
            return [];
        }

        var rows = _entries
            .Where(e => e.Company == company
                && (query.From is null || e.Entry.PostingDate >= query.From)
                && (query.To is null || e.Entry.PostingDate <= query.To)
                && (query.KnownAt is null || e.CommittedAt <= query.KnownAt)
                && Counts(e.Entry, query.ClosingEntries))
            .SelectMany(e => e.Entry.Lines.Where(l => query.MatchesLine(l, slots))
                .Select((l, i) => new JournalLineRow(0, i, e.Entry.PostingDate, e.Entry.DocumentNo, e.Entry.Description, e.CommittedAt, l, e.Entry.Closing)));
        return JournalLineRows.Totals(rows);
    }

    private static string?[]? Slots(IReadOnlyList<GlobalDimensionValue>? dimensions) =>
        new JournalLineQuery(Dimensions: dimensions).SlotValues();

    private static bool Matches(string?[] slots, params string?[] values) =>
        slots.Zip(values).All(p => p.First is null || string.Equals(p.First, p.Second, StringComparison.Ordinal));

    /// <summary>Account (ordinal), then the slot values (ordinal, null first): the order of a ledger balance read.</summary>
    public sealed class LedgerRowOrder : IComparer<LedgerBalanceRow>
    {
        public static readonly LedgerRowOrder Instance = new();

        public int Compare(LedgerBalanceRow? x, LedgerBalanceRow? y)
        {
            ArgumentNullException.ThrowIfNull(x);
            ArgumentNullException.ThrowIfNull(y);
            var c = string.CompareOrdinal(x.Account, y.Account);
            foreach (var (a, b) in new[] { (x.Global1, y.Global1), (x.Global2, y.Global2), (x.Global3, y.Global3), (x.Global4, y.Global4) })
            {
                if (c != 0)
                {
                    break;
                }

                c = RowOrder.Slot(a, b);
            }

            return c;
        }
    }

    /// <summary>
    /// Account (ordinal), month, then the slot values (ordinal, null first), then the closing mark (false first): the
    /// order of the projection reads.
    /// </summary>
    public sealed class RowOrder : IComparer<PeriodBalance>
    {
        public static readonly RowOrder Instance = new();

        public int Compare(PeriodBalance? x, PeriodBalance? y)
        {
            ArgumentNullException.ThrowIfNull(x);
            ArgumentNullException.ThrowIfNull(y);
            var c = string.CompareOrdinal(x.Account, y.Account);
            if (c == 0)
            {
                c = x.Period.CompareTo(y.Period);
            }

            foreach (var (a, b) in new[] { (x.Global1, y.Global1), (x.Global2, y.Global2), (x.Global3, y.Global3), (x.Global4, y.Global4) })
            {
                if (c != 0)
                {
                    break;
                }

                c = Slot(a, b);
            }

            return c != 0 ? c : x.Closing.CompareTo(y.Closing);
        }

        /// <summary>Null first, then ordinal.</summary>
        public static int Slot(string? a, string? b) => (a, b) switch
        {
            (null, null) => 0,
            (null, _) => -1,
            (_, null) => 1,
            _ => string.CompareOrdinal(a, b),
        };
    }
}

/// <summary>A kernel under test with its moving clock and the reference books of what it committed.</summary>
public sealed class BalanceWorld(IKernelUnderTest kernel, MovableClock clock) : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);

    public IKernelUnderTest Kernel => kernel;

    public MovableClock Clock => clock;

    public BalanceBooks Books { get; } = new();

    public static async Task<BalanceWorld> StartAsync(Func<TimeProvider, IKernelFactory> factoryOf, params IModule[] modules)
    {
        ArgumentNullException.ThrowIfNull(factoryOf);
        var clock = new MovableClock(Start);
        var kernel = await factoryOf(clock).StartAsync(modules.Length == 0 ? [new BalanceTestModule(), new LedgerModule()] : modules);
        return new BalanceWorld(kernel, clock);
    }

    /// <summary>Executes the commands as one plan, one second after the last, and books what it committed.</summary>
    public async Task<ExecutionResult> RunAsync(CommandContext context, params Command[] commands)
    {
        clock.Tick();
        var result = await kernel.Kernel.ExecuteAsync(context, CommandPlan.Of(commands), Ct);
        Books.Record(context, result, clock.Now);
        return result;
    }

    public Task<ExecutionResult> RunAsync(params Command[] commands) => RunAsync(Ctx, commands);

    /// <summary>Executes each command as its own plan; each must commit.</summary>
    public async Task GivenAsync(CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await RunAsync(context, command);
            Assert.True(result.Committed && result.Succeeded, $"Given {ContractNameAttribute.Of(command.GetType())} must commit, but got {Canon.Json(result.Errors)}.");
        }
    }

    public Task GivenAsync(params Command[] commands) => GivenAsync(Ctx, commands);

    public Task<IReadOnlyList<PeriodBalance>> RowsAsync(PeriodBalanceQuery? query = null, CompanyId? company = null) =>
        kernel.History.ReadPeriodBalancesAsync(Ctx.Tenant, company ?? Ctx.Company, query ?? new PeriodBalanceQuery(), Ct);

    /// <summary>
    /// The history after a rebuild of the projection from the journal: the in-memory kernel's <c>Replay()</c>, the
    /// PostgreSQL kernel's <see cref="PostgresKernel.RebuildAccountBalancesAsync"/>.
    /// </summary>
    public async Task<IKernelHistory> RebuiltAsync() => kernel switch
    {
        InMemoryUnderTest memory => memory.Inner.Replay(),
        PostgresUnderTest postgres => await RebuildAsync(postgres.Inner),
        _ => throw new InvalidOperationException("Unknown kernel " + kernel.GetType().Name),
    };

    /// <summary>
    /// On PostgreSQL: fails unless the G/L detail's index table <c>journal_line_by_account</c> holds exactly one row per
    /// primary-ledger line of <c>journal_line</c> (company, account, posting date, entry id, line number), no more, no
    /// fewer (review M2 of #303). The in-memory kernel has no such table.
    /// </summary>
    public async Task AssertLineIndexAsync()
    {
        if (kernel is PostgresUnderTest postgres)
        {
            var (missing, extra, rows) = await LineIndexDifferenceAsync(postgres.ConnectionString);
            Assert.True(missing == 0 && extra == 0, $"journal_line_by_account differs from the primary-ledger journal lines: {missing} lines missing, {extra} rows extra ({rows} rows).");
        }
    }

    /// <summary>Primary-ledger lines missing from <c>journal_line_by_account</c>, its rows no such line has, and its row count.</summary>
    public static async Task<(long Missing, long Extra, long Rows)> LineIndexDifferenceAsync(string connectionString)
    {
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("""
            WITH lines AS (
                SELECT e.company, l.account COLLATE "C" AS account, e.posting_date, l.entry_id, l.line_no
                FROM journal_line l JOIN journal_entry e ON e.id = l.entry_id
                WHERE l.ledger IS NULL),
            indexed AS (SELECT company, account COLLATE "C" AS account, posting_date, entry_id, line_no FROM journal_line_by_account)
            SELECT (SELECT count(*) FROM (SELECT * FROM lines EXCEPT ALL SELECT * FROM indexed) m),
                   (SELECT count(*) FROM (SELECT * FROM indexed EXCEPT ALL SELECT * FROM lines) x),
                   (SELECT count(*) FROM indexed)
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        await reader.ReadAsync(Ct);
        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }

    private static async Task<IKernelHistory> RebuildAsync(PostgresKernel postgres)
    {
        await postgres.RebuildAccountBalancesAsync(Ct);
        return postgres;
    }

    public ValueTask DisposeAsync() => kernel.DisposeAsync();
}

/// <summary>Short forms for the balance scenarios.</summary>
public static class Balances
{
    public static BalanceLineInput L(string account, decimal amount, string? dim1 = null, string? dim2 = null, string? ledger = null) =>
        new(account, amount, dim1, dim2, ledger);

    public static BalanceEntryInput E(DateOnly date, string documentNo, params BalanceLineInput[] lines) => new(date, documentNo, lines);

    public static PostBalanceEntries Post(params BalanceEntryInput[] entries) => new(Guid.NewGuid(), entries);

    /// <summary>One entry: <paramref name="debit"/> debits <paramref name="amount"/>, <paramref name="credit"/> is credited.</summary>
    public static PostBalanceEntries Post(DateOnly date, string documentNo, string debit, string credit, decimal amount, string? dim1 = null) =>
        Post(E(date, documentNo, L(debit, amount, dim1), L(credit, -amount)));

    public static PeriodBalance Row(string account, DateOnly period, decimal debit, decimal credit, string? g1 = null, string? g2 = null, bool closing = false) =>
        new(account, period, g1, g2, null, null, debit, credit, closing);

    public static GlobalDimensionValue Dim(int slot, string value) => new(slot, value);

    /// <summary>Fails with both lists as canonical JSON unless they are equal, in order.</summary>
    public static void AssertRows(IEnumerable<PeriodBalance> expected, IEnumerable<PeriodBalance> actual) =>
        Assert.Equal(Canon.Json(expected.ToArray()), Canon.Json(actual.ToArray()));

    public static void AssertTotals(IEnumerable<JournalAccountTotals> expected, IEnumerable<JournalAccountTotals> actual) =>
        Assert.Equal(Canon.Json(expected.ToArray()), Canon.Json(actual.ToArray()));

    public static void AssertBalances(IReadOnlyDictionary<string, decimal> expected, IReadOnlyDictionary<string, decimal> actual) =>
        Assert.Equal(
            Canon.Json(expected.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray()),
            Canon.Json(actual.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray()));
}
