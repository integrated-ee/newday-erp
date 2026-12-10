using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.Balances;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/balance-projection.md (#303) on both kernels: the projection's rows (BP1–BP10), the balance reads that
/// total from it (BP11–BP14), G/L detail paging (BP30) and corrections and periods (BP50–BP54). Every expected value is
/// the sum of journal lines from <see cref="BalanceBooks"/>, never the kernel's own answer.
/// </summary>
public abstract class BalanceProjectionScenarios(Func<TimeProvider, IKernelFactory> factoryOf)
{
    private const string Bank = "1000";
    private const string Receivables = "1200";
    private const string Revenue = "3000";
    private const string Other = "3100";

    private static Guid Id() => Guid.NewGuid();

    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    private static DateOnly M(int year, int month) => new(year, month, 1);

    private Task<BalanceWorld> StartAsync() => BalanceWorld.StartAsync(factoryOf);

    // ---- 1. The projection's rows ------------------------------------------------------------------------------

    [Fact]
    public async Task BP1_a_posting_writes_one_row_per_account_and_month_readable_right_after_its_commit()
    {
        // [SCENARIO] BP1: a posting of 15 Mar 2026, 1000 +100.00 / 3000 −100.00, gives the rows (1000, March, debit
        // 100.00) and (3000, March, credit 100.00) in the same commit: the read after ExecuteAsync returns sees them.
        await using var world = await StartAsync();

        await world.GivenAsync(Post(D(2026, 3, 15), "E1", Bank, Revenue, 100.00m));

        AssertRows([Row(Bank, M(2026, 3), 100.00m, 0m), Row(Revenue, M(2026, 3), 0m, 100.00m)], await world.RowsAsync());
    }

    [Fact]
    public async Task BP2_lines_with_one_key_add_up_with_debit_and_credit_kept_apart_and_dimension_sets_stay_apart()
    {
        // [SCENARIO] BP2: within March, 1000 gets +50 SALES, −20 SALES, +30 ADMIN, +5 (no dimension) and +7 SALES/P1 in one
        // entry, then +10 SALES in another. The rows: none 5/0; ADMIN 30/0; SALES 60/20 (a credit line is not netted
        // into the debit: net 40 but debit 60); SALES/P1 7/0 (global dimension 2 is part of the key). 3000: 0/82.
        await using var world = await StartAsync();

        await world.GivenAsync(
            Post(E(D(2026, 3, 4), "E1", L(Bank, 50m, "SALES"), L(Bank, -20m, "SALES"), L(Bank, 30m, "ADMIN"), L(Bank, 5m), L(Bank, 7m, "SALES", "P1"), L(Revenue, -72m))),
            Post(E(D(2026, 3, 25), "E2", L(Bank, 10m, "SALES"), L(Revenue, -10m))));

        AssertRows(
            [
                Row(Bank, M(2026, 3), 5m, 0m),
                Row(Bank, M(2026, 3), 30m, 0m, "ADMIN"),
                Row(Bank, M(2026, 3), 60m, 20m, "SALES"),
                Row(Bank, M(2026, 3), 7m, 0m, "SALES", "P1"),
                Row(Revenue, M(2026, 3), 0m, 82m),
            ],
            await world.RowsAsync());
        // Slot 1 SALES alone matches SALES with any slot 2; SALES and P1 together only the SALES/P1 row.
        AssertRows(
            [Row(Bank, M(2026, 3), 60m, 20m, "SALES"), Row(Bank, M(2026, 3), 7m, 0m, "SALES", "P1")],
            await world.RowsAsync(new PeriodBalanceQuery([Bank], Dimensions: [Dim(1, "SALES")])));
        AssertRows([Row(Bank, M(2026, 3), 7m, 0m, "SALES", "P1")], await world.RowsAsync(new PeriodBalanceQuery([Bank], Dimensions: [Dim(1, "SALES"), Dim(2, "P1")])));
    }

    [Fact]
    public async Task BP3_the_period_is_the_calendar_month_of_the_posting_date()
    {
        // [SCENARIO] BP3: 31 Jan and 1 Feb fall in two rows; 31 Dec 2026 and 1 Jan 2027 in two years; 29 Feb 2028 in
        // February 2028. The order is account, then month.
        await using var world = await StartAsync();

        await world.GivenAsync(Post(
            E(D(2026, 1, 31), "A", L(Bank, 1m), L(Revenue, -1m)),
            E(D(2026, 2, 1), "B", L(Bank, 2m), L(Revenue, -2m)),
            E(D(2026, 12, 31), "C", L(Bank, 4m), L(Revenue, -4m)),
            E(D(2027, 1, 1), "D", L(Bank, 8m), L(Revenue, -8m)),
            E(D(2028, 2, 29), "E", L(Bank, 16m), L(Revenue, -16m))));

        AssertRows(
            [
                Row(Bank, M(2026, 1), 1m, 0m), Row(Bank, M(2026, 2), 2m, 0m), Row(Bank, M(2026, 12), 4m, 0m), Row(Bank, M(2027, 1), 8m, 0m), Row(Bank, M(2028, 2), 16m, 0m),
                Row(Revenue, M(2026, 1), 0m, 1m), Row(Revenue, M(2026, 2), 0m, 2m), Row(Revenue, M(2026, 12), 0m, 4m), Row(Revenue, M(2027, 1), 0m, 8m), Row(Revenue, M(2028, 2), 0m, 16m),
            ],
            await world.RowsAsync());
    }

    [Fact]
    public async Task BP4_parallel_ledger_lines_are_not_in_the_projection_or_any_balance()
    {
        // [SCENARIO] BP4: an entry with primary lines 1000 +100 / 3000 −100 and IFRS lines 1000 +90 / 3000 −90, and an
        // entry with IFRS lines only: the rows and the balances hold the primary 100 only.
        await using var world = await StartAsync();

        await world.GivenAsync(
            Post(E(D(2026, 3, 1), "E1", L(Bank, 100m), L(Revenue, -100m), L(Bank, 90m, ledger: "IFRS"), L(Revenue, -90m, ledger: "IFRS"))),
            Post(E(D(2026, 4, 1), "E2", L(Bank, 55m, ledger: "IFRS"), L(Revenue, -55m, ledger: "IFRS"))));

        AssertRows([Row(Bank, M(2026, 3), 100m, 0m), Row(Revenue, M(2026, 3), 0m, 100m)], await world.RowsAsync());
        var balances = await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank, Revenue], null, Ct);
        AssertBalances(new Dictionary<string, decimal> { [Bank] = 100m, [Revenue] = -100m }, balances);
    }

    [Fact]
    public async Task BP5_a_simulation_and_a_refused_plan_leave_the_projection_as_it_was()
    {
        // [SCENARIO] BP5 (design rule 3): with January to June open and February closed, simulating a March posting,
        // executing a plan whose second step posts into February, and posting into February alone change no row.
        await using var world = await StartAsync();
        for (var month = 1; month <= 6; month++)
        {
            await world.GivenAsync(new OpenPeriod(Id(), M(2026, month), M(2026, month).AddMonths(1).AddDays(-1)));
        }

        await world.GivenAsync(new ClosePeriod(Id(), M(2026, 2)), Post(D(2026, 3, 5), "E0", Bank, Revenue, 1.00m));
        var before = await world.RowsAsync();

        var simulated = await world.Kernel.SimulateAsync(Post(D(2026, 3, 10), "S1", Bank, Revenue, 100m));
        var refusedPlan = await world.RunAsync(Post(D(2026, 3, 10), "P1", Bank, Revenue, 100m), Post(D(2026, 2, 10), "P2", Bank, Revenue, 100m));
        var refused = await world.RunAsync(Post(D(2026, 2, 10), "P3", Bank, Revenue, 100m));

        Assert.True(simulated.Succeeded);
        Assert.False(refusedPlan.Committed);
        Assert.False(refused.Committed);
        AssertRows(before, await world.RowsAsync());
        AssertRows(world.Books.Rows(Ctx.Company), await world.RowsAsync());
    }

    [Fact]
    public async Task BP6_a_retried_command_counts_once()
    {
        // [SCENARIO] BP6: the same command (same id) executed twice is a duplicate: March holds 100.00, not 200.00.
        await using var world = await StartAsync();
        var command = Post(D(2026, 3, 10), "E1", Bank, Revenue, 100m);

        await world.GivenAsync(command);
        var again = await world.RunAsync(command);

        Assert.True(again.Duplicate);
        AssertRows([Row(Bank, M(2026, 3), 100m, 0m), Row(Revenue, M(2026, 3), 0m, 100m)], await world.RowsAsync());
    }

    [Fact]
    public async Task BP7_two_companies_of_a_tenant_never_mix()
    {
        // [SCENARIO] BP7: company A posts 100.00 and company B 7.00 to the same account and month; each reads its own row
        // and its own balance.
        await using var world = await StartAsync();
        var other = OtherCompany();

        await world.GivenAsync(Post(D(2026, 3, 10), "A1", Bank, Revenue, 100m));
        await world.GivenAsync(other, Post(D(2026, 3, 10), "B1", Bank, Revenue, 7m));

        AssertRows([Row(Bank, M(2026, 3), 100m, 0m), Row(Revenue, M(2026, 3), 0m, 100m)], await world.RowsAsync());
        AssertRows([Row(Bank, M(2026, 3), 7m, 0m), Row(Revenue, M(2026, 3), 0m, 7m)], await world.RowsAsync(company: other.Company));
        var balanceB = await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, other.Company, [Bank], D(2026, 3, 31), Ct);
        AssertBalances(new Dictionary<string, decimal> { [Bank] = 7m }, balanceB);
    }

    [Fact]
    public async Task BP8_amounts_add_exactly_and_a_row_whose_movements_cancel_keeps_both_sides()
    {
        // [SCENARIO] BP8: ten lines of 0.10 make 1.00 exactly; three of 9 999 999 999.99 make 29 999 999 999.97 (money is
        // decimal, never double); 1000 +0.01 and −0.01 in one month leave a row with debit 0.01 and credit 0.01 (net 0),
        // because a trial balance's debit and credit columns need both.
        await using var world = await StartAsync();

        await world.GivenAsync(
            Post([.. Enumerable.Range(1, 10).Select(i => E(D(2026, 3, i), "T" + i, L(Bank, 0.10m), L(Revenue, -0.10m)))]),
            Post([.. Enumerable.Range(1, 3).Select(i => E(D(2026, 4, i), "B" + i, L(Receivables, 9_999_999_999.99m), L(Other, -9_999_999_999.99m)))]),
            Post(E(D(2026, 5, 2), "C1", L(Bank, 0.01m), L(Revenue, -0.01m)), E(D(2026, 5, 3), "C2", L(Revenue, 0.01m), L(Bank, -0.01m))));

        AssertRows(
            [
                Row(Bank, M(2026, 3), 1.00m, 0m), Row(Bank, M(2026, 5), 0.01m, 0.01m),
                Row(Receivables, M(2026, 4), 29_999_999_999.97m, 0m),
                Row(Revenue, M(2026, 3), 0m, 1.00m), Row(Revenue, M(2026, 5), 0.01m, 0.01m),
                Row(Other, M(2026, 4), 0m, 29_999_999_999.97m),
            ],
            await world.RowsAsync());
    }

    [Fact]
    public async Task BP9_a_rebuild_from_the_journal_gives_identical_rows()
    {
        // [SCENARIO] BP9 (replay = state): rows over three years, two dimension slots, a parallel ledger and two
        // companies; the rebuilt projection (in memory: Replay(); PostgreSQL: RebuildAccountBalancesAsync) reads exactly
        // as the live one, for both companies.
        await using var world = await StartAsync();
        var other = OtherCompany();
        await world.GivenAsync(
            Post(E(D(2025, 12, 31), "A", L(Bank, 12.34m, "SALES"), L(Revenue, -12.34m))),
            Post(E(D(2026, 6, 15), "B", L(Bank, 1m, "ADMIN", "P1"), L(Receivables, 2m), L(Revenue, -3m), L(Bank, 9m, ledger: "IFRS"), L(Revenue, -9m, ledger: "IFRS"))),
            Post(E(D(2027, 2, 28), "C", L(Revenue, 5m, "SALES"), L(Bank, -5m, "SALES"))));
        await world.GivenAsync(other, Post(D(2026, 6, 1), "X", Bank, Revenue, 77m));
        var liveA = await world.RowsAsync();
        var liveB = await world.RowsAsync(company: other.Company);

        var rebuilt = await world.RebuiltAsync();

        AssertRows(world.Books.Rows(Ctx.Company), liveA);
        AssertRows(liveA, await rebuilt.ReadPeriodBalancesAsync(Ctx.Tenant, Ctx.Company, new PeriodBalanceQuery(), Ct));
        AssertRows(liveB, await rebuilt.ReadPeriodBalancesAsync(Ctx.Tenant, other.Company, new PeriodBalanceQuery(), Ct));
    }

    [Fact]
    public async Task BP10_a_projection_read_filters_by_account_month_range_and_global_dimension_values()
    {
        // [SCENARIO] BP10: rows January to April on 1000, 1200 and 3000 with SALES, ADMIN, none and SALES/P1. A read for
        // [1000] from February to March; for slot 1 SALES; for SALES and slot 2 P1; for SALES and ADMIN in slot 1 (none).
        await using var world = await StartAsync();
        for (var month = 1; month <= 4; month++)
        {
            await world.GivenAsync(Post(
                E(D(2026, month, 3), "S" + month, L(Bank, 10m * month, "SALES"), L(Receivables, 1m * month, "ADMIN"), L(Revenue, -11m * month)),
                E(D(2026, month, 20), "P" + month, L(Bank, 2m, "SALES", "P1"), L(Bank, 3m), L(Revenue, -5m, "SALES"))));
        }

        PeriodBalanceQuery[] queries =
        [
            new([Bank], M(2026, 2), M(2026, 3)),
            new(Dimensions: [Dim(1, "SALES")]),
            new(Dimensions: [Dim(1, "SALES"), Dim(2, "P1")]),
            new([Revenue, Receivables], ToPeriod: M(2026, 2)),
        ];
        foreach (var query in queries)
        {
            var expected = world.Books.Rows(Ctx.Company, query);
            Assert.NotEmpty(expected);
            AssertRows(expected, await world.RowsAsync(query));
        }

        Assert.Empty(await world.RowsAsync(new PeriodBalanceQuery(Dimensions: [Dim(1, "SALES"), Dim(1, "ADMIN")])));
        Assert.Empty(await world.RowsAsync(new PeriodBalanceQuery(["9999"])));
    }

    // ---- 2. Balance reads total from the projection -------------------------------------------------------------

    /// <summary>Postings on both sides of month ends, in an order that is not the date order.</summary>
    private static async Task<BalanceWorld> WithSpreadPostingsAsync(Func<Task<BalanceWorld>> start)
    {
        var world = await start();
        await world.GivenAsync(
            Post(D(2026, 2, 15), "F15", Bank, Revenue, 400m, "SALES"),
            Post(D(2026, 1, 5), "J05", Bank, Revenue, 100m),
            Post(D(2026, 1, 31), "J31", Bank, Revenue, 200m, "ADMIN"),
            Post(D(2026, 2, 1), "F01", Bank, Revenue, 300m),
            Post(D(2026, 2, 28), "F28", Bank, Revenue, 500m, "SALES"),
            Post(D(2026, 3, 10), "M10", Revenue, Bank, 50m),
            Post(D(2026, 3, 31), "M31", Receivables, Bank, 25m, "ADMIN"));
        return world;
    }

    [Fact]
    public async Task BP11_account_balances_as_of_any_date_equal_the_sum_of_lines_up_to_it()
    {
        // [SCENARIO] BP11: balances of 1000, 1200, 3000 and 9999 (no lines) as of 4 Jan (before every line: left out),
        // 5 Jan, 31 Jan, 14 Feb, 15 Feb, 28 Feb, 1 Mar, 31 Mar, 30 Apr and with no date; each equals the sum of the
        // lines up to that date (1000 as of 14 Feb: 600.00; 28 Feb: 1500.00; 31 Mar: 1425.00).
        await using var world = await WithSpreadPostingsAsync(StartAsync);
        string[] accounts = [Bank, Receivables, Revenue, "9999"];
        DateOnly?[] dates = [D(2026, 1, 4), D(2026, 1, 5), D(2026, 1, 31), D(2026, 2, 14), D(2026, 2, 15), D(2026, 2, 28), D(2026, 3, 1), D(2026, 3, 31), D(2026, 4, 30), null];

        foreach (var asOf in dates)
        {
            var actual = await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, accounts, asOf, Ct);
            AssertBalances(world.Books.Balances(Ctx.Company, accounts, asOf), actual);
        }

        Assert.Equal(600m, (await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank], D(2026, 2, 14), Ct))[Bank]);
        Assert.Equal(1500m, (await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank], D(2026, 2, 28), Ct))[Bank]);
        Assert.Equal(1425m, (await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank], D(2026, 3, 31), Ct))[Bank]);
        Assert.Empty(await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, accounts, D(2026, 1, 4), Ct));
    }

    [Fact]
    public async Task BP12_journal_totals_over_any_range_dimension_and_side_equal_the_sum_of_lines()
    {
        // [SCENARIO] BP12: SummarizeJournalAsync for ranges inside one month, across month ends, starting or ending on a
        // month boundary, open at either end; with slot 1 SALES or ADMIN; debit or credit only; and contradictory
        // dimensions (empty). Each equals the totals of the matching lines.
        await using var world = await WithSpreadPostingsAsync(StartAsync);
        (DateOnly? From, DateOnly? To)[] ranges =
        [
            (D(2026, 2, 2), D(2026, 2, 27)), (D(2026, 1, 15), D(2026, 3, 15)), (D(2026, 2, 1), D(2026, 2, 28)),
            (D(2026, 1, 31), D(2026, 3, 1)), (null, D(2026, 2, 14)), (D(2026, 2, 15), null), (null, null), (D(2026, 4, 1), D(2026, 4, 30)),
        ];
        IReadOnlyList<GlobalDimensionValue>?[] dimensions = [null, [Dim(1, "SALES")], [Dim(1, "ADMIN")]];
        JournalSide?[] sides = [null, JournalSide.Debit, JournalSide.Credit];

        foreach (var (from, to) in ranges)
        {
            foreach (var dimension in dimensions)
            {
                foreach (var side in sides)
                {
                    var query = new JournalLineQuery(null, from, to, null, dimension, side);
                    var actual = await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, query, Ct);
                    AssertTotals(world.Books.Totals(Ctx.Company, query), actual);
                }
            }
        }

        Assert.Empty(await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery(Dimensions: [Dim(1, "SALES"), Dim(1, "ADMIN")]), Ct));
        var bankFeb = await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Bank], D(2026, 2, 1), D(2026, 2, 28)), Ct);
        Assert.Equal(new JournalAccountTotals(Bank, 1200m, 1200m, 0m), Assert.Single(bankFeb));
    }

    [Fact]
    public async Task BP13_known_at_leaves_out_postings_committed_later_even_into_months_long_closed_in_the_projection()
    {
        // [SCENARIO] BP13: January postings commit at T1 and T2; at T3 a posting dated 10 Jan 2026 and one dated 5 Mar
        // commit. Totals to 31 Mar known at T2 count only the first two (the projection's January row already holds the
        // later one, so the read must take it out again); known at exactly T3 counts all; one tick before T3 does not.
        await using var world = await StartAsync();
        await world.GivenAsync(Post(D(2026, 1, 5), "J1", Bank, Revenue, 100m));
        await world.GivenAsync(Post(D(2026, 1, 20), "J2", Bank, Revenue, 20m, "SALES"));
        var t2 = world.Clock.Now;
        world.Clock.Tick(TimeSpan.FromHours(1));
        await world.GivenAsync(Post(E(D(2026, 1, 10), "LATE1", L(Bank, 3m, "SALES"), L(Revenue, -3m)), E(D(2026, 3, 5), "LATE2", L(Revenue, 4m), L(Bank, -4m))));
        var t3 = world.Clock.Now;

        foreach (var knownAt in new[] { t2, t3, t3.AddTicks(-1), t2.AddMinutes(30) })
        {
            foreach (var (from, to) in new (DateOnly?, DateOnly?)[] { (null, D(2026, 3, 31)), (D(2026, 1, 1), D(2026, 1, 31)), (D(2026, 1, 6), D(2026, 3, 4)), (null, D(2026, 1, 15)) })
            {
                var query = new JournalLineQuery([Bank, Revenue], from, to, knownAt);
                AssertTotals(world.Books.Totals(Ctx.Company, query), await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, query, Ct));
            }
        }

        var atT2 = await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Bank], To: D(2026, 3, 31), KnownAt: t2), Ct);
        Assert.Equal(new JournalAccountTotals(Bank, 120m, 120m, 0m), Assert.Single(atT2));
    }

    [Fact]
    public async Task BP14_a_read_batch_totals_from_the_projection_and_states_the_position_at_its_instant()
    {
        // [SCENARIO] BP14: ReadJournalBatchAsync with three totals (opening to 28 Feb, March, closing to 31 Mar) and the
        // position at an instant between two commits: the totals equal the line sums known at that instant and the
        // position is the sequence of the last entry committed by it.
        await using var world = await WithSpreadPostingsAsync(StartAsync);
        var entries = await world.Kernel.PostedEntriesAsync();
        var instant = world.Books.Entries[4].CommittedAt;
        await world.GivenAsync(Post(D(2026, 2, 10), "AFTER", Bank, Revenue, 999m));
        JournalLineQuery[] totals =
        [
            new(To: D(2026, 2, 28), KnownAt: instant),
            new(From: D(2026, 3, 1), To: D(2026, 3, 31), KnownAt: instant),
            new(To: D(2026, 3, 31), KnownAt: instant),
        ];

        var read = await world.Kernel.History.ReadJournalBatchAsync(Ctx.Tenant, Ctx.Company, new JournalReadBatch(totals, Position: true, PositionAt: instant), Ct);

        Assert.Equal(3, read.Totals.Count);
        for (var i = 0; i < totals.Length; i++)
        {
            AssertTotals(world.Books.Totals(Ctx.Company, totals[i]), read.Totals[i]);
        }

        Assert.Equal(entries[4].Sequence, read.Position);
    }

    // ---- 4. G/L detail paging -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    public async Task BP30_account_date_pages_list_every_line_once_in_account_date_sequence_index_order(int limit)
    {
        // [SCENARIO] BP30: lines on several accounts, two lines of one account in one entry, several entries on one date,
        // entries committed out of date order, another company and a later commit. Paging FindJournalLinesAsync in
        // AccountDate order with the cursor of each page's last line gives exactly the matching lines sorted by account,
        // posting date, sequence, index; with a dimension filter and known at an earlier instant as well.
        await using var world = await StartAsync();
        await world.GivenAsync(
            Post(E(D(2026, 3, 10), "A", L(Bank, 5m, "SALES"), L(Bank, 6m), L(Revenue, -11m))),
            Post(E(D(2026, 1, 2), "B", L(Revenue, 7m), L(Bank, -7m, "SALES"))),
            Post(E(D(2026, 3, 10), "C", L(Bank, 1m, "SALES"), L(Receivables, 2m), L(Revenue, -3m)), E(D(2026, 2, 28), "D", L(Bank, 4m), L(Revenue, -4m))));
        await world.GivenAsync(OtherCompany(), Post(D(2026, 3, 10), "X", Bank, Revenue, 1000m));
        var instant = world.Clock.Now;
        await world.GivenAsync(Post(D(2026, 1, 1), "LATE", Bank, Revenue, 50m, "SALES"));
        var posted = (await world.Kernel.PostedEntriesAsync()).ToList();

        JournalLineQuery[] queries =
        [
            new(From: D(2026, 1, 1), To: D(2026, 12, 31)),
            new([Bank], D(2026, 1, 1), D(2026, 3, 10), Dimensions: [Dim(1, "SALES")]),
            new([Bank, Revenue], D(2026, 1, 1), D(2026, 12, 31), KnownAt: instant),
        ];
        foreach (var query in queries)
        {
            var expected = await ReferenceLinesAsync(world, posted, query);
            var pages = new List<JournalLineRow>();
            JournalLineCursor? after = null;
            for (var guard = 0; guard < 100; guard++)
            {
                var page = await world.Kernel.History.FindJournalLinesAsync(Ctx.Tenant, Ctx.Company, query, JournalLineOrder.AccountDate, limit, after, Ct);
                Assert.True(page.Count <= limit);
                pages.AddRange(page);
                if (page.Count < limit)
                {
                    break;
                }

                after = JournalLineCursor.After(page[^1]);
            }

            Assert.Equal(
                expected.Select(r => (r.Line.Account, r.PostingDate, r.Sequence, r.Index, r.Line.Amount.Amount)).ToArray(),
                pages.Select(r => (r.Line.Account, r.PostingDate, r.Sequence, r.Index, r.Line.Amount.Amount)).ToArray());
        }
    }

    /// <summary>The company's matching lines, sorted as a G/L detail lists them, from the posted entries and the books' commit times.</summary>
    private static async Task<IReadOnlyList<JournalLineRow>> ReferenceLinesAsync(BalanceWorld world, IReadOnlyList<PostedEntry> posted, JournalLineQuery query)
    {
        var audits = await world.Kernel.History.FindAuditAsync(Ctx.Tenant, [.. posted.Select(p => p.CommandId).Distinct()], Ct);
        var committed = audits.ToDictionary(a => a.CommandId, a => a.CommittedAt);
        var ours = (await world.Kernel.History.FindEntriesAsync(Ctx.Tenant, Ctx.Company, new EntryQuery(), 10_000, null, Ct)).Select(e => e.Sequence).ToHashSet();
        var slots = query.SlotValues()!;
        var rows = posted
            .Where(p => ours.Contains(p.Sequence) && query.MatchesEntry(p, committed[p.CommandId]))
            .SelectMany(p => p.Entry.Lines.Select((line, index) => (p, line, index)))
            .Where(x => query.MatchesLine(x.line, slots))
            .Select(x => new JournalLineRow(x.p.Sequence, x.index, x.p.Entry.PostingDate, x.p.Entry.DocumentNo, x.p.Entry.Description, committed[x.p.CommandId], x.line));
        return [.. JournalLineRows.Sort(rows, JournalLineOrder.AccountDate)];
    }

    [Fact]
    public async Task BP30_after_a_cursor_on_one_account_the_next_accounts_still_start_at_the_from_date()
    {
        // [SCENARIO] BP30 (review M1 of #303): every account, 1–31 Mar 2026, one line a page. Lines: 1000 on 5 Mar, 3000
        // on 10 Feb (before the period) and 3000 on 6 Mar, each against 0100. Paging gives 0100 (5 Mar), 0100 (6 Mar),
        // 1000 (5 Mar), 3000 (6 Mar) and never 3000 on 10 Feb: an account after the cursor's account keeps the period's
        // lower date bound, although its lines sort after the cursor.
        await using var world = await StartAsync();
        await world.GivenAsync(
            Post(E(D(2026, 3, 5), "A", L(Bank, 5m), L("0100", -5m))),
            Post(E(D(2026, 2, 10), "B", L(Revenue, 7m), L("0100", -7m))),
            Post(E(D(2026, 3, 6), "C", L(Revenue, 9m), L("0100", -9m))));
        var query = new JournalLineQuery(null, D(2026, 3, 1), D(2026, 3, 31));

        var lines = new List<JournalLineRow>();
        JournalLineCursor? after = null;
        for (var guard = 0; guard < 20; guard++)
        {
            var page = await world.Kernel.History.FindJournalLinesAsync(Ctx.Tenant, Ctx.Company, query, JournalLineOrder.AccountDate, 1, after, Ct);
            Assert.True(page.Count <= 1);
            lines.AddRange(page);
            if (page.Count == 0)
            {
                break;
            }

            after = JournalLineCursor.After(page[^1]);
        }

        Assert.Equal(
            [("0100", D(2026, 3, 5), -5m), ("0100", D(2026, 3, 6), -9m), (Bank, D(2026, 3, 5), 5m), (Revenue, D(2026, 3, 6), 9m)],
            lines.Select(l => (l.Line.Account, l.PostingDate, l.Line.Amount.Amount)).ToArray());
        var expected = await ReferenceLinesAsync(world, await world.Kernel.PostedEntriesAsync(), query);
        Assert.Equal(expected.Select(r => (r.Sequence, r.Index)), lines.Select(r => (r.Sequence, r.Index)));
    }

    // ---- 6. Corrections and periods -----------------------------------------------------------------------------

    private async Task<BalanceWorld> WithMonthsOpenAsync()
    {
        var world = await StartAsync();
        for (var month = 1; month <= 6; month++)
        {
            await world.GivenAsync(new OpenPeriod(Id(), M(2026, month), M(2026, month).AddMonths(1).AddDays(-1)));
        }

        return world;
    }

    [Fact]
    public async Task BP50_a_reversal_in_the_same_month_adds_its_negated_lines_to_both_sides()
    {
        // [SCENARIO] BP50: D1 posts 1200 +500.00 (global dimension 1 = D1) / 3000 −500.00 on 10 Mar; its reversal lands on
        // 10 Mar too (March open). March: 1200 D1 debit 500 credit 500, 3000 debit 500 credit 500; every balance 0 from
        // 10 Mar on; the March debit and credit totals both show 500.00.
        await using var world = await WithMonthsOpenAsync();

        await world.GivenAsync(new PostDocument(Id(), "D1", D(2026, 3, 10), 500m), new ReverseDocument(Id(), "D1"));

        AssertRows([Row(Receivables, M(2026, 3), 500m, 500m, "D1"), Row(Revenue, M(2026, 3), 500m, 500m)], await world.RowsAsync());
        AssertBalances(
            new Dictionary<string, decimal> { [Receivables] = 0m, [Revenue] = 0m },
            await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Receivables, Revenue], D(2026, 3, 31), Ct));
        var march = await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Receivables], D(2026, 3, 1), D(2026, 3, 31)), Ct);
        Assert.Equal(new JournalAccountTotals(Receivables, 0m, 500m, 500m), Assert.Single(march));
    }

    [Fact]
    public async Task BP51_with_the_month_closed_the_reversal_goes_to_the_first_open_month_and_the_closed_month_keeps_its_row()
    {
        // [SCENARIO] BP51: D1 on 10 Mar, March closed, reversal dated 1 Apr (first open date). March's rows stay 500 / 0;
        // April gets the negated lines. Balance of 1200 as of 31 Mar 500.00, as of 1 Apr and 30 Apr 0.
        await using var world = await WithMonthsOpenAsync();
        await world.GivenAsync(new PostDocument(Id(), "D1", D(2026, 3, 10), 500m), new ClosePeriod(Id(), M(2026, 3)));
        var marchBefore = await world.RowsAsync(new PeriodBalanceQuery(FromPeriod: M(2026, 3), ToPeriod: M(2026, 3)));

        await world.GivenAsync(new ReverseDocument(Id(), "D1"));

        AssertRows(marchBefore, await world.RowsAsync(new PeriodBalanceQuery(FromPeriod: M(2026, 3), ToPeriod: M(2026, 3))));
        AssertRows(
            [Row(Receivables, M(2026, 3), 500m, 0m, "D1"), Row(Receivables, M(2026, 4), 0m, 500m, "D1"), Row(Revenue, M(2026, 3), 0m, 500m), Row(Revenue, M(2026, 4), 500m, 0m)],
            await world.RowsAsync());
        foreach (var (asOf, expected) in new[] { (D(2026, 3, 31), 500m), (D(2026, 4, 1), 0m), (D(2026, 4, 30), 0m) })
        {
            var balance = await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Receivables], asOf, Ct);
            Assert.Equal(expected, balance[Receivables]);
        }
    }

    [Fact]
    public async Task BP52_a_posting_refused_for_a_closed_month_changes_no_row_executed_or_simulated()
    {
        // [SCENARIO] BP52: March closed; posting into March is refused period.closed, executed and simulated alike, and no
        // row changes.
        await using var world = await WithMonthsOpenAsync();
        await world.GivenAsync(Post(D(2026, 3, 1), "E0", Bank, Revenue, 10m), new ClosePeriod(Id(), M(2026, 3)));
        var before = await world.RowsAsync();

        var simulated = await world.Kernel.SimulateAsync(Post(D(2026, 3, 15), "E1", Bank, Revenue, 70m));
        var executed = await world.RunAsync(Post(D(2026, 3, 15), "E1", Bank, Revenue, 70m));

        Assert.Equal(PeriodErrorCodes.Closed, Assert.Single(simulated.Errors).Code);
        Assert.Equal(PeriodErrorCodes.Closed, Assert.Single(executed.Errors).Code);
        AssertRows(before, await world.RowsAsync());
    }

    [Fact]
    public async Task BP53_a_reopened_month_takes_postings_again_and_every_later_balance_follows()
    {
        // [SCENARIO] BP53: D1 500.00 on 10 Mar, March closed and reopened, then 1000 +70 / 3000 −70 on 20 Mar and an April
        // posting of 1000 +5. March's rows grow; 1000 as of 31 Mar is 70.00 and as of 30 Apr 75.00; 3000 as of 31 Mar
        // −570.00.
        await using var world = await WithMonthsOpenAsync();
        await world.GivenAsync(
            new PostDocument(Id(), "D1", D(2026, 3, 10), 500m),
            Post(D(2026, 4, 2), "APR", Bank, Revenue, 5m),
            new ClosePeriod(Id(), M(2026, 3)),
            new ReopenPeriod(Id(), M(2026, 3)));

        await world.GivenAsync(Post(D(2026, 3, 20), "LATE", Bank, Revenue, 70m));

        AssertRows(world.Books.Rows(Ctx.Company), await world.RowsAsync());
        Assert.Equal(570m, (await world.RowsAsync(new PeriodBalanceQuery([Revenue], M(2026, 3), M(2026, 3)))).Sum(r => r.Credit));
        var march = await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank, Revenue], D(2026, 3, 31), Ct);
        AssertBalances(new Dictionary<string, decimal> { [Bank] = 70m, [Revenue] = -570m }, march);
        Assert.Equal(75m, (await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank], D(2026, 4, 30), Ct))[Bank]);
    }

    [Fact]
    public async Task BP54_a_soft_closed_month_takes_the_allowed_command_only()
    {
        // [SCENARIO] BP54: March soft-closed allowing balance-test.post: that posting moves March's rows; a
        // ledger-test.post-document into March is refused and moves nothing.
        await using var world = await WithMonthsOpenAsync();
        await world.GivenAsync(new SoftClosePeriod(Id(), M(2026, 3), [BalanceTestModule.PostName]));

        await world.GivenAsync(Post(D(2026, 3, 30), "ADJ", Bank, Revenue, 12.5m));
        var refused = await world.RunAsync(new PostDocument(Id(), "D9", D(2026, 3, 30), 40m));

        Assert.False(refused.Committed);
        AssertRows([Row(Bank, M(2026, 3), 12.5m, 0m), Row(Revenue, M(2026, 3), 0m, 12.5m)], await world.RowsAsync());
    }
}

public sealed class InMemoryBalanceProjectionScenarios() : BalanceProjectionScenarios(time => new InMemoryKernelFactory(time));

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresBalanceProjectionScenarios(PostgresServer server)
    : BalanceProjectionScenarios(time => new PostgresKernelFactory(server, new PostgresKernelOptions { Time = time }));
