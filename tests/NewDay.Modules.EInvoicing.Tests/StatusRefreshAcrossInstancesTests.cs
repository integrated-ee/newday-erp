using System.Collections.Concurrent;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec §11, N112–N117 (#307, open question 46): delivery-status refreshes across server instances. Two outbound workers
/// sharing one lease store model two instances; each asks the operator through its own counting wrapper over one fake
/// channel, so the tests see who called the status endpoint and how often. Fake clock. The PostgreSQL store is tested in
/// <see cref="StatusRefreshPostgresTests"/> (N114, N118), the hosted worker in NewDay.Host.Tests (N119).
/// </summary>
public sealed class StatusRefreshAcrossInstancesTests
{
    private static readonly DateTimeOffset T = Start;
    private static readonly TimeSpan Min = EInvoiceWorkerOptions.DefaultStatusRefreshInterval;
    private static readonly TimeSpan Lease = EInvoiceInboundWorker.PollLeaseDuration;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// One tenant's company with <c>invoices</c> sales invoices sent (SI-1 as msg-1, ...), each reported delivered by the
    /// channel; two outbound workers (instances A and B) sharing <see cref="Leases"/>, each with its own counting channel.
    /// </summary>
    internal sealed class Instances
    {
        private Instances(InMemoryKernel kernel, TestClock clock, IEInvoicePollLeases leases, TimeSpan? interval)
        {
            Kernel = kernel;
            Clock = clock;
            Rig = new EInvoicingRig(kernel, clock, options: new EInvoiceWorkerOptions(AttachPdf: false, Time: clock));
            Leases = leases;
            ChannelA = new StatusChannel(Rig.Channel);
            ChannelB = new StatusChannel(Rig.Channel);
            var options = new EInvoiceWorkerOptions(AttachPdf: false, Time: clock, StatusRefreshInterval: interval);
            A = new EInvoiceOutboundWorker(kernel, kernel, Rig.Content, Rig.Providers, [ChannelA], Tenant, options with { Logger = LogA }, leases, "instance-a");
            B = new EInvoiceOutboundWorker(kernel, kernel, Rig.Content, Rig.Providers, [ChannelB], Tenant, options with { Logger = LogB }, leases, "instance-b");
        }

        /// <summary>What instance A logged.</summary>
        public CapturingLogger LogA { get; } = new();

        /// <summary>What instance B logged.</summary>
        public CapturingLogger LogB { get; } = new();

        public InMemoryKernel Kernel { get; }

        public TestClock Clock { get; }

        public EInvoicingRig Rig { get; }

        public IEInvoicePollLeases Leases { get; }

        public StatusChannel ChannelA { get; }

        public StatusChannel ChannelB { get; }

        public EInvoiceOutboundWorker A { get; }

        public EInvoiceOutboundWorker B { get; }

        /// <summary>Calls of the operator's status endpoint by both instances.</summary>
        public int StatusCalls => ChannelA.Calls + ChannelB.Calls;

        public static async Task<Instances> CreateAsync(int invoices = 1, IEInvoicePollLeases? leases = null, TimeSpan? interval = null)
        {
            var clock = new TestClock(Start);
            var commands = new List<Command> { SetUp() };
            for (var i = 1; i <= invoices; i++)
            {
                commands.Add(Si1());
            }

            for (var i = 1; i <= invoices; i++)
            {
                commands.Add(Send("SI-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            var kernel = NewKernel(clock, commands.ToArray());
            var instances = new Instances(kernel, clock, leases ?? new InMemoryEInvoicePollLeases(), interval);
            foreach (var request in kernel.Log.Where(e => e.Event is EInvoiceSendRequested).ToArray())
            {
                var sent = await instances.Rig.Outbound.HandleAsync(request, Ct);
                Assert.True(sent.Kind == EInvoiceOutcomeKind.Sent, $"Test setup: {sent.DocumentNo} must be sent, but was {sent.Kind}");
            }

            Assert.Equal(invoices, Logged<EInvoiceSent>(kernel).Count);
            for (var i = 1; i <= invoices; i++)
            {
                instances.Rig.Channel.Statuses["msg-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)] = new EInvoiceDeliveryReport(EInvoiceDeliveryState.Delivered, null);
            }

            return instances;
        }

        public EInvoiceInboundWorker Inbound(string holder) =>
            new(Kernel, Kernel, Rig.Content, Rig.Providers, [Rig.Channel], Tenant, Clock, Leases, holder);
    }

    private static bool Asked(IReadOnlyList<EInvoiceOutcome> outcomes) =>
        !outcomes.Any(o => o.Kind is EInvoiceOutcomeKind.Throttled or EInvoiceOutcomeKind.PollInProgress);

    // --- N112: one refresh per company per interval, whichever instance ---------------------------------------------

    [Fact]
    public async Task N112_the_status_interval_holds_across_instances()
    {
        // [SCENARIO] N112: a per-process throttle (or none, as before #307) lets B call the operator at T + 1 min.
        var two = await Instances.CreateAsync();

        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await two.A.RefreshStatusesAsync(Company, Ct)).Kind);
        Assert.Equal((1, 0), (two.ChannelA.Calls, two.ChannelB.Calls));

        two.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.B.RefreshStatusesAsync(Company, Ct)).Kind);
        Assert.Equal(1, two.StatusCalls);

        two.Clock.Advance(TimeSpan.FromMinutes(1));
        var again = await two.B.RefreshStatusesAsync(Company, Ct);

        Assert.True(Asked(again), $"B must ask at T + 2 min, but got {Json(again)}");
        Assert.Equal((1, 1), (two.ChannelA.Calls, two.ChannelB.Calls));
        Assert.Single(Logged<EInvoiceDeliveryStatusRecorded>(two.Kernel));
        Assert.Equal(TimeSpan.FromMinutes(2), EInvoiceWorkerOptions.DefaultStatusRefreshInterval);
    }

    [Fact]
    public async Task N112_one_instance_alone_keeps_the_interval_too()
    {
        // [SCENARIO] N112: with a lease store the same instance is throttled, to the second.
        var two = await Instances.CreateAsync();
        await two.A.RefreshStatusesAsync(Company, Ct);

        two.Clock.Advance(TimeSpan.FromSeconds(119));
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.A.RefreshStatusesAsync(Company, Ct)).Kind);
        Assert.Equal(1, two.ChannelA.Calls);

        two.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(Asked(await two.A.RefreshStatusesAsync(Company, Ct)));
        Assert.Equal(2, two.ChannelA.Calls);
    }

    [Fact]
    public async Task N112_the_interval_is_the_workers_setting()
    {
        // [SCENARIO] N112: the hosted worker passes its poll interval, so N instances ask once per company per poll interval.
        var two = await Instances.CreateAsync(interval: TimeSpan.FromMinutes(10));
        await two.A.RefreshStatusesAsync(Company, Ct);

        two.Clock.Now = T + TimeSpan.FromMinutes(5);
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.B.RefreshStatusesAsync(Company, Ct)).Kind);
        two.Clock.Now = T + TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1);
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.A.RefreshStatusesAsync(Company, Ct)).Kind);
        Assert.Equal(1, two.StatusCalls);

        two.Clock.Now = T + TimeSpan.FromMinutes(10);
        Assert.True(Asked(await two.B.RefreshStatusesAsync(Company, Ct)));
        Assert.Equal((1, 1), (two.ChannelA.Calls, two.ChannelB.Calls));
    }

    // --- N113: one refresh at a time --------------------------------------------------------------------------------

    [Fact]
    public async Task N113_while_one_instance_refreshes_the_other_does_not_call_the_operator()
    {
        // [SCENARIO] N113: the throttle alone would let B in at T + 3 min; the lease does not.
        var two = await Instances.CreateAsync();
        var held = two.ChannelA.Hold(1);
        var a = Task.Run(() => two.A.RefreshStatusesAsync(Company, Ct), Ct);
        await held.Entered.WaitAsync(Wait, Ct);

        two.Clock.Advance(TimeSpan.FromMinutes(3));
        var b = await two.B.RefreshStatusesAsync(Company, Ct);

        Assert.Equal(EInvoiceOutcomeKind.PollInProgress, Assert.Single(b).Kind);
        Assert.Equal((1, 0), (two.ChannelA.Calls, two.ChannelB.Calls));

        held.Release();
        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await a.WaitAsync(Wait, Ct)).Kind);
        Assert.True(Asked(await two.B.RefreshStatusesAsync(Company, Ct)), "Once A has ended its lease, B asks at T + 3 min.");
        Assert.Equal((1, 1), (two.ChannelA.Calls, two.ChannelB.Calls));
        Assert.Single(Logged<EInvoiceDeliveryStatusRecorded>(two.Kernel));
    }

    // --- N114: the status lease is not the inbound lease ------------------------------------------------------------

    [Fact]
    public async Task N114_a_status_refresh_and_an_inbound_poll_have_separate_leases_and_throttles()
    {
        // [SCENARIO] N114: an inbound poll is running (its lease held) while A refreshes statuses; A's refresh ends its own
        // lease only, so the poll's lease is still held; the status throttle counts status refreshes only.
        var two = await Instances.CreateAsync();
        var polling = await two.Leases.TryBeginAsync(Tenant, Company, "poller", T, EInvoiceInboundWorker.MinimumPollInterval, Lease, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, polling.Decision);

        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await two.A.RefreshStatusesAsync(Company, Ct)).Kind);

        two.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(EInvoiceOutcomeKind.PollInProgress, Assert.Single(await two.Inbound("instance-b").PollAsync(Company, Ct)).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.B.RefreshStatusesAsync(Company, Ct)).Kind);
        Assert.Equal(0, two.Rig.Channel.Fetches);
        Assert.Equal(1, two.StatusCalls);
    }

    [Fact]
    public async Task N114_an_inbound_poll_does_not_throttle_a_status_refresh_nor_the_other_way_round()
    {
        // [SCENARIO] N114: one lease for both would answer Throttled to whichever comes second within 2 minutes.
        var two = await Instances.CreateAsync();

        Assert.Empty(await two.Inbound("instance-a").PollAsync(Company, Ct));
        Assert.Equal(1, two.Rig.Channel.Fetches);

        two.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await two.B.RefreshStatusesAsync(Company, Ct)).Kind);

        two.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty(await two.Inbound("instance-a").PollAsync(Company, Ct));
        Assert.Equal(2, two.Rig.Channel.Fetches);
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.A.RefreshStatusesAsync(Company, Ct)).Kind);
        Assert.Equal(1, two.StatusCalls);
    }

    [Fact]
    public async Task N114_leases_of_each_kind_are_independent_in_memory()
    {
        // [SCENARIO] N114 on the in-memory store (the caller's clock).
        await LeaseKindChecks.KindsAreIndependentAsync(new InMemoryEInvoicePollLeases(), new TestClock(T), Tenant, Company);
    }

    // --- N115: a long refresh renews its lease ----------------------------------------------------------------------

    [Fact]
    public async Task N115_a_long_refresh_renews_its_lease_so_another_instance_cannot_take_the_company()
    {
        // [SCENARIO] N115: A begins at T with three sent invoices. Asking about the first takes until T + 4 min, the second
        // is still being asked at T + 6 min: past the first lease (T + 5 min), but A renewed before asking about the
        // second. B is refused without calling the operator.
        var three = await Instances.CreateAsync(invoices: 3);
        var first = three.ChannelA.Hold(1);
        var second = three.ChannelA.Hold(2);
        var a = Task.Run(() => three.A.RefreshStatusesAsync(Company, Ct), Ct);

        await first.Entered.WaitAsync(Wait, Ct);
        three.Clock.Now = T + TimeSpan.FromMinutes(4);
        first.Release();
        await second.Entered.WaitAsync(Wait, Ct);
        three.Clock.Now = T + TimeSpan.FromMinutes(6);

        var b = await three.B.RefreshStatusesAsync(Company, Ct);

        Assert.Equal(EInvoiceOutcomeKind.PollInProgress, Assert.Single(b).Kind);
        Assert.Equal(0, three.ChannelB.Calls);
        second.Release();
        var outcomes = await a.WaitAsync(Wait, Ct);
        Assert.Equal(3, outcomes.Count(o => o.Kind == EInvoiceOutcomeKind.StatusRecorded));
        Assert.Equal(3, three.ChannelA.Calls);
        Assert.Equal(["SI-1", "SI-2", "SI-3"], Logged<EInvoiceDeliveryStatusRecorded>(three.Kernel).Select(e => e.DocumentNo).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task N115_the_renewed_lease_runs_from_the_renewal()
    {
        // [SCENARIO] N115 / N101: renewed at T + 4 min before the second attempt, the lease runs to T + 9 min; at
        // T + 9 min (A still asking) B may take it over: a renewal that kept the first expiry, or extended from the
        // start, would answer otherwise.
        var three = await Instances.CreateAsync(invoices: 3);
        var first = three.ChannelA.Hold(1);
        var second = three.ChannelA.Hold(2);
        var a = Task.Run(() => three.A.RefreshStatusesAsync(Company, Ct), Ct);
        await first.Entered.WaitAsync(Wait, Ct);
        three.Clock.Now = T + TimeSpan.FromMinutes(4);
        first.Release();
        await second.Entered.WaitAsync(Wait, Ct);

        three.Clock.Now = T + TimeSpan.FromMinutes(9) - TimeSpan.FromSeconds(1);
        var probe = await three.Leases.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, Tenant, Company, "probe", three.Clock.Now, Min, Lease, Ct);
        Assert.Equal(EInvoicePollDecision.Leased, probe.Decision);
        three.Clock.Now = T + TimeSpan.FromMinutes(9);
        var takeover = await three.Leases.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, Tenant, Company, "probe", three.Clock.Now, Min, Lease, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, takeover.Decision);

        second.Release();
        await a.WaitAsync(Wait, Ct);
        Assert.Equal(2, three.ChannelA.Calls);
    }

    [Fact]
    public async Task N115_a_refresh_that_lost_its_lease_stops_asking()
    {
        // [SCENARIO] N115: A stalls on its first attempt past the lease; B takes the company over and asks about all three.
        // A then cannot renew, so it asks the operator nothing more; each status is recorded once, by B: the answer A had in
        // hand when it lost the lease is not recorded even though it is the same as B's (N123).
        var three = await Instances.CreateAsync(invoices: 3);
        var first = three.ChannelA.Hold(1);
        var a = Task.Run(() => three.A.RefreshStatusesAsync(Company, Ct), Ct);
        await first.Entered.WaitAsync(Wait, Ct);
        three.Clock.Now = T + Lease + TimeSpan.FromMinutes(1);

        var b = await three.B.RefreshStatusesAsync(Company, Ct);

        Assert.Equal(3, b.Count(o => o.Kind == EInvoiceOutcomeKind.StatusRecorded));
        Assert.Equal(3, three.ChannelB.Calls);
        first.Release();
        var outcomes = await a.WaitAsync(Wait, Ct);
        Assert.Equal(1, three.ChannelA.Calls);
        Assert.DoesNotContain(outcomes, o => o.Kind == EInvoiceOutcomeKind.StatusRecorded);
        Assert.Equal(3, Logged<EInvoiceDeliveryStatusRecorded>(three.Kernel).Count);
    }

    // --- N116: a failed refresh -------------------------------------------------------------------------------------

    [Fact]
    public async Task N116_a_failed_refresh_releases_the_lease_and_still_counts_towards_the_interval()
    {
        // [SCENARIO] N116: the failure is raised as before. At T + 1 min the operator is back, but it counted the failed call; at T + 2 min B asks (a lease
        // kept after the failure would answer PollInProgress until T + 5 min).
        var two = await Instances.CreateAsync();
        two.Rig.Channel.Unavailable = true;
        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => two.A.RefreshStatusesAsync(Company, Ct));
        Assert.Equal(1, two.ChannelA.Calls);
        two.Rig.Channel.Unavailable = false;

        two.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.B.RefreshStatusesAsync(Company, Ct)).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.A.RefreshStatusesAsync(Company, Ct)).Kind);

        two.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await two.B.RefreshStatusesAsync(Company, Ct)).Kind);
        Assert.Equal((1, 1), (two.ChannelA.Calls, two.ChannelB.Calls));
    }

    // --- N117: nothing to ask, no lease -----------------------------------------------------------------------------

    [Fact]
    public async Task N117_a_company_with_nothing_to_ask_about_takes_no_status_lease()
    {
        // [SCENARIO] N117: no sent attempt, so the operator is not called and no lease or interval is used up; another
        // instance is granted the status lease at once.
        var none = await Instances.CreateAsync(invoices: 0);

        Assert.Empty(await none.A.RefreshStatusesAsync(Company, Ct));

        Assert.Equal(0, none.StatusCalls);
        var grant = await none.Leases.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, Tenant, Company, "instance-b", T, Min, Lease, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, grant.Decision);
    }

    [Fact]
    public async Task N117_a_company_past_the_status_window_takes_no_status_lease()
    {
        // [SCENARIO] N117 / open question 29: delivered 31 days ago, so nothing is asked any more.
        var two = await Instances.CreateAsync();
        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await two.A.RefreshStatusesAsync(Company, Ct)).Kind);
        two.Clock.Advance(TimeSpan.FromDays(31));

        Assert.Empty(await two.B.RefreshStatusesAsync(Company, Ct));

        Assert.Equal(1, two.StatusCalls);
        var grant = await two.Leases.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, Tenant, Company, "instance-c", two.Clock.Now, Min, Lease, Ct);
        Assert.Equal((EInvoicePollDecision.Granted, two.Clock.Now), (grant.Decision, grant.Lease!.Started));
    }

    [Fact]
    public async Task Concurrent_status_refreshes_in_one_process_ask_once()
    {
        // [INVARIANT] One refresh at a time per company: sixteen instances at one instant over one store.
        var two = await Instances.CreateAsync();
        var channels = Enumerable.Range(0, 16).Select(_ => new StatusChannel(two.Rig.Channel, TimeSpan.FromMilliseconds(100))).ToArray();
        var options = new EInvoiceWorkerOptions(AttachPdf: false, Time: two.Clock);
        var workers = channels.Select((c, i) => new EInvoiceOutboundWorker(two.Kernel, two.Kernel, two.Rig.Content, two.Rig.Providers, [c], Tenant, options, two.Leases, "i" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        using var start = new Barrier(workers.Length);

        var outcomes = await Task.WhenAll(workers.Select(w => Task.Run(
            async () =>
            {
                start.SignalAndWait(Ct);
                return await w.RefreshStatusesAsync(Company, Ct);
            },
            Ct)));

        Assert.Equal(1, channels.Sum(c => c.Calls));
        Assert.Single(outcomes, o => o.Any(x => x.Kind == EInvoiceOutcomeKind.StatusRecorded));
        Assert.All(outcomes.Where(o => !o.Any(x => x.Kind == EInvoiceOutcomeKind.StatusRecorded)), o => Assert.Contains(Assert.Single(o).Kind, new[] { EInvoiceOutcomeKind.PollInProgress, EInvoiceOutcomeKind.Throttled }));
        Assert.Single(Logged<EInvoiceDeliveryStatusRecorded>(two.Kernel));
    }
}

/// <summary>N114: the checks every lease store passes, in memory and on PostgreSQL.</summary>
internal static class LeaseKindChecks
{
    private static readonly TimeSpan Min = EInvoiceWorkerOptions.DefaultStatusRefreshInterval;
    private static readonly TimeSpan Lease = EInvoiceInboundWorker.PollLeaseDuration;

    /// <summary>
    /// A lease of each kind of one company at once; ending or renewing one leaves the other untouched; each kind throttles
    /// from its own last start. <paramref name="clock"/> is both the caller's time and (for the PostgreSQL seam) the
    /// database's.
    /// </summary>
    public static async Task KindsAreIndependentAsync(IEInvoicePollLeases leases, TestClock clock, TenantId tenant, CompanyId company)
    {
        var t = clock.Now;
        var ct = Ct;

        var inbound = await leases.TryBeginAsync(tenant, company, "poller", t, Min, Lease, ct);
        Assert.Equal(EInvoicePollDecision.Granted, inbound.Decision);
        Assert.Equal(EInvoiceLeaseKind.Inbound, inbound.Lease!.Kind);

        var status = await leases.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, tenant, company, "refresher", t, Min, Lease, ct);
        Assert.Equal(EInvoicePollDecision.Granted, status.Decision);
        Assert.Equal((EInvoiceLeaseKind.DeliveryStatus, tenant, company, "refresher", t, t + Lease), (status.Lease!.Kind, status.Lease.Tenant, status.Lease.Company, status.Lease.Holder, status.Lease.Started, status.Lease.Expires));
        Assert.NotEqual(inbound.Lease.Token, status.Lease.Token);
        Assert.Equal(EInvoicePollDecision.Leased, (await leases.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, tenant, company, "other", t, Min, Lease, ct)).Decision);
        Assert.Equal(EInvoicePollDecision.Leased, (await leases.TryBeginAsync(EInvoiceLeaseKind.Inbound, tenant, company, "other", t, Min, Lease, ct)).Decision);

        // Ending the status lease releases it only: the inbound lease is still held; status throttles from its own start.
        clock.Now = t + TimeSpan.FromMinutes(1);
        await leases.EndAsync(status.Lease, ct);
        Assert.Equal(EInvoicePollDecision.Leased, (await leases.TryBeginAsync(tenant, company, "other", clock.Now, Min, Lease, ct)).Decision);
        Assert.Equal(EInvoicePollDecision.Throttled, (await leases.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, tenant, company, "other", clock.Now, Min, Lease, ct)).Decision);

        clock.Now = t + Min;
        var status2 = await leases.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, tenant, company, "refresher", clock.Now, Min, Lease, ct);
        Assert.Equal((EInvoicePollDecision.Granted, t + Min), (status2.Decision, status2.Lease!.Started));

        // Renewing the status lease extends it only: the inbound lease still expires at t + 5 min.
        clock.Now = t + TimeSpan.FromMinutes(4);
        var renewed = await leases.RenewAsync(status2.Lease, clock.Now, Lease, ct);
        Assert.NotNull(renewed);
        Assert.Equal((EInvoiceLeaseKind.DeliveryStatus, status2.Lease.Token, t + TimeSpan.FromMinutes(4) + Lease), (renewed.Kind, renewed.Token, renewed.Expires));

        clock.Now = t + Lease;
        var takeover = await leases.TryBeginAsync(tenant, company, "poller-2", clock.Now, Min, Lease, ct);
        Assert.Equal(EInvoicePollDecision.Granted, takeover.Decision);
        Assert.Equal(EInvoiceLeaseKind.Inbound, takeover.Lease!.Kind);
        Assert.Null(await leases.RenewAsync(inbound.Lease, clock.Now, Lease, ct));
        Assert.Equal(EInvoicePollDecision.Leased, (await leases.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, tenant, company, "other", clock.Now, Min, Lease, ct)).Decision);

        // Ending the inbound lease leaves the renewed status lease held.
        await leases.EndAsync(takeover.Lease, ct);
        Assert.Equal(EInvoicePollDecision.Leased, (await leases.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, tenant, company, "other", clock.Now, Min, Lease, ct)).Decision);
        await leases.EndAsync(renewed, ct);
        Assert.Equal(EInvoicePollDecision.Granted, (await leases.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, tenant, company, "other", clock.Now, Min, Lease, ct)).Decision);
    }
}

/// <summary>
/// One instance's connection to the operator, in front of the shared <see cref="FakeChannel"/>: counts its calls of the
/// status endpoint (and how many ran at once), can hold the n-th call until released (before it reaches the operator,
/// or with the operator's answer in hand), and can answer slowly.
/// </summary>
public sealed class StatusChannel(FakeChannel inner, TimeSpan? delay = null) : IEInvoiceChannel
{
    private readonly Dictionary<int, Hold> _holds = [];
    private readonly Dictionary<int, Hold> _answerHolds = [];
    private int _calls;
    private int _running;
    private int _mostAtOnce;

    public string Code => inner.Code;

    /// <summary>Calls of the status endpoint through this instance.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>The most status calls through this instance that ran at once.</summary>
    public int MostAtOnce => Volatile.Read(ref _mostAtOnce);

    /// <summary>Companies asked about, with how often.</summary>
    public ConcurrentDictionary<CompanyId, int> CallsByCompany { get; } = new();

    /// <summary>Holds the <paramref name="call"/>-th status call (from 1) before it reaches the operator.</summary>
    public Hold Hold(int call)
    {
        var hold = new Hold();
        lock (_holds)
        {
            _holds[call] = hold;
        }

        return hold;
    }

    /// <summary>
    /// Holds the <paramref name="call"/>-th status call (from 1) after the operator answered: the answer is what the
    /// operator said when asked, and it reaches the instance only once released (spec N123).
    /// </summary>
    public Hold HoldAnswer(int call)
    {
        var hold = new Hold();
        lock (_holds)
        {
            _answerHolds[call] = hold;
        }

        return hold;
    }

    public async Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        var n = Interlocked.Increment(ref _calls);
        CallsByCompany.AddOrUpdate(account.Company, 1, (_, c) => c + 1);
        var running = Interlocked.Increment(ref _running);
        int most;
        while (running > (most = Volatile.Read(ref _mostAtOnce)) && Interlocked.CompareExchange(ref _mostAtOnce, running, most) != most)
        {
        }

        try
        {
            Hold? hold;
            Hold? answerHold;
            lock (_holds)
            {
                _holds.TryGetValue(n, out hold);
                _answerHolds.TryGetValue(n, out answerHold);
            }

            if (hold is not null)
            {
                await hold.WaitAsync(cancellationToken);
            }

            if (delay is { } wait)
            {
                await Task.Delay(wait, cancellationToken);
            }

            var answer = await inner.GetStatusAsync(account, messageId, cancellationToken);
            if (answerHold is not null)
            {
                await answerHold.WaitAsync(cancellationToken);
            }

            return answer;
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }

    public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default) => inner.SendAsync(message, cancellationToken);

    public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) =>
        inner.IsReceiverAsync(account, buyer, cancellationToken);

    public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default) =>
        inner.FetchAsync(account, cancellationToken);
}
