using System.Collections.Concurrent;
using System.Globalization;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.Balances;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/balance-projection.md on PostgreSQL only: what a balance read really reads (BP18, by changing rows by hand
/// as a superuser and seeing which changes show), a rebuild that repairs (BP9 on PostgreSQL), concurrent postings
/// (BP40–BP42) and the upgrade of a database written by the release before (BP32). Each test has its own database.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class BalanceProjectionPostgresTests(PostgresServer server)
{
    private const string Bank = "1000";
    private const string Revenue = "3000";

    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    private Task<BalanceWorld> StartAsync() =>
        BalanceWorld.StartAsync(time => new PostgresKernelFactory(server, new PostgresKernelOptions { Time = time }));

    private static string ConnectionString(BalanceWorld world) => ((PostgresUnderTest)world.Kernel).ConnectionString;

    /// <summary>Runs SQL as the superuser with triggers off (session_replication_role = replica): a hand change no kernel path makes.</summary>
    private static async Task TamperAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SET session_replication_role = replica; " + sql + "; SET session_replication_role = origin;", connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<decimal> BalanceAsync(BalanceWorld world, DateOnly asOf, string account = Bank) =>
        (await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [account], asOf, Ct))[account];

    /// <summary>One posting on the 10th of every month of 2026–2035: 1000 +100 / 3000 −100, document Myyyymm.</summary>
    private static async Task TenYearsAsync(BalanceWorld world)
    {
        for (var year = 2026; year <= 2035; year++)
        {
            for (var month = 1; month <= 12; month++)
            {
                await world.GivenAsync(Post(D(year, month, 10), FormattableString.Invariant($"M{year}{month:00}"), Bank, Revenue, 100m));
            }
        }
    }

    // ---- BP18: what a balance read reads -----------------------------------------------------------------------

    [Fact]
    public async Task BP18_a_balance_reads_the_projection_for_whole_months_and_journal_lines_only_for_its_partial_month()
    {
        // [SCENARIO] BP18: ten years of 100.00 a month on 1000; as of 15 Dec 2035 the balance is 12 000.00. Changed by hand
        // (triggers off): a March 2026 line +1000 (and its counter line) does not move the balance, because whole months
        // come from the projection; the projection row of May 2030 +7 does (12 007.00); the 10 Dec 2035 line +3 does as of
        // 15 Dec (12 010.00) but not as of 9 Dec (11 907.00). Totals with "known at" read the same way.
        await using var world = await StartAsync();
        await TenYearsAsync(world);
        var db = ConnectionString(world);
        Assert.Equal(12_000m, await BalanceAsync(world, D(2035, 12, 15)));

        await TamperAsync(db, """
            UPDATE journal_line SET amount = amount + 1000 WHERE account = '1000' AND entry_id = (SELECT id FROM journal_entry WHERE document_no = 'M202603');
            UPDATE journal_line SET amount = amount - 1000 WHERE account = '3000' AND entry_id = (SELECT id FROM journal_entry WHERE document_no = 'M202603')
            """);
        Assert.Equal(12_000m, await BalanceAsync(world, D(2035, 12, 15)));

        await TamperAsync(db, "UPDATE account_period_balance SET debit = debit + 7 WHERE account = '1000' AND period = DATE '2030-05-01'");
        Assert.Equal(12_007m, await BalanceAsync(world, D(2035, 12, 15)));

        await TamperAsync(db, """
            UPDATE journal_line SET amount = amount + 3 WHERE account = '1000' AND entry_id = (SELECT id FROM journal_entry WHERE document_no = 'M203512');
            UPDATE journal_line SET amount = amount - 3 WHERE account = '3000' AND entry_id = (SELECT id FROM journal_entry WHERE document_no = 'M203512')
            """);
        Assert.Equal(12_010m, await BalanceAsync(world, D(2035, 12, 15)));
        Assert.Equal(11_907m, await BalanceAsync(world, D(2035, 12, 9)));

        var knownAt = await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Bank], To: D(2035, 12, 15), KnownAt: world.Clock.Now), Ct);
        Assert.Equal(12_010m, Assert.Single(knownAt).Net);
    }

    [Fact]
    public async Task BP9_on_postgres_a_rebuild_makes_every_row_the_sum_of_the_journal_lines_again()
    {
        // [SCENARIO] BP9 / BP18: after the hand changes above, RebuildAccountBalancesAsync recomputes every row from the
        // lines (the lines are the truth): May 2030 is 100.00 again, March 2026 1100.00, and the balance as of 15 Dec
        // 2035 is 13 003.00. The rows equal a GROUP BY over journal_line.
        await using var world = await StartAsync();
        await TenYearsAsync(world);
        var db = ConnectionString(world);
        await TamperAsync(db, """
            UPDATE journal_line SET amount = amount + 1000 WHERE account = '1000' AND entry_id = (SELECT id FROM journal_entry WHERE document_no = 'M202603');
            UPDATE journal_line SET amount = amount - 1000 WHERE account = '3000' AND entry_id = (SELECT id FROM journal_entry WHERE document_no = 'M202603');
            UPDATE journal_line SET amount = amount + 3 WHERE account = '1000' AND entry_id = (SELECT id FROM journal_entry WHERE document_no = 'M203512');
            UPDATE journal_line SET amount = amount - 3 WHERE account = '3000' AND entry_id = (SELECT id FROM journal_entry WHERE document_no = 'M203512');
            UPDATE account_period_balance SET debit = debit + 7 WHERE account = '1000' AND period = DATE '2030-05-01';
            DELETE FROM account_period_balance WHERE account = '3000' AND period = DATE '2031-01-01'
            """);

        var written = await ((PostgresUnderTest)world.Kernel).Inner.RebuildAccountBalancesAsync(Ct);

        Assert.Equal(240, written);
        Assert.Equal(13_003m, await BalanceAsync(world, D(2035, 12, 15)));
        var rows = await world.RowsAsync();
        Assert.Equal(Row(Bank, D(2030, 5, 1), 100m, 0m), Assert.Single(rows, r => r.Account == Bank && r.Period == D(2030, 5, 1)));
        Assert.Equal(Row(Bank, D(2026, 3, 1), 1100m, 0m), Assert.Single(rows, r => r.Account == Bank && r.Period == D(2026, 3, 1)));
        Assert.Equal(Row(Revenue, D(2031, 1, 1), 0m, 100m), Assert.Single(rows, r => r.Account == Revenue && r.Period == D(2031, 1, 1)));
        AssertRows(await LineSumsAsync(db, Ctx.Company), rows);
    }

    [Fact]
    public async Task BP33_a_rebuild_refills_the_g_l_detail_index_from_the_journal()
    {
        // [SCENARIO] BP33 (review M2 of #303): journal_line_by_account holds exactly the primary-ledger lines. A row
        // deleted by hand and a row added by hand (triggers off) make it differ; RebuildAccountBalancesAsync rebuilds it
        // from journal_line with the projection: no line missing, no row extra, every G/L detail page and every balance as
        // the lines say.
        await using var world = await StartAsync();
        var other = OtherCompany();
        await world.GivenAsync(
            Post(E(D(2026, 1, 5), "A", L(Bank, 10m, "SALES"), L(Revenue, -10m)), E(D(2026, 1, 20), "B", L(Bank, 3m), L(Revenue, -3m), L(Bank, 1m, ledger: "IFRS"), L(Revenue, -1m, ledger: "IFRS"))),
            Post(E(D(2026, 2, 14), "C", L(Revenue, 4m), L(Bank, -4m))),
            Post(E(D(2026, 3, 2), "D", L(Bank, 6m, "ADMIN", "P1"), L(Revenue, -6m))));
        await world.GivenAsync(other, Post(D(2026, 1, 7), "X", Bank, Revenue, 99m));
        await world.AssertLineIndexAsync();
        var db = ConnectionString(world);

        await TamperAsync(db, FormattableString.Invariant($"""
            DELETE FROM journal_line_by_account WHERE ctid = (SELECT ctid FROM journal_line_by_account WHERE company = '{Ctx.Company.Value:D}' AND account = '1000' AND posting_date = DATE '2026-01-20');
            INSERT INTO journal_line_by_account (company, account, posting_date, entry_id, line_no) VALUES ('{Ctx.Company.Value:D}', '1000', DATE '2026-02-02', 999999, 0)
            """));
        var (missing, extra, _) = await BalanceWorld.LineIndexDifferenceAsync(db);
        Assert.Equal((1L, 1L), (missing, extra));

        await ((PostgresUnderTest)world.Kernel).Inner.RebuildAccountBalancesAsync(Ct);

        await world.AssertLineIndexAsync();
        AssertRows(world.Books.Rows(Ctx.Company), await world.RowsAsync());
        foreach (var asOf in new DateOnly?[] { D(2026, 1, 19), D(2026, 1, 20), D(2026, 2, 10), D(2026, 3, 2), null })
        {
            AssertBalances(world.Books.Balances(Ctx.Company, [Bank, Revenue], asOf), await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank, Revenue], asOf, Ct));
        }

        var page = await world.Kernel.History.FindJournalLinesAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Bank], D(2026, 1, 1), D(2026, 3, 31)), JournalLineOrder.AccountDate, 100, null, Ct);
        Assert.Equal(
            [(D(2026, 1, 5), 10m), (D(2026, 1, 20), 3m), (D(2026, 2, 14), -4m), (D(2026, 3, 2), 6m)],
            page.Select(l => (l.PostingDate, l.Line.Amount.Amount)).ToArray());
    }

    /// <summary>The projection computed straight from the tables: primary lines grouped by account, month and slots.</summary>
    private static async Task<IReadOnlyList<PeriodBalance>> LineSumsAsync(string connectionString, CompanyId company)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT l.account, date_trunc('month', e.posting_date)::date, l.global_dim_1, l.global_dim_2, l.global_dim_3, l.global_dim_4,
                   coalesce(sum(l.amount) FILTER (WHERE l.amount > 0), 0), coalesce(-sum(l.amount) FILTER (WHERE l.amount < 0), 0)
            FROM journal_line l JOIN journal_entry e ON e.id = l.entry_id
            WHERE e.company = $1 AND l.ledger IS NULL
            GROUP BY 1, 2, 3, 4, 5, 6
            """, connection);
        command.Parameters.Add(new NpgsqlParameter { Value = company.Value });
        var rows = new List<PeriodBalance>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new PeriodBalance(
                reader.GetString(0),
                DateOnly.FromDateTime(reader.GetDateTime(1)),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetDecimal(6),
                reader.GetDecimal(7)));
        }

        return [.. rows.Order(BalanceBooks.RowOrder.Instance)];
    }

    // ---- BP40–BP42: concurrency ---------------------------------------------------------------------------------

    /// <summary>A deterministic amount in cents for writer <paramref name="writer"/>, step <paramref name="step"/>.</summary>
    private static decimal Amount(int writer, int step) => (((writer * 7919) + (step * 104_729)) % 99_999 + 1) / 100m;

    [Fact]
    public async Task BP40_concurrent_postings_to_the_same_keys_all_commit_and_the_totals_are_exact()
    {
        // [SCENARIO] BP40: 8 writers × 15 commands post to 1000 (no dimension and SALES) and 3000 in March 2026 at once,
        // half of them listing the lines in the other order (3000 first). Every command commits (no lost update, no
        // deadlock or serialization failure reaches the caller) and every row is the exact sum of what committed.
        await using var world = await StartAsync();
        var results = new ConcurrentBag<(Command Command, ExecutionResult Result)>();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(writer => Task.Run(async () =>
        {
            for (var step = 0; step < 15; step++)
            {
                var a = Amount(writer, step);
                var b = Amount(writer + 100, step);
                BalanceLineInput[] lines = writer % 2 == 0
                    ? [L(Bank, a), L(Bank, b, "SALES"), L(Revenue, -(a + b))]
                    : [L(Revenue, -(a + b)), L(Bank, b, "SALES"), L(Bank, a)];
                var command = Post(E(D(2026, 3, 1 + ((writer + step) % 28)), FormattableString.Invariant($"W{writer}-{step}"), lines));
                results.Add((command, await world.Kernel.Kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct)));
            }
        }, Ct)));

        Assert.Equal(120, results.Count);
        Assert.All(results, r => Assert.True(r.Result.Committed && r.Result.Succeeded, Canon.Json(r.Result.Errors)));
        foreach (var (_, result) in results)
        {
            world.Books.Record(Ctx, result, world.Clock.Now);
        }

        AssertRows(world.Books.Rows(Ctx.Company), await world.RowsAsync());
        var balances = await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank, Revenue], D(2026, 3, 31), Ct);
        AssertBalances(world.Books.Balances(Ctx.Company, [Bank, Revenue], D(2026, 3, 31)), balances);
        Assert.Equal(0m, balances[Bank] + balances[Revenue]);
    }

    [Fact]
    public async Task BP41_commits_updating_the_same_rows_of_two_months_in_opposite_orders_never_deadlock()
    {
        // [SCENARIO] BP41 (review M3 of #303): 8 writers × 15 commands, each posting a March and an April entry on 1000,
        // 1000 SALES and 3000; odd writers list the April entry first and the lines in the other order, so two commits
        // touch the same six rows in opposite orders. All commit with exact totals, and the database counts no deadlock
        // (pg_stat_database.deadlocks), so none was retried away inside the kernel either. The counter is first shown to
        // move with one deliberate deadlock, so the check cannot pass by reading a counter that never changes.
        var db = await server.CreateDatabaseAsync();
        await MakeOneDeadlockAsync(db);
        var baseline = await DeadlocksAsync(db);
        Assert.True(baseline >= 1, "The deadlock counter did not move for a deliberate deadlock; the check would prove nothing.");
        var clock = new MovableClock(BalanceWorld.Start);
        var world = new BalanceWorld(new PostgresUnderTest(await PostgresKernel.CreateAsync(db, [new BalanceTestModule()], new PostgresKernelOptions { Time = clock }, Ct), db), clock);
        var results = new ConcurrentBag<ExecutionResult>();
        try
        {

            await Task.WhenAll(Enumerable.Range(0, 8).Select(writer => Task.Run(async () =>
            {
                for (var step = 0; step < 15; step++)
                {
                    var a = Amount(writer, step);
                    var b = Amount(writer + 100, step);
                    BalanceLineInput[] lines = writer % 2 == 0
                        ? [L(Bank, a), L(Bank, b, "SALES"), L(Revenue, -(a + b))]
                        : [L(Revenue, -(a + b)), L(Bank, b, "SALES"), L(Bank, a)];
                    var day = 1 + ((writer + step) % 28);
                    var march = E(D(2026, 3, day), FormattableString.Invariant($"M{writer}-{step}"), lines);
                    var april = E(D(2026, 4, day), FormattableString.Invariant($"A{writer}-{step}"), [.. Enumerable.Reverse(lines)]);
                    var command = writer % 2 == 0 ? Post(march, april) : Post(april, march);
                    results.Add(await world.Kernel.Kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct));
                }
            }, Ct)));

            Assert.Equal(120, results.Count);
            Assert.All(results, r => Assert.True(r.Committed && r.Succeeded, Canon.Json(r.Errors)));
            foreach (var result in results)
            {
                world.Books.Record(Ctx, result, world.Clock.Now);
            }

            AssertRows(world.Books.Rows(Ctx.Company), await world.RowsAsync());
        }
        finally
        {
            await world.DisposeAsync();
        }

        Assert.Equal(baseline, await DeadlocksAsync(db));
    }

    [Fact]
    public async Task BP42_a_balance_read_never_sees_half_a_commit()
    {
        // [SCENARIO] BP42: while one writer posts 150 balanced entries 1000 / 3000 on dates in January to March 2026
        // (whole months and the partial month of the read), readers keep reading the balances of 1000 and 3000 as of
        // 15 Feb and the totals to 15 Feb. A read takes the projection and the partial month's lines from one snapshot,
        // so the two accounts always sum to zero.
        await using var world = await StartAsync();
        await world.GivenAsync(Post(D(2026, 1, 2), "SEED", Bank, Revenue, 1m));
        using var done = new CancellationTokenSource();
        var torn = new ConcurrentBag<string>();

        var writer = Task.Run(async () =>
        {
            try
            {
                for (var step = 0; step < 150; step++)
                {
                    var date = D(2026, 1 + (step % 3), 1 + ((step * 7) % 28));
                    var result = await world.Kernel.Kernel.ExecuteAsync(Ctx, CommandPlan.Of(Post(date, "P" + step.ToString(CultureInfo.InvariantCulture), Bank, Revenue, Amount(1, step))), Ct);
                    Assert.True(result.Committed);
                }
            }
            finally
            {
                await done.CancelAsync();
            }
        }, Ct);
        var readers = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            var reads = 0;
            while (!done.IsCancellationRequested || reads == 0)
            {
                var balances = await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank, Revenue], D(2026, 2, 15), Ct);
                var sum = balances.GetValueOrDefault(Bank) + balances.GetValueOrDefault(Revenue);
                if (sum != 0m)
                {
                    torn.Add(FormattableString.Invariant($"balances {balances.GetValueOrDefault(Bank)} + {balances.GetValueOrDefault(Revenue)}"));
                }

                var totals = await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Bank, Revenue], To: D(2026, 2, 15)), Ct);
                if (totals.Sum(t => t.Net) != 0m)
                {
                    torn.Add(FormattableString.Invariant($"totals {totals.Sum(t => t.Net)}"));
                }

                reads++;
            }
        }, Ct)).ToArray();

        await writer;
        await Task.WhenAll(readers);

        Assert.Empty(torn);
    }

    // ---- BP32: the upgrade of a database written by the release before -----------------------------------------

    /// <summary>Writes an entry straight into the journal tables of the schema before #303, as the release before committed it.</summary>
    private static async Task<long> InsertEntryAsync(NpgsqlConnection connection, CompanyId company, DateOnly date, string documentNo, DateTimeOffset committedAt, params BalanceLineInput[] lines)
    {
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var entry = new NpgsqlCommand(
            "INSERT INTO journal_entry (command_id, company, posting_date, document_no, description, currency, currency_decimals, committed_at) VALUES ($1, $2, $3, $4, $5, 'EUR', 2, $6) RETURNING id",
            connection,
            transaction);
        entry.Parameters.Add(new NpgsqlParameter { Value = Guid.NewGuid() });
        entry.Parameters.Add(new NpgsqlParameter { Value = company.Value });
        entry.Parameters.Add(new NpgsqlParameter { Value = date });
        entry.Parameters.Add(new NpgsqlParameter { Value = documentNo });
        entry.Parameters.Add(new NpgsqlParameter { Value = "Entry " + documentNo });
        entry.Parameters.Add(new NpgsqlParameter { Value = committedAt.UtcDateTime });
        var id = (long)(await entry.ExecuteScalarAsync(Ct))!;
        for (var i = 0; i < lines.Length; i++)
        {
            await using var line = new NpgsqlCommand(
                "INSERT INTO journal_line (entry_id, line_no, account, amount, global_dim_1, global_dim_2, ledger) VALUES ($1, $2, $3, $4, $5, $6, $7)",
                connection,
                transaction);
            line.Parameters.Add(new NpgsqlParameter { Value = id });
            line.Parameters.Add(new NpgsqlParameter { Value = i });
            line.Parameters.Add(new NpgsqlParameter { Value = lines[i].Account });
            line.Parameters.Add(new NpgsqlParameter { Value = lines[i].Amount });
            line.Parameters.Add(new NpgsqlParameter { Value = (object?)lines[i].Dim1 ?? DBNull.Value });
            line.Parameters.Add(new NpgsqlParameter { Value = (object?)lines[i].Dim2 ?? DBNull.Value });
            line.Parameters.Add(new NpgsqlParameter { Value = (object?)lines[i].Ledger ?? DBNull.Value });
            await line.ExecuteNonQueryAsync(Ct);
        }

        await transaction.CommitAsync(Ct);
        return id;
    }

    [Fact]
    public async Task BP32_a_database_of_the_release_before_with_books_migrates_on_first_use_with_every_balance_and_page_as_the_lines_say()
    {
        // [SCENARIO] BP32: a database at the schema before (7, the release before #303; #378's migration 9 came later) holds 30 months of
        // books of two companies, with dimensions and parallel-ledger lines, written by that release (straight into its
        // journal tables). Two kernels start on it at once (the local dev database migrates at start). Afterwards: the
        // schema is current; the projection equals the line sums; the projection and the G/L detail index were filled
        // once (every row inserted once, none deleted: review of #303); balances and G/L detail pages are what the lines
        // say; a new posting adds to the rows; and the ledger tables are still append-only.
        var db = await server.CreateDatabaseAsync();
        await using (var dataSource = NpgsqlDataSource.Create(db))
        {
            await KernelSchema.MigrateToAsync(dataSource, 7, Ct);
        }

        var books = new BalanceBooks();
        var other = OtherCompany();
        var committed = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        await using (var connection = new NpgsqlConnection(db))
        {
            await connection.OpenAsync(Ct);
            for (var month = 0; month < 30; month++)
            {
                var first = new DateOnly(2024, 7, 1).AddMonths(month);
                (CompanyId Company, DateOnly Date, string Doc, BalanceLineInput[] Lines)[] entries =
                [
                    (Ctx.Company, first.AddDays(4), $"A{month}", [L(Bank, 100m + month, "SALES"), L(Revenue, -(100m + month))]),
                    (Ctx.Company, first.AddDays(14), $"B{month}", [L(Bank, 7.5m), L("1200", 2.25m, "ADMIN", "P1"), L(Revenue, -9.75m), L(Bank, 3m, ledger: "IFRS"), L(Revenue, -3m, ledger: "IFRS")]),
                    (other.Company, first.AddDays(20), $"X{month}", [L(Bank, 1m), L(Revenue, -1m)]),
                ];
                foreach (var (company, date, doc, entryLines) in entries)
                {
                    committed = committed.AddMinutes(1);
                    await InsertEntryAsync(connection, company, date, doc, committed, entryLines);
                    books.Add(new BookedEntry(company, committed, BalanceTestModule.EntryOf(new BalanceEntryInput(date, doc, entryLines))));
                }
            }
        }

        var options = new PostgresKernelOptions { Time = new FixedTime(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero)) };
        var starting = await Task.WhenAll(
            PostgresKernel.CreateAsync(db, [new BalanceTestModule()], options, Ct),
            PostgresKernel.CreateAsync(db, [new BalanceTestModule()], options, Ct));
        var kernel = starting[0];
        var second = starting[1];
        await Task.WhenAll(
            ((IKernelHistory)kernel).ReadPeriodBalancesAsync(Ctx.Tenant, Ctx.Company, new PeriodBalanceQuery(), Ct),
            ((IKernelHistory)second).ReadPeriodBalancesAsync(Ctx.Tenant, Ctx.Company, new PeriodBalanceQuery(), Ct));
        IKernelHistory history = kernel;

        await using (var connection = new NpgsqlConnection(db))
        {
            await connection.OpenAsync(Ct);
            await using var version = new NpgsqlCommand("SELECT max(version) FROM kernel_schema_version", connection);
            Assert.Equal(KernelSchema.CurrentVersion, (int)(await version.ExecuteScalarAsync(Ct))!);
            Assert.True(KernelSchema.CurrentVersion > 6, "#303 brings a schema migration.");
        }

        foreach (var company in new[] { Ctx.Company, other.Company })
        {
            AssertRows(books.Rows(company), await history.ReadPeriodBalancesAsync(Ctx.Tenant, company, new PeriodBalanceQuery(), Ct));
        }

        foreach (var asOf in new DateOnly?[] { D(2024, 7, 4), D(2024, 7, 5), D(2025, 2, 28), D(2025, 9, 14), D(2026, 12, 31), null })
        {
            AssertBalances(books.Balances(Ctx.Company, [Bank, "1200", Revenue], asOf), await history.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank, "1200", Revenue], asOf, Ct));
        }

        var query = new JournalLineQuery([Bank], D(2025, 1, 1), D(2025, 12, 31));
        var lines = new List<JournalLineRow>();
        JournalLineCursor? after = null;
        while (true)
        {
            var page = await history.FindJournalLinesAsync(Ctx.Tenant, Ctx.Company, query, JournalLineOrder.AccountDate, 5, after, Ct);
            lines.AddRange(page);
            if (page.Count < 5)
            {
                break;
            }

            after = JournalLineCursor.After(page[^1]);
        }

        var expected = books.Entries
            .Where(e => e.Company == Ctx.Company && e.Entry.PostingDate.Year == 2025)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Account == Bank && l.Ledger is null).Select(l => (e.Entry.PostingDate, e.Entry.DocumentNo, l.Amount.Amount)))
            .OrderBy(x => x.PostingDate)
            .ToArray();
        Assert.Equal(expected, lines.Select(l => (l.PostingDate, l.DocumentNo, l.Line.Amount.Amount)).ToArray());

        var posted = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(Post(D(2026, 12, 15), "NEW", Bank, Revenue, 5m)), Ct);
        Assert.True(posted.Committed);
        var december = await history.ReadPeriodBalancesAsync(Ctx.Tenant, Ctx.Company, new PeriodBalanceQuery([Bank], D(2026, 12, 1), D(2026, 12, 1)), Ct);
        Assert.Equal(books.Rows(Ctx.Company, new PeriodBalanceQuery([Bank], D(2026, 12, 1), D(2026, 12, 1))).Sum(r => r.Debit) + 5m, december.Sum(r => r.Debit));

        await using (var connection = new NpgsqlConnection(db))
        {
            await connection.OpenAsync(Ct);
            await using var update = new NpgsqlCommand("UPDATE journal_line SET amount = amount WHERE account = '1000'", connection);
            await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync(Ct));
        }

        await kernel.DisposeAsync();
        await second.DisposeAsync();
        await SettleStatisticsAsync(db);
        foreach (var table in new[] { "account_period_balance", "journal_line_by_account" })
        {
            var (inserted, deleted, rows) = await InsertsAsync(db, table);
            Assert.True(deleted == 0 && inserted == rows, $"{table}: {inserted} rows inserted and {deleted} deleted for {rows} rows; filled once means each row inserted once and none deleted.");
        }
    }

    /// <summary>Rows inserted into and deleted from a table since the database was created (pg_stat_user_tables), and its rows now.</summary>
    private static async Task<(long Inserted, long Deleted, long Rows)> InsertsAsync(string connectionString, string table)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"SELECT n_tup_ins, n_tup_del, (SELECT count(*) FROM {table}) FROM pg_stat_user_tables WHERE relname = '{table}'", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct), "No statistics for " + table);
        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }

    /// <summary>
    /// Ends every other session of the database and waits until they are gone: a backend flushes its statistics (rows
    /// inserted and deleted, deadlocks) when it exits, so afterwards pg_stat_* tell everything the kernels did.
    /// </summary>
    private static async Task SettleStatisticsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            await using var command = new NpgsqlCommand(
                "SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()", connection);
            if ((long)(await command.ExecuteScalarAsync(Ct))! == 0)
            {
                break;
            }

            await Task.Delay(100, Ct);
        }

        await using var settle = new NpgsqlCommand("SELECT pg_sleep(0.5)", connection);
        await settle.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>Deadlocks the database has seen, after <see cref="SettleStatisticsAsync"/>.</summary>
    private static async Task<long> DeadlocksAsync(string connectionString)
    {
        await SettleStatisticsAsync(connectionString);
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()", connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>Makes one deadlock between two sessions of the database, so a test can see that the counter moves.</summary>
    private static async Task MakeOneDeadlockAsync(string connectionString)
    {
        var unpooled = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString;
        await using (var setup = new NpgsqlConnection(unpooled))
        {
            await setup.OpenAsync(Ct);
            await using var create = new NpgsqlCommand("CREATE TABLE deadlock_probe (id int PRIMARY KEY, v int); INSERT INTO deadlock_probe VALUES (1, 0), (2, 0)", setup);
            await create.ExecuteNonQueryAsync(Ct);
        }

        await using var first = new NpgsqlConnection(unpooled);
        await using var second = new NpgsqlConnection(unpooled);
        await first.OpenAsync(Ct);
        await second.OpenAsync(Ct);
        await using var t1 = await first.BeginTransactionAsync(Ct);
        await using var t2 = await second.BeginTransactionAsync(Ct);
        await using var lock1 = new NpgsqlCommand("UPDATE deadlock_probe SET v = 1 WHERE id = 1", first, t1);
        await using var lock2 = new NpgsqlCommand("UPDATE deadlock_probe SET v = 1 WHERE id = 2", second, t2);
        await using var cross1 = new NpgsqlCommand("UPDATE deadlock_probe SET v = 2 WHERE id = 2", first, t1);
        await using var cross2 = new NpgsqlCommand("UPDATE deadlock_probe SET v = 2 WHERE id = 1", second, t2);
        await lock1.ExecuteNonQueryAsync(Ct);
        await lock2.ExecuteNonQueryAsync(Ct);
        var failures = 0;
        foreach (var update in new[] { cross1.ExecuteNonQueryAsync(Ct), cross2.ExecuteNonQueryAsync(Ct) })
        {
            try
            {
                await update;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.DeadlockDetected)
            {
                failures++;
            }
        }

        Assert.Equal(1, failures);
    }
}
