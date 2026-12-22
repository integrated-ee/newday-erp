using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.InboundOpenSetKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// #773, the e-invoicing half: the period-close warning <c>e-invoice.not-posted</c> (spec period-close PC53-PC55) reads an
/// open set of the inbound e-invoices that are neither converted nor discarded (<see cref="InboundOpenSet"/>, a
/// state-aware synchronous projection, ADR 0045) instead of every inbound e-invoice issued in the period. The warning
/// does not change: the same text, args and suggestion, also while inbound e-invoices leave the open set and come back
/// (discarded then reopened, a duplicate recorded, accepted and converted). What changes is what the close reads: no
/// inbound e-invoice that is not open, and a footprint that does not grow with the closed ones. In memory; PostgreSQL in
/// <see cref="InboundCloseOpenSetPostgresTests"/>, random histories in <see cref="InboundCloseOpenSetPropertyTests"/>.
/// </summary>
public sealed class InboundCloseOpenSetTests
{
    private static readonly Guid DupId = new("00000000-0000-4000-8000-0000000ed0d1");
    private static readonly DateOnly Oct1 = new(2026, 10, 1);
    private static readonly DateOnly Oct31 = new(2026, 10, 31);
    private static readonly DateOnly Nov30 = new(2026, 11, 30);
    private static readonly DateOnly Dec1 = new(2026, 12, 1);

    private static readonly ProposedPurchaseLine[] Proposal =
    [
        new(1, EstonianAccounts.Purchases, EstonianTaxCategories.Standard),
        new(2, "4100", EstonianTaxCategories.Standard),
    ];

    private static ClosePeriod Close(DateOnly start) => new(Id(), start);

    private static ExecutionResult Preview(InMemoryKernel kernel, DateOnly start) => kernel.Simulate(SignIn(kernel, Person), CommandPlan.Of(Close(start)));

    private static ExecutionResult PreviewNovember(InMemoryKernel kernel) => Preview(kernel, Nov1);

    /// <summary>Simulates a plan, checks the simulation wrote nothing and agrees with the execution, and returns the execution (which must commit).</summary>
    private static ExecutionResult Ok(InMemoryKernel kernel, params Command[] commands)
    {
        var context = SignIn(kernel, Person);
        var log = kernel.Log.Count;
        var simulated = kernel.Simulate(context, CommandPlan.Of(commands));
        Assert.Equal(log, kernel.Log.Count);
        var executed = kernel.Execute(context, CommandPlan.Of(commands));
        Assert.True(executed.Committed && executed.Succeeded, Json(executed.Errors));
        Assert.Equal(Json(simulated.Events.Select(e => new { stream = e.Stream.ToString(), e.Event })), Json(executed.Events.Select(e => new { stream = e.Stream.ToString(), e.Event })));
        return executed;
    }

    private static void AssertWarnings(ExecutionResult close, params TypedError[] expected) =>
        Assert.Equal(Json(expected.Length == 0 ? null : expected), Json(ClosedWarnings(close)));

    private static void AssertOpenSetIsTheOracle(InMemoryKernel kernel)
    {
        var oracle = Fold(kernel.Log);
        Assert.Equal(StatesOpen(kernel.Streams()), OracleOpen(oracle.Values));
        Assert.Equal(OpenOf(oracle.Values), OpenSet(kernel.Streams()));
    }

    private static InMemoryKernel WithD1() => NewKernel(null, SetUp(), Receive(D1(), D1Id, VendorV));

    // ---- behaviour unchanged ------------------------------------------------------------------------------------------

    [Fact]
    public void PC53_the_warning_keeps_its_text_args_and_suggestion()
    {
        // [SCENARIO] PC53, word for word.
        var kernel = WithD1();

        AssertWarnings(Ok(kernel, Close(Nov1)), Warning(D1Id, "A-1001", Nov3));
    }

    [Fact]
    public void PC54_inbound_e_invoices_that_leave_the_open_set_and_come_back_are_warned_about_as_they_stand_at_the_close()
    {
        // [SCENARIO] PC53 / PC54 / N56 / N80 / N85 with every way out of the open set and back: D1 discarded and reopened;
        // a corrected resend recorded as a duplicate (it warns too: it is neither converted nor discarded), D1 discarded,
        // the duplicate received anyway, then converted. A vendor assigned or a proposal changes nothing.
        var kernel = NewKernel(null, SetUp(), Receive(D1(), D1Id));
        AssertWarnings(PreviewNovember(kernel), Warning(D1Id, "A-1001", Nov3));

        Given(kernel, Person, new AssignInboundEInvoiceVendor(Id(), D1Id, VendorV));
        Given(kernel, Agent, new ProposeInboundPurchaseInvoice(Id(), D1Id, Proposal));
        AssertWarnings(PreviewNovember(kernel), Warning(D1Id, "A-1001", Nov3));

        Given(kernel, Person, new DiscardInboundEInvoice(Id(), D1Id, "Entered by hand"));
        AssertWarnings(PreviewNovember(kernel));

        Given(kernel, Person, new ReopenInboundEInvoice(Id(), D1Id, "Not entered after all"));
        AssertWarnings(PreviewNovember(kernel), Warning(D1Id, "A-1001", Nov3));

        Given(kernel, Person, RecordDuplicate(Corrected(), DupId, "m-3"));
        Assert.Equal(InboundEInvoiceStatus.Duplicate, InboundState(kernel, DupId)!.Status);
        AssertWarnings(PreviewNovember(kernel), Warning(D1Id, "A-1001", Nov3), Warning(DupId, "A-1001", Nov3));

        Given(kernel, Person, new DiscardInboundEInvoice(Id(), D1Id, "Replaced by the corrected file"), new AcceptDuplicateEInvoice(Id(), DupId, "Corrected invoice"));
        AssertWarnings(PreviewNovember(kernel), Warning(DupId, "A-1001", Nov3));

        Given(kernel, Person, BookD1(DupId));
        Assert.Equal(InboundEInvoiceStatus.Converted, InboundState(kernel, DupId)!.Status);
        AssertWarnings(Ok(kernel, Close(Nov1)));
    }

    [Fact]
    public void PC53_needs_attention_credit_notes_and_unmatched_vendors_warn_and_an_unreadable_file_does_not()
    {
        // [SCENARIO] PC53 as the close gives it today: every inbound e-invoice with a parsed invoice issued in the period
        // that is neither converted nor discarded, whatever else its status; an unreadable file has no date.
        var kernel = WithD1();
        var (attention, credit, noVendor, unreadable) = (Id(), Id(), Id(), Id());
        Given(
            kernel,
            Person,
            Receive(D1("NA-1", total: 421.00m), attention, VendorV, messageId: "m-5"),
            Receive(D1("CN-1") with { Kind = EInvoiceKind.CreditNote, PrecedingInvoice = new EInvoicePrecedingInvoice("A-1000", null) }, credit, VendorV, messageId: "m-4"),
            Receive(D1("NV-1"), noVendor, null, messageId: "m-7"),
            Receive(null, unreadable, messageId: "m-6"));
        Assert.Equal(
            (InboundEInvoiceStatus.NeedsAttention, InboundEInvoiceStatus.Unreadable),
            (InboundState(kernel, attention)!.Status, InboundState(kernel, unreadable)!.Status));

        var close = Ok(kernel, Close(Nov1));

        AssertWarnings(
            close,
            [.. new[] { Warning(D1Id, "A-1001", Nov3), Warning(attention, "NA-1", Nov3), Warning(credit, "CN-1", Nov3), Warning(noVendor, "NV-1", Nov3) }
                .OrderBy(w => w.Args!["inboundId"], StringComparer.Ordinal)]);
    }

    [Fact]
    public void PC55_the_issue_date_decides_the_period()
    {
        // [SCENARIO] PC55 at the month edges: issued 31 Oct, 30 Nov and 1 Dec.
        var kernel = NewKernel(null, SetUp());
        var (oct, nov, dec) = (Id(), Id(), Id());
        Given(
            kernel,
            Person,
            Receive(Invoice("OCT-1", Oct31), oct, VendorV, messageId: "m-1"),
            Receive(Invoice("NOV-1", Nov30), nov, VendorV, messageId: "m-2"),
            Receive(Invoice("DEC-1", Dec1), dec, VendorV, messageId: "m-3"));

        AssertWarnings(Preview(kernel, Oct1), Warning(oct, "OCT-1", Oct31));
        AssertWarnings(Preview(kernel, Nov1), Warning(nov, "NOV-1", Nov30));
        AssertWarnings(Preview(kernel, Dec1), Warning(dec, "DEC-1", Dec1));
    }

    [Fact]
    public void PC53_a_plan_sees_the_inbound_e_invoices_its_earlier_steps_received_or_converted()
    {
        // [SCENARIO] PC53 / design rule 3: the open set is folded in the plan's overlay.
        var received = WithD1();
        var d2 = new Guid("00000000-0000-4000-8000-0000000ed002");
        AssertWarnings(
            Ok(received, Receive(D1("A-1002"), d2, VendorV, messageId: "m-2"), Close(Nov1)),
            Warning(D1Id, "A-1001", Nov3),
            Warning(d2, "A-1002", Nov3));

        var converted = WithD1();
        AssertWarnings(Ok(converted, BookD1(D1Id), Close(Nov1)));
    }

    // ---- what the close reads (#773) ----------------------------------------------------------------------------------

    [Fact]
    public void The_close_reads_no_inbound_e_invoice_that_is_converted_discarded_unreadable_or_issued_outside_the_period()
    {
        // [SCENARIO] #773: of D1 (converted), D2 (discarded), D3 (open), D4 (issued 1 Dec), D5 (issued 31 Oct) and an
        // unreadable file, the close of November may read D3 only.
        var kernel = WithD1();
        var (d2, d3, d4, d5, unreadable) = (Id(), Id(), Id(), Id(), Id());
        Given(
            kernel,
            Person,
            BookD1(D1Id),
            Receive(D1("A-1002"), d2, VendorV, messageId: "m-2"),
            new DiscardInboundEInvoice(Id(), d2, "Not ours"),
            Receive(D1("A-1003"), d3, VendorV, messageId: "m-3"),
            Receive(Invoice("A-1004", Dec1), d4, VendorV, messageId: "m-4"),
            Receive(Invoice("A-1005", Oct31), d5, VendorV, messageId: "m-5"),
            Receive(null, unreadable, messageId: "m-6"));

        var close = PreviewNovember(kernel);

        AssertWarnings(close, Warning(d3, "A-1003", Nov3));
        AssertNotRead(close, [D1Id], "converted");
        AssertNotRead(close, [d2], "discarded");
        AssertNotRead(close, [unreadable], "unreadable");
        AssertNotRead(close, [d4, d5], "issued outside November");
    }

    /// <summary>The company with e-invoicing, two open inbound e-invoices (A-1 and A-2, 3 Nov) and <paramref name="discarded"/> received and discarded.</summary>
    private static InMemoryKernel OpenAndDiscarded(int discarded, out Guid[] closed)
    {
        var kernel = NewKernel(null, SetUp());
        Given(kernel, Person, Receive(D1("A-1"), new Guid("00000000-0000-4000-8000-00000000a001"), VendorV, messageId: "o-1"), Receive(D1("A-2"), new Guid("00000000-0000-4000-8000-00000000a002"), VendorV, messageId: "o-2"));
        closed = [.. Enumerable.Range(1, discarded).Select(_ => Id())];
        foreach (var (id, i) in closed.Select((id, i) => (id, i)))
        {
            var number = "X-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Given(kernel, Person, Receive(D1(number), id, VendorV, messageId: "x-" + number), new DiscardInboundEInvoice(Id(), id, "Entered by hand"));
        }

        return kernel;
    }

    [Fact]
    public void Three_hundred_discarded_e_invoices_in_the_period_add_nothing_to_the_close_footprint()
    {
        // [SCENARIO] #773 footprint bound: the same two open inbound e-invoices with 20 or 300 discarded ones issued in
        // November. The close gives the same two warnings, reads none of the discarded ones and touches the same number of
        // names give or take two; today it reads every inbound e-invoice of the month.
        var small = OpenAndDiscarded(20, out _);
        var big = OpenAndDiscarded(300, out var discarded);

        var smallClose = PreviewNovember(small);
        var bigClose = PreviewNovember(big);

        TypedError[] expected = [Warning(new Guid("00000000-0000-4000-8000-00000000a001"), "A-1", Nov3), Warning(new Guid("00000000-0000-4000-8000-00000000a002"), "A-2", Nov3)];
        AssertWarnings(smallClose, expected);
        AssertWarnings(bigClose, expected);
        AssertNotRead(bigClose, discarded, "discarded");
        var (smallNames, bigNames) = (Names(smallClose, Company).Count, Names(bigClose, Company).Count);
        Assert.True(bigNames - smallNames <= 2, $"The close touched {smallNames} names with 20 discarded e-invoices and {bigNames} with 300: it must not grow with closed ones.");
    }

    // ---- the open set (InboundOpenSet) --------------------------------------------------------------------------------

    [Fact]
    public void The_open_set_holds_exactly_the_open_inbound_e_invoices_as_they_leave_it_and_come_back()
    {
        // [INVARIANT] #773 open set = fold over all events, along PC54's path plus an unreadable file.
        var kernel = NewKernel(null, SetUp(), Receive(D1(), D1Id), Receive(null, Id(), messageId: "m-9"));
        AssertOpenSetIsTheOracle(kernel);
        Assert.Equal(new[] { (D1Id, Nov3) }, OpenSet(kernel.Streams()));

        (CommandContext Context, Command Command)[] steps =
        [
            (Person, new AssignInboundEInvoiceVendor(Id(), D1Id, VendorV)),
            (Agent, new ProposeInboundPurchaseInvoice(Id(), D1Id, Proposal)),
            (Person, new DiscardInboundEInvoice(Id(), D1Id, "Entered by hand")),
            (Person, new ReopenInboundEInvoice(Id(), D1Id, "Not entered after all")),
            (Person, RecordDuplicate(Corrected(), DupId, "m-3")),
            (Person, new DiscardInboundEInvoice(Id(), D1Id, "Replaced by the corrected file")),
            (Person, new AcceptDuplicateEInvoice(Id(), DupId, "Corrected invoice")),
            (Person, BookD1(DupId)),
        ];
        foreach (var (context, command) in steps)
        {
            Given(kernel, context, command);
            AssertOpenSetIsTheOracle(kernel);
        }

        Assert.Empty(OpenSet(kernel.Streams()));
    }

    [Fact]
    public void Assigning_a_vendor_or_proposing_lines_writes_no_open_set_row()
    {
        // [INVARIANT] ADR 0045, no key without a change: a vendor assigned and a proposal leave every open-set row at its
        // version; a discard takes the inbound e-invoice out and rewrites a row.
        var kernel = NewKernel(null, SetUp(), Receive(D1(), D1Id));
        var before = RowVersions(kernel.Streams());
        Assert.NotEqual("[]", before);

        Given(kernel, Person, new AssignInboundEInvoiceVendor(Id(), D1Id, VendorV));
        Given(kernel, Agent, new ProposeInboundPurchaseInvoice(Id(), D1Id, Proposal));

        Assert.Equal(before, RowVersions(kernel.Streams()));

        Given(kernel, Person, new DiscardInboundEInvoice(Id(), D1Id, "Entered by hand"));

        Assert.NotEqual(before, RowVersions(kernel.Streams()));
        Assert.Empty(OpenSet(kernel.Streams()));
    }

    [Fact]
    public void Replay_rebuilds_the_open_set_rows_and_the_close_gives_the_same_warnings()
    {
        // [INVARIANT] Replaying events rebuilds identical state: the open-set rows (key, version, content) and the close.
        var kernel = WithD1();
        var d2 = new Guid("00000000-0000-4000-8000-0000000ed002");
        Given(kernel, Person, Receive(D1("A-1002"), d2, VendorV, messageId: "m-2"), new DiscardInboundEInvoice(Id(), d2, "Not ours"), new ReopenInboundEInvoice(Id(), d2, "Ours"));
        var rows = Rows(kernel.Streams());
        Assert.NotEqual("[]", rows);

        var replayed = kernel.Replay();

        Assert.Equal(rows, Rows(replayed.Streams()));
        AssertWarnings(PreviewNovember(replayed), Warning(D1Id, "A-1001", Nov3), Warning(d2, "A-1002", Nov3));
    }
}
