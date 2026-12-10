using Npgsql;
using Testcontainers.PostgreSql;
using static NewDay.Kernel.Postgres.Tests.Balances;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// A PostgreSQL 17 server of its own with <c>pg_stat_statements</c> loaded, so a test can count the buffers (pages) every
/// statement of a read touched: what the read cost, whatever SQL the kernel runs.
/// </summary>
public sealed class StatementStatsPostgres : IAsyncLifetime
{
    private PostgreSqlContainer? _container;

    public string ConnectionString => _container?.GetConnectionString() ?? throw NewDay.Kernel.Testing.PostgresFixture.Unavailable();

    public async ValueTask InitializeAsync()
    {
        if (NewDay.Kernel.Testing.PostgresFixture.SkipRequested)
        {
            return; // ConnectionString then skips the test (NewDay.Kernel.Testing.PostgresFixture.SkipVariable).
        }

        // Started and checked through its host port, as the shared server (#462).
        _container = await NewDay.Kernel.Testing.PostgresFixture.StartServerAsync(b => b
            .WithCommand("-c", "shared_preload_libraries=pg_stat_statements", "-c", "pg_stat_statements.track=all"));
    }

    public async Task<string> CreateDatabaseAsync()
    {
        var name = "c_" + Guid.NewGuid().ToString("N");
        await using (var connection = new NpgsqlConnection(ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        var builder = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name };
        await using (var connection = new NpgsqlConnection(builder.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("CREATE EXTENSION IF NOT EXISTS pg_stat_statements", connection);
            await command.ExecuteNonQueryAsync();
        }

        return builder.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}

/// <summary>
/// docs/specs/balance-projection.md BP19 and BP31 (#303): the cost of a balance read and of a G/L detail page does not
/// grow with the history. The same read runs on a company with 24 months of history and on one with 96 (four times the
/// lines, the same lines per month, the same partial month); the buffers its statements touch (pg_stat_statements) may
/// grow by half at most. Summing every line (today's balance read), or sorting the period's lines across two tables for
/// each page (today's G/L detail page), grows about fourfold.
/// </summary>
public sealed class JournalReadCostTests(StatementStatsPostgres postgres) : IClassFixture<StatementStatsPostgres>
{
    private const string Bank = "1000";
    private const string Revenue = "3000";
    private const int LinesPerEntry = 100;
    private const int EntriesPerMonth = 5;

    private static readonly DateTimeOffset Now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    private sealed record Books(string ConnectionString, PostgresKernel Kernel, DateOnly First, DateOnly Last) : IAsyncDisposable
    {
        public IKernelHistory History => Kernel;

        public ValueTask DisposeAsync() => Kernel.DisposeAsync();
    }

    /// <summary>
    /// <paramref name="months"/> months ending in December 2026; each month one command with five entries (3rd, 9th,
    /// 15th, 21st, 27th) of 100 lines of 1000 +1.00 and one line of 3000 −100.00.
    /// </summary>
    private async Task<Books> BooksAsync(int months)
    {
        var db = await postgres.CreateDatabaseAsync();
        var kernel = await PostgresKernel.CreateAsync(db, [new BalanceTestModule()], new PostgresKernelOptions { Time = new FixedTime(Now) }, Ct);
        var first = new DateOnly(2026, 12, 1).AddMonths(1 - months);
        for (var month = 0; month < months; month++)
        {
            var start = first.AddMonths(month);
            var entries = Enumerable.Range(0, EntriesPerMonth).Select(e => E(
                start.AddDays(2 + (6 * e)),
                FormattableString.Invariant($"M{month}-{e}"),
                [.. Enumerable.Repeat(L(Bank, 1m), LinesPerEntry), L(Revenue, -LinesPerEntry)])).ToArray();
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(Post(entries)), Ct);
            Assert.True(result.Committed, Canon.Json(result.Errors));
        }

        // Fresh statistics and visibility maps on both databases, so the planner picks its plans from what the tables hold
        // and index-only scans see the same heap at every size (review m1 of #303).
        await ScalarAsync(db, "VACUUM ANALYZE");
        return new Books(db, kernel, first, new DateOnly(2026, 12, 31));
    }

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>The buffers every statement of <paramref name="read"/> touched in the database, after one warm-up run.</summary>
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
    public async Task BP19_a_balance_as_of_a_date_costs_the_same_over_two_years_and_over_eight()
    {
        // [SCENARIO] BP19: 1000 as of 12 Dec 2026 (and totals to that date with known at; and the trial balance totals for
        // December). Over 96 months 4 × as many lines precede it as over 24; the cost may not follow.
        await using var small = await BooksAsync(24);
        await using var large = await BooksAsync(96);
        var asOf = new DateOnly(2026, 12, 12);

        Task Balance(Books books) => books.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank], asOf, Ct);
        Task Totals(Books books) => books.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Bank, Revenue], To: asOf, KnownAt: Now), Ct);
        Task Month(Books books) => books.History.ReadJournalBatchAsync(
            Ctx.Tenant,
            Ctx.Company,
            new JournalReadBatch([new(To: new(2026, 11, 30), KnownAt: Now), new(From: new(2026, 12, 1), To: new(2026, 12, 31), KnownAt: Now), new(To: new(2026, 12, 31), KnownAt: Now)], Position: true, PositionAt: Now),
            Ct);

        Assert.Equal(23 * 500m + 200m, (await small.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank], asOf, Ct))[Bank]);
        Assert.Equal(95 * 500m + 200m, (await large.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank], asOf, Ct))[Bank]);
        AssertFlat("Balance as of 12 Dec", await BuffersAsync(small.ConnectionString, () => Balance(small)), await BuffersAsync(large.ConnectionString, () => Balance(large)));
        AssertFlat("Totals known at", await BuffersAsync(small.ConnectionString, () => Totals(small)), await BuffersAsync(large.ConnectionString, () => Totals(large)));
        AssertFlat("Trial balance batch for December", await BuffersAsync(small.ConnectionString, () => Month(small)), await BuffersAsync(large.ConnectionString, () => Month(large)));
    }

    [Fact]
    public async Task BP31_a_g_l_detail_page_in_the_middle_of_the_history_costs_the_same_over_two_years_and_over_eight()
    {
        // [SCENARIO] BP31: a page of 100 lines of 1000 in account, date, sequence, index order, over the whole history,
        // starting after the first line of December 2025 (a cursor deep in the history). With a keyset index matching the
        // order the page reads about its own 100 lines; without it, it sorts the whole period first.
        await using var small = await BooksAsync(24);
        await using var large = await BooksAsync(96);

        async Task<JournalLineCursor> CursorAsync(Books books)
        {
            var entries = await books.Kernel.ReadJournalAsync(Ct);
            var entry = entries.First(e => e.Entry.PostingDate >= new DateOnly(2025, 12, 1));
            return new JournalLineCursor(Bank, entry.Entry.PostingDate, entry.EntryId, 0);
        }

        var smallCursor = await CursorAsync(small);
        var largeCursor = await CursorAsync(large);
        Task<IReadOnlyList<JournalLineRow>> Page(Books books, JournalLineCursor cursor) =>
            books.History.FindJournalLinesAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Bank], books.First, books.Last, KnownAt: Now), JournalLineOrder.AccountDate, 100, cursor, Ct);

        var smallPage = await Page(small, smallCursor);
        var largePage = await Page(large, largeCursor);
        Assert.Equal(100, smallPage.Count);
        Assert.Equal(100, largePage.Count);
        Assert.Equal((smallCursor.PostingDate, smallCursor.Sequence, 1), (smallPage[0].PostingDate, smallPage[0].Sequence, smallPage[0].Index));
        Assert.All(largePage, l => Assert.True(l.PostingDate >= largeCursor.PostingDate));

        AssertFlat(
            "A G/L detail page of 100 after a cursor in December 2025",
            await BuffersAsync(small.ConnectionString, () => Page(small, smallCursor)),
            await BuffersAsync(large.ConnectionString, () => Page(large, largeCursor)));
    }
}
