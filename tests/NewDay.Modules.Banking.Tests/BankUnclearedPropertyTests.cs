using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// docs/specs/home-key-figures.md (#403) Cash <c>UnclearedEntries</c> and Work <c>bank-entries</c> / <c>bank-proposals</c>,
/// ADR 0030: over random sequences of bank commands on two bank accounts (statement imports, duplicates and
/// re-imports, voids, payments recorded for an entry or on their own, matches, unmatches, postings to an account,
/// their reversals and rejected proposals), the company's <c>bank.account-uncleared</c> row always says what the bank
/// lists say: per bank account its open count is the entries listed as unmatched plus those listed as proposed (and the
/// entries whose state is open), and <see cref="BankAccountFigures.OpenEntriesAsync"/> is the count of
/// <c>bank-entry.list?status=unmatched</c> and of <c>bank-proposal.list</c>. The row also equals the one rebuilt from
/// the log. <see cref="KernelProperties.CheckSequences"/> adds simulate = execute, refusals change nothing, balanced
/// entries, audit and replay = state. CsCheck, in memory.
/// </summary>
public sealed class BankUnclearedPropertyTests
{
    private const string Seb = "SEB";

    /// <summary>A statement line the generator knows by heart: its entry id, signed amount, booking date and the bank account's G/L.</summary>
    private sealed record KnownEntry(Guid Id, decimal Amount, DateOnly Date, string Gl);

    /// <summary>A statement template: bank account, IBAN, G/L, statement id, opening balance and lines.</summary>
    private sealed record Template(string Bank, string Iban, string Gl, string StatementId, decimal Opening, BankStatementLine[] Lines)
    {
        public ImportBankStatement Command(Guid id) =>
            new(id, Bank, Iban, StatementId, Nov1, Nov30, Eur, Opening, Opening + Lines.Sum(l => l.Amount), Lines);
    }

    /// <summary>
    /// LHV-A is S1's lines (a reference proposal for SI-1, a remittance proposal for SI-2, an end-to-end link to PM-1, a
    /// fee); LHV-B repeats L1's bank reference (a duplicate while LHV-A stands) next to new lines; the SEB statements do the
    /// same on the second account.
    /// </summary>
    private static readonly Template[] Templates =
    [
        new(Lhv, LhvIban, BankGl, "LHV-A", 1000.00m, [L1, L2, L3, L4]),
        new(Lhv, LhvIban, BankGl, "LHV-B", 555.50m, [Credit(434.00m, reference: "13", bankRef: "A1"), Debit(1000.00m, endToEndId: "PM-1", bankRef: "B2"), Credit(124.00m, remittance: "Arve SI-2", bankRef: "B3", date: Nov12)]),
        new(Seb, SebIban, SecondBank, "SEB-A", 0.00m, [Credit(434.00m, reference: "13", bankRef: "S1"), Debit(1000.00m, endToEndId: "PM-1", bankRef: "S2"), Credit(50.00m, bankRef: "S3", date: Nov12)]),
        new(Seb, SebIban, SecondBank, "SEB-B", 0.00m, [Credit(434.00m, reference: "13", bankRef: "S1"), Debit(25.00m, bankRef: "S4")]),
    ];

    private static readonly KnownEntry[] Known =
    [
        .. Templates.SelectMany(t => t.Lines.Select((l, i) => new KnownEntry(EntryId(t.StatementId, i + 1, t.Bank), l.Amount, l.BookingDate, t.Gl))),
    ];

    private static readonly string[] PaymentNos = ["PR-1", "PR-2", "PR-3", "PR-4", "PM-1", "PM-2", "PM-3"];

    private static readonly string[] Contras = [OperatingExpenses, FinancialIncome];

    private static readonly Gen<KnownEntry> AnEntry = Gen.OneOf(Known);

    private static Command Payment(KnownEntry e, Guid? entry) => e.Amount > 0
        ? BankTestData.Receive(e.Amount, e.Date, bankAccount: e.Gl, bankEntryId: entry)
        : Pay(-e.Amount, e.Date, bankAccount: e.Gl, bankEntryId: entry);

    private static readonly Gen<Command> Commands = Gen.Frequency(
        (5, Gen.OneOf(Templates).Select(t => (Command)t.Command(Id()))),
        (1, Gen.OneOf(Templates).Select(t => (Command)new VoidBankStatement(Id(), t.Bank, t.StatementId, "redo"))),
        (2, AnEntry.Select(e => Payment(e, e.Id))),
        (1, AnEntry.Select(e => Payment(e, null))),
        (2, Gen.Select(AnEntry, Gen.OneOf(PaymentNos), (e, no) => (Command)new MatchBankEntryToPayment(Id(), e.Id, no))),
        (2, AnEntry.Select(e => (Command)new UnmatchBankEntry(Id(), e.Id))),
        (2, Gen.Select(AnEntry, Gen.OneOf(Contras), (e, account) => (Command)Post(e.Id, To(account)))),
        (2, Gen.Select(AnEntry, Gen.Bool, (e, later) => (Command)Reverse(e.Id, later ? Dec1 : e.Date))),
        (2, AnEntry.Select(e => (Command)new RejectBankEntryProposal(Id(), e.Id, "not this one"))));

    /// <summary>
    /// Random plans of one command each, with a posting followed at once by its reversal mixed in (a random posting and a
    /// random reversal of the same entry rarely meet among the entries), and likewise a payment recorded for an entry
    /// followed by the entry's unmatch.
    /// </summary>
    private static readonly Gen<Command[][]> Sequences = Gen.Frequency(
            (6, Commands.Select(c => new[] { new[] { c } })),
            (1, Gen.Select(AnEntry, Gen.OneOf(Contras), Gen.Bool, (e, account, later) => new[] { new Command[] { Post(e.Id, To(account)) }, [Reverse(e.Id, later ? Dec1 : e.Date)] })),
            (1, AnEntry.Select(e => new[] { new[] { Payment(e, e.Id) }, new Command[] { new UnmatchBankEntry(Id(), e.Id) } })))
        .Array[1, 20]
        .Select(steps => steps.SelectMany(s => s).ToArray());

    /// <summary>Company, pack, LHV on 1020 and SEB on 1021, C, D, V, SI-1, SI-2 and PM-1 1000.00 to V on 20 Nov (so LHV-A's L3 proposes a link).</summary>
    private static InMemoryKernel TwoBankKernel()
    {
        var kernel = BankTestData.NewKernel(
            null,
            NewLhv(),
            new Finance.CreateAccount(Id(), SecondBank, "Pank SEB", Finance.AccountCategory.Asset),
            NewLhv(code: Seb, iban: SebIban, glAccount: SecondBank, bic: null, name: "SEB"),
            NewCustomer(),
            NewCustomer(CustomerD, CustomerDName),
            NewVendor());
        Given(kernel, P, Si1(), Si2(), Pay(1000.00m));
        return kernel;
    }

    private static T Sync<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static readonly Dictionary<Type, int> Seen = [];

    private static void CountPaths(InMemoryKernel kernel)
    {
        foreach (var type in kernel.Log.Select(r => r.Event.GetType()))
        {
            Seen[type] = Seen.GetValueOrDefault(type) + 1;
        }
    }

    private static void UnclearedIsWhatTheListsSay(InMemoryKernel kernel)
    {
        CountPaths(kernel);
        var unmatched = Sync(BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, ("status", "unmatched")));
        var proposed = Sync(BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, ("status", "proposed")));
        var proposals = Sync(BankReads.AllAsync<BankProposalListRow>(kernel, BankReadNames.ProposalList));
        var open = kernel.Streams().Values.Select(s => s.State).OfType<BankEntryState>().Where(e => e.Status == BankEntryStatus.Open).ToArray();
        var uncleared = Sync(BankAccountFigures.UnclearedAsync(Scope(kernel), Ct));
        var row = kernel.State<BankUnclearedState>(BankAccountFigures.Uncleared(Company));

        foreach (var bank in new[] { Lhv, Seb })
        {
            var listedUnmatched = unmatched.Count(r => r.BankAccount == bank);
            var listedProposed = proposed.Count(r => r.BankAccount == bank);
            var expected = new { bank, open = listedUnmatched + listedProposed, proposed = listedProposed };

            // The money card's uncleared count and the row's own counts, per bank account.
            Assert.Equal(expected.open, uncleared.GetValueOrDefault(bank));
            Assert.Equal(open.Count(e => e.Entry.BankAccount == bank), uncleared.GetValueOrDefault(bank));
            var counted = row?.Accounts.SingleOrDefault(a => a.BankAccount == bank);
            Assert.Equal(expected, new { bank, open = counted?.Count ?? 0, proposed = counted?.Proposed ?? 0 });

            // The proposal list and the entry list's "proposed" are the same entries.
            Assert.Equal(listedProposed, proposals.Count(r => r.BankAccount == bank));
        }

        // A bank account without open entries carries no zero row that would differ from a rebuilt one.
        Assert.All(row?.Accounts ?? [], a => Assert.True(a.Count > 0 && a.Proposed >= 0 && a.Proposed <= a.Count, Json(a)));

        // The work card's two counts.
        var counts = Sync(BankAccountFigures.OpenEntriesAsync(Scope(kernel), Ct));
        Assert.Equal(new BankOpenEntryCounts(unmatched.Count, proposals.Count), counts);

        // The live row is the row rebuilt from the log.
        var rebuilt = KernelRebuild.SyncProjectionRows(kernel.Catalog, kernel.Log, [BankAccountFigures.UnclearedCategory]);
        Assert.Equal(Json(rebuilt.GetValueOrDefault(BankAccountFigures.Uncleared(Company)).State), Json(row));

        if (open.Length > 0 && unmatched.Count > 0 && proposals.Count > 0)
        {
            Seen[typeof(BankUnclearedPropertyTests)] = Seen.GetValueOrDefault(typeof(BankUnclearedPropertyTests)) + 1;
        }
    }

    /// <summary>The paths that change an entry back to open or away from it.</summary>
    private static readonly Type[] CoveredPaths =
    [
        typeof(BankEntryImported), typeof(BankEntryMatched), typeof(BankEntryUnmatched), typeof(BankEntryVoided),
        typeof(BankEntryPostedToAccount), typeof(BankEntryPostingReversed), typeof(BankEntryProposalRejected),
    ];

    /// <summary>
    /// A fixed sequence through every path: LHV-A imported (L1 proposed for SI-1, L2 for SI-2), L1's proposal rejected, a
    /// payment recorded for L1 and L1 unmatched, the fee L4 posted and reversed, SEB-A imported and voided. It ends with L1
    /// and L4 unmatched and L2 still proposed.
    /// </summary>
    private static Command[][] DirectedPaths()
    {
        KnownEntry Line(string statementId, int line) => Known.Single(k => k.Id == EntryId(statementId, line, Templates.Single(t => t.StatementId == statementId).Bank));
        var l1 = Line("LHV-A", 1);
        var l4 = Line("LHV-A", 4);
        var lhvA = Templates.Single(t => t.StatementId == "LHV-A");
        var sebA = Templates.Single(t => t.StatementId == "SEB-A");
        return
        [
            [lhvA.Command(Id())],
            [new RejectBankEntryProposal(Id(), l1.Id, "not this one")],
            [Payment(l1, l1.Id)],
            [new UnmatchBankEntry(Id(), l1.Id)],
            [Post(l4.Id, To(OperatingExpenses))],
            [Reverse(l4.Id, l4.Date)],
            [sebA.Command(Id())],
            [new VoidBankStatement(Id(), Seb, "SEB-A", "redo")],
        ];
    }

    [Fact]
    public void The_uncleared_row_counts_exactly_the_entries_the_bank_lists_show_as_unmatched_and_proposed()
    {
        // [INVARIANT] home-key-figures Cash UnclearedEntries = "its entries that are unmatched or proposed now"; Work
        // bank-entries = bank-entry.list?status=unmatched, bank-proposals = bank-proposal.list (ADR 0030: read from the
        // bank.account-uncleared row); replay rebuilds the row.
        Seen.Clear();
        KernelProperties.CheckSequences(
            TwoBankKernel,
            Sequences,
            UnclearedIsWhatTheListsSay,
            iterations: 60);

        // The same property on a fixed sequence that reaches every path on every run: the random plans reach a rejection
        // only when a reject happens to meet an entry that is proposed at that moment (#568).
        KernelProperties.CheckSequences(
            TwoBankKernel,
            Gen.Const(DirectedPaths()),
            kernel =>
            {
                var reached = kernel.Log.Select(r => r.Event.GetType()).ToHashSet();
                Assert.All(CoveredPaths, path => Assert.Contains(path, reached));
                var both = Seen.GetValueOrDefault(typeof(BankUnclearedPropertyTests));
                UnclearedIsWhatTheListsSay(kernel);
                Assert.True(Seen.GetValueOrDefault(typeof(BankUnclearedPropertyTests)) > both, "The directed sequence must end with unmatched entries and proposals both open.");
            },
            iterations: 1);

        // No coverage assert over Seen after the runs: the fixed run above reaches every path and the end state with
        // both open on every run (its own asserts), so one over the counts would always pass.
    }
}
