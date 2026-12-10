using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.Balances;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/balance-projection.md BP15–BP17 (Villem, 2 Dec 2026: "a customer with 10 million entries over 10 years —
/// can I still get the balance?"): over ten years of postings, a balance as of any date reads at most one projection row
/// per month and key and journal entries only of its partial month (plus, with "known at", those committed after it).
/// The reads are the interface defaults (the in-memory kernel's path) over a <see cref="CountingKernelHistory"/>, so
/// every entry they touch is counted. PostgreSQL's own reads are pinned by BP18 and BP19.
/// </summary>
public sealed class BalanceReadBoundTests
{
    private const string Bank = "1000";
    private const string Receivables = "1200";
    private const string Revenue = "3000";

    /// <summary>Slack for the journal position of a read batch: it may read a few of the newest entries.</summary>
    private const int PositionSlack = 16;

    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    /// <summary>
    /// 2026–2035, one command a month with four entries: 5th 1000 +100 / 3000; 12th 1000 +10 / 3000; 19th 1200 +1 SALES /
    /// 3000; 26th 3000 +5 / 1000. 480 entries; keys (1000), (1200, SALES), (3000).
    /// </summary>
    private static async Task<BalanceWorld> TenYearsAsync()
    {
        var world = await BalanceWorld.StartAsync(time => new InMemoryKernelFactory(time));
        for (var year = 2026; year <= 2035; year++)
        {
            for (var month = 1; month <= 12; month++)
            {
                await world.GivenAsync(Post(
                    E(D(year, month, 5), $"A{year}{month}", L(Bank, 100m), L(Revenue, -100m)),
                    E(D(year, month, 12), $"B{year}{month}", L(Bank, 10m), L(Revenue, -10m)),
                    E(D(year, month, 19), $"C{year}{month}", L(Receivables, 1m, "SALES"), L(Revenue, -1m)),
                    E(D(year, month, 26), $"D{year}{month}", L(Revenue, 5m), L(Bank, -5m))));
            }
        }

        return world;
    }

    private static CountingKernelHistory Counting(BalanceWorld world) => new(((InMemoryUnderTest)world.Kernel).Inner);

    private static void AssertEntriesOnlyFrom(CountingKernelHistory counting, Func<PostedEntry, bool> allowed, string what)
    {
        var outside = counting.EntriesRead.Where(e => !allowed(e)).Select(e => e.Entry.PostingDate).Distinct().Order().ToArray();
        Assert.True(outside.Length == 0, $"{what} read {counting.EntriesRead.Count} entries, {outside.Length} dates outside what it may read, e.g. {string.Join(", ", outside.Take(5))}.");
    }

    [Fact]
    public async Task BP15_a_balance_in_the_middle_of_a_month_reads_at_most_120_rows_and_that_months_lines()
    {
        // [SCENARIO] BP15: 1000 as of 15 Dec 2035 = 119 months × 105.00 + 110.00 = 12 605.00, read from at most 120
        // projection rows and only the entries dated 1–15 Dec 2035 (two), never the 478 before.
        await using var world = await TenYearsAsync();
        var counting = Counting(world);

        var balance = await counting.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank], D(2035, 12, 15), Ct);

        Assert.Equal(12_605m, balance[Bank]);
        AssertBalances(world.Books.Balances(Ctx.Company, [Bank], D(2035, 12, 15)), balance);
        AssertEntriesOnlyFrom(counting, e => e.Entry.PostingDate >= D(2035, 12, 1) && e.Entry.PostingDate <= D(2035, 12, 15), "A balance as of 15 Dec 2035");
        Assert.InRange(counting.EntriesRead.Count, 1, 4);
        Assert.InRange(counting.ProjectionRows, 1, 120);
    }

    [Fact]
    public async Task BP15_a_balance_at_a_month_end_or_of_all_time_reads_rows_only()
    {
        // [SCENARIO] BP15: as of 31 Dec 2035 and with no date the month is whole: rows only, no journal entry. Three
        // accounts at once read at most 120 rows per key (three keys).
        await using var world = await TenYearsAsync();
        var counting = Counting(world);

        foreach (var asOf in new DateOnly?[] { D(2035, 12, 31), null, D(2031, 2, 28) })
        {
            counting.Reset();
            var balance = await counting.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Bank, Receivables, Revenue], asOf, Ct);

            AssertBalances(world.Books.Balances(Ctx.Company, [Bank, Receivables, Revenue], asOf), balance);
            AssertEntriesOnlyFrom(counting, _ => false, "A balance at a month end");
            Assert.InRange(counting.ProjectionRows, 1, 3 * 120);
        }
    }

    [Fact]
    public async Task BP16_journal_totals_over_a_range_read_rows_and_the_two_partial_months_only()
    {
        // [SCENARIO] BP16: SummarizeJournalAsync for 1000 and 3000 from 10 Mar 2035 to 20 Jun 2035 (and with slot 1 SALES
        // on 1200, and debit only) equals the line sums, reading at most two rows per month and key and entries dated in
        // March or June 2035 only.
        await using var world = await TenYearsAsync();
        var counting = Counting(world);
        JournalLineQuery[] queries =
        [
            new([Bank, Revenue], D(2035, 3, 10), D(2035, 6, 20)),
            new([Receivables], D(2035, 3, 10), D(2035, 6, 20), Dimensions: [Dim(1, "SALES")]),
            new([Bank, Revenue], D(2035, 3, 10), D(2035, 6, 20), Side: JournalSide.Debit),
        ];

        foreach (var query in queries)
        {
            counting.Reset();
            var totals = await counting.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, query, Ct);

            AssertTotals(world.Books.Totals(Ctx.Company, query), totals);
            AssertEntriesOnlyFrom(counting, e => (e.Entry.PostingDate.Year, e.Entry.PostingDate.Month) is (2035, 3) or (2035, 6), "Totals from 10 Mar to 20 Jun 2035");
            Assert.InRange(counting.ProjectionRows, 1, 2 * 120 * query.Accounts!.Count);
        }
    }

    [Fact]
    public async Task BP17_known_at_reads_only_the_partial_month_and_what_committed_after_the_instant()
    {
        // [SCENARIO] BP17: after the ten years (instant T), three postings dated in 2028 commit. Totals of 1000 to
        // 15 Dec 2035 known at T leave them out (12 605.00) and read only entries of 1–15 Dec 2035 and the three late
        // ones, plus at most a few of the newest for the journal position; a read batch with the position at T too.
        await using var world = await TenYearsAsync();
        var instant = world.Clock.Now;
        world.Clock.Tick(TimeSpan.FromMinutes(5));
        await world.GivenAsync(Post(D(2028, 4, 4), "L1", Bank, Revenue, 1000m), Post(D(2028, 4, 5), "L2", Bank, Revenue, 2000m), Post(D(2028, 7, 1), "L3", Revenue, Bank, 4m));
        var late = world.Books.Entries.Where(e => e.CommittedAt > instant).Select(e => e.Entry.DocumentNo).ToHashSet();
        var counting = Counting(world);
        var query = new JournalLineQuery([Bank], To: D(2035, 12, 15), KnownAt: instant);
        bool Allowed(PostedEntry e) => late.Contains(e.Entry.DocumentNo) || (e.Entry.PostingDate >= D(2035, 12, 1) && e.Entry.PostingDate <= D(2035, 12, 15));

        var totals = await counting.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, query, Ct);

        Assert.Equal(12_605m, Assert.Single(totals).Net);
        AssertTotals(world.Books.Totals(Ctx.Company, query), totals);
        Assert.InRange(counting.EntriesRead.Count(e => !Allowed(e)), 0, PositionSlack);
        Assert.InRange(counting.EntriesRead.Count, 1, (2 * (2 + late.Count)) + PositionSlack);
        Assert.InRange(counting.ProjectionRows, 1, 120);

        counting.Reset();
        var batch = await counting.History.ReadJournalBatchAsync(Ctx.Tenant, Ctx.Company, new JournalReadBatch([query, query with { To = D(2035, 11, 30) }], Position: true, PositionAt: instant), Ct);

        AssertTotals(world.Books.Totals(Ctx.Company, query), batch.Totals[0]);
        Assert.Equal(12_495m, Assert.Single(batch.Totals[1]).Net);
        Assert.Equal((await world.Kernel.PostedEntriesAsync())[479].Sequence, batch.Position);
        Assert.InRange(counting.EntriesRead.Count(e => !Allowed(e)), 0, PositionSlack);
        Assert.InRange(counting.ProjectionRows, 1, 2 * 120);
    }
}
