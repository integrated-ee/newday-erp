using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.Balances;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.YearEndGivens;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/year-end-close.md (#71, increment A) on PostgreSQL only: phase 2 of a <see cref="IReadContext.LedgerBalances"/>
/// read under the company's period calendar held exclusively (YE89), the migration of a database of the release before
/// (YE95: <c>journal_entry.closing</c> added without rewriting a row, the <c>closing</c> key of
/// <c>account_period_balance</c>) and a rebuild that restores the closing key from the journal (YE94). Each test has its
/// own database.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ClosingEntryPostgresTests(PostgresServer server)
{
    /// <summary>The kernel schema before migration 15 (the closing mark): YE95 must cross it whatever migrations follow.</summary>
    private const int BeforeClosingMark = 14;

    private static readonly IModule[] Modules = [new BalanceTestModule(), new LedgerModule(), new ClosingTestModule()];

    private static Command[] OpenMonths(DateOnly first, int months) =>
        [.. Enumerable.Range(0, months).Select(m => (Command)new OpenPeriod(Guid.NewGuid(), first.AddMonths(m), first.AddMonths(m + 1).AddDays(-1)))];

    /// <summary>The kernel under test (with hooks) and a second kernel on the same database, with 2026 and January 2027 open and the Givens committed.</summary>
    private async Task<(PostgresKernel Kernel, PostgresKernel Other)> GivensAsync(KernelTestHooks hooks)
    {
        var db = await server.CreateDatabaseAsync();
        var other = await PostgresKernel.CreateAsync(db, Modules, null, Ct);
        var kernel = await PostgresKernel.CreateAsync(db, Modules, new PostgresKernelOptions { Hooks = hooks }, Ct);
        await other.GivenAsync(OpenMonths(D(2026, 1, 1), 13));
        await other.GivenAsync(Entries());
        return (kernel, other);
    }

    private static TestCloseFromBalances CloseDecember() => new(Guid.NewGuid(), D(2026, 12, 1), D(2026, 12, 31), Retained, "YE-DEC");

    private static (string, decimal, string?)[] Lines(JournalEntry entry) =>
        [.. entry.Lines.Select(l => (l.Account, l.Amount.Amount, l.Dimensions.Global1))];

    // ---- YE89: phase 2 -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task YE89_a_posting_into_the_read_range_committed_between_the_phases_makes_the_plan_decide_again()
    {
        // [SCENARIO] YE89: a handler read LedgerBalances for [1 Dec, 31 Dec 2026]; between its phases a posting dated
        // 15 Dec (3000 −7.00 SALES / 1000 +7.00) commits on another kernel. The plan is decided again: the committed
        // closing entry closes 3000 at +507.00, not the +500.00 phase 1 saw.
        var interference = new Interference();
        var (kernel, other) = await GivensAsync(interference.Hooks);
        await using var _ = kernel;
        await using var __ = other;
        var close = CloseDecember();
        interference.Target = close.CommandId;
        interference.Action = _ => other.GivenAsync(Post(E(D(2026, 12, 15), "LATE", L(Revenue, -7.00m, "SALES"), L(Bank, 7.00m))));
        var reruns = kernel.Reruns;

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(close), Ct);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.True(kernel.Reruns > reruns, "A changed ledger balance read must make the plan decide again.");
        Assert.Equal([(Revenue, 507.00m, "SALES"), (Retained, -507.00m, null)], Lines(Assert.Single(result.JournalEntries)));
        var december = await ((IKernelHistory)kernel).SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Revenue], D(2026, 12, 1), D(2026, 12, 31)), Ct);
        Assert.Equal(0m, Assert.Single(december).Net);
    }

    [Fact]
    public async Task YE89_a_posting_outside_the_read_range_committed_between_the_phases_does_not_make_the_plan_decide_again()
    {
        // [SCENARIO] YE89: the same read, but the posting between the phases is dated 2 Jan 2027. The rows are unchanged,
        // so the plan is not decided again and commits the entry of phase 1 (+500.00).
        var interference = new Interference();
        var (kernel, other) = await GivensAsync(interference.Hooks);
        await using var _ = kernel;
        await using var __ = other;
        var close = CloseDecember();
        interference.Target = close.CommandId;
        interference.Action = _ => other.GivenAsync(Post(E(D(2027, 1, 2), "NEXT", L(Revenue, -7.00m, "SALES"), L(Bank, 7.00m))));
        var reruns = kernel.Reruns;

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(close), Ct);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(reruns, kernel.Reruns);
        Assert.Equal([0], interference.Attempts);
        Assert.Equal([(Revenue, 500.00m, "SALES"), (Retained, -500.00m, null)], Lines(Assert.Single(result.JournalEntries)));
    }

    [Fact]
    public async Task YE89_a_posting_started_during_phase_2_waits_on_the_exclusive_calendar_lock_and_commits_after_the_close()
    {
        // [SCENARIO] YE89: a posting dated 15 Dec started while the close's commit transaction is open (after its writes,
        // before COMMIT) cannot commit: every posting takes the period calendar shared and the close holds it exclusively.
        // It commits after the close, so the close's entry does not count it (+500.00) and the posting's entry comes after
        // the closing entry in the journal.
        Task<ExecutionResult>? posting = null;
        var completedDuringPhase2 = true;
        var close = CloseDecember();
        PostgresKernel? otherKernel = null;
        var hooks = new KernelTestHooks
        {
            BeforeCommit = async (plan, attempt, ct) =>
            {
                if (plan.PlanId != close.CommandId || posting is not null)
                {
                    return;
                }

                posting = Task.Run(() => otherKernel!.ExecuteAsync(Ctx, CommandPlan.Of(Post(E(D(2026, 12, 15), "WAIT", L(Revenue, -7.00m, "SALES"), L(Bank, 7.00m)))), ct), ct);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                completedDuringPhase2 = posting.IsCompleted;
            },
        };
        var (kernel, other) = await GivensAsync(hooks);
        otherKernel = other;
        await using var _ = kernel;
        await using var __ = other;

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(close), Ct);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.NotNull(posting);
        Assert.False(completedDuringPhase2, "A posting of the company must wait while the close's phase 2 holds the calendar exclusively.");
        var waited = await posting;
        Assert.True(waited.Committed, Canon.Json(waited.Errors));
        Assert.Equal([(Revenue, 500.00m, "SALES"), (Retained, -500.00m, null)], Lines(Assert.Single(result.JournalEntries)));
        var journal = await kernel.ReadJournalAsync(Ct);
        var closeId = Assert.Single(journal, e => e.CommandId == close.CommandId).EntryId;
        var waitId = Assert.Single(journal, e => e.Entry.DocumentNo == "WAIT").EntryId;
        Assert.True(waitId > closeId, "The waiting posting commits after the close.");
    }

    // ---- YE94: rebuild restores the closing key ----------------------------------------------------------------------

    [Fact]
    public async Task YE94_on_postgres_a_rebuild_restores_the_closing_rows_from_the_journal_entries_flag()
    {
        // [SCENARIO] YE94 / BP9: closing rows deleted and an ordinary row changed by hand (triggers off);
        // RebuildAccountBalancesAsync makes every row, closing key included, the sum of its lines again, taking the flag
        // from journal_entry.closing.
        await using var world = await BalanceWorld.StartAsync(time => new PostgresKernelFactory(server, new PostgresKernelOptions { Time = time }), Modules);
        await world.GivenAsync(Post(E0), Close(Ye2025));
        await world.GivenAsync(Entries());
        await world.GivenAsync(Close(Ye2026));
        var db = ((PostgresUnderTest)world.Kernel).ConnectionString;
        await using (var connection = new NpgsqlConnection(db))
        {
            await connection.OpenAsync(Ct);
            await using var tamper = new NpgsqlCommand("""
                SET session_replication_role = replica;
                DELETE FROM account_period_balance WHERE closing;
                UPDATE account_period_balance SET credit = credit + 1 WHERE account = '3000' AND period = DATE '2026-12-01';
                SET session_replication_role = origin;
                """, connection);
            await tamper.ExecuteNonQueryAsync(Ct);
        }

        await ((PostgresUnderTest)world.Kernel).Inner.RebuildAccountBalancesAsync(Ct);

        AssertRows(world.Books.Rows(Ctx.Company), await world.RowsAsync());
        foreach (var mode in new[] { ClosingEntries.Include, ClosingEntries.Exclude, ClosingEntries.Only })
        {
            var query = new JournalLineQuery(To: D(2026, 12, 31), ClosingEntries: mode);
            AssertTotals(world.Books.Totals(Ctx.Company, query), await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, query, Ct));
        }
    }

    [Fact]
    public async Task YE94_the_projection_s_unique_key_includes_closing_with_nulls_not_distinct()
    {
        // [SCENARIO] Decision 18: the unique key becomes (company, account, period, global_dim_1 … 4, closing), still NULLS
        // NOT DISTINCT. Every unique index of account_period_balance that holds account and period also holds closing.
        await using var world = await BalanceWorld.StartAsync(time => new PostgresKernelFactory(server, new PostgresKernelOptions { Time = time }), Modules);
        await world.GivenAsync(Entries());
        var keys = await UniqueKeysAsync(((PostgresUnderTest)world.Kernel).ConnectionString);

        AssertClosingKey(keys);
    }

    private static void AssertClosingKey(IReadOnlyList<(string Columns, bool NullsNotDistinct)> keys)
    {
        var balanceKeys = keys.Where(k => k.Columns.Split(',').Contains("account") && k.Columns.Split(',').Contains("period")).ToArray();
        Assert.NotEmpty(balanceKeys);
        Assert.All(balanceKeys, k =>
        {
            Assert.Equal(
                ["account", "closing", "company", "global_dim_1", "global_dim_2", "global_dim_3", "global_dim_4", "period"],
                k.Columns.Split(',').Order(StringComparer.Ordinal).ToArray());
            Assert.True(k.NullsNotDistinct, "The key stays NULLS NOT DISTINCT.");
        });
    }

    /// <summary>The unique indexes of account_period_balance: their columns (comma-separated, sorted by position) and whether NULLS NOT DISTINCT.</summary>
    private static async Task<IReadOnlyList<(string Columns, bool NullsNotDistinct)>> UniqueKeysAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT string_agg(a.attname, ',' ORDER BY k.ord), i.indnullsnotdistinct
            FROM pg_index i
            JOIN pg_class t ON t.oid = i.indrelid AND t.relname = 'account_period_balance'
            CROSS JOIN LATERAL unnest(i.indkey) WITH ORDINALITY AS k(attnum, ord)
            JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = k.attnum
            WHERE i.indisunique
            GROUP BY i.indexrelid, i.indnullsnotdistinct
            """, connection);
        var keys = new List<(string, bool)>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            keys.Add((reader.GetString(0), reader.GetBoolean(1)));
        }

        return keys;
    }

    // ---- YE95: the migration -----------------------------------------------------------------------------------------

    /// <summary>Writes an entry straight into the journal tables of schema 7, as BP32's release before committed it.</summary>
    private static async Task InsertEntryAsync(NpgsqlConnection connection, CompanyId company, DateOnly date, string documentNo, DateTimeOffset committedAt, params BalanceLineInput[] lines)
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
    }

    private static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>Each journal_entry row's id with its xmin (the transaction that wrote that row version): an UPDATE changes it.</summary>
    private static async Task<IReadOnlyList<(long Id, string Xmin)>> EntryVersionsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT id, xmin::text FROM journal_entry ORDER BY id", connection);
        var rows = new List<(long, string)>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((reader.GetInt64(0), reader.GetString(1)));
        }

        return rows;
    }

    private static async Task<(string Type, string Nullable, string? Default)> ColumnAsync(string connectionString, string table, string column)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT data_type, is_nullable, column_default FROM information_schema.columns WHERE table_name = $1 AND column_name = $2", connection);
        command.Parameters.Add(new NpgsqlParameter { Value = table });
        command.Parameters.Add(new NpgsqlParameter { Value = column });
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct), $"{table}.{column} must exist.");
        return (reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2));
    }

    [Fact]
    public async Task YE95_a_database_of_the_release_before_migrates_adding_the_closing_mark_without_rewriting_a_row_and_reads_as_before()
    {
        // [SCENARIO] YE95: a database at schema 14 (before the closing mark) holding BP32's 30 months of books (two companies, dimensions,
        // parallel-ledger lines). Starting the kernel migrates it: journal_entry.closing exists (boolean, NOT NULL, default
        // false), false for every old entry, and no old row was updated or the table rewritten (same xmin per row, same
        // relfilenode). account_period_balance has the closing key, false on every existing row, and the new unique key.
        // Every balance, in every mode, equals the one the lines give; a closing entry after the migration gets its own row.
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
                    (Ctx.Company, first.AddDays(14), $"B{month}", [L(Bank, 7.5m), L(Receivables, 2.25m, "ADMIN", "P1"), L(Revenue, -9.75m), L(Bank, 3m, ledger: "IFRS"), L(Revenue, -3m, ledger: "IFRS")]),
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

        await using (var dataSource = NpgsqlDataSource.Create(db))
        {
            await KernelSchema.MigrateToAsync(dataSource, BeforeClosingMark, Ct);
        }

        var versionsBefore = await EntryVersionsAsync(db);
        var fileBefore = await ScalarAsync<uint>(db, "SELECT relfilenode FROM pg_class WHERE relname = 'journal_entry'");
        Assert.Equal(90, versionsBefore.Count);

        await using var kernel = await PostgresKernel.CreateAsync(db, Modules, new PostgresKernelOptions { Time = new FixedTime(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero)) }, Ct);
        IKernelHistory history = kernel;
        await history.ReadPeriodBalancesAsync(Ctx.Tenant, Ctx.Company, new PeriodBalanceQuery(), Ct);

        Assert.Equal(KernelSchema.CurrentVersion, await ScalarAsync<int>(db, "SELECT max(version) FROM kernel_schema_version"));
        var column = await ColumnAsync(db, "journal_entry", "closing");
        Assert.Equal(("boolean", "NO"), (column.Type, column.Nullable));
        Assert.Equal("false", column.Default);
        Assert.Equal(0L, await ScalarAsync<long>(db, "SELECT count(*) FROM journal_entry WHERE closing"));
        Assert.Equal(versionsBefore, await EntryVersionsAsync(db));
        Assert.Equal(fileBefore, await ScalarAsync<uint>(db, "SELECT relfilenode FROM pg_class WHERE relname = 'journal_entry'"));

        var key = await ColumnAsync(db, "account_period_balance", "closing");
        Assert.Equal(("boolean", "NO", "false"), (key.Type, key.Nullable, key.Default));
        Assert.Equal(0L, await ScalarAsync<long>(db, "SELECT count(*) FROM account_period_balance WHERE closing"));
        AssertClosingKey(await UniqueKeysAsync(db));

        foreach (var company in new[] { Ctx.Company, other.Company })
        {
            AssertRows(books.Rows(company), await history.ReadPeriodBalancesAsync(Ctx.Tenant, company, new PeriodBalanceQuery(), Ct));
        }

        foreach (var mode in new[] { ClosingEntries.Include, ClosingEntries.Exclude, ClosingEntries.Only })
        {
            foreach (var (from, to) in new (DateOnly?, DateOnly?)[] { (null, D(2025, 9, 14)), (D(2025, 1, 1), D(2025, 12, 31)), (null, null) })
            {
                var query = new JournalLineQuery([Bank, Receivables, Revenue], from, to, ClosingEntries: mode);
                AssertTotals(books.Totals(Ctx.Company, query), await history.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, query, Ct));
            }
        }

        foreach (var asOf in new DateOnly?[] { D(2024, 7, 4), D(2025, 2, 28), D(2026, 12, 31), null })
        {
            AssertBalances(books.Balances(Ctx.Company, [Bank, Receivables, Revenue], asOf), await history.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank, Receivables, Revenue], asOf, Ct));
        }

        var close = Close(E(D(2027, 1, 31), "YE-NEW", L(Revenue, 50m), L(Retained, -50m)));
        var closed = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(close), Ct);
        Assert.True(closed.Committed, Canon.Json(closed.Errors));
        Assert.Equal(1L, await ScalarAsync<long>(db, "SELECT count(*) FROM journal_entry WHERE closing"));
        var january = await history.ReadPeriodBalancesAsync(Ctx.Tenant, Ctx.Company, new PeriodBalanceQuery([Revenue], D(2027, 1, 1), D(2027, 1, 1)), Ct);
        Assert.Equal(Row(Revenue, D(2027, 1, 1), 50m, 0m, closing: true), Assert.Single(january));
    }

    // ---- YEE9: an older migration run again while closing entries exist ------------------------------------------------

    [Fact]
    public async Task YEE9_migrating_again_from_below_the_balance_projection_keeps_closing_entries_in_their_own_rows_and_exclude_reads_without_them()
    {
        // [SCENARIO] Erratum YEE9 (review of PR #543): a database with the Givens and YE2026-12 committed is set back below
        // migration 7 (the balance projection; the upgrade tests set the version back the same way) and migrated forward.
        // Migration 7 refills account_period_balance from the journal: the refill keeps the closing key, so the closing
        // lines are in their own rows again, the projection equals the one before, Exclude reads still leave the closing
        // entry out (the income statement of 2026, 3000 −1500.00, not 0) and Include and Only read as before.
        var db = await server.CreateDatabaseAsync();
        var ye2026 = Close(Ye2026);
        IReadOnlyList<PeriodBalance> rowsBefore;
        await using (var kernel = await PostgresKernel.CreateAsync(db, Modules, null, Ct))
        {
            await kernel.GivenAsync(OpenMonths(D(2026, 1, 1), 13));
            await kernel.GivenAsync(Entries());
            await kernel.GivenAsync(ye2026);
            rowsBefore = await ((IKernelHistory)kernel).ReadPeriodBalancesAsync(Ctx.Tenant, Ctx.Company, new PeriodBalanceQuery(), Ct);
        }

        Assert.Contains(rowsBefore, r => r.Closing);
        await using (var connection = new NpgsqlConnection(db))
        {
            await connection.OpenAsync(Ct);
            await using var setBack = new NpgsqlCommand("UPDATE kernel_schema_version SET version = 6", connection);
            Assert.True(await setBack.ExecuteNonQueryAsync(Ct) > 0, "kernel_schema_version must hold the installed version.");
        }

        await using (var dataSource = NpgsqlDataSource.Create(db))
        {
            await KernelSchema.MigrateAsync(dataSource, Ct);
        }

        Assert.Equal(KernelSchema.CurrentVersion, await ScalarAsync<int>(db, "SELECT max(version) FROM kernel_schema_version"));
        Assert.Equal(1L, await ScalarAsync<long>(db, "SELECT count(*) FROM journal_entry WHERE closing"));
        Assert.Equal(4L, await ScalarAsync<long>(db, "SELECT count(*) FROM account_period_balance WHERE closing"));

        await using var again = await PostgresKernel.CreateAsync(db, Modules, null, Ct);
        IKernelHistory history = again;
        AssertRows(rowsBefore, await history.ReadPeriodBalancesAsync(Ctx.Tenant, Ctx.Company, new PeriodBalanceQuery(), Ct));
        var december = await history.ReadPeriodBalancesAsync(Ctx.Tenant, Ctx.Company, new PeriodBalanceQuery([Revenue], D(2026, 12, 1), D(2026, 12, 1)), Ct);
        AssertRows([Row(Revenue, D(2026, 12, 1), 0m, 500.00m, "SALES"), Row(Revenue, D(2026, 12, 1), 1500.00m, 0m, "SALES", closing: true)], december);

        async Task<(decimal Revenue, decimal Purchases, decimal Salaries, decimal Retained)> NetsAsync(ClosingEntries mode)
        {
            var totals = await history.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Revenue, Purchases, Salaries, Retained], D(2026, 1, 1), D(2026, 12, 31), ClosingEntries: mode), Ct);
            decimal Net(string account) => totals.Where(t => t.Account == account).Sum(t => t.Net);
            return (Net(Revenue), Net(Purchases), Net(Salaries), Net(Retained));
        }

        Assert.Equal((-1500.00m, 300.00m, 800.00m, 0m), await NetsAsync(ClosingEntries.Exclude));
        Assert.Equal((0m, 0m, 0m, -400.00m), await NetsAsync(ClosingEntries.Include));
        Assert.Equal((1500.00m, -300.00m, -800.00m, -400.00m), await NetsAsync(ClosingEntries.Only));

        ICommittedReads reads = again;
        Assert.Equal(Text(Before2026), Text((await reads.ReadCommittedAsync(Ctx, r => r.LedgerBalances(D(2026, 1, 1), D(2026, 12, 31), ClosingEntries.Exclude), Ct)).Rows));
        Assert.Equal(Text(After2026), Text((await reads.ReadCommittedAsync(Ctx, r => r.LedgerBalances(D(2026, 1, 1), D(2026, 12, 31), ClosingEntries.Include), Ct)).Rows));
    }
}
