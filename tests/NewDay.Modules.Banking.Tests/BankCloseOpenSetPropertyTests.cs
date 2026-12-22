using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Banking.Tests.BankOpenSetKit;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// #773, the bank half, as properties over random histories on two bank accounts with entries booked in October,
/// November and December (imports, duplicates, voids and re-imports, payments recorded for an entry, links, unmatches,
/// postings to an account and their reversals, rejected proposals): (1) the close warning equals the full scan, a fold over
/// every logged event, for any period (this holds before and after #773: behaviour unchanged); (2) the open set
/// <see cref="BankOpenEntries"/> counts exactly the entries the fold says are open, per bank account and booking date
/// (#867), and the close of November reads no entry that is not open in November (#773). <see cref="KernelProperties.CheckSequences"/> adds simulate = execute,
/// refusals change nothing, balanced entries, audit and replay = state (so replay rebuilds the open-set rows). CsCheck,
/// in memory.
/// </summary>
public sealed class BankCloseOpenSetPropertyTests
{
    private const string Seb = "SEB";
    private static readonly DateOnly Oct1 = new(2026, 10, 1);
    private static readonly DateOnly Oct20 = new(2026, 10, 20);
    private static readonly DateOnly Oct31 = new(2026, 10, 31);
    private static readonly DateOnly Dec15 = new(2026, 12, 15);
    private static readonly DateOnly Dec31 = new(2026, 12, 31);

    /// <summary>The periods the slot is asked for: each month, the quarter and a range across two months.</summary>
    private static readonly (DateOnly Start, DateOnly End)[] Ranges = [(Oct1, Oct31), (Nov1, Nov30), (Dec1, Dec31), (Oct1, Dec31), (Nov15, Dec15)];

    private sealed record KnownEntry(Guid Id, decimal Amount, DateOnly Date, string Gl);

    private sealed record Template(string Bank, string Iban, string Gl, string StatementId, decimal Opening, BankStatementLine[] Lines)
    {
        public ImportBankStatement Command(Guid id) => QuarterStatement(Bank, Iban, StatementId, Opening, Lines) with { CommandId = id };
    }

    /// <summary>
    /// LHV-A is S1 (November: a reference proposal for SI-1, a remittance proposal for SI-2, an end-to-end link to PM-1, a
    /// fee); LHV-Q books on 31 Oct, 1 Dec and 30 Nov, the last repeating L1's bank reference (a duplicate while LHV-A
    /// stands); SEB-A is November's, SEB-Q books on 20 Oct (repeating SEB-A's S1, a duplicate while SEB-A stands) and 15 Dec.
    /// </summary>
    private static readonly Template[] Templates =
    [
        new(Lhv, LhvIban, BankGl, "LHV-A", 1000.00m, [L1, L2, L3, L4]),
        new(Lhv, LhvIban, BankGl, "LHV-Q", 555.50m, [Credit(9.00m, bankRef: "Q1", date: Oct31, iban: null), Debit(2.00m, bankRef: "Q2", date: Dec1), Credit(434.00m, reference: "13", bankRef: "A1", date: Nov30)]),
        new(Seb, SebIban, SecondBank, "SEB-A", 0.00m, [Credit(434.00m, reference: "13", bankRef: "S1"), Debit(1000.00m, endToEndId: "PM-1", bankRef: "S2"), Credit(50.00m, bankRef: "S3", date: Nov12)]),
        new(Seb, SebIban, SecondBank, "SEB-Q", 0.00m, [Credit(434.00m, reference: "13", bankRef: "S1", date: Oct20), Debit(25.00m, bankRef: "S4", date: Dec15)]),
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
        (2, Gen.Select(AnEntry, Gen.Bool, (e, later) => (Command)Reverse(e.Id, later ? Dec31 : e.Date))),
        (1, AnEntry.Select(e => (Command)new RejectBankEntryProposal(Id(), e.Id, "not this one"))));

    /// <summary>Random plans of one command, with a posting followed by its reversal and a payment for an entry followed by its unmatch mixed in.</summary>
    private static readonly Gen<Command[][]> Sequences = Gen.Frequency(
            (6, Commands.Select(c => new[] { new[] { c } })),
            (1, Gen.Select(AnEntry, Gen.OneOf(Contras), Gen.Bool, (e, account, later) => new[] { new Command[] { Post(e.Id, To(account)) }, [Reverse(e.Id, later ? Dec31 : e.Date)] })),
            (1, AnEntry.Select(e => new[] { new[] { Payment(e, e.Id) }, new Command[] { new UnmatchBankEntry(Id(), e.Id) } })))
        .Array[1, 20]
        .Select(steps => steps.SelectMany(s => s).ToArray());

    /// <summary>Company, pack, LHV on 1020 and SEB on 1021, C, D, V, SI-1, SI-2 and PM-1 1000.00 to V on 20 Nov.</summary>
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

    /// <summary>
    /// A fixed sequence through every path: LHV-A and LHV-Q imported (a duplicate of L1), L1's proposal rejected, L1
    /// matched and unmatched, the fee L4 posted and the posting reversed after the period, SEB-A imported, voided and
    /// imported again, SEB-Q imported, PM-1 linked to L3.
    /// </summary>
    private static Command[][] DirectedPaths()
    {
        KnownEntry Line(string statementId, int line) => Known.Single(k => k.Id == EntryId(statementId, line, Templates.Single(t => t.StatementId == statementId).Bank));
        Template Of(string statementId) => Templates.Single(t => t.StatementId == statementId);
        var (l1, l3, l4) = (Line("LHV-A", 1), Line("LHV-A", 3), Line("LHV-A", 4));
        return
        [
            [Of("LHV-A").Command(Id())],
            [Of("LHV-Q").Command(Id())],
            [new RejectBankEntryProposal(Id(), l1.Id, "not this one")],
            [Payment(l1, l1.Id)],
            [new UnmatchBankEntry(Id(), l1.Id)],
            [Post(l4.Id, To(OperatingExpenses))],
            [Reverse(l4.Id, Dec31)],
            [Of("SEB-A").Command(Id())],
            [new VoidBankStatement(Id(), Seb, "SEB-A", "redo")],
            [Of("SEB-A").Command(Id())],
            [Of("SEB-Q").Command(Id())],
            [new MatchBankEntryToPayment(Id(), l3.Id, "PM-1")],
        ];
    }

    /// <summary>The paths that move an entry in or out of the open set.</summary>
    private static readonly Type[] CoveredPaths =
    [
        typeof(BankEntryImported), typeof(BankEntryMatched), typeof(BankEntryUnmatched), typeof(BankEntryVoided),
        typeof(BankEntryPostedToAccount), typeof(BankEntryPostingReversed), typeof(BankEntryProposalRejected),
    ];

    private static T Sync<T>(Task<T> task) => task.GetAwaiter().GetResult();

    /// <summary>The fold agrees with the kernel's own entry states, so a wrong oracle cannot make a property pass.</summary>
    private static IReadOnlyDictionary<Guid, OracleEntry> CheckedFold(InMemoryKernel kernel)
    {
        var oracle = Fold(kernel.Log);
        var states = kernel.Streams().Values.Select(s => s.State).OfType<BankEntryState>().ToArray();
        Assert.Equal(
            Json(states.Select(s => new { s.Entry.EntryId, s.Status }).OrderBy(s => s.EntryId)),
            Json(oracle.Values.Select(e => new { e.EntryId, e.Status }).OrderBy(s => s.EntryId)));
        return oracle;
    }

    private static int s_withWarnings;

    private static void WarningsAreTheFullScan(InMemoryKernel kernel)
    {
        var oracle = CheckedFold(kernel);
        foreach (var (start, end) in Ranges)
        {
            var expected = Expected(oracle.Values, start, end);
            Assert.Equal(Json(expected), Json(Sync(SlotAsync(kernel, P, start, end))));
            s_withWarnings += expected.Length > 0 ? 1 : 0;
        }

        var close = kernel.Simulate(P, CommandPlan.Of(new ClosePeriod(Id(), Nov1)));
        var november = Expected(oracle.Values, Nov1, Nov30);
        Assert.Equal(Json(november.Length == 0 ? null : november), Json(ClosedWarnings(close)));
    }

    private static int s_openEntries;

    private static void OpenSetIsTheFoldAndTheCloseReadsNothingElse(InMemoryKernel kernel)
    {
        var oracle = CheckedFold(kernel);
        var open = OpenOf(oracle.Values);
        Assert.Equal(open, OpenSet(kernel.Streams()));
        s_openEntries += open.Sum(c => c.Count);

        var close = kernel.Simulate(P, CommandPlan.Of(new ClosePeriod(Id(), Nov1)));
        AssertNotRead(close, oracle.Values.Where(e => e.Status != BankEntryStatus.Open).Select(e => e.EntryId), "not open");
        AssertNotRead(close, oracle.Values.Where(e => e.BookingDate < Nov1 || e.BookingDate > Nov30).Select(e => e.EntryId), "booked outside November");
    }

    [Fact]
    public void The_close_warning_equals_the_full_scan_for_any_period()
    {
        // [INVARIANT] Behaviour unchanged by #773 (BW70-BW73): for every period asked, the warnings (text, args, order)
        // equal the fold over all events; the close of November records them.
        s_withWarnings = 0;
        KernelProperties.CheckSequences(TwoBankKernel, Sequences, WarningsAreTheFullScan, iterations: 40);
        KernelProperties.CheckSequences(
            TwoBankKernel,
            Gen.Const(DirectedPaths()),
            kernel =>
            {
                var reached = kernel.Log.Select(r => r.Event.GetType()).ToHashSet();
                Assert.All(CoveredPaths, path => Assert.Contains(path, reached));
                WarningsAreTheFullScan(kernel);
            },
            iterations: 1);

        Assert.True(s_withWarnings > 20, $"The histories must leave open entries in the periods asked; only {s_withWarnings} answers had warnings.");
    }

    [Fact]
    public void The_open_set_equals_the_fold_over_all_events_and_the_close_reads_no_other_entry()
    {
        // [INVARIANT] #773, #867: BankOpenEntries holds how many open entries each bank account has on each booking date,
        // and nothing else; the close of November reads no entry that is not open or not booked in November. Replay
        // rebuilds the rows (CheckSequences compares every stream after replay).
        s_openEntries = 0;
        KernelProperties.CheckSequences(TwoBankKernel, Sequences, OpenSetIsTheFoldAndTheCloseReadsNothingElse, iterations: 40);
        KernelProperties.CheckSequences(TwoBankKernel, Gen.Const(DirectedPaths()), OpenSetIsTheFoldAndTheCloseReadsNothingElse, iterations: 1);

        Assert.True(s_openEntries > 20, $"The histories must leave open entries; only {s_openEntries} were seen.");
    }
}
