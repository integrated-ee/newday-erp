using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/slice-2/payments.md §6 "The entry says what kind it is" (#277, ADR 0044) on PostgreSQL only: kernel migration
/// 19 adds <c>journal_entry.kind text NULL</c> with no default and no backfill (Y75: rows posted before read back with kind
/// null, and no row is rewritten), and its <c>CHECK</c> refuses a malformed kind written straight into the table (Y73,
/// decision 2). Written like YE95 (ClosingEntryPostgresTests): rows seeded with the insert of the schema before, then the
/// kernel migrates. Each test has its own database.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class JournalEntryKindPostgresTests(PostgresServer server)
{
    /// <summary>The kernel schema before migration 19 (the kind): the migration test must cross it whatever migrations follow.</summary>
    private const int BeforeKind = 18;

    /// <summary>The first schema version with <c>journal_entry.kind</c>.</summary>
    private const int KindVersion = 19;

    /// <summary>The PostgreSQL error code of a failed CHECK constraint.</summary>
    private const string CheckViolation = "23514";

    private static readonly IModule[] Modules = [new KindTestModule()];

    private static readonly DateTimeOffset CommittedAt = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    /// <summary>One seeded entry: its document number, entry number in its command, and two lines (account, amount, party id or null).</summary>
    private sealed record Seeded(Guid CommandId, int EntryNo, string DocumentNo, bool Closing, (string Account, decimal Amount, string? Party)[] Lines);

    /// <summary>
    /// Writes an entry straight into the journal tables of schema 18, as the release before committed it: the insert names
    /// every journal_entry column of that schema (entry_no and closing included) and no kind.
    /// </summary>
    private static async Task InsertSchema18EntryAsync(NpgsqlConnection connection, CompanyId company, DateOnly date, Seeded seeded)
    {
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var entry = new NpgsqlCommand(
            "INSERT INTO journal_entry (command_id, company, entry_no, posting_date, document_no, description, currency, currency_decimals, committed_at, closing) VALUES ($1, $2, $3, $4, $5, $6, 'EUR', 2, $7, $8) RETURNING id",
            connection,
            transaction);
        entry.Parameters.Add(new NpgsqlParameter { Value = seeded.CommandId });
        entry.Parameters.Add(new NpgsqlParameter { Value = company.Value });
        entry.Parameters.Add(new NpgsqlParameter { Value = seeded.EntryNo });
        entry.Parameters.Add(new NpgsqlParameter { Value = date });
        entry.Parameters.Add(new NpgsqlParameter { Value = seeded.DocumentNo });
        entry.Parameters.Add(new NpgsqlParameter { Value = "Entry " + seeded.DocumentNo });
        entry.Parameters.Add(new NpgsqlParameter { Value = CommittedAt.UtcDateTime });
        entry.Parameters.Add(new NpgsqlParameter { Value = seeded.Closing });
        var id = (long)(await entry.ExecuteScalarAsync(Ct))!;
        for (var i = 0; i < seeded.Lines.Length; i++)
        {
            var (account, amount, party) = seeded.Lines[i];
            await using var line = new NpgsqlCommand(
                "INSERT INTO journal_line (entry_id, line_no, account, amount, description, party_kind, party_id) VALUES ($1, $2, $3, $4, $5, $6, $7)",
                connection,
                transaction);
            line.Parameters.Add(new NpgsqlParameter { Value = id });
            line.Parameters.Add(new NpgsqlParameter { Value = i });
            line.Parameters.Add(new NpgsqlParameter { Value = account });
            line.Parameters.Add(new NpgsqlParameter { Value = amount });
            line.Parameters.Add(new NpgsqlParameter { Value = seeded.DocumentNo });
            line.Parameters.Add(new NpgsqlParameter { Value = party is null ? DBNull.Value : "customer" });
            line.Parameters.Add(new NpgsqlParameter { Value = (object?)party ?? DBNull.Value });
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

    /// <summary>A column's type, nullability and default; fails when it does not exist.</summary>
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

    /// <summary>The definitions of journal_entry's CHECK constraints.</summary>
    private static async Task<IReadOnlyList<string>> EntryChecksAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'journal_entry'::regclass AND contype = 'c'", connection);
        var checks = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            checks.Add(reader.GetString(0));
        }

        return checks;
    }

    /// <summary>
    /// Inserts a journal_entry row with <paramref name="kind"/> straight in SQL, inside a transaction that is rolled back:
    /// null when the insert is accepted, otherwise the PostgreSQL error.
    /// </summary>
    private static async Task<PostgresException?> TryInsertKindAsync(string connectionString, string? kind)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var insert = new NpgsqlCommand(
            "INSERT INTO journal_entry (command_id, company, entry_no, posting_date, document_no, description, currency, currency_decimals, committed_at, closing, kind) VALUES ($1, $2, 1, DATE '2026-11-20', 'SQL-1', 'Direct', 'EUR', 2, now(), false, $3)",
            connection,
            transaction);
        insert.Parameters.Add(new NpgsqlParameter { Value = Guid.NewGuid() });
        insert.Parameters.Add(new NpgsqlParameter { Value = Ctx.Company.Value });
        insert.Parameters.Add(new NpgsqlParameter { Value = (object?)kind ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        try
        {
            await insert.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException e)
        {
            return e;
        }
        finally
        {
            await transaction.RollbackAsync(Ct);
        }
    }

    // ---- Y75: the migration ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Y75_a_database_of_schema_18_migrates_adding_a_nullable_kind_without_rewriting_a_row_and_reads_every_old_entry_with_kind_null()
    {
        // [SCENARIO] Y75 / decision 5: entries committed before this change have no kind and never get one. Seeded with
        // schema 18's insert: a payment-shaped entry PR-1 and its exchange-shaped entry (same command, entries 1 and 2), a
        // closing entry and an entry of another company. Starting the kernel migrates to 19 (or later): journal_entry.kind
        // exists (text, nullable, no default), NULL on every old row; no row was updated and the table was not rewritten
        // (same xmin per row, same relfilenode); the kernel reads every old entry back with kind null and everything else
        // as seeded.
        var db = await server.CreateDatabaseAsync();
        await using (var dataSource = NpgsqlDataSource.Create(db))
        {
            await KernelSchema.MigrateToAsync(dataSource, BeforeKind, Ct);
        }

        var payment = Guid.NewGuid();
        var other = OtherCompany().Company;
        var seeded = new (CompanyId Company, Seeded Entry)[]
        {
            (Ctx.Company, new Seeded(payment, 1, "PR-1", false, [("1020", 117.80m, null), ("1200", -117.80m, "c")])),
            (Ctx.Company, new Seeded(payment, 2, "PR-1", false, [("1200", 3.72m, "c"), ("1020", -3.72m, null)])),
            (Ctx.Company, new Seeded(Guid.NewGuid(), 1, "YE-1", true, [("3000", 50m, null), ("2950", -50m, null)])),
            (other, new Seeded(Guid.NewGuid(), 1, "X-1", false, [("1020", 1m, null), ("3000", -1m, null)])),
        };
        await using (var connection = new NpgsqlConnection(db))
        {
            await connection.OpenAsync(Ct);
            foreach (var (company, entry) in seeded)
            {
                await InsertSchema18EntryAsync(connection, company, KindTestModule.Nov20, entry);
            }
        }

        var versionsBefore = await EntryVersionsAsync(db);
        var fileBefore = await ScalarAsync<uint>(db, "SELECT relfilenode FROM pg_class WHERE relname = 'journal_entry'");
        Assert.Equal(4, versionsBefore.Count);

        await using var kernel = await PostgresKernel.CreateAsync(db, Modules, null, Ct);

        Assert.True(await ScalarAsync<int>(db, "SELECT max(version) FROM kernel_schema_version") >= KindVersion, "The kernel must migrate the database to schema 19 or later.");
        Assert.Equal(("text", "YES", (string?)null), await ColumnAsync(db, "journal_entry", "kind"));
        Assert.Equal(0L, await ScalarAsync<long>(db, "SELECT count(*) FROM journal_entry WHERE kind IS NOT NULL"));
        Assert.Equal(versionsBefore, await EntryVersionsAsync(db));
        Assert.Equal(fileBefore, await ScalarAsync<uint>(db, "SELECT relfilenode FROM pg_class WHERE relname = 'journal_entry'"));

        var journal = await kernel.ReadJournalAsync(Ct);
        Assert.Equal(4, journal.Count);
        Assert.All(journal, e => Assert.Null(e.Entry.Kind));
        Assert.Equal(
            seeded.Select(s => (s.Entry.DocumentNo, s.Entry.Closing, Lines: string.Join(";", s.Entry.Lines.Select(l => $"{l.Account} {l.Amount:0.00} {l.Party}")))).ToArray(),
            journal.Select(e => (e.Entry.DocumentNo!, e.Entry.Closing, Lines: string.Join(";", e.Entry.Lines.Select(l => $"{l.Account} {l.Amount.Amount:0.00} {l.Party?.Id}")))).ToArray());

        // After the migration the kernel stores a kind beside the old rows, which stay null.
        var posted = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new PostKindEntries(Guid.NewGuid(), [new KindEntryInput("PR-2", "payments.payment", 10m)])), Ct);
        Assert.True(posted.Committed && posted.Succeeded, Canon.Json(posted.Errors));
        Assert.Equal(1L, await ScalarAsync<long>(db, "SELECT count(*) FROM journal_entry WHERE kind = 'payments.payment' AND document_no = 'PR-2'"));
        Assert.Equal(0L, await ScalarAsync<long>(db, "SELECT count(*) FROM journal_entry WHERE kind IS NOT NULL AND document_no <> 'PR-2'"));
        Assert.Equal(versionsBefore, (await EntryVersionsAsync(db)).Take(4).ToArray());
    }

    // ---- Y73: the CHECK ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Y73_journal_entry_has_a_check_on_kind_after_the_migration()
    {
        // [SCENARIO] Decision 2 "Database": a CHECK added with the column names the kind.
        await using var under = await new PostgresKernelFactory(server).StartAsync(Modules);
        var db = ((PostgresUnderTest)under).ConnectionString;

        var checks = await EntryChecksAsync(db);

        Assert.Contains(checks, c => c.Contains("kind", StringComparison.Ordinal) && c.Contains("length", StringComparison.Ordinal));
    }

    public static TheoryData<string> RefusedBySql() => new()
    {
        "Payments",
        "payments",
        "payments.",
        "payments..payment",
        "payments.1payment",
        "payments.-payment",
        "",
        " ",
        "payments." + new string('a', 56),
        "payments.payment\n",
        "payments.päyment",
    };

    [Theory]
    [MemberData(nameof(RefusedBySql))]
    public async Task Y73_a_journal_entry_row_with_a_malformed_kind_inserted_in_sql_fails_the_check(string kind)
    {
        // [SCENARIO] Y73: "Insert a journal_entry row with kind Payments directly in SQL ... The SQL insert fails the CHECK
        // constraint"; the other malformed kinds of Y73 fail it too: kind IS NULL OR (kind ~ '^[a-z][a-z0-9-]*(\.[a-z][a-z0-9-]*)+$'
        // AND length(kind) <= 64).
        await using var under = await new PostgresKernelFactory(server).StartAsync(Modules);
        var db = ((PostgresUnderTest)under).ConnectionString;

        var error = await TryInsertKindAsync(db, kind);

        Assert.NotNull(error);
        Assert.Equal(CheckViolation, error.SqlState);
    }

    [Fact]
    public async Task Y73_the_check_accepts_the_well_formed_kinds_and_null()
    {
        // The CHECK is not stricter than the code: every kind the constructor accepts can be stored.
        await using var under = await new PostgresKernelFactory(server).StartAsync(Modules);
        var db = ((PostgresUnderTest)under).ConnectionString;

        foreach (var kind in new string?[] { null, "payments.payment", "payments.exchange-difference", "payments.write-off", "a.b", "a1.b-2.c3", "payments." + new string('a', 55) })
        {
            var error = await TryInsertKindAsync(db, kind);
            Assert.True(error is null, $"Kind '{kind}' must be accepted; got {error?.SqlState} {error?.MessageText}.");
        }
    }
}
