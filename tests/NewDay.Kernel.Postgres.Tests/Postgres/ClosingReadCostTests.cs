using Npgsql;
using static NewDay.Kernel.Postgres.Tests.Balances;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/year-end-close.md YE96 (#71, increment A) on PostgreSQL, as BP19: reads with closing entries excluded or
/// only, and the <see cref="IReadContext.LedgerBalances"/> read, cost the same over 24 and over 96 months of history, each
/// year closed by test.close. A read that sums every line of the history to leave the closing entries out grows about
/// fourfold. The figures equal the line sums.
/// </summary>
public sealed class ClosingReadCostTests(StatementStatsPostgres postgres) : IClassFixture<StatementStatsPostgres>
{
    private const string Bank = "1000";
    private const string Retained = "2950";
    private const string Revenue = "3000";
    private const int LinesPerEntry = 100;
    private const int EntriesPerMonth = 5;

    private static readonly DateTimeOffset Now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly AsOf = new(2026, 12, 12);

    private sealed record Books(string ConnectionString, PostgresKernel Kernel, int Months) : IAsyncDisposable
    {
        public IKernelHistory History => Kernel;

        public ValueTask DisposeAsync() => Kernel.DisposeAsync();
    }

    /// <summary>
    /// <paramref name="months"/> months ending in December 2026, as BP19's books (each month five entries of 100 lines of
    /// 1000 +1.00 and one of 3000 −100.00), and on 31 Dec of every year a test.close of that year's revenue to 2950.
    /// </summary>
    private async Task<Books> BooksAsync(int months)
    {
        var db = await postgres.CreateDatabaseAsync();
        var kernel = await PostgresKernel.CreateAsync(db, [new BalanceTestModule(), new ClosingTestModule()], new PostgresKernelOptions { Time = new FixedTime(Now) }, Ct);
        var first = new DateOnly(2026, 12, 1).AddMonths(1 - months);
        var yearRevenue = 0m;
        for (var month = 0; month < months; month++)
        {
            var start = first.AddMonths(month);
            var entries = Enumerable.Range(0, EntriesPerMonth).Select(e => E(
                start.AddDays(2 + (6 * e)),
                FormattableString.Invariant($"M{month}-{e}"),
                [.. Enumerable.Repeat(L(Bank, 1m), LinesPerEntry), L(Revenue, -LinesPerEntry)])).ToArray();
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(Post(entries)), Ct);
            Assert.True(result.Committed, Canon.Json(result.Errors));
            yearRevenue += EntriesPerMonth * LinesPerEntry;
            if (start.Month == 12)
            {
                var close = new TestClose(Guid.NewGuid(), [E(new DateOnly(start.Year, 12, 31), "YE" + start.Year, L(Revenue, yearRevenue), L(Retained, -yearRevenue))]);
                var closed = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(close), Ct);
                Assert.True(closed.Committed, Canon.Json(closed.Errors));
                yearRevenue = 0m;
            }
        }

        await ScalarAsync(db, "VACUUM ANALYZE");
        return new Books(db, kernel, months);
    }

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task<long> BuffersAsync(string connectionString, Func<Task> read)
    {
        await read();
        await ScalarAsync(connectionString, "SELECT pg_stat_statements_reset()");
        await read();
        var buffers = await ScalarAsync(connectionString, """
            SELECT coalesce(sum(shared_blks_hit + shared_blks_read + local_blks_hit + local_blks_read + temp_blks_read + temp_blks_written), 0)::bigint
            FROM pg_stat_statements
            WHERE dbid = (SELECT oid FROM pg_database WHERE datname = current_database()) AND query NOT ILIKE '%pg_stat_statements%'
            """);
        return (long)buffers!;
    }

    private static void AssertFlat(string what, long small, long large) =>
        Assert.True(
            large <= (small * 3 / 2) + 32,
            $"{what}: {small} buffers over 24 months of history but {large} over 96 months; a read that does not grow with history stays within 1.5 × + 32.");

    [Fact]
    public async Task YE96_reads_without_or_with_only_closing_entries_and_ledger_balance_reads_cost_the_same_over_two_years_and_over_eight()
    {
        // [SCENARIO] YE96: over 24 and 96 months, each year closed: totals to 12 Dec 2026 with Exclude, with Only and with
        // Include, a December trial balance batch with Exclude, and LedgerBalances of 2026 and of December (Exclude and
        // Include) equal the line sums, and their buffers over 96 months stay within 1.5 × those over 24 + 32.
        await using var small = await BooksAsync(24);
        await using var large = await BooksAsync(96);

        foreach (var books in new[] { small, large })
        {
            var closedYears = (books.Months / 12) - 1;
            var revenueBefore = -((books.Months - 1) * 500m + 200m);
            var exclude = await books.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Revenue], To: AsOf, ClosingEntries: ClosingEntries.Exclude), Ct);
            Assert.Equal(revenueBefore, Assert.Single(exclude).Net);
            var only = await books.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Revenue, Retained], To: AsOf, ClosingEntries: ClosingEntries.Only), Ct);
            Assert.Equal([(Retained, -6000m * closedYears), (Revenue, 6000m * closedYears)], only.Select(t => (t.Account, t.Net)).ToArray());
            var include = await books.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Revenue], To: AsOf), Ct);
            Assert.Equal(-(11 * 500m + 200m), Assert.Single(include).Net);
            var year = await books.Kernel.ReadCommittedAsync(Ctx, r => r.LedgerBalances(new(2026, 1, 1), new(2026, 12, 31), ClosingEntries.Exclude), Ct);
            Assert.Equal([(Bank, 6000m), (Revenue, -6000m)], year.Rows.Select(r => (r.Account, r.Net)).ToArray());
            var closedYear = await books.Kernel.ReadCommittedAsync(Ctx, r => r.LedgerBalances(new(2026, 1, 1), new(2026, 12, 31), ClosingEntries.Include), Ct);
            Assert.Equal([(Bank, 6000m), (Retained, -6000m)], closedYear.Rows.Select(r => (r.Account, r.Net)).ToArray());
        }

        Task Totals(Books books, ClosingEntries mode) =>
            books.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Bank, Revenue, Retained], To: AsOf, KnownAt: Now, ClosingEntries: mode), Ct);
        Task Month(Books books) => books.History.ReadJournalBatchAsync(
            Ctx.Tenant,
            Ctx.Company,
            new JournalReadBatch(
                [
                    new(To: new(2026, 11, 30), KnownAt: Now, ClosingEntries: ClosingEntries.Exclude),
                    new(From: new(2026, 12, 1), To: new(2026, 12, 31), KnownAt: Now, ClosingEntries: ClosingEntries.Exclude),
                    new(To: new(2026, 12, 31), KnownAt: Now, ClosingEntries: ClosingEntries.Exclude),
                    new(To: new(2026, 12, 31), KnownAt: Now),
                ],
                Position: true,
                PositionAt: Now),
            Ct);
        Task Ledger(Books books, DateOnly from, ClosingEntries mode) =>
            books.Kernel.ReadCommittedAsync(Ctx, r => r.LedgerBalances(from, new(2026, 12, 31), mode), Ct);

        foreach (var mode in new[] { ClosingEntries.Exclude, ClosingEntries.Only, ClosingEntries.Include })
        {
            AssertFlat($"Totals to 12 Dec, {mode}", await BuffersAsync(small.ConnectionString, () => Totals(small, mode)), await BuffersAsync(large.ConnectionString, () => Totals(large, mode)));
        }

        AssertFlat("Trial balance batch for December, Exclude", await BuffersAsync(small.ConnectionString, () => Month(small)), await BuffersAsync(large.ConnectionString, () => Month(large)));
        foreach (var mode in new[] { ClosingEntries.Exclude, ClosingEntries.Include })
        {
            AssertFlat($"LedgerBalances of 2026, {mode}", await BuffersAsync(small.ConnectionString, () => Ledger(small, new(2026, 1, 1), mode)), await BuffersAsync(large.ConnectionString, () => Ledger(large, new(2026, 1, 1), mode)));
            AssertFlat($"LedgerBalances of December 2026, {mode}", await BuffersAsync(small.ConnectionString, () => Ledger(small, new(2026, 12, 1), mode)), await BuffersAsync(large.ConnectionString, () => Ledger(large, new(2026, 12, 1), mode)));
        }
    }
}
