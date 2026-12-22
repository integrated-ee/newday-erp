using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Banking.Tests.BankOpenSetKit;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// #867 as a property over random histories whose entries crowd on two booking dates, so a count taken down once too often
/// or once too little shows: four statements on two bank accounts with every line on 10 or 11 Nov, two of them repeating
/// bank references of the others (duplicates on dates that have open entries), voided and imported again with the two
/// dates swapped, and their entries posted, reversed, paid and unmatched. (1) The row (<see cref="BankOpenCountsRow"/>)
/// holds the fold's open entries counted per bank account and booking date, each count at least one; (2) its version is
/// the number of events that opened or cleared an entry, plus at most one per voided duplicate; (3) the close's warnings
/// equal the full scan. <see cref="KernelProperties.CheckSequences"/> adds simulate = execute, refusals change nothing,
/// balanced entries, audit and replay = state. CsCheck, in memory.
/// </summary>
public sealed class BankOpenCountsPropertyTests
{
    private const string Seb = "SEB";

    private sealed record KnownEntry(Guid Id, decimal Amount, string Gl);

    private sealed record Template(string Bank, string Iban, string Gl, string StatementId, (decimal Amount, string Reference, bool Later)[] Lines)
    {
        /// <summary>The statement with its lines on 10 Nov, the later ones on 11 Nov; <paramref name="swapped"/> swaps the two dates.</summary>
        public ImportBankStatement Command(bool swapped)
        {
            BankStatementLine[] lines = [.. Lines.Select(l => Credit(l.Amount, bankRef: l.Reference, date: l.Later == swapped ? Nov10 : Nov11, iban: null))];
            return new(Id(), Bank, Iban, StatementId, Nov1, Nov30, Eur, 0m, lines.Sum(l => l.Amount), lines);
        }
    }

    /// <summary>LHV-B repeats LHV-A's R1 and R3, SEB-B repeats SEB-A's R1; R1 on LHV and on SEB are two bank references.</summary>
    private static readonly Template[] Templates =
    [
        new(Lhv, LhvIban, BankGl, "LHV-A", [(1.00m, "R1", false), (2.00m, "R2", false), (3.00m, "R3", true)]),
        new(Lhv, LhvIban, BankGl, "LHV-B", [(1.00m, "R1", false), (4.00m, "R4", false), (3.00m, "R3", true)]),
        new(Seb, SebIban, SecondBank, "SEB-A", [(5.00m, "R1", false), (6.00m, "R5", true)]),
        new(Seb, SebIban, SecondBank, "SEB-B", [(5.00m, "R1", true), (7.00m, "R6", true)]),
    ];

    private static readonly KnownEntry[] Known =
    [
        .. Templates.SelectMany(t => t.Lines.Select((l, i) => new KnownEntry(EntryId(t.StatementId, i + 1, t.Bank), l.Amount, t.Gl))),
    ];

    private static readonly Gen<KnownEntry> AnEntry = Gen.OneOf(Known);

    private static readonly Gen<Command> Commands = Gen.Frequency(
        (5, Gen.Select(Gen.OneOf(Templates), Gen.Bool, (t, swapped) => (Command)t.Command(swapped))),
        (2, Gen.OneOf(Templates).Select(t => (Command)new VoidBankStatement(Id(), t.Bank, t.StatementId, "redo"))),
        (3, AnEntry.Select(e => (Command)Post(e.Id, To(FinancialIncome)))),
        (2, AnEntry.Select(e => (Command)Reverse(e.Id, Nov30))),
        (3, Gen.Select(AnEntry, Gen.Bool, (e, later) => (Command)BankTestData.Receive(e.Amount, later ? Nov11 : Nov10, bankAccount: e.Gl, bankEntryId: e.Id))),
        (2, AnEntry.Select(e => (Command)new UnmatchBankEntry(Id(), e.Id))));

    /// <summary>
    /// Random plans of one command, with an account's two statements imported and the second, whose repeated lines are
    /// duplicates while the first stands, voided mixed in (random commands alone seldom void a duplicate).
    /// </summary>
    private static readonly Gen<Command[][]> Sequences = Gen.Frequency(
            (6, Commands.Select(c => new[] { new[] { c } })),
            (1, Gen.Select(Gen.Bool, Gen.Bool, Gen.Bool, (seb, first, second) =>
            {
                var (a, b) = seb ? (Templates[2], Templates[3]) : (Templates[0], Templates[1]);
                return new[] { new Command[] { a.Command(first) }, [b.Command(second)], [new VoidBankStatement(Id(), b.Bank, b.StatementId, "redo")] };
            })))
        .Array[1, 20]
        .Select(steps => steps.SelectMany(s => s).ToArray());

    private static InMemoryKernel TwoBankKernel() => NewKernel(
        null,
        NewLhv(),
        new Finance.CreateAccount(Id(), SecondBank, "Pank SEB", Finance.AccountCategory.Asset),
        NewLhv(code: Seb, iban: SebIban, glAccount: SecondBank, bic: null, name: "SEB"),
        NewCustomer());

    /// <summary>
    /// A fixed sequence: LHV-A (R1, R2 on 10 Nov, R3 on 11 Nov); LHV-B, whose R1 and R3 are duplicates on those dates and
    /// whose R4 is new; LHV-B voided and imported again with the dates swapped; LHV-A's R1 posted and reversed, its R2 paid
    /// and unmatched; SEB-A. It ends with two LHV entries open on each date and one SEB entry on each.
    /// </summary>
    private static Command[][] DirectedPaths()
    {
        var (lhvA, lhvB, sebA) = (Templates[0], Templates[1], Templates[2]);
        return
        [
            [lhvA.Command(swapped: false)],
            [lhvB.Command(swapped: false)],
            [new VoidBankStatement(Id(), Lhv, lhvB.StatementId, "redo")],
            [lhvB.Command(swapped: true)],
            [Post(EntryId(lhvA.StatementId, 1), To(FinancialIncome))],
            [Reverse(EntryId(lhvA.StatementId, 1), Nov30)],
            [BankTestData.Receive(2.00m, Nov10, bankEntryId: EntryId(lhvA.StatementId, 2))],
            [new UnmatchBankEntry(Id(), EntryId(lhvA.StatementId, 2))],
            [sebA.Command(swapped: false)],
        ];
    }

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

            BankEntryStatus? before = status.TryGetValue(change.Id, out var known) ? known : null;
            status[change.Id] = change.Status;
            moves += (before == BankEntryStatus.Open) != (change.Status == BankEntryStatus.Open) ? 1 : 0;
            voidedDuplicates += (before, change.Status) == (BankEntryStatus.Duplicate, BankEntryStatus.Void) ? 1 : 0;
        }

        return (moves, voidedDuplicates);
    }

    private static int s_sharedDates;
    private static int s_voidedDuplicates;

    private static void TheRowIsTheCountOfTheFold(InMemoryKernel kernel)
    {
        // The fold agrees with the kernel's own entry states, so a wrong oracle cannot make the rest pass.
        var oracle = Fold(kernel.Log);
        Assert.Equal(
            Json(kernel.Streams().Values.Select(s => s.State).OfType<BankEntryState>().Select(s => new { s.Entry.EntryId, s.Entry.BookingDate, s.Status }).OrderBy(s => s.EntryId)),
            Json(oracle.Values.Select(e => new { e.EntryId, e.BookingDate, e.Status }).OrderBy(e => e.EntryId)));

        var counts = OpenSet(kernel.Streams());
        Assert.Equal(OpenOf(oracle.Values), counts);

        var (moves, voidedDuplicates) = Moves(kernel.Log);
        var version = kernel.Streams().GetValueOrDefault(BankOpenEntries.Row(Company)).Version;
        Assert.True(version >= moves && version <= moves + voidedDuplicates, $"The row is at version {version} after {moves} events that opened or cleared an entry and {voidedDuplicates} voided duplicates.");

        Assert.Equal(Json(Expected(oracle.Values, Nov1, Nov30)), Json(SlotAsync(kernel, P, Nov1, Nov30).GetAwaiter().GetResult()));
        Assert.Equal(Json(Expected(oracle.Values, Nov11, Nov30)), Json(SlotAsync(kernel, P, Nov11, Nov30).GetAwaiter().GetResult()));

        s_sharedDates += counts.Any(c => c.Count > 1) ? 1 : 0;
        s_voidedDuplicates += voidedDuplicates;
    }

    [Fact]
    public void The_row_counts_the_open_entries_per_bank_account_and_date_and_moves_only_with_them()
    {
        // [INVARIANT] #867: the counts are the fold over all events, none below one; the version moves only when an entry
        // opens or clears (a voided duplicate may move it, PR #864); the warnings are the full scan's; replay rebuilds the row.
        (s_sharedDates, s_voidedDuplicates) = (0, 0);
        KernelProperties.CheckSequences(TwoBankKernel, Sequences, TheRowIsTheCountOfTheFold, iterations: 60);
        Assert.True(s_sharedDates > 10 && s_voidedDuplicates > 10, $"The histories must share dates and void duplicates; {s_sharedDates} ended with a count above one and {s_voidedDuplicates} duplicates were voided.");

        KernelProperties.CheckSequences(
            TwoBankKernel,
            Gen.Const(DirectedPaths()),
            kernel =>
            {
                Assert.Equal(2, Moves(kernel.Log).VoidedDuplicates);
                Assert.Equal([(Lhv, Nov10, 2), (Lhv, Nov11, 2), (Seb, Nov10, 1), (Seb, Nov11, 1)], OpenOf(Fold(kernel.Log).Values));
                TheRowIsTheCountOfTheFold(kernel);
            },
            iterations: 1);
    }
}
