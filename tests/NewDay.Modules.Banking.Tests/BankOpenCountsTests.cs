using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Banking.Tests.BankOpenSetKit;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// #867 (option 2): the bank open set (<see cref="BankOpenEntries"/>) holds, per company, how many open entries each bank
/// account has on each booking date (<see cref="BankOpenCountsRow"/>), not the entries. A set forgives an entry taken out
/// twice, or one that was never in; a count does not, and then the period-close warning is wrong without an error. So
/// several entries and their duplicates share a booking date here, and each test checks the counts and the close's warning
/// (<see cref="BankOpenSetKit.OpenSet"/> also fails on a count below one). In memory; the upgrade from the row of entries and
/// parallel commands are in <see cref="BankOpenCountsPostgresTests"/>, random histories in
/// <see cref="BankOpenCountsPropertyTests"/>.
/// </summary>
public sealed class BankOpenCountsTests
{
    private const string Seb = "SEB";

    private static InMemoryKernel WithLhv() => NewKernel(null, NewLhv());

    /// <summary>The counts, and the bank warnings the close of November gives (none when <paramref name="warnings"/> is empty).</summary>
    private static void AssertCounts(InMemoryKernel kernel, (string BankAccount, DateOnly BookingDate, int Count)[] counts, params TypedError[] warnings)
    {
        Assert.Equal(counts, OpenSet(kernel.Streams()));
        var close = kernel.Simulate(P, CommandPlan.Of(new ClosePeriod(Id(), Nov1)));
        Assert.True(close.Succeeded, Json(close.Errors));
        Assert.Equal(Json(warnings.Length == 0 ? null : warnings), Json(ClosedWarnings(close)));
    }

    private static long Version(InMemoryKernel kernel) => kernel.Streams()[BankOpenEntries.Row(Company)].Version;

    // ---- what the row holds -------------------------------------------------------------------------------------------

    [Fact]
    public void The_row_counts_the_open_entries_of_each_bank_account_on_each_booking_date()
    {
        // [SCENARIO] #867: LHV has three entries on 10 Nov (from two statements) and one on 12 Nov, SEB one on 5 Nov and one
        // on 10 Nov. The same date on two bank accounts is two counts.
        var kernel = NewKernel(
            null,
            NewLhv(),
            new CreateAccount(Id(), SecondBank, "Pank SEB", AccountCategory.Asset),
            NewLhv(code: Seb, iban: SebIban, glAccount: SecondBank, bic: null, name: "SEB"));

        Given(
            kernel,
            P,
            Statement("A", 0m, Credit(1.00m, bankRef: "A1"), Credit(2.00m, bankRef: "A2"), Credit(3.00m, bankRef: "A3", date: Nov12)),
            Statement("B", 6.00m, Credit(4.00m, bankRef: "B1")),
            new ImportBankStatement(Id(), Seb, SebIban, "S", Nov1, Nov30, Eur, 0m, 11.00m, [Credit(5.00m, bankRef: "S1"), Credit(6.00m, bankRef: "S2", date: Nov5)]));

        AssertCounts(kernel, [(Lhv, Nov10, 3), (Lhv, Nov12, 1), (Seb, Nov5, 1), (Seb, Nov10, 1)], Warning(Lhv, 4, Nov10), Warning(Seb, 2, Nov5));
    }

    [Fact]
    public void Each_company_counts_its_own_open_entries()
    {
        // [SCENARIO] #867 "per company": the same bank account code, IBAN, statement and date in two companies are counted in
        // each company's own row, and posting one company's entry leaves the other's row as it is.
        var kernel = WithLhv();
        var other = P with { Company = new CompanyId(new Guid("00000000-0000-4000-8000-000000008670")) };
        Given(kernel, other, NewCompany() with { CompanyId = other.Company.Value }, ApplyPack(), NewLhv());
        Given(kernel, P, Statement("A", 0m, Credit(1.00m, bankRef: "A1"), Credit(2.00m, bankRef: "A2")));
        Given(kernel, other, Statement("A", 0m, Credit(1.00m, bankRef: "A1")));
        IReadOnlyList<BankOpenCount>? Counts(CompanyId company) => (kernel.Streams().GetValueOrDefault(BankOpenEntries.Row(company)).State as BankOpenCountsRow)?.Counts;
        Assert.Equal([new BankOpenCount(Lhv, Nov10, 2)], Counts(Company) ?? []);
        Assert.Equal([new BankOpenCount(Lhv, Nov10, 1)], Counts(other.Company) ?? []);

        Given(kernel, other, Post(BankEntries.Id(Tenant, other.Company, Lhv, "A", 1), To(FinancialIncome)));

        Assert.Empty(Counts(other.Company) ?? []);
        AssertCounts(kernel, [(Lhv, Nov10, 2)], Warning(Lhv, 2, Nov10));
    }

    // ---- a date's count goes down to one, then the date leaves the row -----------------------------------------------

    [Fact]
    public void Clearing_one_of_two_entries_of_a_date_keeps_the_date_and_clearing_the_last_takes_it_out()
    {
        // [SCENARIO] #867 "a date with zero open entries leaves the row": two entries on 10 Nov, one on 12 Nov. The first date
        // stays 10 Nov while one entry of it is open, then moves to 12 Nov; with nothing open there is no count and no
        // warning; a reversal brings the date back with one.
        var kernel = WithLhv();
        Given(kernel, P, Statement("A", 0m, Credit(1.00m, bankRef: "A1"), Credit(2.00m, bankRef: "A2"), Credit(3.00m, bankRef: "A3", date: Nov12)));
        AssertCounts(kernel, [(Lhv, Nov10, 2), (Lhv, Nov12, 1)], Warning(Lhv, 3, Nov10));

        Given(kernel, P, Post(EntryId("A", 1), To(FinancialIncome)));
        AssertCounts(kernel, [(Lhv, Nov10, 1), (Lhv, Nov12, 1)], Warning(Lhv, 2, Nov10));

        Given(kernel, P, Post(EntryId("A", 2), To(FinancialIncome)));
        AssertCounts(kernel, [(Lhv, Nov12, 1)], Warning(Lhv, 1, Nov12));

        Given(kernel, P, Post(EntryId("A", 3), To(FinancialIncome)));
        AssertCounts(kernel, []);

        Given(kernel, P, Reverse(EntryId("A", 2), Nov30));
        AssertCounts(kernel, [(Lhv, Nov10, 1)], Warning(Lhv, 1, Nov10));
    }

    // ---- a count never goes below one --------------------------------------------------------------------------------

    [Fact]
    public void Voiding_a_statement_takes_one_off_per_open_entry_and_nothing_for_a_duplicate_of_the_same_date()
    {
        // [SCENARIO] #867 "a count must never go negative": DUP-A's entry (Z1, 10 Nov) is open. MIX repeats Z1 on 10 Nov (a
        // duplicate, never counted) next to new entries on 10 and 11 Nov. Voiding MIX takes its two open entries out; one
        // off for the duplicate as well would empty 10 Nov, and the close would miss DUP-A's entry.
        var kernel = WithLhv();
        Given(
            kernel,
            P,
            Statement("DUP-A", 0m, Credit(3.00m, bankRef: "Z1")),
            Statement("MIX", 3.00m, Credit(3.00m, bankRef: "Z1"), Credit(4.00m, bankRef: "M1"), Credit(5.00m, bankRef: "M2", date: Nov11)));
        Assert.Equal(BankEntryStatus.Duplicate, Entry(kernel, EntryId("MIX", 1)).Status);
        AssertCounts(kernel, [(Lhv, Nov10, 2), (Lhv, Nov11, 1)], Warning(Lhv, 3, Nov10));

        Given(kernel, P, new VoidBankStatement(Id(), Lhv, "MIX", "wrong file"));

        Assert.Equal(BankEntryStatus.Void, Entry(kernel, EntryId("MIX", 1)).Status);
        AssertCounts(kernel, [(Lhv, Nov10, 1)], Warning(Lhv, 1, Nov10));

        // A statement whose only entry is a duplicate, voided: the counts stay. (The row's version may move here: the void
        // event does not say that the entry was never open, see BankOpenSetKit.RowVersions.)
        Given(kernel, P, Statement("DUP-B", 3.00m, Credit(3.00m, bankRef: "Z1")), new VoidBankStatement(Id(), Lhv, "DUP-B", "wrong file"));

        AssertCounts(kernel, [(Lhv, Nov10, 1)], Warning(Lhv, 1, Nov10));
    }

    [Fact]
    public void An_entry_imported_again_on_another_date_takes_nothing_off_its_old_date()
    {
        // [SCENARIO] #867: KEEP's and MOVE's entries are booked on 10 Nov. MOVE is voided (one off) and imported again with
        // its line on 20 Nov (same statement id and line, so the same entry). 10 Nov keeps KEEP's entry: one off again for
        // the date the void entry had would empty it.
        var kernel = WithLhv();
        Given(kernel, P, Statement("KEEP", 0m, Credit(1.00m, bankRef: "K1")), Statement("MOVE", 1.00m, Credit(2.00m, bankRef: "V1")));
        AssertCounts(kernel, [(Lhv, Nov10, 2)], Warning(Lhv, 2, Nov10));

        Given(kernel, P, new VoidBankStatement(Id(), Lhv, "MOVE", "wrong booking date"));
        AssertCounts(kernel, [(Lhv, Nov10, 1)], Warning(Lhv, 1, Nov10));

        Given(kernel, P, Statement("MOVE", 1.00m, Credit(2.00m, bankRef: "V1", date: Nov20)));

        Assert.Equal((BankEntryStatus.Open, Nov20), (Entry(kernel, EntryId("MOVE", 1)).Status, Entry(kernel, EntryId("MOVE", 1)).Entry.BookingDate));
        AssertCounts(kernel, [(Lhv, Nov10, 1), (Lhv, Nov20, 1)], Warning(Lhv, 2, Nov10));
    }

    public enum WayOut
    {
        Match,
        Post,
        Void,
    }

    [Theory]
    [InlineData(WayOut.Match)]
    [InlineData(WayOut.Post)]
    [InlineData(WayOut.Void)]
    public void An_entry_the_row_never_counted_is_cleared_without_a_count_below_one_and_without_touching_another_count(WayOut way)
    {
        // [SCENARIO] #867 "a count must never go negative": an app server of the previous release that still runs beside this
        // one imports a statement and does not write the counts (ADR 0023 item 7, "Rolling deploys"); its entry is then
        // cleared here. The row has no count for the entry's date: it must not hold -1, no other count pays for the entry,
        // and the command is not stopped. RebuildProjectionsAsync then puts the row right, as for every projection.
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

        // The registered fold of the event, on a row that does not know the entry: it has another date of the bank account,
        // and the entry's date on another bank account.
        var (row, fold) = Assert.Single(kernel.Catalog.SyncProjectionsOf(stream, cleared, before, after), r => r.Row.Category == BankOpenEntries.Category);
        Assert.Equal(BankOpenEntries.Row(Company), row);
        BankOpenCount[] others = [new(Lhv, Nov12, 2), new(Seb, before.Entry.BookingDate, 1)];

        Assert.Equal(others, Assert.IsType<BankOpenCountsRow>(fold(new BankOpenCountsRow(others))).Counts);
        Assert.Empty((fold(null) as BankOpenCountsRow)?.Counts ?? []);
    }

    // ---- what moves the row's version ---------------------------------------------------------------------------------

    [Fact]
    public void The_row_version_moves_once_for_each_entry_that_opens_or_clears_and_for_nothing_else()
    {
        // [INVARIANT] #867 "a duplicate import and events that do not change openness must not move the row's version": S1
        // opens four entries, so the row is at version 4. A rejected proposal, an outside proposal, a payment recorded
        // without an entry and a duplicate import leave it there. A new line next to a duplicate moves it by one, not two.
        var kernel = WithS1();
        Assert.Equal(4, Version(kernel));
        var counts = OpenSet(kernel.Streams());

        Given(
            kernel,
            P,
            new RejectBankEntryProposal(Id(), E2, "not SI-2"),
            new ProposeBankEntryMatch(Id(), E1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", 400.00m), Apply("SI-2", 34.00m)], "acme-recon"),
            BankTestData.Receive(10.00m, Nov11),
            Statement("DUP", 555.50m, Credit(434.00m, bankRef: "A1")));

        Assert.Equal(BankEntryStatus.Duplicate, Entry(kernel, EntryId("DUP", 1)).Status);
        Assert.Equal(4, Version(kernel));
        Assert.Equal(counts, OpenSet(kernel.Streams()));

        Given(kernel, P, Statement("NEW", 989.50m, Credit(434.00m, bankRef: "A1"), Credit(7.00m, bankRef: "N1", date: Nov11)));
        Assert.Equal(5, Version(kernel));

        Given(kernel, P, Post(E4, To(FinancialCosts)));
        Assert.Equal(6, Version(kernel));

        Given(kernel, P, Reverse(E4, Dec1));
        Assert.Equal(7, Version(kernel));
        Assert.Equal([(Lhv, Nov10, 1), (Lhv, Nov11, 1), (Lhv, Nov12, 1), (Lhv, Nov20, 1), (Lhv, Nov30, 1)], OpenSet(kernel.Streams()));
    }

    [Fact]
    public void A_retried_command_moves_no_count()
    {
        // [INVARIANT] Idempotent retries: the import and the posting sent again (same command ids, new plans) return their
        // stored results; a second import or removal would show in the count.
        var kernel = WithLhv();
        Command[] commands =
        [
            Statement("A", 0m, Credit(1.00m, bankRef: "A1"), Credit(2.00m, bankRef: "A2"), Credit(3.00m, bankRef: "A3")),
            Post(EntryId("A", 1), To(FinancialIncome)),
        ];
        Given(kernel, P, commands);
        AssertCounts(kernel, [(Lhv, Nov10, 2)], Warning(Lhv, 2, Nov10));
        var row = Rows(kernel.Streams());

        Given(kernel, P, commands);

        Assert.Equal(row, Rows(kernel.Streams()));
    }

    // ---- the row's size and the plans' footprints -------------------------------------------------------------------

    [Fact]
    public void The_row_grows_with_the_booking_dates_not_with_the_entries()
    {
        // [SCENARIO] #867: 28 entries on 28 dates, then 1,000 more on the same 28 dates. The row still has 28 counts, and its
        // JSON (what PostgreSQL stores and rewrites on every bank-entry command) is longer only by the counts' extra digit;
        // the row of entries grew by 98 bytes an entry. One entry on a new date adds one count.
        var kernel = WithLhv();
        int Stored() => Json(kernel.Streams()[BankOpenEntries.Row(Company)].State).Length;
        Given(kernel, P, Statement("A", 1000.00m, Fees("A", 28)));
        Assert.Equal(28, OpenSet(kernel.Streams()).Length);
        var few = Stored();

        Given(kernel, P, Statement("B", 1000.00m, Fees("B", 500)), Statement("C", 1000.00m, Fees("C", 500)));

        var many = OpenSet(kernel.Streams());
        Assert.Equal((28, 1028), (many.Length, many.Sum(c => c.Count)));
        Assert.True(Stored() - few <= 2 * 28, $"1,000 more open entries on the same 28 dates made the row {Stored() - few} characters longer (it was {few}).");

        Given(kernel, P, Statement("D", 1000.00m, Debit(1.00m, bankRef: "D1", date: Nov1)));
        Assert.Equal(29, OpenSet(kernel.Streams()).Length);
    }

    /// <summary>A kernel with the company, the pack and LHV (and <paramref name="more"/>) whose plans may touch at most <paramref name="limit"/> names.</summary>
    private static InMemoryKernel WithLimit(int limit, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules())) { MaxPlanFootprint = limit };
        Given(kernel, P, [NewCompany(), ApplyPack(), NewLhv(), .. more]);
        return kernel;
    }

    private static ImportBankStatement Import500() => BankPartsTestData.Import(BankPartsTestData.Big("LHV-500", 500, prefix: "F"));

    [Fact]
    public void An_import_of_500_lines_still_touches_at_most_1010_names()
    {
        // [SCENARIO] #867 footprints, as measured with the row of entries (#864): one row per company, and no name for the
        // category it replaces. B110's own limit (1,020) would let ten more names through.
        Given(WithLimit(1010), P, Import500());
    }

    [Fact]
    public void An_import_of_500_credits_that_each_propose_an_invoice_still_touches_at_most_2010_names()
    {
        // [SCENARIO] #867 footprints: B114's plan, measured at 2,010 names (#864).
        var kernel = WithLimit(2010, NewCustomer());
        var lines = new List<BankStatementLine>();
        for (var i = 1; i <= 500; i++)
        {
            var posted = Ok(kernel, P, new PostSalesInvoice(Id(), CustomerC, Nov5, [new SalesLine("Consulting", 1m, 10.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Exempt)]));
            lines.Add(Credit(10.00m, reference: Item(kernel, Assert.Single(posted.Numbers).Value).Item.PaymentReference, bankRef: $"B{i}"));
        }

        var imported = Ok(kernel, P, Statement("LHV-REF-500", 0m, [.. lines]));

        Assert.All(All<BankEntryImported>(imported), e => Assert.NotNull(e.Proposal));
    }

    [Fact]
    public void The_void_of_500_entries_still_touches_at_most_505_names()
    {
        // [SCENARIO] #867 footprints: B122's void, measured at 505 names (#864). The statement and its entries are given as
        // the events their import wrote (the import itself is 1,010 names).
        var source = WithLhv();
        Given(source, P, Import500());
        var kernel = WithLimit(505);
        foreach (var stream in source.Log.Where(r => r.Stream.Category is BankStreams.StatementCategory or BankStreams.EntryCategory).GroupBy(r => r.Stream))
        {
            kernel.Seed(stream.Key, [.. stream.Select(r => r.Event)]);
        }

        Assert.Equal(BankEntryStatus.Open, Entry(kernel, EntryId("LHV-500", 500)).Status);

        var voided = Ok(kernel, P, new VoidBankStatement(Id(), Lhv, "LHV-500", "wrong file"));

        Assert.Equal(500, All<BankEntryVoided>(voided).Length);
    }
}
