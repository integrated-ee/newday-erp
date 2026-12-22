using System.Text.Json;
using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using static NewDay.Modules.Banking.Tests.BankOpenSetKit;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// #867 (option 2) on PostgreSQL (Testcontainers; needs Docker): a database of the previous release, whose bank open set
/// holds the open entries (#773), has the counts before its first command and without a manual step; and commands that
/// clear and reopen entries of one booking date at the same time each move its count by one.
/// </summary>
public sealed class BankOpenCountsPostgresTests(BankPostgres postgres) : IClassFixture<BankPostgres>
{
    /// <summary>The category the previous release (#773, PR #864) keeps its row of open entries in.</summary>
    private const string OldCategory = "bank.open-entries";

    private static async Task<PostgresKernel> KernelAsync(string database) =>
        await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);

    private static async Task<ExecutionResult> OkAsync(PostgresKernel kernel, params Command[] commands)
    {
        ExecutionResult? last = null;
        foreach (var command in commands)
        {
            last = await kernel.ExecuteAsync(P, CommandPlan.Of(command), Ct);
            Assert.True(last.Committed && last.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(last.Errors)}");
        }

        return last!;
    }

    // ---- upgrade from the row of entries ------------------------------------------------------------------------------

    /// <summary>LHV; A1 and A2 on 10 Nov, A3 on 12 Nov, A4 on 30 Nov posted; a voided entry of 5 Nov; D1 on 1 Dec.</summary>
    private static Command[] History() =>
    [
        NewCompany(), ApplyPack(), NewLhv(),
        Statement("A", 0m, Credit(1.00m, bankRef: "A1"), Credit(2.00m, bankRef: "A2"), Credit(3.00m, bankRef: "A3", date: Nov12), Debit(4.00m, bankRef: "A4", date: Nov30)),
        Post(EntryId("A", 4), To(FinancialCosts)),
        Statement("VOID", 2.00m, Credit(5.00m, bankRef: "V1", date: Nov5)),
        new VoidBankStatement(Id(), Lhv, "VOID", "wrong file"),
        new ImportBankStatement(Id(), Lhv, LhvIban, "DEC", Dec1, new DateOnly(2026, 12, 31), Eur, 2.00m, 9.00m, [Credit(7.00m, bankRef: "D1", date: Dec1)]),
    ];

    /// <summary>What <see cref="History"/> leaves open.</summary>
    private static readonly (Guid EntryId, DateOnly BookingDate)[] Open = [(EntryId("A", 1), Nov10), (EntryId("A", 2), Nov10), (EntryId("A", 3), Nov12), (EntryId("DEC", 1), Dec1)];

    /// <summary>How many events of <see cref="History"/> moved an entry in or out of the open set: the old row's version.</summary>
    private const long OldVersion = 8;

    /// <summary>The old row's state, as PR #864 stored it for <see cref="Open"/>: the entries in ordinal order of the id.</summary>
    private static string OldState() => JsonSerializer.Serialize(new
    {
        entries = Open.OrderBy(e => e.EntryId.ToString("D"), StringComparer.Ordinal).Select(e => new { entryId = e.EntryId, bankAccount = Lhv, bookingDate = Day(e.BookingDate) }),
    });

    /// <summary>
    /// Makes the database one the previous release wrote: no row and no record of the counts, and its own row of entries,
    /// which <c>sync_projection</c> lists as built.
    /// </summary>
    private static async Task WriteAsThePreviousReleaseAsync(NpgsqlDataSource db)
    {
        await using var batch = db.CreateBatch();
        foreach (var sql in new[] { "DELETE FROM stream WHERE category = $1", "DELETE FROM sync_projection WHERE category = $1" })
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand(sql) { Parameters = { new NpgsqlParameter { Value = BankOpenEntries.Category } } });
        }

        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO stream (category, key, version, state) VALUES ($1, $2, $3, $4::jsonb)")
        {
            Parameters =
            {
                new NpgsqlParameter { Value = OldCategory },
                new NpgsqlParameter { Value = Company.Value.ToString("D") },
                new NpgsqlParameter { Value = OldVersion },
                new NpgsqlParameter { Value = OldState() },
            },
        });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO sync_projection (category, built_at) VALUES ($1, clock_timestamp())") { Parameters = { new NpgsqlParameter { Value = OldCategory } } });
        _ = await batch.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> CountAsync(NpgsqlDataSource db, string sql, string category)
    {
        await using var command = db.CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter { Value = category });
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task A_database_with_the_old_row_of_entries_has_the_counts_before_its_first_command_and_the_close_warns_the_same()
    {
        // [SCENARIO] #867 upgrade: the kernel folds a category from the log on first use only when sync_projection does not
        // list it or marks it for a refold (PostgresKernel's PendingBuild, ADR 0015 item 4, ADR 0022 item 4). A database of
        // the previous release lists bank.open-entries as built, so under that name the counts would never be folded, and
        // reading the row of entries as counts throws in the close and in every command that opens or clears an entry. So
        // the counts have a category name of their own: the kernel folds it before the first command, and drops the old
        // category and its rows, which no module registers any more. No schema migration and no manual step.
        Assert.True(BankOpenEntries.Category != OldCategory, $"The counts are kept under {OldCategory}, which a database of the previous release lists as built: the kernel would not fold them, and the close and every bank-entry command would fail to read its row of entries as counts. Give them a category name of their own.");
        var database = await postgres.CreateDatabaseAsync();
        string written;
        await using (var before = await KernelAsync(database))
        {
            await OkAsync(before, History());
            written = Rows(await before.StreamsAsync(Ct));
        }

        await using var db = NpgsqlDataSource.Create(database);
        await WriteAsThePreviousReleaseAsync(db);

        await using var after = await KernelAsync(database);
        var preview = await after.SimulateAsync(P, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct);

        // A1, A2 and A3 are November's, the first on 10 Nov.
        Assert.Equal(Json(new[] { Warning(Lhv, 3, Nov10) }), Json(ClosedWarnings(preview)));
        var streams = await after.StreamsAsync(Ct);
        Assert.Equal([(Lhv, Nov10, 2), (Lhv, Nov12, 1), (Lhv, Dec1, 1)], OpenSet(streams));
        Assert.Equal(written, Rows(streams));
        Assert.Equal(
            (0L, 0L, 1L),
            (await CountAsync(db, "SELECT count(*) FROM stream WHERE category = $1", OldCategory),
                await CountAsync(db, "SELECT count(*) FROM sync_projection WHERE category = $1", OldCategory),
                await CountAsync(db, "SELECT count(*) FROM sync_projection WHERE category = $1", BankOpenEntries.Category)));

        // The next commands go on from the folded counts.
        await OkAsync(after, Post(EntryId("A", 2), To(FinancialIncome)));
        Assert.Equal([(Lhv, Nov10, 1), (Lhv, Nov12, 1), (Lhv, Dec1, 1)], OpenSet(await after.StreamsAsync(Ct)));
        Assert.Equal(Json(new[] { Warning(Lhv, 2, Nov10) }), Json(ClosedWarnings(await OkAsync(after, new ClosePeriod(Id(), Nov1)))));
    }

    // ---- parallel commands on one date ----------------------------------------------------------------------------------

    /// <summary>Runs the commands at the same time, in turn on the two app servers; each must commit.</summary>
    private static async Task InParallelAsync(PostgresKernel first, PostgresKernel second, IReadOnlyList<Command> commands)
    {
        using var barrier = new Barrier(commands.Count);
        var results = await Task.WhenAll(commands.Select((command, i) => Task.Run(
            () =>
            {
                barrier.SignalAndWait(Ct);
                return (i % 2 == 0 ? first : second).ExecuteAsync(P, CommandPlan.Of(command), Ct);
            },
            Ct)));
        Assert.All(results, r => Assert.True(r.Committed && r.Succeeded, Json(r.Errors)));
    }

    [Fact]
    public async Task Entries_of_one_date_cleared_and_reopened_at_the_same_time_on_two_servers_each_move_its_count_by_one()
    {
        // [INVARIANT] #867, no lost or repeated update: twelve entries on 10 Nov, eight posted at the same time on two app
        // servers, then four of those reversed while two more are posted. Every command folds into the company's one row, and
        // some are decided again after another commits; each still moves the count once, and a replay gives the same row.
        var database = await postgres.CreateDatabaseAsync();
        await using var first = await KernelAsync(database);
        await using var second = await KernelAsync(database);
        await OkAsync(first, NewCompany(), ApplyPack(), NewLhv(), Statement("A", 0m, [.. Enumerable.Range(1, 12).Select(i => Credit(i, bankRef: $"A{i}"))]));
        Assert.Equal([(Lhv, Nov10, 12)], OpenSet(await first.StreamsAsync(Ct)));

        await InParallelAsync(first, second, [.. Enumerable.Range(1, 8).Select(i => (Command)Post(EntryId("A", i), To(FinancialIncome)))]);
        Assert.Equal([(Lhv, Nov10, 4)], OpenSet(await first.StreamsAsync(Ct)));

        await InParallelAsync(first, second, [.. Enumerable.Range(1, 4).Select(i => (Command)Reverse(EntryId("A", i), Nov30)), .. Enumerable.Range(9, 2).Select(i => (Command)Post(EntryId("A", i), To(FinancialIncome)))]);

        var streams = await second.StreamsAsync(Ct);
        Assert.Equal([(Lhv, Nov10, 6)], OpenSet(streams));
        Assert.Equal(12 + 8 + 6, streams[BankOpenEntries.Row(Company)].Version);
        Assert.Equal(Rows(streams), Rows(await second.ReplayAsync(Ct)));
    }
}
