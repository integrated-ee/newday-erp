using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec e-invoicing §5a (N104–N111, decision #194 items 80 and 84): auto-send is decided at posting. The e-invoicing
/// module adds <c>e-invoice.auto-send-requested</c> to the posting's own commit when the setup the posting read had
/// <c>autoSend</c> on; the outbound worker sends exactly the marked postings, once, and never compares commit times.
/// </summary>
public sealed class AutoSendAtPostingTests
{
    /// <summary>The worker without PDFs, so a request is sent without rendering first.</summary>
    private static readonly EInvoiceWorkerOptions NoPdf = new(AttachPdf: false);

    private static EInvoiceAutoSendRequested Marker(string number = "SI-1", string type = Si, long setupVersion = 1) => new(type, number, setupVersion);

    private static StreamId MarkerStream(string number = "SI-1", string type = Si) => EInvoicingStreams.AutoSend(Company, type, number);

    private static EmittedEvent[] Markers(ExecutionResult result) => [.. result.Events.Where(e => e.Event is EInvoiceAutoSendRequested)];

    private static void AssertOneMarker(ExecutionResult result, string number, string type, long setupVersion)
    {
        var marker = Assert.Single(Markers(result));
        Assert.Equal(MarkerStream(number, type), marker.Stream);
        Assert.Equal(Json(Marker(number, type, setupVersion)), Json(marker.Event));
    }

    /// <summary>The posting's plan recorded a read of the setup record at <paramref name="version"/>, so a change before commit reruns it.</summary>
    private static void AssertSetupReadAt(InMemoryKernel kernel, Guid postingCommandId, long version)
    {
        var posting = Assert.Single(kernel.Audit, a => a.CommandId == postingCommandId);
        var reads = kernel.Audit.Where(a => a.PlanId == posting.PlanId).SelectMany(a => a.Reads).ToArray();
        Assert.Contains(reads, r => r.Stream == EInvoicingStreams.Setup(Company) && r.Kind == AuditReadKind.Version && r.Version == version);
    }

    // ---- N104: auto-send on marks the posting, in its own commit and in simulate ---------------------------------

    [Fact]
    public void N104_auto_send_on_marks_the_invoice_posting_in_its_own_commit_and_simulate_shows_it()
    {
        // [SCENARIO] N104: set up with autoSend (version 1); posting SI-1 emits the marker on its own stream, and the
        // simulation of the posting shows the same marker (the scenario DSL also checks simulate wrote nothing).
        var si1 = Si1();
        var result = WithCompany().GivenExecuted(SetUp(autoSend: true)).When(si1);

        result.ThenEventsIn(MarkerStream(), Marker());
        AssertOneMarker(result.Executed, "SI-1", Si, 1);
        AssertOneMarker(result.Simulated, "SI-1", Si, 1);

        // In the posting's own commit (a contributor), not a later command.
        var marker = LoggedEvent<EInvoiceAutoSendRequested>(result.Kernel);
        Assert.Equal(si1.CommandId, marker.CommandId);
        Assert.Equal(LoggedEvent<SalesInvoicePosted>(result.Kernel).CommandId, marker.CommandId);

        // Sending is still never part of posting: no request, nothing on the outbound stream (N36).
        Assert.DoesNotContain(result.Executed.Events, e => e.Event is EInvoiceSendRequested);
        Assert.DoesNotContain(result.Executed.Events, e => e.Stream == Outbound());
        Assert.Null(OutboundState(result.Kernel));

        // "At that moment" is a recorded read of the setup record.
        AssertSetupReadAt(result.Kernel, si1.CommandId, 1);
    }

    [Fact]
    public void N104_auto_send_on_marks_the_credit_memo_posting()
    {
        // [SCENARIO] N104: the same for sales.post-credit-memo.
        var result = WithCompany().GivenExecuted(SetUp(autoSend: true), Si1()).When(CreditSi1());

        result.ThenEventsIn(MarkerStream("SC-1", Sc), Marker("SC-1", Sc));
        AssertOneMarker(result.Executed, "SC-1", Sc, 1);
        AssertOneMarker(result.Simulated, "SC-1", Sc, 1);
    }

    [Fact]
    public void N104_the_marker_names_the_setup_version_the_posting_read()
    {
        // [SCENARIO] N104: on (v1), off (v2), on again (v3): the marker names version 3, the one that decided.
        var si1 = Si1();
        var result = WithCompany().GivenExecuted(SetUp(autoSend: true), SetUp(autoSend: false), SetUp(autoSend: true)).When(si1);

        AssertOneMarker(result.Executed, "SI-1", Si, 3);
        AssertSetupReadAt(result.Kernel, si1.CommandId, 3);
    }

    [Fact]
    public void N104_the_marker_does_not_depend_on_the_receiver_register()
    {
        // [SCENARIO] N104: the contributor is pure (no I/O): customer B with a name only is marked as well; the receiver
        // check stays in the worker (N34).
        var result = WithCompany().GivenExecuted(NewCustomerB(), SetUp(autoSend: true))
            .When(new PostSalesInvoice(Id(), CustomerB, Nov5, [Line(1m, 10.00m)]));

        AssertOneMarker(result.Executed, "SI-1", Si, 1);
    }

    [Fact]
    public void N104_a_setup_change_earlier_in_the_same_plan_is_what_the_posting_sees()
    {
        // [SCENARIO] N104: in one plan, set-up then posting → marked; posting then set-up → not marked.
        AssertOneMarker(WithCompany().When(SetUp(autoSend: true), Si1()).Executed, "SI-1", Si, 1);

        var after = WithCompany().When(Si1(), SetUp(autoSend: true));
        Assert.True(after.Executed.Succeeded);
        Assert.Empty(Markers(after.Executed));
        Assert.Empty(Markers(after.Simulated));
    }

    [Fact]
    public void N104_a_retried_posting_returns_its_marker_and_writes_no_second_one()
    {
        // [SCENARIO] N104 with K2: the same command id again is a duplicate with the stored result, marker included.
        var kernel = NewKernel(null, SetUp(autoSend: true));
        var si1 = Si1();
        RunOk(kernel, si1);
        var logged = kernel.Log.Count;

        var retry = Run(kernel, si1);

        Assert.True(retry.Duplicate);
        AssertOneMarker(retry, "SI-1", Si, 1);
        Assert.Equal(logged, kernel.Log.Count);
        Assert.Single(Logged<EInvoiceAutoSendRequested>(kernel));
    }

    // ---- N105: auto-send off or not set up → no marker -----------------------------------------------------------

    [Fact]
    public void N105_auto_send_off_marks_nothing_and_the_posting_read_the_setup_that_said_off()
    {
        // [SCENARIO] N105: on (v1) then off (v2); SI-1 posted → no marker, in commit or simulate; the posting read v2.
        var si1 = Si1();
        var result = WithCompany().GivenExecuted(SetUp(autoSend: true), SetUp(autoSend: false)).When(si1);

        Assert.True(result.Executed.Succeeded);
        Assert.Empty(Markers(result.Executed));
        Assert.Empty(Markers(result.Simulated));
        Assert.Empty(Logged<EInvoiceAutoSendRequested>(result.Kernel));
        AssertSetupReadAt(result.Kernel, si1.CommandId, 2);
    }

    [Fact]
    public void N105_set_up_with_auto_send_off_or_not_set_up_marks_neither_invoices_nor_credit_memos()
    {
        // [SCENARIO] N105
        var off = WithCompany().GivenExecuted(SetUp(autoSend: false), Si1()).When(CreditSi1());
        Assert.True(off.Executed.Succeeded);
        Assert.Empty(Logged<EInvoiceAutoSendRequested>(off.Kernel));

        var notSetUp = WithCompany().GivenExecuted(Si1()).When(CreditSi1());
        Assert.True(notSetUp.Executed.Succeeded);
        Assert.Empty(Logged<EInvoiceAutoSendRequested>(notSetUp.Kernel));
    }

    // ---- N106: turning auto-send on later does not send earlier postings ------------------------------------------

    [Fact]
    public async Task N106_turning_auto_send_on_later_does_not_send_earlier_postings()
    {
        // [SCENARIO] N106: SI-1 before set-up, SI-2 while off; then on. Delivering the whole log (as a new subscriber or
        // a rebuild would) sends neither; SI-3, posted after, is marked (setup v2) and sent.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, Si1());
        Given(kernel, Person, SetUp(autoSend: false), Si1() with { CommandId = Id() }, SetUp(autoSend: true));
        var rig = new EInvoicingRig(kernel, clock, options: NoPdf);

        Assert.Empty(Logged<EInvoiceAutoSendRequested>(kernel));
        var outcomes = await rig.DeliverFromAsync(0);

        Assert.DoesNotContain(outcomes, o => o.Kind == EInvoiceOutcomeKind.Requested);
        Assert.Empty(Logged<EInvoiceSendRequested>(kernel));
        Assert.Equal(0, rig.Channel.ReceiverChecks);

        var from = kernel.Log.Count;
        Given(kernel, Person, Si1() with { CommandId = Id() });
        Assert.Equal(Json(Marker("SI-3", Si, 2)), Json(Assert.Single(Logged<EInvoiceAutoSendRequested>(kernel))));

        var later = await rig.DeliverFromAsync(from);

        Assert.Equal(EInvoiceOutcomeKind.Requested, Assert.Single(later, o => o.Kind != EInvoiceOutcomeKind.Ignored).Kind);
        Assert.Equal("SI-3", Assert.Single(Logged<EInvoiceSendRequested>(kernel)).DocumentNo);
    }

    [Fact]
    public async Task N106_commit_times_decide_nothing_a_posting_committed_with_a_clock_behind_the_switch_is_still_sent()
    {
        // [SCENARIO] N106 (clock skew, the reason for the change): auto-send on at 09:00; the posting's commit time reads
        // 08:55 (a node's clock behind). It read the setup with autoSend on, so it is marked and sent.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(autoSend: true));
        clock.Now = Start - TimeSpan.FromMinutes(5);
        Given(kernel, Person, Si1());
        var posting = LoggedEvent<SalesInvoicePosted>(kernel);
        var setupCommitted = Assert.Single(kernel.RecordVersions, v => v.Record == EInvoicingStreams.Setup(Company)).CommittedAt;
        Assert.True(posting.CommittedAt < setupCommitted, "Test setup: the posting's commit time must read earlier than the switch.");
        var rig = new EInvoicingRig(kernel, clock, options: NoPdf);

        Assert.Equal(EInvoiceOutcomeKind.Requested, (await rig.Outbound.HandleAsync(posting, Ct)).Kind);
        Assert.Equal("SI-1", Assert.Single(Logged<EInvoiceSendRequested>(kernel)).DocumentNo);
    }

    [Fact]
    public async Task N106_commit_times_decide_nothing_a_posting_made_while_off_is_not_sent_when_the_switch_reads_earlier()
    {
        // [SCENARIO] N106 (clock skew the other way): off (v1) at 09:00, SI-1 posted at 09:10 while off, then on (v2)
        // with a commit time reading 09:05. Comparing times would call SI-1 "after the switch"; it is not marked, so it
        // is not sent.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(autoSend: false));
        clock.Now = Start + TimeSpan.FromMinutes(10);
        Given(kernel, Person, Si1());
        clock.Now = Start + TimeSpan.FromMinutes(5);
        Given(kernel, Person, SetUp(autoSend: true));
        var posting = LoggedEvent<SalesInvoicePosted>(kernel);
        var turnedOn = Assert.Single(kernel.RecordVersions, v => v.Record == EInvoicingStreams.Setup(Company) && v.Version == 2).CommittedAt;
        Assert.True(posting.CommittedAt > turnedOn, "Test setup: the posting's commit time must read later than the switch.");
        var rig = new EInvoicingRig(kernel, clock, options: NoPdf);

        Assert.Equal(EInvoiceOutcomeKind.Ignored, (await rig.Outbound.HandleAsync(posting, Ct)).Kind);
        Assert.Empty(Logged<EInvoiceSendRequested>(kernel));
        Assert.Equal(0, rig.Channel.ReceiverChecks);
    }

    // ---- N107: turning auto-send off after posting still sends the marked posting ---------------------------------

    [Fact]
    public async Task N107_turning_auto_send_off_after_posting_still_sends_the_marked_posting()
    {
        // [SCENARIO] N107 (decision: the posting decided; what simulate showed is what happens): on, SI-1 posted and
        // marked, then off, then SI-2 posted (not marked). The worker sends SI-1 to the end and ignores SI-2.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(autoSend: true), Si1(), SetUp(autoSend: false), Si1() with { CommandId = Id() });
        var rig = new EInvoicingRig(kernel, clock, options: NoPdf);
        Assert.Equal(Json(Marker()), Json(Assert.Single(Logged<EInvoiceAutoSendRequested>(kernel))));

        var first = await rig.DeliverFromAsync(0);
        var count = kernel.Log.Count;
        Assert.Equal(EInvoiceOutcomeKind.Requested, Assert.Single(first, o => o.Kind != EInvoiceOutcomeKind.Ignored).Kind);
        await rig.DeliverFromAsync(count - 1);

        Assert.Equal("SI-1", Assert.Single(Logged<EInvoiceSendRequested>(kernel)).DocumentNo);
        Assert.Equal(("SI-1", 1), (Assert.Single(Logged<EInvoiceSent>(kernel)).DocumentNo, Logged<EInvoiceSent>(kernel)[0].Attempt));
        Assert.Equal("SI-1", Assert.Single(rig.Channel.Sends).DocumentNo);
        Assert.Null(OutboundState(kernel, "SI-2"));
    }

    // ---- N108: the worker sends only marked postings, with or without a record change log -------------------------

    [Fact]
    public async Task N108_the_worker_sends_a_marked_posting_without_any_record_change_log()
    {
        // [SCENARIO] N108: the decision is in the log, so a store that keeps no record versions (only state) still sends
        // the marked posting (the old rule failed closed here) and still ignores an unmarked one.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, Si1(), SetUp(autoSend: true), Si1() with { CommandId = Id() });
        var channel = new FakeChannel();
        var outbound = new EInvoiceOutboundWorker(
            new CrashingKernel(kernel, failures: 0), new StateOnly(kernel), new Documents.ContentStore(new MemoryBlobStore()), EInvoiceProviders.Of(AllModules()), [channel], Tenant, NoPdf);
        var postings = kernel.Log.Where(e => e.Event is SalesInvoicePosted).ToArray();

        Assert.Equal(EInvoiceOutcomeKind.Ignored, (await outbound.HandleAsync(postings[0], Ct)).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Requested, (await outbound.HandleAsync(postings[1], Ct)).Kind);

        var request = LoggedEvent<EInvoiceSendRequested>(kernel);
        Assert.Equal("SI-2", ((EInvoiceSendRequested)request.Event).DocumentNo);
        Assert.Equal(EInvoiceOutboundWorker.AutoSendCommandId(Tenant, postings[1]), request.CommandId);
    }

    [Fact]
    public async Task N108_the_marker_itself_is_not_a_trigger_the_posting_is()
    {
        // [SCENARIO] N108: the worker acts on the posting (ids stay AutoSendCommandId(tenant, posting), N33); handed the
        // marker event it records nothing and does not ask the channel.
        var rig = EInvoicingRig.Create(SetUp(autoSend: true), Si1());
        var logged = rig.Kernel.Log.Count;

        var outcome = await rig.Outbound.HandleAsync(rig.Logged<EInvoiceAutoSendRequested>(), Ct);

        Assert.Equal(EInvoiceOutcomeKind.Ignored, outcome.Kind);
        Assert.Equal(logged, rig.Kernel.Log.Count);
        Assert.Equal(0, rig.Channel.ReceiverChecks);
    }

    // ---- N109: replay gives the same markers ------------------------------------------------------------------------

    [Fact]
    public async Task N109_the_same_commands_give_the_same_markers_and_sends_whatever_the_clocks_say()
    {
        // [SCENARIO] N109: one command history run twice, once with a clock going forward and once with one jumping
        // backwards at every step; the markers (stream, event, command) are identical, the event log replays to the
        // same state, and the worker sends the same documents from each.
        Command[] history =
        [
            Si1(), SetUp(autoSend: true), Si1() with { CommandId = Id() }, SetUp(autoSend: false),
            Si1() with { CommandId = Id() }, SetUp(autoSend: true), Si1() with { CommandId = Id() }, CreditSi1(),
        ];

        async Task<(string Markers, string[] Sent)> RunAsync(int direction)
        {
            var clock = new TestClock(Start);
            var kernel = NewKernel(clock);
            foreach (var command in history)
            {
                clock.Advance(TimeSpan.FromMinutes(7 * direction));
                Given(kernel, Person, command);
            }

            ReplayAssert.RebuildsIdenticalState(kernel);
            var markers = Json(kernel.Log.Where(e => e.Event is EInvoiceAutoSendRequested).Select(e => new { stream = e.Stream.ToString(), e.CommandId, e.Event }).ToArray());
            var rig = new EInvoicingRig(kernel, clock, options: NoPdf);
            await rig.DeliverFromAsync(0);
            return (markers, [.. Logged<EInvoiceSendRequested>(kernel).Select(r => r.DocumentType + "/" + r.DocumentNo).Order(StringComparer.Ordinal)]);
        }

        var forward = await RunAsync(1);
        var backward = await RunAsync(-1);

        Assert.Equal(forward.Markers, backward.Markers);
        Assert.Equal(forward.Sent, backward.Sent);
        Assert.Equal([Sc + "/SC-1", Si + "/SI-2", Si + "/SI-4"], forward.Sent);
    }

    /// <summary>A state store with nothing else: no record change log, no stream history.</summary>
    private sealed class StateOnly(IStateStore inner) : IStateStore
    {
        public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) => inner.GetStateAsync(tenant, stream, cancellationToken);

        public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
            inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);
    }
}

/// <summary>
/// Spec e-invoicing invariants "auto-send is decided at posting" and "the worker sends exactly the marked postings once"
/// (N110), for random histories of postings and setup changes.
/// </summary>
public sealed class AutoSendAtPostingPropertyTests
{
    private const int Post = 0;
    private const int TurnOn = 1;
    private const int TurnOff = 2;

    [Fact]
    public void N110_markers_follow_the_setup_each_posting_read_and_the_worker_sends_exactly_the_marked_postings_once()
    {
        // [INVARIANT] For any history of postings and autoSend changes: a posting carries a marker iff the company was
        // set up with autoSend on when it posted, the marker names that setup version and is in the posting's commit;
        // replay rebuilds identical state; delivering the whole log to the worker any number of times sends each marked
        // posting exactly once (attempt 1) and nothing else.
        Gen.Int[0, 2].Array[1, 10].Sample(
            ops =>
            {
                var clock = new TestClock(Start);
                var kernel = NewKernel(clock);
                var expected = new List<(string Number, long Version)>();
                var setUp = false;
                var on = false;
                long version = 0;
                var posted = 0;
                foreach (var op in ops)
                {
                    clock.Advance(TimeSpan.FromMinutes(1));
                    if (op == Post)
                    {
                        posted++;
                        Given(kernel, Person, Si1() with { CommandId = Id() });
                        if (setUp && on)
                        {
                            expected.Add(("SI-" + posted.ToString(System.Globalization.CultureInfo.InvariantCulture), version));
                        }

                        continue;
                    }

                    var want = op == TurnOn;
                    if (!setUp)
                    {
                        (setUp, on, version) = (true, want, 1);
                    }
                    else if (on != want)
                    {
                        (on, version) = (want, version + 1);
                    }

                    Given(kernel, Person, SetUp(autoSend: want));
                }

                var markers = kernel.Log.Where(e => e.Event is EInvoiceAutoSendRequested).ToArray();
                Assert.Equal(
                    expected.Select(x => $"{x.Number}@{x.Version}"),
                    markers.Select(m => (EInvoiceAutoSendRequested)m.Event).Select(m => $"{m.DocumentNo}@{m.SetupVersion}"));
                foreach (var marker in markers)
                {
                    var number = ((EInvoiceAutoSendRequested)marker.Event).DocumentNo;
                    Assert.Equal(EInvoicingStreams.AutoSend(Company, Si, number), marker.Stream);
                    Assert.Equal(LoggedEvent<SalesInvoicePosted>(kernel, p => p.No == number).CommandId, marker.CommandId);
                }

                ReplayAssert.RebuildsIdenticalState(kernel);

                var rig = new EInvoicingRig(kernel, clock, options: new EInvoiceWorkerOptions(AttachPdf: false));
                var start = 0;
                for (var round = 0; round < 3; round++)
                {
                    var count = kernel.Log.Count;
                    rig.DeliverFromAsync(start).GetAwaiter().GetResult();
                    start = count;
                }

                rig.DeliverFromAsync(0).GetAwaiter().GetResult();

                var requests = Logged<EInvoiceSendRequested>(kernel);
                Assert.Equal(expected.Select(x => x.Number).Order(StringComparer.Ordinal), requests.Select(r => r.DocumentNo).Order(StringComparer.Ordinal));
                Assert.All(requests, r => Assert.Equal(1, r.Attempt));
                Assert.Equal(expected.Count, Logged<EInvoiceSent>(kernel).Count);
                Assert.Equal(expected.Count, rig.Channel.Sends.Count);
                Assert.Empty(Logged<EInvoiceAutoSendRefused>(kernel));
            },
            iter: 20,
            threads: 1);
    }
}
