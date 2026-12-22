using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using static NewDay.Modules.Banking.Tests.BankOpenSetKit;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// #773, the bank half: the period-close warning <c>bank-entry.not-cleared</c> (spec bank-web BW70-BW73) reads an open set
/// of the entries that are neither matched nor posted (<see cref="BankOpenEntries"/>, a synchronous projection keyed by
/// the entry's stream and the event, ADR 0017) instead of every entry booked in the period. The warning itself does not change: the same
/// text, args and suggestion, also while entries leave the open set and come back (matched then unmatched, posted then
/// reversed, voided then imported again). What changes is what the close reads: no entry that is not open, and a
/// footprint that does not grow with the cleared entries of the period. In memory; PostgreSQL in
/// <see cref="BankCloseOpenSetPostgresTests"/>, random histories in <see cref="BankCloseOpenSetPropertyTests"/>.
/// </summary>
public sealed class BankCloseOpenSetTests
{
    private static readonly DateOnly Oct1 = new(2026, 10, 1);
    private static readonly DateOnly Oct31 = new(2026, 10, 31);
    private static readonly DateOnly Nov3 = new(2026, 11, 3);
    private static readonly DateOnly Nov7 = new(2026, 11, 7);
    private const string Seb = "SEB";

    private static ClosePeriod Close(DateOnly start) => new(Id(), start);

    /// <summary>The close's preview of November (the simulation; it writes nothing).</summary>
    private static ExecutionResult PreviewNovember(InMemoryKernel kernel) => kernel.Simulate(P, CommandPlan.Of(Close(Nov1)));

    private static void AssertWarnings(ExecutionResult close, params TypedError[] expected) =>
        Assert.Equal(Json(expected.Length == 0 ? null : expected), Json(ClosedWarnings(close)));

    /// <summary>The oracle's open entries of the kernel's log.</summary>
    private static OracleEntry[] OracleOpen(InMemoryKernel kernel) => [.. Fold(kernel.Log).Values.Where(e => e.Status == BankEntryStatus.Open)];

    private static void AssertOpenSetIsTheOracle(InMemoryKernel kernel)
    {
        var expected = OracleOpen(kernel);

        // The oracle agrees with the kernel's own entry states (so a wrong oracle cannot make the next line pass).
        Assert.Equal(
            expected.Select(e => (e.EntryId, e.BankAccount, e.BookingDate)).OrderBy(e => e.EntryId).ToArray(),
            kernel.Streams().Values.Select(s => s.State).OfType<BankEntryState>().Where(e => e.Status == BankEntryStatus.Open)
                .Select(e => (e.Entry.EntryId, e.Entry.BankAccount, e.Entry.BookingDate)).OrderBy(e => e.EntryId).ToArray());

        // The row holds the oracle's entries as counts per bank account and booking date (#867).
        Assert.Equal(OpenOf(expected), OpenSet(kernel.Streams()));
    }

    // ---- behaviour unchanged ------------------------------------------------------------------------------------------

    [Fact]
    public void BW70_the_warning_keeps_its_text_args_and_suggestion()
    {
        // [SCENARIO] BW70, word for word: S1 imported, nothing cleared.
        var kernel = WithS1();

        AssertWarnings(Ok(kernel, P, Close(Nov1)), Warning(Lhv, 4, Nov10));
    }

    [Fact]
    public void BW71_entries_that_leave_the_open_set_and_come_back_are_counted_as_they_stand_at_the_close()
    {
        // [SCENARIO] BW71 / BW72 with every way out of the open set and back: matched then unmatched, posted then the
        // posting reversed (dated after the period), linked then the payment reversed; a rejected proposal changes
        // nothing; at the end every entry is cleared and the close records no warning.
        var kernel = WithS1();
        AssertWarnings(PreviewNovember(kernel), Warning(Lhv, 4, Nov10));

        Given(kernel, P, BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")));
        AssertWarnings(PreviewNovember(kernel), Warning(Lhv, 3, Nov12));

        Given(kernel, P, new UnmatchBankEntry(Id(), E1));
        AssertWarnings(PreviewNovember(kernel), Warning(Lhv, 4, Nov10));

        Given(kernel, P, Post(E4, To(FinancialCosts)));
        AssertWarnings(PreviewNovember(kernel), Warning(Lhv, 3, Nov10));

        Given(kernel, P, Reverse(E4, Dec1));
        AssertWarnings(PreviewNovember(kernel), Warning(Lhv, 4, Nov10));

        Given(kernel, P, new MatchBankEntryToPayment(Id(), E3, "PM-1"));
        AssertWarnings(PreviewNovember(kernel), Warning(Lhv, 3, Nov10));

        Given(kernel, P, new ReversePayment(Id(), "PM-1", Nov21));
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, E3).Status);
        AssertWarnings(PreviewNovember(kernel), Warning(Lhv, 4, Nov10));

        Given(kernel, P, new RejectBankEntryProposal(Id(), E2, "not SI-2"));
        AssertWarnings(PreviewNovember(kernel), Warning(Lhv, 4, Nov10));

        Given(
            kernel,
            P,
            new MatchBankEntryToPayment(Id(), E1, "PR-1"),
            BankTestData.Receive(124.00m, Nov12, bankEntryId: E2, applications: Apply("SI-2")),
            Post(E3, To(OperatingExpenses)),
            Post(E4, To(FinancialCosts)));
        AssertWarnings(Ok(kernel, P, Close(Nov1)));
    }

    [Fact]
    public void BW72_the_booking_date_decides_the_period_not_the_value_date()
    {
        // [SCENARIO] BW72 ("dated December"): an entry booked 30 Nov with value date 1 Dec is November's, one booked 31 Oct
        // with value date 1 Nov is October's.
        var kernel = WithParties();
        Given(kernel, P, QuarterStatement(Lhv, LhvIban, "X-1", 0m, new BankStatementLine(Nov30, 1.00m, Dec1, "Q1"), new BankStatementLine(Oct31, 2.00m, Nov1, "Q2")));

        AssertWarnings(kernel.Simulate(P, CommandPlan.Of(Close(Oct1))), Warning(Lhv, 1, Oct31));
        AssertWarnings(PreviewNovember(kernel), Warning(Lhv, 1, Nov30));
        AssertWarnings(kernel.Simulate(P, CommandPlan.Of(Close(Dec1))));
    }

    [Fact]
    public void BW72_a_voided_statement_leaves_the_warning_and_the_same_statement_imported_again_is_counted_again()
    {
        // [SCENARIO] BW72 (void) and back: the re-import opens the same entries again.
        var kernel = WithS1();
        Given(kernel, P, new VoidBankStatement(Id(), Lhv, S1Id, "wrong file"));
        AssertWarnings(PreviewNovember(kernel));

        Given(kernel, P, S1());

        Assert.Equal(BankEntryStatus.Open, Entry(kernel, E1).Status);
        AssertWarnings(Ok(kernel, P, Close(Nov1)), Warning(Lhv, 4, Nov10));
    }

    [Fact]
    public void BW73_each_bank_account_keeps_its_own_count_and_first_date_in_code_order_and_drops_out_when_cleared()
    {
        // [SCENARIO] BW73 with counts that move: SEB's two entries (3 and 21 Nov) next to LHV's four; then LHV is cleared.
        var kernel = WithS1();
        Given(
            kernel,
            P,
            new CreateAccount(Id(), SecondBank, "Pank SEB", AccountCategory.Asset),
            NewLhv(code: Seb, iban: SebIban, glAccount: SecondBank, bic: null, name: "SEB"),
            new ImportBankStatement(Id(), Seb, SebIban, "SEB-11", Nov1, Nov30, Eur, 0m, 1.00m, [Debit(4.00m, bankRef: "S1", date: Nov21), Credit(5.00m, bankRef: "S2", date: Nov3, iban: null)]));
        AssertWarnings(PreviewNovember(kernel), Warning(Lhv, 4, Nov10), Warning(Seb, 2, Nov3));

        Given(
            kernel,
            P,
            BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")),
            BankTestData.Receive(124.00m, Nov12, bankEntryId: E2, applications: Apply("SI-2")),
            new MatchBankEntryToPayment(Id(), E3, "PM-1"),
            Post(E4, To(FinancialCosts)),
            Post(EntryId("SEB-11", 2, Seb), To(FinancialIncome)));

        AssertWarnings(Ok(kernel, P, Close(Nov1)), Warning(Seb, 1, Nov21));
    }

    [Fact]
    public void BW70_a_plan_sees_the_entries_its_earlier_steps_opened_or_cleared()
    {
        // [SCENARIO] BW70 / design rule 3: the open set is folded in the plan's overlay, so a close in the same plan as an
        // import or a match sees them, in the preview and in the commit alike.
        var withImport = WithS1();
        var imported = Ok(withImport, P, Statement(S2Id, 555.50m, Credit(7.00m, bankRef: "B1", date: Nov3, iban: null)), Close(Nov1));
        AssertWarnings(imported, Warning(Lhv, 5, Nov3));

        var withMatch = WithS1();
        var matched = Ok(withMatch, P, BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")), Close(Nov1));
        AssertWarnings(matched, Warning(Lhv, 3, Nov12));
    }

    // ---- what the close reads (#773) ----------------------------------------------------------------------------------

    /// <summary>
    /// S1 with L1 matched, L3 linked and L4 posted (L2 open); a voided statement of three lines; a duplicate (DUP-B
    /// repeats the posted DUP-A's bank reference); an open entry booked 1 Dec.
    /// </summary>
    private static InMemoryKernel MixedNovember()
    {
        var kernel = WithS1();
        Given(
            kernel,
            P,
            BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")),
            new MatchBankEntryToPayment(Id(), E3, "PM-1"),
            Post(E4, To(FinancialCosts)));
        Given(kernel, P, Statement("VOID-1", 0m, Credit(5.00m, bankRef: "V1"), Credit(6.00m, bankRef: "V2"), Debit(1.00m, bankRef: "V3")), new VoidBankStatement(Id(), Lhv, "VOID-1", "wrong file"));
        Given(kernel, P, Statement("DUP-A", 0m, Credit(3.00m, bankRef: "Z1")), Post(EntryId("DUP-A", 1), To(FinancialIncome)), Statement("DUP-B", 3.00m, Credit(3.00m, bankRef: "Z1", date: Nov11)));
        Given(kernel, P, new ImportBankStatement(Id(), Lhv, LhvIban, "DEC-1", Dec1, new DateOnly(2026, 12, 31), Eur, 0m, 7.00m, [Credit(7.00m, bankRef: "D1", date: Dec1)]));
        Assert.Equal(BankEntryStatus.Duplicate, Entry(kernel, EntryId("DUP-B", 1)).Status);
        return kernel;
    }

    [Fact]
    public void The_close_reads_no_entry_that_is_matched_posted_void_duplicate_or_booked_outside_the_period()
    {
        // [SCENARIO] #773: the close of November reads the open set, so of all the entries above it may read L2 only.
        var kernel = MixedNovember();

        var close = PreviewNovember(kernel);

        AssertWarnings(close, Warning(Lhv, 1, Nov12));
        AssertNotRead(close, [E1, E3, E4], "matched or posted");
        AssertNotRead(close, [EntryId("VOID-1", 1), EntryId("VOID-1", 2), EntryId("VOID-1", 3)], "void");
        AssertNotRead(close, [EntryId("DUP-A", 1)], "posted");
        AssertNotRead(close, [EntryId("DUP-B", 1)], "duplicate");
        AssertNotRead(close, [EntryId("DEC-1", 1)], "booked in December");
    }

    /// <summary>
    /// Company, LHV, two open entries (5 and 7 Nov), <paramref name="posted"/> fee entries of November posted to 4500, and
    /// a statement of <paramref name="voided"/> lines voided.
    /// </summary>
    private static InMemoryKernel OpenAndCleared(int posted, int voided)
    {
        var kernel = WithParties();
        Given(kernel, P, Statement("OPEN", 0m, Credit(5.00m, bankRef: "O1", date: new DateOnly(2026, 11, 5), iban: null), Credit(7.00m, bankRef: "O2", date: Nov7, iban: null)));
        Given(kernel, P, Statement("POSTED", 1000.00m, Fees("P", posted)));
        Given(kernel, P, [.. Enumerable.Range(1, posted).Select(i => (Command)Post(EntryId("POSTED", i), To(FinancialCosts)))]);
        Given(kernel, P, Statement("VOIDED", 1000.00m, Fees("V", voided)), new VoidBankStatement(Id(), Lhv, "VOIDED", "wrong file"));
        return kernel;
    }

    [Fact]
    public void Five_hundred_cleared_entries_in_the_period_add_nothing_to_the_close_footprint()
    {
        // [SCENARIO] #773 footprint bound: the same two open entries, with 10 + 10 or 400 + 100 cleared entries (posted,
        // voided) booked in November. The close gives the same warning, reads none of the cleared entries, and touches the
        // same number of names (decision 17's footprint) give or take two; today it reads every entry of the month.
        var small = OpenAndCleared(posted: 10, voided: 10);
        var big = OpenAndCleared(posted: 400, voided: 100);

        var smallClose = PreviewNovember(small);
        var bigClose = PreviewNovember(big);

        AssertWarnings(smallClose, Warning(Lhv, 2, new DateOnly(2026, 11, 5)));
        AssertWarnings(bigClose, Warning(Lhv, 2, new DateOnly(2026, 11, 5)));
        AssertNotRead(bigClose, Enumerable.Range(1, 400).Select(i => EntryId("POSTED", i)), "posted");
        AssertNotRead(bigClose, Enumerable.Range(1, 100).Select(i => EntryId("VOIDED", i)), "void");
        var (smallNames, bigNames) = (Names(smallClose, Company).Count, Names(bigClose, Company).Count);
        Assert.True(bigNames - smallNames <= 2, $"The close touched {smallNames} names with 20 cleared entries and {bigNames} with 500: it must not grow with cleared entries.");
        var bankNames = Names(bigClose, Company).Count(n => n.Category.StartsWith("bank.", StringComparison.Ordinal));
        Assert.True(bankNames <= 2 + 32, $"The close touched {bankNames} bank names for 2 open entries; the open set's rows and the open entries are all it needs.");
    }

    // ---- the open set (BankOpenEntries) -------------------------------------------------------------------------------

    [Fact]
    public void The_open_set_holds_exactly_the_open_entries_as_they_leave_it_and_come_back()
    {
        // [INVARIANT] #773 open set = fold over all events, at each step of BW71's path and the void / re-import path; the
        // row holds it as counts (#867).
        var kernel = WithS1();
        Assert.Equal(4, OpenSet(kernel.Streams()).Sum(c => c.Count));
        AssertOpenSetIsTheOracle(kernel);

        Command[] steps =
        [
            BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")),
            new UnmatchBankEntry(Id(), E1),
            Post(E4, To(FinancialCosts)),
            Reverse(E4, Dec1),
            new MatchBankEntryToPayment(Id(), E3, "PM-1"),
            new ReversePayment(Id(), "PM-1", Nov21),
            new RejectBankEntryProposal(Id(), E2, "not SI-2"),
            new VoidBankStatement(Id(), Lhv, S1Id, "wrong file"),
            S1(),
            Post(E2, To(FinancialIncome)),
        ];
        foreach (var step in steps)
        {
            Given(kernel, P, step);
            AssertOpenSetIsTheOracle(kernel);
        }

        // L1, L3 and L4 are open (one each on 10, 20 and 30 Nov); L2 was the only entry of 12 Nov, so that date is gone.
        Assert.Equal([(Lhv, Nov10, 1), (Lhv, Nov20, 1), (Lhv, Nov30, 1)], OpenSet(kernel.Streams()));
    }

    [Fact]
    public void An_event_that_keeps_every_entry_where_it_was_writes_no_open_set_row()
    {
        // [INVARIANT] No key without a change (the key is ADR 0017's, from the entry's stream and the event): a rejected
        // proposal and a payment recorded without an entry move no entry in or out of the open set, so they leave every
        // open-set row at its version. A posting takes an entry out, so it rewrites a row.
        var kernel = WithS1();
        var before = RowVersions(kernel.Streams());
        Assert.NotEqual("[]", before);

        Given(kernel, P, new RejectBankEntryProposal(Id(), E2, "not SI-2"), BankTestData.Receive(10.00m, Nov11));

        Assert.Equal(before, RowVersions(kernel.Streams()));

        Given(kernel, P, Post(E4, To(FinancialCosts)));

        Assert.NotEqual(before, RowVersions(kernel.Streams()));
        Assert.DoesNotContain(OpenSet(kernel.Streams()), c => c.BookingDate == Nov30); // L4 was the only entry of 30 Nov
    }

    [Fact]
    public void Replay_rebuilds_the_open_set_rows_and_the_close_gives_the_same_warning()
    {
        // [INVARIANT] Replaying events rebuilds identical state: the open-set rows (key, version, content) and the close.
        var kernel = MixedNovember();
        Given(kernel, P, new UnmatchBankEntry(Id(), E1));
        var rows = Rows(kernel.Streams());
        Assert.NotEqual("[]", rows);

        var replayed = kernel.Replay();

        Assert.Equal(rows, Rows(replayed.Streams()));
        AssertWarnings(PreviewNovember(replayed), Warning(Lhv, 2, Nov10));
        AssertWarnings(PreviewNovember(kernel), Warning(Lhv, 2, Nov10));
    }
}
