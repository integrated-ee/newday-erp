using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.YearEndGivens;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/year-end-close.md decisions 5, 6 and 18 (#71, increment A) without a kernel: the closing mark on
/// <see cref="JournalEntry"/> and its reversal (YE86, YE101), the defaults that make old data read as "include", and the
/// canonical rows and digest of a <see cref="LedgerBalanceRows"/> (YE90). No Docker.
/// </summary>
public sealed class ClosingEntryUnitTests
{
    private static readonly Currency Eur = new("EUR", 2);

    [Fact]
    public void An_entry_is_not_closing_unless_marked_and_its_reversal_keeps_the_mark_either_way()
    {
        // [SCENARIO] Model / YE86: JournalEntry gains Closing (default false); Reverse keeps it, so the reversal of a
        // closing entry is a closing entry and the reversal of an ordinary one is not.
        var ordinary = ClosingTestModule.EntryOf(E1, closing: false);
        var closing = ClosingTestModule.EntryOf(Ye2026, closing: true);

        Assert.False(new JournalEntry(new DateOnly(2026, 1, 1), [new JournalLine("1000", new Money(1m, Eur), Dimensions.None), new JournalLine("3000", new Money(-1m, Eur), Dimensions.None)]).Closing);
        Assert.False(ordinary.Closing);
        Assert.True(closing.Closing);
        Assert.False(ordinary.Reverse(new DateOnly(2026, 2, 1)).Closing);
        var reversal = closing.Reverse(new DateOnly(2026, 12, 31));
        Assert.True(reversal.Closing);
        Assert.Equal("YE2026-12", reversal.DocumentNo);
        Assert.Equal(closing.Lines.Select(l => -l.Amount.Amount), reversal.Lines.Select(l => l.Amount.Amount));
        Assert.True(closing.Reverse(new DateOnly(2027, 1, 1), "OTHER", "Other text").Closing, "A reversal with its own number and text keeps the mark too.");
    }

    [Fact]
    public void YE101_a_closing_entry_and_its_reversal_each_sum_to_zero_and_an_unbalanced_closing_entry_cannot_exist()
    {
        // [SCENARIO] YE101: each closing and reversal entry sums to zero (the kernel's rule; the test checks it too): the
        // constructor refuses unbalanced lines whatever the mark.
        var closing = ClosingTestModule.EntryOf(Ye2026, closing: true);
        Assert.Equal(0m, closing.Lines.Sum(l => l.Amount.Amount));
        Assert.Equal(0m, closing.Reverse(closing.PostingDate).Lines.Sum(l => l.Amount.Amount));

        Assert.Throws<UnbalancedEntryException>(() => new JournalEntry(
            new DateOnly(2026, 12, 31),
            [new JournalLine("3000", new Money(1500m, Eur), Dimensions.None), new JournalLine("2950", new Money(-1400m, Eur), Dimensions.None)],
            "YE2026-12",
            closing: true));
    }

    [Fact]
    public void Include_is_the_default_of_every_mode_so_data_saved_before_reads_as_including_closing_entries()
    {
        // [SCENARIO] YE92 / decision 18: a query, a balance target, a projection row and a JSON value without the member
        // all mean Include / not closing (Include is the enum's zero value).
        Assert.Equal(ClosingEntries.Include, default(ClosingEntries));
        Assert.Equal(ClosingEntries.Include, new JournalLineQuery().ClosingEntries);
        Assert.Equal(ClosingEntries.Include, new BalanceTarget("3000").ClosingEntries);
        Assert.False(new PeriodBalance("3000", new DateOnly(2026, 12, 1), null, null, null, null, 0m, 1m).Closing);
        Assert.Equal(["Include", "Exclude", "Only"], Enum.GetNames<ClosingEntries>());
    }

    [Fact]
    public void YE90_the_canonical_rows_are_one_line_per_row_with_tabs_empty_null_slots_and_plain_nets()
    {
        // [SCENARIO] YE90: "the SHA-256 of the canonical rows (account, slots and net as invariant text, one row per line)",
        // pinned in SIGNATURES-71A.md: {account}\t{g1}\t{g2}\t{g3}\t{g4}\t{net}\n, null as empty, net without trailing
        // zeros (so 2940.00 from PostgreSQL and 2940 from memory hash alike).
        var rows = new LedgerBalanceRows([Lb(Bank, 2940.00m), new LedgerBalanceRow(Revenue, "SALES", null, "X", null, -1500.50m), new LedgerBalanceRow(Salaries, null, "P1", null, "Z", 0.10m)]);

        Assert.Equal("1000\t\t\t\t\t2940\n3000\tSALES\t\tX\t\t-1500.5\n4100\t\tP1\t\tZ\t0.1\n", rows.CanonicalText());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rows.CanonicalText()))), rows.Sha256());
        Assert.Equal(Sha256(Before2026), new LedgerBalanceRows(Before2026).Sha256());
        Assert.Equal(string.Empty, new LedgerBalanceRows([]).CanonicalText());
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", new LedgerBalanceRows([]).Sha256());
    }

    [Fact]
    public void YE90_ledger_balance_rows_compare_by_value_so_phase_two_sees_an_unchanged_read_as_unchanged()
    {
        // [SCENARIO] Model: LedgerBalanceRows "compared by value": equal rows in the same order are equal (also with
        // another decimal scale), a changed net, a changed slot, another order or one row more are not.
        var a = new LedgerBalanceRows(Before2026);

        Assert.Equal(a, new LedgerBalanceRows([.. Before2026]));
        Assert.Equal(a.GetHashCode(), new LedgerBalanceRows([.. Before2026]).GetHashCode());
        Assert.Equal(new LedgerBalanceRows([Lb(Bank, 2940.00m)]), new LedgerBalanceRows([Lb(Bank, 2940m)]));
        Assert.NotEqual(a, new LedgerBalanceRows([.. Before2026.Take(7), Lb(Salaries, 800.01m, "ADMIN")]));
        Assert.NotEqual(a, new LedgerBalanceRows([.. Before2026.Take(7), Lb(Salaries, 800.00m, "SALES")]));
        Assert.NotEqual(a, new LedgerBalanceRows([.. Before2026.Reverse()]));
        Assert.NotEqual(a, new LedgerBalanceRows([.. Before2026, Lb(Retained, -1m)]));
        Assert.False(a.Equals(null));
    }

    [Fact]
    public void A_ledger_balance_read_is_on_the_company_s_period_calendar_and_states_its_count_and_digest()
    {
        // [SCENARIO] Decision 18: the recorded read names the calendar stream phase 2 locks exclusively.
        var read = new LedgerBalanceRead(TestContexts.Default.Company, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), ClosingEntries.Exclude, new LedgerBalanceRows(Before2026));

        Assert.Equal(Periods.Calendar(TestContexts.Default.Company), read.Stream);
        Assert.Equal((8, Sha256(Before2026), ClosingEntries.Exclude), (read.RowCount, read.Sha256, read.Mode));
    }
}
