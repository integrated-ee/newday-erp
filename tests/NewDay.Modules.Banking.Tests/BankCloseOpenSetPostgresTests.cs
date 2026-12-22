using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Payments;
using static NewDay.Modules.Banking.Tests.BankOpenSetKit;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// #773, the bank half, on PostgreSQL (Testcontainers; needs Docker): an entry that enters or leaves the open set between
/// the close's phases makes the close rerun with it; the open-set rows (<see cref="BankOpenEntries"/>, ADR 0045) are
/// written in the commit, rebuilt identically by <c>RebuildProjectionsAsync</c> and replay, and built before the first
/// command in a database written without them; both kernels give the same warning, rows and entry reads; and a month
/// with many cleared entries closes under a small footprint limit (today the close reads every entry of the month).
/// </summary>
public sealed class BankCloseOpenSetPostgresTests(BankPostgres postgres) : IClassFixture<BankPostgres>
{
    private static async Task<ExecutionResult> OkAsync(IKernel kernel, params Command[] commands)
    {
        ExecutionResult? last = null;
        foreach (var command in commands)
        {
            last = await kernel.ExecuteAsync(P, CommandPlan.Of(command), Ct);
            Assert.True(last.Committed && last.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(last.Errors)}");
        }

        return last!;
    }

    /// <summary>Company, pack, LHV, C, D, V, SI-1, SI-2, PM-1 and S1, then L1 matched (PR-1), L3 linked to PM-1 and L4 posted: only L2 (12 Nov) is open.</summary>
    private static Command[] OnlyL2Open() =>
    [
        NewCompany(), ApplyPack(), NewLhv(), NewCustomer(), NewCustomer(CustomerD, CustomerDName), NewVendor(),
        Si1(), Si2(), Pay(1000.00m), S1(),
        BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")),
        new MatchBankEntryToPayment(Id(), E3, "PM-1"),
        Post(E4, To(FinancialCosts)),
    ];

    private static async Task<PostgresKernel> KernelAsync(string database, PostgresKernelOptions? options = null) =>
        await PostgresKernel.CreateAsync(database, AllModules(), options ?? new PostgresKernelOptions(), Ct);

    // ---- concurrency: the open set is in the close's read set -------------------------------------------------------

    public enum Between
    {
        Nothing,
        UnmatchL1,
        ReverseL4Posting,
        ImportEntryOn5Nov,
        PostL2,
    }

    [Theory]
    [InlineData(Between.Nothing)]
    [InlineData(Between.UnmatchL1)]
    [InlineData(Between.ReverseL4Posting)]
    [InlineData(Between.ImportEntryOn5Nov)]
    [InlineData(Between.PostL2)]
    public async Task An_entry_that_enters_or_leaves_the_open_set_between_the_phases_makes_the_close_rerun_with_it(Between change)
    {
        // [SCENARIO] BW70/BW71 under concurrency (period-close PC9): only L2 is open; between the close's phases another
        // app server unmatches L1, reverses L4's posting (dated 1 Dec), imports an entry booked 5 Nov or posts L2. The
        // close reruns and records the warning as it stands after the change; without a change it does not rerun.
        var database = await postgres.CreateDatabaseAsync();
        await using var other = await KernelAsync(database);
        await OkAsync(other, OnlyL2Open());
        var close = new ClosePeriod(Id(), Nov1);
        var attempts = new List<int>();
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId != close.CommandId)
                {
                    return;
                }

                attempts.Add(attempt);
                if (attempt == 0 && change != Between.Nothing)
                {
                    Command command = change switch
                    {
                        Between.UnmatchL1 => new UnmatchBankEntry(Id(), E1),
                        Between.ReverseL4Posting => Reverse(E4, Dec1),
                        Between.ImportEntryOn5Nov => Statement(S2Id, 555.50m, Credit(7.00m, bankRef: "B1", date: Nov5, iban: null)),
                        _ => Post(E2, To(FinancialIncome)),
                    };
                    var result = await other.ExecuteAsync(P, CommandPlan.Of(command), ct);
                    Assert.True(result.Committed, Json(result.Errors));
                }
            },
        };
        await using var kernel = await KernelAsync(database, new PostgresKernelOptions { Hooks = hooks });
        var reruns = kernel.Reruns;

        var closed = await kernel.ExecuteAsync(P, CommandPlan.Of(close), Ct);

        Assert.True(closed.Committed && closed.Succeeded, Json(closed.Errors));
        Assert.Equal(0, attempts[0]);
        TypedError[] expected = change switch
        {
            Between.Nothing => [Warning(Lhv, 1, Nov12)],
            Between.UnmatchL1 => [Warning(Lhv, 2, Nov10)],
            Between.ReverseL4Posting => [Warning(Lhv, 2, Nov12)],
            Between.ImportEntryOn5Nov => [Warning(Lhv, 2, Nov5)],
            _ => [],
        };
        Assert.Equal(Json(expected.Length == 0 ? null : expected), Json(ClosedWarnings(closed)));
        if (change == Between.Nothing)
        {
            Assert.Equal(reruns, kernel.Reruns);
        }
        else
        {
            Assert.True(kernel.Reruns > reruns, "The open set changed between the phases, so the close must be decided again.");
        }
    }

    // ---- the open-set rows: commit, rebuild, replay, deployment -------------------------------------------------------

    /// <summary><see cref="OnlyL2Open"/>, then L1 unmatched, L4's posting reversed, a voided statement and a December entry: L1, L2, L4 and the December one open.</summary>
    private static Command[] History() =>
    [
        .. OnlyL2Open(),
        new UnmatchBankEntry(Id(), E1),
        Reverse(E4, Dec1),
        Statement("VOID-1", 0m, Credit(5.00m, bankRef: "V1"), Debit(1.00m, bankRef: "V2")),
        new VoidBankStatement(Id(), Lhv, "VOID-1", "wrong file"),
        new ImportBankStatement(Id(), Lhv, LhvIban, "DEC-1", Dec1, new DateOnly(2026, 12, 31), Eur, 0m, 7.00m, [Credit(7.00m, bankRef: "D1", date: Dec1)]),
    ];

    private static readonly TypedError[] HistoryWarnings = [Warning(Lhv, 3, Nov10)];

    [Fact]
    public async Task The_open_set_rows_the_commits_wrote_are_what_a_rebuild_and_a_replay_give()
    {
        // [INVARIANT] ADR 0045 / period-close PC83 for the bank open set: RebuildProjectionsAsync and replay give every row
        // identical (key, version, content) to what the commits wrote.
        await using var kernel = await KernelAsync(await postgres.CreateDatabaseAsync());
        await OkAsync(kernel, History());
        var written = Rows(await kernel.StreamsAsync(Ct));
        Assert.Contains("\"" + BankOpenEntries.Category + "/", written, StringComparison.Ordinal);

        _ = await kernel.RebuildProjectionsAsync(Ct);

        Assert.Equal(written, Rows(await kernel.StreamsAsync(Ct)));
        Assert.Equal(written, Rows(await kernel.ReplayAsync(Ct)));
        var close = await kernel.SimulateAsync(P, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct);
        Assert.Equal(Json(HistoryWarnings), Json(ClosedWarnings(close)));
    }

    public enum Written
    {
        /// <summary>The rows are missing and <c>sync_projection</c> does not list the category (the previous version never folded it).</summary>
        NotListed,

        /// <summary>The rows are missing and the category is listed but marked for a refold.</summary>
        MarkedForRefold,
    }

    [Theory]
    [InlineData(Written.NotListed)]
    [InlineData(Written.MarkedForRefold)]
    public async Task A_database_written_without_the_open_set_gets_it_before_its_first_command_and_the_close_sees_every_open_entry(Written lacking)
    {
        // [SCENARIO] Deployment (period-close decision 21, PC83): a database written by the previous version has no
        // open-set rows. Started with the new modules, the kernel builds them before its first command, identical to what
        // the commits wrote, and the close of November warns about the same three entries.
        var database = await postgres.CreateDatabaseAsync();
        string written;
        await using (var before = await KernelAsync(database))
        {
            await OkAsync(before, History());
            written = Rows(await before.StreamsAsync(Ct));
        }

        Assert.Contains("\"" + BankOpenEntries.Category + "/", written, StringComparison.Ordinal);
        string[] categories = [BankOpenEntries.Category];
        await using (var db = NpgsqlDataSource.Create(database))
        {
            await using var remove = db.CreateCommand("DELETE FROM stream WHERE category = ANY($1)");
            remove.Parameters.Add(new NpgsqlParameter { Value = categories });
            _ = await remove.ExecuteNonQueryAsync(Ct);
            await using var mark = db.CreateCommand(lacking == Written.NotListed
                ? "DELETE FROM sync_projection WHERE category = ANY($1)"
                : "INSERT INTO sync_projection (category, built_at) SELECT unnest($1::text[]), '-infinity' ON CONFLICT (category) DO UPDATE SET built_at = '-infinity'");
            mark.Parameters.Add(new NpgsqlParameter { Value = categories });
            _ = await mark.ExecuteNonQueryAsync(Ct);
        }

        await using var after = await KernelAsync(database);
        var preview = await after.SimulateAsync(P, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct);

        Assert.Equal(written, Rows(await after.StreamsAsync(Ct)));
        Assert.Equal(Json(HistoryWarnings), Json(ClosedWarnings(preview)));
        Assert.Equal(Json(HistoryWarnings), Json(ClosedWarnings(await OkAsync(after, new ClosePeriod(Id(), Nov1)))));
    }

    [Fact]
    public async Task Postgres_and_in_memory_give_the_same_warning_open_set_and_entry_reads()
    {
        // [INVARIANT] Both kernels: the same history gives the same close warning, the same open-set rows (key, version,
        // content) and the same bank streams read by the close.
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        await OkAsync(memory, History());
        await using var pg = await KernelAsync(await postgres.CreateDatabaseAsync());
        await OkAsync(pg, History());

        var inMemory = memory.Simulate(P, CommandPlan.Of(new ClosePeriod(Id(), Nov1)));
        var onPostgres = await pg.SimulateAsync(P, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct);

        Assert.Equal(Json(HistoryWarnings), Json(ClosedWarnings(inMemory)));
        Assert.Equal(Json(ClosedWarnings(inMemory)), Json(ClosedWarnings(onPostgres)));
        static string[] BankReads(ExecutionResult r) => [.. Reads(r).Where(s => s.Category.StartsWith("bank.", StringComparison.Ordinal)).Select(s => s.ToString()).Order(StringComparer.Ordinal)];
        Assert.Equal(BankReads(inMemory), BankReads(onPostgres));
        var rows = Rows(memory.Streams());
        Assert.Contains("\"" + BankOpenEntries.Category + "/", rows, StringComparison.Ordinal);
        Assert.Equal(rows, Rows(await pg.StreamsAsync(Ct)));
    }

    // ---- the footprint ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_month_with_hundreds_of_cleared_entries_closes_under_a_small_footprint_limit()
    {
        // [SCENARIO] #773 (bank.md "Known limits": a month of more than about 4,900 entries is refused): two open entries,
        // a statement of 500 lines voided and 40 entries posted, all booked in November. A kernel limited to 150 names
        // previews and commits the close of November with the one warning; today it reads all 542 entries and is refused
        // kernel.plan-too-large.
        var database = await postgres.CreateDatabaseAsync();
        await using (var kernel = await KernelAsync(database))
        {
            await OkAsync(kernel, NewCompany(), ApplyPack(), NewLhv());
            await OkAsync(kernel, Statement("OPEN", 0m, Credit(5.00m, bankRef: "O1", date: Nov5, iban: null), Credit(7.00m, bankRef: "O2", date: Nov12, iban: null)));
            await OkAsync(kernel, Statement("VOIDED", 1000.00m, Fees("V", 500)), new VoidBankStatement(Id(), Lhv, "VOIDED", "wrong file"));
            await OkAsync(kernel, Statement("POSTED", 1000.00m, Fees("P", 40)));
            await OkAsync(kernel, [.. Enumerable.Range(1, 40).Select(i => (Command)Post(EntryId("POSTED", i), To(FinancialCosts)))]);
        }

        await using var limited = await KernelAsync(database, new PostgresKernelOptions { MaxPlanFootprint = 150 });
        var preview = await limited.SimulateAsync(P, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct);
        Assert.True(preview.Succeeded, $"The preview must not be refused: {Json(preview.Errors)}");
        Assert.Equal(Json(new[] { Warning(Lhv, 2, Nov5) }), Json(ClosedWarnings(preview)));
        Assert.True(Names(preview, Company).Count <= 150);

        var closed = await OkAsync(limited, new ClosePeriod(Id(), Nov1));

        Assert.Equal(Json(new[] { Warning(Lhv, 2, Nov5) }), Json(ClosedWarnings(closed)));
    }
}
