using System.Collections.Concurrent;
using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, amendment of 23 Dec 2026 (#1028), decisions 50 to 56, ES160 to ES172a: the delivery
/// status refresh reads only the deliveries that are still open, asks about each less often as it gets older (every refresh in
/// its first hour, then once an hour, from a day on once a day), and marks a sent attempt without a report <c>unconfirmed</c>
/// once <see cref="EInvoiceWorkerOptions.SentWindow"/> has passed. In memory; ES174 is in <see cref="OpenDeliveryPostgresTests"/>.
/// </summary>
public sealed class OpenDeliveryTests
{
    private static readonly DateTimeOffset T = Start;

    /// <summary>The attempt's error after 7 days without a report (decision 53).</summary>
    private const string UnconfirmedText =
        "No delivery report came within 7 days of sending, so the channel is no longer asked about it. Ask the customer whether the e-invoice arrived; if it did not, send it again with a reason.";

    private static TimeSpan Minutes(double minutes) => TimeSpan.FromMinutes(minutes);

    private static TimeSpan Hours(double hours) => TimeSpan.FromHours(hours);

    private static TimeSpan Days(double days) => TimeSpan.FromDays(days);

    private static string Number(int number) => "SI-" + number.ToString(CultureInfo.InvariantCulture);

    /// <summary>The channel's message id of an attempt, as the rig records it.</summary>
    private static string MessageOf(string number, int attempt = 1) => "m:" + number + ":" + attempt.ToString(CultureInfo.InvariantCulture);

    private static readonly EInvoiceDeliveryReport Delivered = new(EInvoiceDeliveryState.Delivered, null);

    /// <summary>
    /// A company with e-invoicing set up and <c>invoices</c> sales invoices posted (SI-1, SI-2, …) and requested at T, a test
    /// channel that knows nothing until told, and one outbound worker on the test's clock.
    /// </summary>
    private sealed class Rig
    {
        public Rig(int invoices, string channelEnvironment = EInvoiceEnvironments.Local, string channelCode = FakeChannel.ChannelCode, bool leases = false)
        {
            Clock = new TestClock(T);
            Kernel = NewKernel(Clock, [SetUp(), .. Enumerable.Range(1, invoices).Select(_ => (Command)Si1()), .. Enumerable.Range(1, invoices).Select(i => (Command)Send(Number(i)))]);
            Channel = new SeamChannel(Clock, channelEnvironment, channelCode) { Report = _ => null };
            Leases = leases ? new InMemoryEInvoicePollLeases() : null;
            Worker = NewWorker();
        }

        public TestClock Clock { get; }

        public InMemoryKernel Kernel { get; }

        public SeamChannel Channel { get; }

        public InMemoryEInvoicePollLeases? Leases { get; }

        public EInvoiceOutboundWorker Worker { get; set; }

        /// <summary>A new worker over the same kernel: a server that has just started.</summary>
        public EInvoiceOutboundWorker NewWorker(IStateStore? state = null)
        {
            var options = new EInvoiceWorkerOptions(AttachPdf: false, Time: Clock);
            var content = new Documents.ContentStore(new MemoryBlobStore());
            var providers = EInvoiceProviders.Of(AllModules());
            return Leases is null
                ? new EInvoiceOutboundWorker(Kernel, state ?? Kernel, content, providers, [Channel], Tenant, options)
                : new EInvoiceOutboundWorker(Kernel, state ?? Kernel, content, providers, [Channel], Tenant, options, Leases, "instance-a");
        }

        /// <summary>The channel accepted the attempt at <paramref name="at"/> (as the worker records it).</summary>
        public void SentAt(string number, DateTimeOffset at, int attempt = 1, string environment = EInvoiceEnvironments.Local)
        {
            Clock.Now = at;
            RunOk(Kernel, new RecordEInvoiceSent(Id(), Si, number, attempt, new string('a', 64), 100, number + ".json", MessageOf(number, attempt), Environment: environment));
        }

        /// <summary>The channel's report of the attempt was recorded at <paramref name="at"/>.</summary>
        public void ReportedAt(string number, DateTimeOffset at, EInvoiceDeliveryState status = EInvoiceDeliveryState.Delivered, string? detail = null, int attempt = 1)
        {
            Clock.Now = at;
            RunOk(Kernel, new RecordEInvoiceDeliveryStatus(Id(), Si, number, attempt, status, detail));
        }

        /// <summary>The worker refreshes the company at <paramref name="at"/>: what it asked the channel about, and its outcomes.</summary>
        public async Task<(string[] Asked, IReadOnlyList<EInvoiceOutcome> Outcomes)> RefreshAt(DateTimeOffset at)
        {
            Clock.Now = at;
            var before = Channel.AskedAbout.Count;
            var outcomes = await Worker.RefreshStatusesAsync(Company, Ct);
            return ([.. Channel.AskedAbout.Skip(before)], outcomes);
        }

        /// <summary>Whether another instance is granted the status lease at once, at the clock's time (N117): no lease was left taken.</summary>
        public async Task<bool> LeaseFreeAsync()
        {
            var grant = await Leases!.TryBeginAsync(
                EInvoiceLeaseKind.DeliveryStatus, Tenant, Company, "instance-c", Clock.Now, EInvoiceWorkerOptions.DefaultStatusRefreshInterval, EInvoiceInboundWorker.PollLeaseDuration, Ct);
            return grant.Decision == EInvoicePollDecision.Granted && grant.Lease!.Started == Clock.Now;
        }

        public IReadOnlyList<EInvoiceDeliveryUnconfirmed> Unconfirmed() => Logged<EInvoiceDeliveryUnconfirmed>(Kernel);
    }

    // ---- ES160 to ES162: a sent attempt without a report -------------------------------------------------------------------

    [Fact]
    public async Task ES160_a_sent_e_invoice_is_asked_about_at_every_refresh_in_its_first_hour()
    {
        // [SCENARIO] ES160
        var rig = new Rig(1);
        rig.SentAt("SI-1", T);

        foreach (var at in new[] { T + Minutes(1), T + Minutes(30), T + Minutes(59) })
        {
            Assert.Equal([MessageOf("SI-1")], (await rig.RefreshAt(at)).Asked);
        }
    }

    [Fact]
    public async Task ES161_from_its_first_hour_on_it_is_asked_about_once_an_hour()
    {
        // [SCENARIO] ES161: at T + 61 min its first hour has come since the last refresh; at T + 90 min no hour has; by
        // T + 3 h 10 min its second and third have, and it is asked once.
        var rig = new Rig(1);
        rig.SentAt("SI-1", T);
        foreach (var at in new[] { T + Minutes(1), T + Minutes(30), T + Minutes(59) })
        {
            await rig.RefreshAt(at);
        }

        Assert.Equal([MessageOf("SI-1")], (await rig.RefreshAt(T + Minutes(61))).Asked);
        var quiet = await rig.RefreshAt(T + Minutes(90));
        Assert.Empty(quiet.Asked);
        Assert.Empty(quiet.Outcomes);
        Assert.Equal([MessageOf("SI-1")], (await rig.RefreshAt(T + Hours(3) + Minutes(10))).Asked);
    }

    [Fact]
    public async Task ES162_from_its_first_day_on_it_is_asked_about_once_a_day()
    {
        // [SCENARIO] ES162
        var rig = new Rig(1);
        rig.SentAt("SI-1", T);
        await rig.RefreshAt(T + Hours(23) + Minutes(59));

        Assert.Equal([MessageOf("SI-1")], (await rig.RefreshAt(T + Hours(24) + Minutes(1))).Asked);
        Assert.Empty((await rig.RefreshAt(T + Hours(36))).Asked);
        Assert.Equal([MessageOf("SI-1")], (await rig.RefreshAt(T + Days(3) + Hours(1))).Asked);
        Assert.Empty(rig.Unconfirmed());
    }

    // ---- ES163, ES163a: delivered or rejected ---------------------------------------------------------------------------------

    [Fact]
    public async Task ES163_a_delivered_e_invoice_is_asked_about_on_the_same_intervals_until_30_days_after_its_last_change()
    {
        // [SCENARIO] ES163, with a lease store: the last refresh has nothing to ask and takes no lease (N117).
        var rig = new Rig(1, leases: true);
        var d = T + Minutes(10);
        rig.SentAt("SI-1", T);
        rig.ReportedAt("SI-1", d);
        rig.Channel.Report = _ => Delivered;
        Assert.Equal([MessageOf("SI-1")], (await rig.RefreshAt(d)).Asked);

        Assert.Equal([MessageOf("SI-1")], (await rig.RefreshAt(d + Minutes(40))).Asked);
        Assert.Equal([MessageOf("SI-1")], (await rig.RefreshAt(d + Minutes(80))).Asked);
        Assert.Empty((await rig.RefreshAt(d + Minutes(110))).Asked);
        Assert.Equal([MessageOf("SI-1")], (await rig.RefreshAt(d + Days(29) + Minutes(1))).Asked);

        var past = await rig.RefreshAt(d + Days(30) + Minutes(1));
        Assert.Empty(past.Asked);
        Assert.Empty(past.Outcomes);
        Assert.True(await rig.LeaseFreeAsync(), "Nothing was due, so no status lease may be left taken.");
        Assert.Single(Logged<EInvoiceDeliveryStatusRecorded>(rig.Kernel));
    }

    [Fact]
    public async Task ES163a_a_new_report_starts_the_count_again()
    {
        // [SCENARIO] ES163a: the rejection is 30 minutes old. Counted from the delivery, nothing would be due before D + 6 d.
        var rig = new Rig(1);
        var d = T + Minutes(10);
        rig.SentAt("SI-1", T);
        rig.ReportedAt("SI-1", d);
        await rig.RefreshAt(d);
        rig.ReportedAt("SI-1", d + Days(5), EInvoiceDeliveryState.ReceiverRejected, "Wrong buyer");
        await rig.RefreshAt(d + Days(5) + Minutes(5));

        Assert.Equal([MessageOf("SI-1")], (await rig.RefreshAt(d + Days(5) + Minutes(30))).Asked);
    }

    // ---- ES164, ES165: no report after 7 days -------------------------------------------------------------------------------

    [Fact]
    public async Task ES164_a_sent_e_invoice_without_a_report_after_7_days_is_asked_once_more_and_marked_unconfirmed()
    {
        // [SCENARIO] ES164
        var rig = new Rig(1);
        rig.SentAt("SI-1", T);
        await rig.RefreshAt(T + Days(6) + Hours(23));

        var last = await rig.RefreshAt(T + Days(7) + Minutes(1));

        Assert.Equal([MessageOf("SI-1")], last.Asked);
        var outcome = Assert.Single(last.Outcomes);
        Assert.Equal((EInvoiceOutcomeKind.DeliveryUnconfirmed, Si, "SI-1"), (outcome.Kind, outcome.DocumentType, outcome.DocumentNo));
        Assert.Equal(Json(new EInvoiceDeliveryUnconfirmed(Si, "SI-1", 1, 7)), Json(Assert.Single(rig.Unconfirmed())));

        var state = OutboundState(rig.Kernel)!;
        Assert.Equal(OutboundEInvoiceStatus.Unconfirmed, state.Status);
        var attempt = Assert.Single(state.Attempts);
        Assert.Equal(OutboundEInvoiceStatus.Unconfirmed, attempt.Status);
        Assert.Equal((EInvoiceErrors.DeliveryUnconfirmed, UnconfirmedText), (attempt.Error?.Code, attempt.Error?.Message));

        // What a person sees on the e-invoice.
        var view = await SeamKit.ViewAsync(rig.Kernel);
        Assert.Equal(("unconfirmed", UnconfirmedText), (view.Status, view.Error));

        foreach (var at in new[] { T + Days(7) + Minutes(2), T + Days(8) })
        {
            var after = await rig.RefreshAt(at);
            Assert.Empty(after.Asked);
            Assert.Empty(after.Outcomes);
        }

        Assert.Single(rig.Unconfirmed());
    }

    [Fact]
    public async Task ES165_a_report_that_comes_at_the_last_question_is_recorded_and_nothing_is_marked()
    {
        // [SCENARIO] ES165
        var rig = new Rig(1);
        rig.SentAt("SI-1", T);
        await rig.RefreshAt(T + Days(6) + Hours(23));
        rig.Channel.Report = _ => Delivered;

        var last = await rig.RefreshAt(T + Days(7) + Minutes(1));

        Assert.Equal([MessageOf("SI-1")], last.Asked);
        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(last.Outcomes).Kind);
        Assert.Empty(rig.Unconfirmed());
        Assert.Equal(OutboundEInvoiceStatus.Delivered, OutboundState(rig.Kernel)!.Status);
    }

    // ---- ES166: an attempt this server cannot ask about ---------------------------------------------------------------------

    [Theory]
    [InlineData("another environment")]
    [InlineData("no connection")]
    public async Task ES166_an_attempt_this_server_cannot_ask_about_is_never_asked_and_marked_after_7_days_without_a_call(string why)
    {
        // [SCENARIO] ES166 with ES29k1: sent to the test environment while the channel is local, or through a channel this
        // server has no connection for.
        var rig = why == "another environment"
            ? new Rig(1, leases: true)
            : new Rig(1, channelCode: "other", leases: true);
        rig.SentAt("SI-1", T, environment: why == "another environment" ? EInvoiceEnvironments.Test : EInvoiceEnvironments.Local);

        var early = await rig.RefreshAt(T + Hours(1));
        Assert.Empty(early.Asked);
        Assert.Empty(early.Outcomes);
        Assert.True(await rig.LeaseFreeAsync(), "Nothing could be asked, so no status lease may be left taken.");

        var late = await rig.RefreshAt(T + Days(7) + Minutes(1));
        Assert.Empty(late.Asked);
        Assert.Equal(EInvoiceOutcomeKind.DeliveryUnconfirmed, Assert.Single(late.Outcomes).Kind);
        Assert.Equal(Json(new EInvoiceDeliveryUnconfirmed(Si, "SI-1", 1, 7)), Json(Assert.Single(rig.Unconfirmed())));
        Assert.True(await rig.LeaseFreeAsync(), "Marking calls nothing, so it takes no status lease.");
        Assert.Empty(rig.Channel.AskedAbout);
    }

    // ---- ES167, ES168: a server that starts, a channel that cannot be reached -----------------------------------------------

    [Fact]
    public async Task ES167_the_first_refresh_of_a_new_worker_asks_about_every_open_delivery_once()
    {
        // [SCENARIO] ES167
        var rig = new Rig(2);
        var now = T + Days(10);
        rig.SentAt("SI-2", now - Days(3) - Minutes(10));
        rig.ReportedAt("SI-2", now - Days(3));
        rig.SentAt("SI-1", now - Hours(2) - Minutes(10));
        rig.ReportedAt("SI-1", now - Hours(2));
        rig.Channel.Report = _ => Delivered;
        rig.Worker = rig.NewWorker();

        Assert.Equal([MessageOf("SI-1"), MessageOf("SI-2")], (await rig.RefreshAt(now)).Asked.Order(StringComparer.Ordinal));
        Assert.Empty((await rig.RefreshAt(now + Minutes(2))).Asked);
    }

    [Fact]
    public async Task ES168_a_refresh_that_fails_leaves_what_was_due_due()
    {
        // [SCENARIO] ES168: the day's point came at T + 24 h; the refresh at T + 24 h 5 min could not reach the channel.
        var rig = new Rig(1);
        rig.SentAt("SI-1", T);
        await rig.RefreshAt(T + Hours(23) + Minutes(50));
        rig.Channel.Report = _ => throw new EInvoiceChannelUnavailableException("connection refused");

        rig.Clock.Now = T + Hours(24) + Minutes(5);
        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => rig.Worker.RefreshStatusesAsync(Company, Ct));
        rig.Channel.Report = _ => null;

        Assert.Equal([MessageOf("SI-1")], (await rig.RefreshAt(T + Hours(24) + Minutes(15))).Asked);
    }

    // ---- ES169: only the open deliveries are read ---------------------------------------------------------------------------

    [Fact]
    public async Task ES169_the_refresh_reads_the_state_of_the_due_e_invoices_only()
    {
        // [SCENARIO] ES169: 20 e-invoices delivered 31 to 50 days ago; SI-21 to SI-23 sent at the refresh's start.
        var rig = new Rig(23);
        for (var i = 1; i <= 20; i++)
        {
            rig.SentAt(Number(i), T + Days(i - 1));
            rig.ReportedAt(Number(i), T + Days(i - 1) + Hours(1));
        }

        var sent = T + Days(19) + Hours(1) + Days(31);
        foreach (var i in new[] { 21, 22, 23 })
        {
            rig.SentAt(Number(i), sent);
        }

        var store = new CountingStore(rig.Kernel);
        rig.Worker = rig.NewWorker(store);

        var refresh = await rig.RefreshAt(sent + Minutes(1));

        Assert.Equal([MessageOf("SI-21"), MessageOf("SI-22"), MessageOf("SI-23")], refresh.Asked.Order(StringComparer.Ordinal));
        Assert.Equal(["SI-21", "SI-22", "SI-23"], store.OutboundStatesRead().Order(StringComparer.Ordinal));
        Assert.DoesNotContain(EInvoicingStreams.OutboundCategory, store.CategoriesListed);
        Assert.Empty(store.StreamsRead);
    }

    // ---- ES170, ES171: books from before the upgrade, a new attempt ----------------------------------------------------------

    [Fact]
    public async Task ES170_books_from_before_the_upgrade_go_by_their_real_dates()
    {
        // [SCENARIO] ES170: the read model is built from the log as at the first start; SI-3's last change is 40 days old.
        var rig = new Rig(4);
        var now = T + Days(60);
        rig.SentAt("SI-3", now - Days(41));
        rig.ReportedAt("SI-3", now - Days(40));
        rig.SentAt("SI-1", now - Days(11));
        rig.ReportedAt("SI-1", now - Days(10));
        rig.SentAt("SI-2", now - Days(8));
        rig.SentAt("SI-4", now - Days(2));
        rig.Kernel.RebuildReadModel(EInvoicingReadNames.OpenDeliveries);
        rig.Channel.Report = id => id == MessageOf("SI-1") ? Delivered : null;
        rig.Worker = rig.NewWorker();

        var first = await rig.RefreshAt(now);

        Assert.Equal([MessageOf("SI-1"), MessageOf("SI-2"), MessageOf("SI-4")], first.Asked.Order(StringComparer.Ordinal));
        Assert.Equal(Json(new EInvoiceDeliveryUnconfirmed(Si, "SI-2", 1, 7)), Json(Assert.Single(rig.Unconfirmed())));
        Assert.Equal(OutboundEInvoiceStatus.Sent, OutboundState(rig.Kernel, "SI-4")!.Status);
        Assert.Equal(OutboundEInvoiceStatus.Delivered, OutboundState(rig.Kernel, "SI-3")!.Status);
    }

    [Fact]
    public async Task ES171_an_unconfirmed_e_invoice_sent_again_is_asked_about_from_its_new_sending_on()
    {
        // [SCENARIO] ES171
        var rig = new Rig(1);
        rig.SentAt("SI-1", T);
        await rig.RefreshAt(T + Days(7) + Minutes(1));
        Assert.Single(rig.Unconfirmed());

        var u = T + Days(8);
        rig.Clock.Now = u - Minutes(5);
        RunOk(rig.Kernel, Send("SI-1", reason: "Customer asked"));
        rig.SentAt("SI-1", u, attempt: 2);

        Assert.Equal([MessageOf("SI-1", 2)], (await rig.RefreshAt(u + Minutes(1))).Asked);
        Assert.Equal([MessageOf("SI-1", 2)], (await rig.RefreshAt(u + Minutes(30))).Asked);
        Assert.Equal(OutboundEInvoiceStatus.Sent, OutboundState(rig.Kernel)!.Status);
    }

    // ---- ES172, ES172a: the command ------------------------------------------------------------------------------------------

    private static RecordEInvoiceDeliveryUnconfirmed Unconfirm(int attempt) => new(Id(), Si, "SI-1", attempt, 7);

    private static RecordEInvoiceDeliveryStatus DeliveredOf(int attempt) => new(Id(), Si, "SI-1", attempt, EInvoiceDeliveryState.Delivered);

    [Fact]
    public void ES172_a_sent_attempt_without_a_report_is_marked_unconfirmed()
    {
        // [SCENARIO] ES172: simulate equals commit (the scenario checks it).
        var result = WithCompany().GivenExecuted(SetUp(), Si1(), Send(), SetupAndSendTests.Sent(1))
            .When(Unconfirm(1))
            .ThenEvents(new EInvoiceDeliveryUnconfirmed(Si, "SI-1", 1, 7));

        var state = result.Kernel.State<OutboundEInvoiceState>(Outbound())!;
        Assert.Equal(OutboundEInvoiceStatus.Unconfirmed, state.Status);
        Assert.Equal((OutboundEInvoiceStatus.Unconfirmed, EInvoiceErrors.DeliveryUnconfirmed, UnconfirmedText), (state.Attempts[^1].Status, state.Attempts[^1].Error?.Code, state.Attempts[^1].Error?.Message));
    }

    public static TheoryData<string> NotAwaiting() => ["delivered", "failed", "requested", "none", "an earlier attempt"];

    [Theory]
    [MemberData(nameof(NotAwaiting))]
    public void ES172_an_attempt_that_awaits_no_report_is_refused(string given)
    {
        // [SCENARIO] ES172
        Command[] history = given switch
        {
            "delivered" => [SetUp(), Si1(), Send(), SetupAndSendTests.Sent(1), DeliveredOf(1)],
            "failed" => [SetUp(), Si1(), Send(), SetupAndSendTests.Failed(1)],
            "requested" => [SetUp(), Si1(), Send()],
            "none" => [SetUp(), Si1()],
            _ => [SetUp(), Si1(), Send(), SetupAndSendTests.Sent(1), Send(reason: "Buyer lost it"), SetupAndSendTests.Sent(2)],
        };

        WithCompany().GivenExecuted(history).When(Unconfirm(1)).ThenRefused(EInvoiceErrors.NotAwaitingReport, "attempt");
    }

    [Fact]
    public void ES172_an_attempt_marked_already_records_nothing()
    {
        // [SCENARIO] ES172
        WithCompany().GivenExecuted(SetUp(), Si1(), Send(), SetupAndSendTests.Sent(1), Unconfirm(1)).When(Unconfirm(1)).ThenNoEvents();
    }

    [Fact]
    public void ES172a_a_report_of_an_unconfirmed_attempt_is_recorded_and_clears_its_error()
    {
        // [SCENARIO] ES172a
        var result = WithCompany().GivenExecuted(SetUp(), Si1(), Send(), SetupAndSendTests.Sent(1), Unconfirm(1))
            .When(DeliveredOf(1))
            .ThenEvents(new EInvoiceDeliveryStatusRecorded(Si, "SI-1", 1, EInvoiceDeliveryState.Delivered, null));

        var state = result.Kernel.State<OutboundEInvoiceState>(Outbound())!;
        Assert.Equal(OutboundEInvoiceStatus.Delivered, state.Status);
        Assert.Null(state.Attempts[^1].Error);
    }

    // ---- Doubles -------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The kernel's stores, noting which states the worker reads, which categories it lists and which streams' events it reads.
    /// The read models are the kernel's.
    /// </summary>
    private sealed class CountingStore(InMemoryKernel inner) : IStateStore, IReadModelStore, IStreamLog
    {
        private readonly ConcurrentQueue<StreamId> _states = new();
        private readonly ConcurrentQueue<string> _listed = new();
        private readonly ConcurrentQueue<StreamId> _streams = new();

        public IReadOnlyList<string> CategoriesListed => [.. _listed];

        public IReadOnlyList<StreamId> StreamsRead => [.. _streams];

        /// <summary>The document numbers of the outbound e-invoices whose state was read.</summary>
        public IReadOnlyList<string> OutboundStatesRead() =>
            [.. _states.Where(s => s.Category == EInvoicingStreams.OutboundCategory).Select(s => Uri.UnescapeDataString(s.Key[(s.Key.LastIndexOf(':') + 1)..]))];

        public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
        {
            _states.Enqueue(stream);
            return inner.GetStateAsync(tenant, stream, cancellationToken);
        }

        public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default)
        {
            _listed.Enqueue(category);
            return inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);
        }

        public Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default) =>
            inner.ListIndexAsync(tenant, read, cancellationToken);

        public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) =>
            inner.LastNumberAsync(tenant, company, series, cancellationToken);

        public Task<TRow?> GetAsync<TRow>(string model, string key, CancellationToken cancellationToken = default)
            where TRow : class => inner.GetAsync<TRow>(model, key, cancellationToken);

        public Task<IReadOnlyList<ReadModelRow<TRow>>> ListAsync<TRow>(string model, string? after = null, int limit = 100, CancellationToken cancellationToken = default)
            where TRow : class => inner.ListAsync<TRow>(model, after, limit, cancellationToken);

        public Task<ReadModelStatus> StatusAsync(string model, CancellationToken cancellationToken = default) => inner.StatusAsync(model, cancellationToken);

        public Task<IReadOnlyList<RecordedEvent>> ReadStreamAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
        {
            _streams.Enqueue(stream);
            return inner.ReadStreamAsync(tenant, stream, cancellationToken);
        }
    }
}
