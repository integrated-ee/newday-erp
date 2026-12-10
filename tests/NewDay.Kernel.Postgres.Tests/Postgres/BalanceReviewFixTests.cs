using Npgsql;
using static NewDay.Kernel.Postgres.Tests.Balances;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Regressions from the code review of #303 (ADR 0029): the commit batch writes the balance projection last (m5), a page
/// over every account keeps its from date after a cursor (M1), the G/L detail index is append-only and the rebuild repairs
/// it (M2).
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class BalanceReviewFixTests(PostgresServer server)
{
    private const string Bank = "1000";
    private const string Revenue = "3000";

    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    private static async Task ExecuteAsync(string connectionString, string sql, bool triggersOff = false)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(triggersOff ? "SET session_replication_role = replica; " + sql + "; SET session_replication_role = origin;" : sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task The_balance_projection_is_the_last_statement_of_the_commit_batch_after_every_journal_write()
    {
        // ADR 0029 item 1: a commit waiting on a projection row must hold no row lock another commit waits on, so the
        // projection's write comes after the journal and every other write of the batch.
        var batches = new List<IReadOnlyList<string>>();
        var hooks = new KernelTestHooks { CommitBatch = statements => batches.Add(statements) };
        await using var world = await BalanceWorld.StartAsync(time => new PostgresKernelFactory(server, new PostgresKernelOptions { Time = time, Hooks = hooks }));

        await world.GivenAsync(Post(
            E(D(2026, 3, 1), "A", L(Bank, 10m), L(Revenue, -10m)),
            E(D(2026, 4, 1), "B", L(Revenue, 5m, "SALES"), L(Bank, -5m))));

        var batch = Assert.Single(batches, b => b.Any(s => s.Contains("account_period_balance", StringComparison.Ordinal)));
        Assert.StartsWith("INSERT INTO account_period_balance", batch[^1].TrimStart(), StringComparison.Ordinal);
        Assert.Single(batch, s => s.Contains("account_period_balance", StringComparison.Ordinal));
        Assert.Equal(2, batch.Count(s => s.Contains("INSERT INTO journal_entry", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_page_over_every_account_keeps_its_from_date_after_a_cursor()
    {
        // M1: lines of 1000 and 3000 in January and March; a G/L page of March over every account (no account list), one
        // line at a time, lists the March lines only, also after the cursor moved past 1000.
        await using var world = await BalanceWorld.StartAsync(time => new PostgresKernelFactory(server, new PostgresKernelOptions { Time = time }));
        await world.GivenAsync(
            Post(D(2026, 1, 10), "JAN", Bank, Revenue, 7m),
            Post(D(2026, 3, 10), "MAR", Bank, Revenue, 9m),
            Post(D(2026, 3, 20), "MAR2", Revenue, Bank, 2m));
        var query = new JournalLineQuery(From: D(2026, 3, 1), To: D(2026, 3, 31));

        var lines = new List<JournalLineRow>();
        JournalLineCursor? after = null;
        for (var guard = 0; guard < 20; guard++)
        {
            var page = await world.Kernel.History.FindJournalLinesAsync(Ctx.Tenant, Ctx.Company, query, JournalLineOrder.AccountDate, 1, after, Ct);
            lines.AddRange(page);
            if (page.Count < 1)
            {
                break;
            }

            after = JournalLineCursor.After(page[^1]);
        }

        Assert.Equal(
            [(Bank, D(2026, 3, 10)), (Bank, D(2026, 3, 20)), (Revenue, D(2026, 3, 10)), (Revenue, D(2026, 3, 20))],
            lines.Select(l => (l.Line.Account, l.PostingDate)).ToArray());
    }

    [Fact]
    public async Task The_g_l_detail_index_is_append_only_and_the_rebuild_restores_a_missing_row_and_removes_a_stray_one()
    {
        // M2: journal_line_by_account decides which lines balances and pages read. UPDATE, DELETE and TRUNCATE are refused
        // like on the ledger tables; RebuildAccountBalancesAsync (as the owner) brings back a row removed by hand and removes
        // one no line has, and the append-only trigger is on again afterwards.
        await using var world = await BalanceWorld.StartAsync(time => new PostgresKernelFactory(server, new PostgresKernelOptions { Time = time }));
        await world.GivenAsync(Post(D(2026, 3, 10), "A", Bank, Revenue, 7m), Post(D(2026, 3, 12), "B", Bank, Revenue, 3m));
        var db = ((PostgresUnderTest)world.Kernel).ConnectionString;
        var postgres = ((PostgresUnderTest)world.Kernel).Inner;
        var query = new JournalLineQuery([Bank], D(2026, 3, 1), D(2026, 3, 31));
        async Task<int> LinesAsync() => (await world.Kernel.History.FindJournalLinesAsync(Ctx.Tenant, Ctx.Company, query, JournalLineOrder.AccountDate, 100, null, Ct)).Count;

        foreach (var sql in new[] { "UPDATE journal_line_by_account SET line_no = line_no", "DELETE FROM journal_line_by_account", "TRUNCATE journal_line_by_account" })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(db, sql));
            Assert.Equal("23001", refused.SqlState);
        }

        await ExecuteAsync(db, "DELETE FROM journal_line_by_account WHERE account = '1000' AND posting_date = DATE '2026-03-12'", triggersOff: true);
        Assert.Equal(1, await LinesAsync());

        await postgres.RebuildAccountBalancesAsync(Ct);
        Assert.Equal(2, await LinesAsync());

        await ExecuteAsync(db, $"INSERT INTO journal_line_by_account VALUES ('{Ctx.Company.Value}', '1000', DATE '2026-03-15', 999999, 1)");
        await postgres.RebuildAccountBalancesAsync(Ct);
        Assert.Equal(2, await LinesAsync());
        Assert.Equal(10m, (await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank], D(2026, 3, 31), Ct))[Bank]);
        Assert.Equal("23001", (await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(db, "DELETE FROM journal_line_by_account"))).SqlState);
    }
}

/// <summary>
/// The code review of #303 (m2): a G/L page over many accounts takes at most one round trip plus one per account with
/// lines in the range that it reaches, counted as statements in pg_stat_statements.
/// </summary>
public sealed class GlPageRoundTripTests(StatementStatsPostgres postgres) : IClassFixture<StatementStatsPostgres>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    private static async Task<long> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task A_page_over_forty_one_accounts_of_which_three_have_lines_takes_four_statements()
    {
        var db = await postgres.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(db, [new BalanceTestModule()], new PostgresKernelOptions { Time = new FixedTime(Now) }, Ct);
        foreach (var (debit, credit) in new[] { ("1100", "3000"), ("2200", "3000") })
        {
            var posted = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(Post(new DateOnly(2026, 3, 10), "D" + debit, debit, credit, 5m)), Ct);
            Assert.True(posted.Committed);
        }

        var accounts = Enumerable.Range(0, 40).Select(i => (1000 + (i * 50)).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("3000").ToArray();
        var query = new JournalLineQuery(accounts, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31));
        IKernelHistory history = kernel;
        await history.FindJournalLinesAsync(Ctx.Tenant, Ctx.Company, query, JournalLineOrder.AccountDate, 100, null, Ct);
        await ScalarAsync(db, "SELECT count(*) FROM (SELECT pg_stat_statements_reset()) r");

        var page = await history.FindJournalLinesAsync(Ctx.Tenant, Ctx.Company, query, JournalLineOrder.AccountDate, 100, null, Ct);

        Assert.Equal([("1100", 5m), ("2200", 5m), ("3000", -5m), ("3000", -5m)], page.Select(l => (l.Line.Account, l.Line.Amount.Amount)).ToArray());
        var statements = await ScalarAsync(db, """
            SELECT coalesce(sum(calls), 0) FROM pg_stat_statements
            WHERE dbid = (SELECT oid FROM pg_database WHERE datname = current_database())
              AND query ILIKE 'select%' AND query NOT ILIKE '%pg_stat_statements%'
            """);
        Assert.Equal(4, statements);
    }
}
