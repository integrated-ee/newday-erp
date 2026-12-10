using NewDay.Kernel.Tests.Toy;
using Npgsql;
using NpgsqlTypes;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// The guards the database itself enforces, so a bug or a hand-written query outside the kernel
/// cannot break the ledger: K5 (append-only tables) and K4 at the database level (the deferred
/// balance check and the closed-entry rule). Raw SQL against <see cref="KernelSchema"/>.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class DatabaseGuardTests(PostgresServer server)
{
    private const string RestrictViolation = "23001";
    private const string CheckViolation = "23514";

    private async Task<NpgsqlDataSource> MigratedDatabaseAsync()
    {
        var dataSource = NpgsqlDataSource.Create(await server.CreateDatabaseAsync());
        await KernelSchema.MigrateAsync(dataSource, Ct);
        return dataSource;
    }

    private static async Task ExecAsync(NpgsqlDataSource dataSource, string sql)
    {
        await using var command = dataSource.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> CountAsync(NpgsqlDataSource dataSource, string table)
    {
        await using var command = dataSource.CreateCommand($"SELECT count(*) FROM \"{table}\"");
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<long> InsertEntryAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction)
    {
        await using var command = new NpgsqlCommand(
            "INSERT INTO journal_entry (command_id, company, posting_date, currency) VALUES ($1, $2, $3, 'EUR') RETURNING id",
            connection,
            transaction);
        command.Parameters.Add(new NpgsqlParameter { Value = Guid.NewGuid() });
        command.Parameters.Add(new NpgsqlParameter { Value = Ctx.Company.Value });
        command.Parameters.Add(new NpgsqlParameter { Value = new DateOnly(2026, 11, 5) });
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task InsertLineAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, long entryId, int lineNo, string account, decimal amount, string? ledger = null)
    {
        await using var command = new NpgsqlCommand(
            "INSERT INTO journal_line (entry_id, line_no, account, amount, ledger) VALUES ($1, $2, $3, $4, $5)",
            connection,
            transaction);
        command.Parameters.Add(new NpgsqlParameter { Value = entryId });
        command.Parameters.Add(new NpgsqlParameter { Value = lineNo });
        command.Parameters.Add(new NpgsqlParameter { Value = account });
        command.Parameters.Add(new NpgsqlParameter { Value = amount });
        command.Parameters.Add(new NpgsqlParameter { Value = (object?)ledger ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>Writes one entry with the given lines in one transaction and commits.</summary>
    private static async Task PostRawAsync(NpgsqlDataSource dataSource, params (string Account, decimal Amount, string? Ledger)[] lines)
    {
        await using var connection = await dataSource.OpenConnectionAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        var entryId = await InsertEntryAsync(connection, transaction);
        for (var i = 0; i < lines.Length; i++)
        {
            await InsertLineAsync(connection, transaction, entryId, i + 1, lines[i].Account, lines[i].Amount, lines[i].Ledger);
        }

        await transaction.CommitAsync(Ct);
    }

    // ---- K5: append-only -----------------------------------------------------------------------

    [Theory]
    [InlineData("journal_entry")]
    [InlineData("journal_line")]
    [InlineData("event")]
    [InlineData("command_log")]
    [InlineData("plan_log")]
    public async Task K5_rows_of_append_only_tables_cannot_be_updated_deleted_or_truncated(string table)
    {
        // [SCENARIO] K5: posted entries, events and the command log are immutable (design rule 4);
        // corrections are new reversing entries. The database refuses UPDATE, DELETE and TRUNCATE with
        // 23001 even for a connection that bypasses the kernel, and the rows stay as they were.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct))
        {
            await kernel.GivenAsync(new OpenAccount(Guid.NewGuid(), "A1", "Alice"), new Deposit(Guid.NewGuid(), "A1", 10m));
        }

        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var rows = await CountAsync(dataSource, table);
        Assert.True(rows > 0, $"The kernel must have written {table} rows for this test to mean anything.");
        await using var columnQuery = dataSource.CreateCommand(
            "SELECT column_name FROM information_schema.columns WHERE table_schema = ANY (current_schemas(false)) AND table_name = $1 " +
            "AND is_identity = 'NO' AND is_generated = 'NEVER' ORDER BY ordinal_position DESC LIMIT 1");
        columnQuery.Parameters.Add(new NpgsqlParameter { Value = table });
        var column = (string)(await columnQuery.ExecuteScalarAsync(Ct))!;

        string[] attempts =
        [
            $"UPDATE \"{table}\" SET \"{column}\" = \"{column}\"",
            $"DELETE FROM \"{table}\"",
            $"TRUNCATE \"{table}\" CASCADE",
        ];
        foreach (var sql in attempts)
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(dataSource, sql));
            Assert.True(refused.SqlState == RestrictViolation, $"'{sql}' must fail with 23001, but failed with {refused.SqlState}: {refused.MessageText}");
        }

        Assert.Equal(rows, await CountAsync(dataSource, table));
    }

    // ---- K4 at the database level ----------------------------------------------------------------

    [Fact]
    public async Task A_balanced_entry_written_with_raw_SQL_commits()
    {
        // [SCENARIO] Control for the refusals below: the guards refuse unbalanced entries, not entries
        // in general. Lines balance per ledger (primary and X).
        await using var dataSource = await MigratedDatabaseAsync();

        await PostRawAsync(dataSource, ("1000", 100m, null), ("2000", -100m, null), ("1000", 5m, "X"), ("2000", -5m, "X"));

        Assert.Equal(1, await CountAsync(dataSource, "journal_entry"));
        Assert.Equal(4, await CountAsync(dataSource, "journal_line"));
    }

    [Fact]
    public async Task K4_an_entry_whose_lines_sum_to_one_cent_is_refused_at_commit()
    {
        // [SCENARIO] K4: even SQL that bypasses the kernel cannot commit an unbalanced entry; the
        // deferred constraint refuses it at COMMIT and nothing remains.
        await using var dataSource = await MigratedDatabaseAsync();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => PostRawAsync(dataSource, ("1000", 100.01m, null), ("2000", -100m, null)));

        Assert.Equal(CheckViolation, refused.SqlState);
        Assert.Equal(KernelSchema.BalancedConstraint, refused.ConstraintName);
        Assert.Equal(0, await CountAsync(dataSource, "journal_entry"));
    }

    [Fact]
    public async Task K4_an_entry_without_lines_is_refused_at_commit()
    {
        // [SCENARIO] K4: an entry with no lines is not a journal entry (JournalEntry.Check).
        await using var dataSource = await MigratedDatabaseAsync();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => PostRawAsync(dataSource));

        Assert.Equal(CheckViolation, refused.SqlState);
        Assert.Equal(KernelSchema.BalancedConstraint, refused.ConstraintName);
    }

    [Fact]
    public async Task K4_an_entry_balanced_in_the_primary_ledger_but_not_in_ledger_X_is_refused()
    {
        // [SCENARIO] K4: an entry balances per ledger; a parallel ledger out by one cent is refused
        // even though the primary ledger and the total over all lines would not show it.
        await using var dataSource = await MigratedDatabaseAsync();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => PostRawAsync(
            dataSource, ("1000", 100m, null), ("2000", -100m, null), ("1000", 50m, "X"), ("2000", -49.99m, "X"), ("2000", -0.01m, null)));

        Assert.Equal(CheckViolation, refused.SqlState);
        Assert.Equal(KernelSchema.BalancedConstraint, refused.ConstraintName);
    }

    [Fact]
    public async Task A_line_added_to_an_entry_after_its_balance_check_ran_is_refused()
    {
        // [SCENARIO] K4: once the balance check of an entry has run (forced early with SET CONSTRAINTS
        // ALL IMMEDIATE), the entry is closed; a further line would slip past the check.
        await using var dataSource = await MigratedDatabaseAsync();
        await using var connection = await dataSource.OpenConnectionAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        var entryId = await InsertEntryAsync(connection, transaction);
        await InsertLineAsync(connection, transaction, entryId, 1, "1000", 10m);
        await InsertLineAsync(connection, transaction, entryId, 2, "2000", -10m);
        await using (var immediate = new NpgsqlCommand("SET CONSTRAINTS ALL IMMEDIATE", connection, transaction))
        {
            await immediate.ExecuteNonQueryAsync(Ct);
        }

        var refused = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await InsertLineAsync(connection, transaction, entryId, 3, "1000", 0m);
            await transaction.CommitAsync(Ct);
        });

        Assert.Equal(RestrictViolation, refused.SqlState);
        Assert.Equal(KernelSchema.ClosedEntryConstraint, refused.ConstraintName);
    }

    [Fact]
    public async Task A_line_added_to_an_entry_committed_by_an_earlier_transaction_is_refused()
    {
        // [SCENARIO] K5/K4: a posted entry is immutable, including adding lines to it later.
        await using var dataSource = await MigratedDatabaseAsync();
        await PostRawAsync(dataSource, ("1000", 10m, null), ("2000", -10m, null));
        await using var idQuery = dataSource.CreateCommand("SELECT id FROM journal_entry");
        var entryId = (long)(await idQuery.ExecuteScalarAsync(Ct))!;

        await using var connection = await dataSource.OpenConnectionAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        var refused = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await InsertLineAsync(connection, transaction, entryId, 3, "1000", 0m);
            await transaction.CommitAsync(Ct);
        });

        Assert.Equal(RestrictViolation, refused.SqlState);
        Assert.Equal(KernelSchema.ClosedEntryConstraint, refused.ConstraintName);
        Assert.Equal(2, await CountAsync(dataSource, "journal_line"));
    }

    // ---- migration ---------------------------------------------------------------------------

    [Fact]
    public async Task Migrating_three_times_in_parallel_and_again_afterwards_leaves_a_working_schema()
    {
        // [SCENARIO] KernelSchema.MigrateAsync is safe concurrently and repeatedly: several app
        // instances start at once against a new tenant database.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var dataSource = NpgsqlDataSource.Create(connectionString))
        {
            await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => KernelSchema.MigrateAsync(dataSource, Ct)));
            await KernelSchema.MigrateAsync(dataSource, Ct);
        }

        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct);
        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new OpenAccount(Guid.NewGuid(), "A1", "Alice")), Ct);

        Assert.True(result.Committed);
        Assert.Single(await kernel.ReadLogAsync(Ct));
    }
}
