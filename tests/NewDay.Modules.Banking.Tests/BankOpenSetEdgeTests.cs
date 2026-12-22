using NewDay.Kernel;
using static NewDay.Modules.Banking.Tests.BankOpenSetKit;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// #773, two edges of the bank open set (<see cref="BankOpenEntries"/>) found in review: a statement whose every line is a
/// duplicate writes no open-set row (its key gives none for a duplicate import), and an entry voided and imported again
/// with a booking date in another month is counted once by the close of a period that spans both months (the month rows
/// the close read before #773 listed it under each month, so it was counted twice).
/// </summary>
public sealed class BankOpenSetEdgeTests
{
    private static readonly DateOnly Jan1 = new(2027, 1, 1);
    private static readonly DateOnly Jan20 = new(2027, 1, 20);
    private static readonly DateOnly Feb3 = new(2027, 2, 3);
    private static readonly DateOnly Feb28 = new(2027, 2, 28);

    /// <summary>A statement of LHV over January and February 2027 whose closing balance is opening + lines.</summary>
    private static ImportBankStatement TwoMonthStatement(string statementId, params BankStatementLine[] lines) =>
        new(Id(), Lhv, LhvIban, statementId, Jan1, Feb28, Eur, 0m, lines.Sum(l => l.Amount), lines);

    [Fact]
    public void A_statement_whose_every_line_is_a_duplicate_leaves_the_open_set_row_version_unchanged()
    {
        // [SCENARIO] DUP-B repeats DUP-A's bank reference, so its one entry is imported as a duplicate: never open, so no
        // open-set row is keyed and the version stays. Posting DUP-A's entry afterwards does move it.
        var kernel = NewKernel(null, NewLhv());
        Given(kernel, P, Statement("DUP-A", 0m, Credit(3.00m, bankRef: "Z1")));
        var before = RowVersions(kernel.Streams());
        Assert.Contains(BankOpenEntries.Category + "/", before, StringComparison.Ordinal);

        Given(kernel, P, Statement("DUP-B", 3.00m, Credit(3.00m, bankRef: "Z1")));

        Assert.Equal(BankEntryStatus.Duplicate, Entry(kernel, EntryId("DUP-B", 1)).Status);
        Assert.Equal(before, RowVersions(kernel.Streams()));
        Assert.Equal([(Lhv, Nov10, 1)], OpenSet(kernel.Streams())); // DUP-A's; DUP-B's is booked on the same date and not counted

        Given(kernel, P, BankWebTestData.Post(EntryId("DUP-A", 1), BankWebTestData.To(BankWebTestData.FinancialIncome)));

        Assert.NotEqual(before, RowVersions(kernel.Streams()));
        Assert.Empty(OpenSet(kernel.Streams()));
    }

    [Fact]
    public async Task An_entry_voided_and_imported_again_in_the_next_month_of_a_two_month_period_is_counted_once()
    {
        // [SCENARIO] A period of January and February 2027. Statement TWO books its line on 20 Jan; it is voided and
        // imported again with the line on 3 Feb (same statement id and line, so the same entry). The close of the period
        // warns about one entry, first on 3 Feb. Before #773 the close read the entry from both months' rows and
        // counted it twice.
        var kernel = NewKernel(null, NewLhv(), new OpenPeriod(Id(), Jan1, Feb28));
        Given(
            kernel,
            P,
            TwoMonthStatement("TWO", Credit(5.00m, bankRef: "T1", date: Jan20)),
            new VoidBankStatement(Id(), Lhv, "TWO", "wrong booking date"),
            TwoMonthStatement("TWO", Credit(5.00m, bankRef: "T1", date: Feb3)));
        var entry = Entry(kernel, EntryId("TWO", 1));
        Assert.Equal((BankEntryStatus.Open, Feb3), (entry.Status, entry.Entry.BookingDate));

        var close = kernel.Simulate(P, CommandPlan.Of(new ClosePeriod(Id(), Jan1)));

        Assert.True(close.Succeeded, Json(close.Errors));
        Assert.Equal(Json(new[] { Warning(Lhv, 1, Feb3) }), Json(ClosedWarnings(close)));
        Assert.Equal(Json(new[] { Warning(Lhv, 1, Feb3) }), Json(await SlotAsync(kernel, P, Jan1, Feb28)));
    }
}
