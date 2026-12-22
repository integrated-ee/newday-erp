using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.InboundOpenSetKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// #773, the e-invoicing half, as properties over random histories of six inbound e-invoices issued on 31 Oct, 3 Nov,
/// 30 Nov or 1 Dec (receives, credit notes, files that need attention, unreadable files, recorded and accepted
/// duplicates, discards and reopens, conversions, vendors assigned): (1) the close warning equals the full scan, a fold
/// over every logged event, for any period (before and after #773: behaviour unchanged); (2) the open set
/// <see cref="InboundOpenSet"/> holds exactly the inbound e-invoices the fold says are open, and the close of November
/// reads no inbound e-invoice that is not open in November (#773). <see cref="KernelProperties.CheckSequences"/> adds
/// simulate = execute, refusals change nothing, balanced entries, audit and replay = state. CsCheck, in memory.
/// </summary>
public sealed class InboundCloseOpenSetPropertyTests
{
    private static readonly DateOnly Oct1 = new(2026, 10, 1);
    private static readonly DateOnly Oct31 = new(2026, 10, 31);
    private static readonly DateOnly Nov15 = new(2026, 11, 15);
    private static readonly DateOnly Nov30 = new(2026, 11, 30);
    private static readonly DateOnly Dec1 = new(2026, 12, 1);
    private static readonly DateOnly Dec15 = new(2026, 12, 15);
    private static readonly DateOnly Dec31 = new(2026, 12, 31);

    private static readonly (DateOnly Start, DateOnly End)[] Ranges = [(Oct1, Oct31), (Nov1, Nov30), (Dec1, Dec31), (Oct1, Dec31), (Nov15, Dec15)];

    private static readonly Guid[] InboundIds = [.. Enumerable.Range(1, 6).Select(i => new Guid($"00000000-0000-4000-8000-0000000ed3{i:D2}"))];

    private static readonly string[] Numbers = ["A-1", "A-2", "A-3"];

    private static readonly DateOnly[] Dates = [Oct31, Nov3, Nov30, Dec1];

    /// <summary>What kind of file arrives.</summary>
    private enum Kind
    {
        Invoice,
        CreditNote,
        NeedsAttention,
        Unreadable,
    }

    private static EInvoice? Model(int number, int date, Kind kind) => kind switch
    {
        Kind.Unreadable => null,
        Kind.CreditNote => Invoice(Numbers[number], Dates[date]) with { Kind = EInvoiceKind.CreditNote, PrecedingInvoice = new EInvoicePrecedingInvoice("A-0", null) },
        Kind.NeedsAttention => D1(Numbers[number], total: 421.00m) with { IssueDate = Dates[date] },
        _ => Invoice(Numbers[number], Dates[date]),
    };

    private static string Message(int id, int number, int date, Kind kind, string what = "r") =>
        string.Create(CultureInfo.InvariantCulture, $"{what}-{id}-{number}-{date}-{(int)kind}");

    private static Command ReceiveOf(int id, int number, int date, Kind kind) =>
        Receive(Model(number, date, kind), InboundIds[id], VendorV, messageId: Message(id, number, date, kind));

    private static Command DuplicateOf(int id, int number, int date) =>
        RecordDuplicate(Corrected(Numbers[number]) with { IssueDate = Dates[date] }, InboundIds[id], Message(id, number, date, Kind.Invoice, "d"));

    private static readonly Gen<int> AnId = Gen.Int[0, 5];
    private static readonly Gen<int> ANumber = Gen.Int[0, 2];
    private static readonly Gen<int> ADate = Gen.Int[0, 3];
    private static readonly Gen<Kind> AKind = Gen.Frequency((5, Gen.Const(Kind.Invoice)), (1, Gen.Const(Kind.CreditNote)), (1, Gen.Const(Kind.NeedsAttention)), (1, Gen.Const(Kind.Unreadable)));

    private static readonly Gen<Command> InboundCommand = Gen.Frequency(
        (5, Gen.Select(AnId, ANumber, ADate, AKind, ReceiveOf)),
        (2, Gen.Select(AnId, ANumber, ADate, DuplicateOf)),
        (1, AnId.Select(id => (Command)new AcceptDuplicateEInvoice(Id(), InboundIds[id], "Corrected"))),
        (2, AnId.Select(id => (Command)new DiscardInboundEInvoice(Id(), InboundIds[id], "Not ours"))),
        (2, AnId.Select(id => (Command)new ReopenInboundEInvoice(Id(), InboundIds[id], "Ours after all"))),
        (2, Gen.Select(AnId, ANumber, (id, number) => (Command)BookD1(InboundIds[id], number: Numbers[number]))),
        (1, AnId.Select(id => (Command)new AssignInboundEInvoiceVendor(Id(), InboundIds[id], VendorV))));

    /// <summary>A step is one plan of one or two random commands, or the duplicate path (receive X, record Y as its duplicate, discard X, accept Y) as four plans.</summary>
    private static readonly Gen<Command[][]> Step = Gen.Frequency(
        (1, Gen.Select(AnId, AnId, ANumber, ADate, (x, y, number, date) => x == y
            ? new[] { new[] { ReceiveOf(x, number, date, Kind.Invoice) } }
            : new[]
            {
                new[] { ReceiveOf(x, number, date, Kind.Invoice) },
                new[] { DuplicateOf(y, number, date) },
                new Command[] { new DiscardInboundEInvoice(Id(), InboundIds[x], "Replaced") },
                new Command[] { new AcceptDuplicateEInvoice(Id(), InboundIds[y], "Corrected") },
            })),
        (4, InboundCommand.Array[1, 2].Select(plan => new[] { plan })));

    private static readonly Gen<Command[][]> Sequence = Step.Array[1, 14].Select(steps => steps.SelectMany(s => s).ToArray());

    /// <summary>
    /// A fixed sequence through every path: A-1 received (3 Nov) and its corrected resend recorded as a duplicate, the
    /// first discarded and the duplicate accepted and converted; an unreadable file; A-2 issued 31 Oct received, discarded
    /// and reopened; A-3 issued 1 Dec received; a credit note issued 30 Nov.
    /// </summary>
    private static Command[][] DirectedPaths() =>
    [
        [ReceiveOf(0, 0, 1, Kind.Invoice)],
        [DuplicateOf(1, 0, 1)],
        [new DiscardInboundEInvoice(Id(), InboundIds[0], "Replaced")],
        [new AcceptDuplicateEInvoice(Id(), InboundIds[1], "Corrected")],
        [BookD1(InboundIds[1], number: Numbers[0])],
        [ReceiveOf(2, 1, 0, Kind.Unreadable)],
        [ReceiveOf(3, 1, 0, Kind.Invoice)],
        [new DiscardInboundEInvoice(Id(), InboundIds[3], "Not ours")],
        [new ReopenInboundEInvoice(Id(), InboundIds[3], "Ours after all")],
        [ReceiveOf(4, 2, 3, Kind.Invoice)],
        [ReceiveOf(5, 0, 2, Kind.CreditNote)],
    ];

    private static readonly Type[] CoveredPaths =
    [
        typeof(EInvoiceReceived), typeof(EInvoiceDuplicateReceived), typeof(InboundEInvoiceDuplicateAccepted), typeof(InboundEInvoiceDiscarded),
        typeof(InboundEInvoiceReopened), typeof(InboundEInvoiceConverted),
    ];

    private static T Sync<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static InMemoryKernel NewInboundKernel() => NewKernel(null, SetUp());

    /// <summary>The fold agrees with the kernel's own inbound states, so a wrong oracle cannot make a property pass.</summary>
    private static IReadOnlyDictionary<Guid, OracleInbound> CheckedFold(InMemoryKernel kernel)
    {
        var oracle = Fold(kernel.Log);
        Assert.Equal(StatesOpen(kernel.Streams()), OracleOpen(oracle.Values));
        return oracle;
    }

    private static int s_withWarnings;

    private static void WarningsAreTheFullScan(InMemoryKernel kernel)
    {
        var oracle = CheckedFold(kernel);
        var context = SignIn(kernel, Person);
        foreach (var (start, end) in Ranges)
        {
            var expected = Expected(oracle.Values, start, end);
            Assert.Equal(Json(expected), Json(Sync(SlotAsync(kernel, context, start, end))));
            s_withWarnings += expected.Length > 0 ? 1 : 0;
        }

        var close = kernel.Simulate(context, CommandPlan.Of(new ClosePeriod(Id(), Nov1)));
        var november = Expected(oracle.Values, Nov1, Nov30);
        Assert.Equal(Json(november.Length == 0 ? null : november), Json(ClosedWarnings(close)));
    }

    private static int s_open;

    private static void OpenSetIsTheFoldAndTheCloseReadsNothingElse(InMemoryKernel kernel)
    {
        var oracle = CheckedFold(kernel);
        var open = OpenOf(oracle.Values);
        Assert.Equal(open, OpenSet(kernel.Streams()));
        s_open += open.Length;

        var close = kernel.Simulate(SignIn(kernel, Person), CommandPlan.Of(new ClosePeriod(Id(), Nov1)));
        AssertNotRead(close, oracle.Values.Where(i => !i.Open).Select(i => i.InboundId), "not open");
        AssertNotRead(close, oracle.Values.Where(i => i.IssueDate is not { } d || d < Nov1 || d > Nov30).Select(i => i.InboundId), "not issued in November");
    }

    [Fact]
    public void The_close_warning_equals_the_full_scan_for_any_period()
    {
        // [INVARIANT] Behaviour unchanged by #773 (PC53-PC55): for every period asked, the warnings (text, args, order)
        // equal the fold over all events; the close of November records them.
        s_withWarnings = 0;
        KernelProperties.CheckSequences(NewInboundKernel, Sequence, WarningsAreTheFullScan, iterations: 40);
        KernelProperties.CheckSequences(
            NewInboundKernel,
            Gen.Const(DirectedPaths()),
            kernel =>
            {
                var reached = kernel.Log.Select(r => r.Event.GetType()).ToHashSet();
                Assert.All(CoveredPaths, path => Assert.Contains(path, reached));
                WarningsAreTheFullScan(kernel);
            },
            iterations: 1);

        Assert.True(s_withWarnings > 20, $"The histories must leave open inbound e-invoices in the periods asked; only {s_withWarnings} answers had warnings.");
    }

    [Fact]
    public void The_open_set_equals_the_fold_over_all_events_and_the_close_reads_no_other_inbound_e_invoice()
    {
        // [INVARIANT] #773: InboundOpenSet holds exactly the open inbound e-invoices (id, issue date), each once; the close
        // of November reads no inbound e-invoice that is not open or not issued in November. Replay rebuilds the rows.
        s_open = 0;
        KernelProperties.CheckSequences(NewInboundKernel, Sequence, OpenSetIsTheFoldAndTheCloseReadsNothingElse, iterations: 40);
        KernelProperties.CheckSequences(NewInboundKernel, Gen.Const(DirectedPaths()), OpenSetIsTheFoldAndTheCloseReadsNothingElse, iterations: 1);

        Assert.True(s_open > 20, $"The histories must leave open inbound e-invoices; only {s_open} were seen.");
    }
}
