using System.Text.Json;
using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using static NewDay.Modules.Banking.Tests.BankOpenSetKit;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// #867 review, in memory: an entry the row never counted (imported by an app server of the previous release), cleared
/// where its bank account already has a count for its date. <see cref="BankOpenCountsTests"/> covers a row without one.
/// </summary>
public sealed class BankOpenCountsEdgeTests
{
    private const string Seb = "SEB";

    public enum WayOut
    {
        Match,
        Post,
        Void,
    }

    [Theory]
    [InlineData(WayOut.Match, 1)]
    [InlineData(WayOut.Post, 1)]
    [InlineData(WayOut.Void, 1)]
    [InlineData(WayOut.Match, 2)]
    [InlineData(WayOut.Post, 2)]
    [InlineData(WayOut.Void, 2)]
    public void An_entry_the_row_never_counted_takes_one_off_the_count_its_bank_account_has_for_its_date(WayOut way, int held)
    {
        // [SCENARIO] #867 decision 3: the row holds `held` other open entries of the entry's own bank account and date, and
        // not the entry. Counts do not tell entries apart, so clearing the entry takes one off theirs. At one the date leaves
        // the row: the close no longer warns about the entry still open on it, until RebuildProjectionsAsync folds the row
        // again (BankOpenCountsEdgePostgresTests). No count goes below one; the bank account's other date and the other bank
        // account keep their counts.
        var kernel = WithS1();
        var (entryId, command) = way switch
        {
            WayOut.Match => (E1, (Command)BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1"))),
            WayOut.Post => (E4, Post(E4, To(FinancialCosts))),
            _ => (E1, new VoidBankStatement(Id(), Lhv, S1Id, "wrong file")),
        };
        var stream = BankStreams.Entry(Company, entryId);
        var before = Entry(kernel, entryId);
        Given(kernel, P, command);
        var (cleared, after) = (kernel.Log.Last(r => r.Stream == stream).Event, Entry(kernel, entryId));
        Assert.Equal(BankEntryStatus.Open, before.Status);
        Assert.NotEqual(BankEntryStatus.Open, after.Status);

        var (row, fold) = Assert.Single(kernel.Catalog.SyncProjectionsOf(stream, cleared, before, after), r => r.Row.Category == BankOpenEntries.Category);
        Assert.Equal(BankOpenEntries.Row(Company), row);
        var date = before.Entry.BookingDate;
        BankOpenCount[] others = [new(Lhv, Nov12, 2), new(Seb, date, 1)];
        BankOpenCount[] expected = held == 1 ? others : [new(Lhv, date, held - 1), .. others];

        var folded = Assert.IsType<BankOpenCountsRow>(fold(new BankOpenCountsRow(Sorted([new(Lhv, date, held), .. others])))).Counts;

        Assert.Equal(Sorted(expected), folded);
    }

    private static BankOpenCount[] Sorted(IEnumerable<BankOpenCount> counts) =>
        [.. counts.OrderBy(c => c.BankAccount, StringComparer.Ordinal).ThenBy(c => c.BookingDate)];
}

/// <summary>
/// #867 review on PostgreSQL (Testcontainers; needs Docker), where the fold's states before and after come from the
/// stored JSON:
/// <list type="bullet">
/// <item>the upgrade of a database whose two companies each have a row of entries;</item>
/// <item>a history that voids duplicates and imports an entry again on another date;</item>
/// <item>counts an app server of the previous release left too low or too high, which stay wrong until
/// <c>RebuildProjectionsAsync</c> folds the row again.</item>
/// </list>
/// </summary>
public sealed class BankOpenCountsEdgePostgresTests(BankPostgres postgres) : IClassFixture<BankPostgres>
{
    /// <summary>The category the previous release (#773, PR #864) keeps its row of open entries in.</summary>
    private const string OldCategory = "bank.open-entries";

    private static readonly CommandContext Other = P with { Company = new CompanyId(new Guid("00000000-0000-4000-8000-000000008671")) };

    private static async Task<PostgresKernel> KernelAsync(string database) =>
        await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);

    private static async Task OkAsync(PostgresKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        }
    }

    private static Guid OtherEntry(string statementId, int line) => BankEntries.Id(Tenant, Other.Company, Lhv, statementId, line);

    private static IReadOnlyList<BankOpenCount> CountsOf(IReadOnlyDictionary<StreamId, StreamSnapshot> streams, CompanyId company) =>
        (streams.GetValueOrDefault(BankOpenEntries.Row(company)).State as BankOpenCountsRow)?.Counts ?? [];

    private static async Task<BankEntryState> EntryAsync(PostgresKernel kernel, Guid entryId) =>
        (await kernel.StateAsync<BankEntryState>(BankStreams.Entry(Company, entryId), Ct))!;

    /// <summary>The bank warnings the close of November gives for the company of P (none: empty).</summary>
    private static async Task<TypedError[]> CloseWarningsAsync(PostgresKernel kernel) =>
        ClosedWarnings(await kernel.SimulateAsync(P, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct)) ?? [];

    private static async Task<long> CountAsync(NpgsqlDataSource db, string sql, string category)
    {
        await using var command = db.CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter { Value = category });
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    // ---- upgrade from the rows of entries of two companies --------------------------------------------------------------

    /// <summary>A row of entries as PR #864 stored it: the open entries of LHV, in ordinal order of the id.</summary>
    private static string OldState(params (Guid EntryId, DateOnly BookingDate)[] open) => JsonSerializer.Serialize(new
    {
        entries = open.OrderBy(e => e.EntryId.ToString("D"), StringComparer.Ordinal).Select(e => new { entryId = e.EntryId, bankAccount = Lhv, bookingDate = Day(e.BookingDate) }),
    });

    /// <summary>
    /// Makes the database one the previous release wrote: no row and no record of the counts, and the given rows of
    /// entries, which <c>sync_projection</c> lists as built.
    /// </summary>
    private static async Task WriteAsThePreviousReleaseAsync(NpgsqlDataSource db, params (CompanyId Company, long Version, string State)[] rows)
    {
        await using var batch = db.CreateBatch();
        foreach (var sql in new[] { "DELETE FROM stream WHERE category = $1", "DELETE FROM sync_projection WHERE category = $1" })
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand(sql) { Parameters = { new NpgsqlParameter { Value = BankOpenEntries.Category } } });
        }

        foreach (var (company, version, state) in rows)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO stream (category, key, version, state) VALUES ($1, $2, $3, $4::jsonb)")
            {
                Parameters =
                {
                    new NpgsqlParameter { Value = OldCategory },
                    new NpgsqlParameter { Value = company.Value.ToString("D") },
                    new NpgsqlParameter { Value = version },
                    new NpgsqlParameter { Value = state },
                },
            });
        }

        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO sync_projection (category, built_at) VALUES ($1, clock_timestamp())") { Parameters = { new NpgsqlParameter { Value = OldCategory } } });
        _ = await batch.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task A_database_with_rows_of_entries_of_two_companies_has_each_company_s_counts_and_no_old_row_left()
    {
        // [SCENARIO] #867 upgrade with a second company that has its own row of entries: before the first command each
        // company's counts are folded from its own entries, both rows of entries go with the old category, each company's
        // close warns about its own entries, and a command of one company moves only its own counts.
        var database = await postgres.CreateDatabaseAsync();
        string written;
        await using (var before = await KernelAsync(database))
        {
            await OkAsync(before, P, NewCompany(), ApplyPack(), NewLhv(), Statement("A", 0m, Credit(1.00m, bankRef: "A1"), Credit(2.00m, bankRef: "A2"), Credit(3.00m, bankRef: "A3", date: Nov12)));
            await OkAsync(
                before,
                Other,
                NewCompany() with { CompanyId = Other.Company.Value },
                ApplyPack(),
                NewLhv(),
                Statement("A", 0m, Credit(1.00m, bankRef: "A1", date: Nov5), Credit(4.00m, bankRef: "A2", date: Nov5), Debit(2.00m, bankRef: "A3")),
                Post(OtherEntry("A", 3), To(FinancialCosts)));
            written = Rows(await before.StreamsAsync(Ct));
        }

        await using var db = NpgsqlDataSource.Create(database);
        await WriteAsThePreviousReleaseAsync(
            db,
            (Company, 3, OldState((EntryId("A", 1), Nov10), (EntryId("A", 2), Nov10), (EntryId("A", 3), Nov12))),
            (Other.Company, 4, OldState((OtherEntry("A", 1), Nov5), (OtherEntry("A", 2), Nov5))));

        await using var after = await KernelAsync(database);
        var streams = await after.StreamsAsync(Ct);

        Assert.Equal([new BankOpenCount(Lhv, Nov10, 2), new BankOpenCount(Lhv, Nov12, 1)], CountsOf(streams, Company));
        Assert.Equal([new BankOpenCount(Lhv, Nov5, 2)], CountsOf(streams, Other.Company));
        Assert.Equal(written, Rows(streams));
        Assert.Equal(
            (0L, 0L, 1L),
            (await CountAsync(db, "SELECT count(*) FROM stream WHERE category = $1", OldCategory),
                await CountAsync(db, "SELECT count(*) FROM sync_projection WHERE category = $1", OldCategory),
                await CountAsync(db, "SELECT count(*) FROM sync_projection WHERE category = $1", BankOpenEntries.Category)));
        Assert.Equal(Json(new[] { Warning(Lhv, 3, Nov10) }), Json(await SlotAsync(after, P, Nov1, Nov30)));
        Assert.Equal(Json(new[] { Warning(Lhv, 2, Nov5) }), Json(await SlotAsync(after, Other, Nov1, Nov30)));

        await OkAsync(after, Other, Post(OtherEntry("A", 1), To(FinancialIncome)));

        streams = await after.StreamsAsync(Ct);
        Assert.Equal([new BankOpenCount(Lhv, Nov5, 1)], CountsOf(streams, Other.Company));
        Assert.Equal([new BankOpenCount(Lhv, Nov10, 2), new BankOpenCount(Lhv, Nov12, 1)], CountsOf(streams, Company));
    }

    // ---- duplicates voided and an entry imported again on another date ------------------------------------------------

    /// <summary>How many events of the log opened or cleared an entry, and how many voided a duplicate (which was never open).</summary>
    private static (int Moves, int VoidedDuplicates) Moves(IEnumerable<RecordedEvent> log)
    {
        var status = new Dictionary<Guid, BankEntryStatus>();
        var (moves, voidedDuplicates) = (0, 0);
        foreach (var recorded in log)
        {
            (Guid Id, BankEntryStatus Status)? now = recorded.Event switch
            {
                BankEntryImported e => (e.EntryId, e.DuplicateOf is null ? BankEntryStatus.Open : BankEntryStatus.Duplicate),
                BankEntryMatched e => (e.EntryId, BankEntryStatus.Matched),
                BankEntryUnmatched e => (e.EntryId, BankEntryStatus.Open),
                BankEntryPostedToAccount e => (e.EntryId, BankEntryStatus.Posted),
                BankEntryPostingReversed e => (e.EntryId, BankEntryStatus.Open),
                BankEntryVoided e => (e.EntryId, BankEntryStatus.Void),
                _ => null,
            };
            if (now is not { } change)
            {
                continue;
            }

            BankEntryStatus? was = status.TryGetValue(change.Id, out var known) ? known : null;
            status[change.Id] = change.Status;
            moves += (was == BankEntryStatus.Open) != (change.Status == BankEntryStatus.Open) ? 1 : 0;
            voidedDuplicates += (was, change.Status) == (BankEntryStatus.Duplicate, BankEntryStatus.Void) ? 1 : 0;
        }

        return (moves, voidedDuplicates);
    }

    [Fact]
    public async Task Voided_duplicates_take_nothing_off_and_an_entry_imported_again_on_another_date_moves_its_count()
    {
        // [SCENARIO] #867, BankOpenCountsTests' duplicate and re-import scenarios as one history on PostgreSQL. MIX repeats
        // DUP-A's Z1 (a duplicate, never counted) next to two new entries; voiding MIX takes the two off and nothing for the
        // duplicate. DUP-B, only a duplicate, is imported and voided. MOVE is voided and imported again with its line on 20 Nov.
        // The counts are the full scan's, the version moved once per entry that opened or cleared plus at most once per voided
        // duplicate, the close warns as the full scan does, and a replay gives the same row.
        var database = await postgres.CreateDatabaseAsync();
        await using var kernel = await KernelAsync(database);
        async Task<(string BankAccount, DateOnly BookingDate, int Count)[]> CountsAsync() => OpenSet(await kernel.StreamsAsync(Ct));

        await OkAsync(
            kernel,
            P,
            NewCompany(),
            ApplyPack(),
            NewLhv(),
            Statement("DUP-A", 0m, Credit(3.00m, bankRef: "Z1")),
            Statement("MIX", 3.00m, Credit(3.00m, bankRef: "Z1"), Credit(4.00m, bankRef: "M1"), Credit(5.00m, bankRef: "M2", date: Nov11)));
        Assert.Equal(BankEntryStatus.Duplicate, (await EntryAsync(kernel, EntryId("MIX", 1))).Status);
        Assert.Equal([(Lhv, Nov10, 2), (Lhv, Nov11, 1)], await CountsAsync());

        await OkAsync(kernel, P, new VoidBankStatement(Id(), Lhv, "MIX", "wrong file"));
        Assert.Equal(BankEntryStatus.Void, (await EntryAsync(kernel, EntryId("MIX", 1))).Status);
        Assert.Equal([(Lhv, Nov10, 1)], await CountsAsync());

        await OkAsync(kernel, P, Statement("DUP-B", 3.00m, Credit(3.00m, bankRef: "Z1")), new VoidBankStatement(Id(), Lhv, "DUP-B", "wrong file"));
        Assert.Equal([(Lhv, Nov10, 1)], await CountsAsync());

        await OkAsync(kernel, P, Statement("MOVE", 3.00m, Credit(2.00m, bankRef: "V1")), new VoidBankStatement(Id(), Lhv, "MOVE", "wrong booking date"));
        Assert.Equal([(Lhv, Nov10, 1)], await CountsAsync());

        await OkAsync(kernel, P, Statement("MOVE", 3.00m, Credit(2.00m, bankRef: "V1", date: Nov20)));
        var moved = await EntryAsync(kernel, EntryId("MOVE", 1));
        Assert.Equal((BankEntryStatus.Open, Nov20), (moved.Status, moved.Entry.BookingDate));
        Assert.Equal([(Lhv, Nov10, 1), (Lhv, Nov20, 1)], await CountsAsync());

        var log = await kernel.ReadLogAsync(Ct);
        var oracle = Fold(log);
        var streams = await kernel.StreamsAsync(Ct);
        Assert.Equal(OpenOf(oracle.Values), OpenSet(streams));
        var (moves, voidedDuplicates) = Moves(log);
        Assert.Equal((8, 2), (moves, voidedDuplicates));
        var version = streams[BankOpenEntries.Row(Company)].Version;
        Assert.True(version >= moves && version <= moves + voidedDuplicates, $"The row is at version {version} after {moves} events that opened or cleared an entry and {voidedDuplicates} voided duplicates.");
        Assert.Equal(Json(Expected(oracle.Values, Nov1, Nov30)), Json(await CloseWarningsAsync(kernel)));
        Assert.Equal(Rows(streams), Rows(await kernel.ReplayAsync(Ct)));
    }

    // ---- counts an app server of the previous release left wrong -----------------------------------------------------

    /// <summary>
    /// Writes the company's open-set row as an app server of the previous release leaves it, which commits without writing
    /// the counts: <paramref name="counts"/>, at the version the row has.
    /// </summary>
    private static async Task WriteCountsAsync(NpgsqlDataSource db, params BankOpenCount[] counts)
    {
        var row = BankOpenEntries.Row(Company);
        await using var command = db.CreateCommand("UPDATE stream SET state = $1::jsonb WHERE category = $2 AND key = $3");
        command.Parameters.Add(new NpgsqlParameter { Value = KernelJson.Serialize(new BankOpenCountsRow(counts)) });
        command.Parameters.Add(new NpgsqlParameter { Value = row.Category });
        command.Parameters.Add(new NpgsqlParameter { Value = row.Key });
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    public async Task Counts_an_old_server_left_too_low_or_too_high_stay_so_until_a_rebuild()
    {
        // [SCENARIO] #867 decision 3, during a rolling deploy (#826). A1 imported by an app server of the previous release is
        // not counted: the row counts only A2 on 10 Nov. Clearing A1 here takes A2's count, so the close no longer warns
        // although A2 is open: too low, also after the uncounted entry is cleared. A2 cleared by the old server is not taken
        // off, so the close warns about an entry that is not open: too high. Each time RebuildProjectionsAsync folds the row
        // from the log and the close warns as the entries are.
        var database = await postgres.CreateDatabaseAsync();
        await using var kernel = await KernelAsync(database);
        await using var db = NpgsqlDataSource.Create(database);
        await OkAsync(kernel, P, NewCompany(), ApplyPack(), NewLhv(), Statement("A", 0m, Credit(1.00m, bankRef: "A1"), Credit(2.00m, bankRef: "A2")));
        Assert.Equal([(Lhv, Nov10, 2)], OpenSet(await kernel.StreamsAsync(Ct)));

        await WriteCountsAsync(db, new BankOpenCount(Lhv, Nov10, 1));
        await OkAsync(kernel, P, Post(EntryId("A", 1), To(FinancialIncome)));

        Assert.Equal(BankEntryStatus.Open, (await EntryAsync(kernel, EntryId("A", 2))).Status);
        Assert.Empty(OpenSet(await kernel.StreamsAsync(Ct)));
        Assert.Empty(await CloseWarningsAsync(kernel));

        _ = await kernel.RebuildProjectionsAsync(Ct);

        Assert.Equal([(Lhv, Nov10, 1)], OpenSet(await kernel.StreamsAsync(Ct)));
        Assert.Equal(Json(new[] { Warning(Lhv, 1, Nov10) }), Json(await CloseWarningsAsync(kernel)));

        await OkAsync(kernel, P, Post(EntryId("A", 2), To(FinancialIncome)));
        await WriteCountsAsync(db, new BankOpenCount(Lhv, Nov10, 1));

        Assert.Equal(Json(new[] { Warning(Lhv, 1, Nov10) }), Json(await CloseWarningsAsync(kernel)));

        _ = await kernel.RebuildProjectionsAsync(Ct);

        Assert.Empty(OpenSet(await kernel.StreamsAsync(Ct)));
        Assert.Empty(await CloseWarningsAsync(kernel));
    }
}
