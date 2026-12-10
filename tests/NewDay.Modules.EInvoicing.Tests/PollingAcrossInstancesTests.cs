using NewDay.Kernel;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec §11, N89–N92 and N95 (#290): polling across server instances. Two inbound workers sharing one lease store model
/// two instances; the PostgreSQL store is tested in NewDay.Host.Tests (N93–N94).
/// </summary>
public sealed class PollingAcrossInstancesTests
{
    private static readonly DateTimeOffset T = Start;

    /// <summary>Two instances of the inbound worker over one tenant's kernel, sharing <see cref="Leases"/> and the channel.</summary>
    private sealed class Instances
    {
        public Instances(IEInvoicePollLeases? leases = null)
        {
            Rig = EInvoicingRig.Create(SetUp());
            Rig.Channel.Inbox.Add(new EInvoiceInboundMessage("m-1", Bytes(D1()), null));
            Channel = new GatedChannel(Rig.Channel);
            Leases = leases ?? new InMemoryEInvoicePollLeases();
            A = New("instance-a");
            B = New("instance-b");
        }

        public EInvoicingRig Rig { get; }

        public GatedChannel Channel { get; }

        public IEInvoicePollLeases Leases { get; }

        public EInvoiceInboundWorker A { get; }

        public EInvoiceInboundWorker B { get; }

        public TestClock Clock => Rig.Clock;

        private EInvoiceInboundWorker New(string holder) =>
            new(Rig.Kernel, Rig.Kernel, Rig.Content, Rig.Providers, [Channel], Tenant, Rig.Clock, Leases, holder);
    }

    [Fact]
    public async Task N89_the_two_minute_limit_holds_across_instances()
    {
        // [SCENARIO] N89: a per-process throttle would let B fetch at T + 1 min.
        var two = new Instances();

        Assert.Equal(EInvoiceOutcomeKind.Received, Assert.Single(await two.A.PollAsync(Company, Ct)).Kind);
        Assert.Equal(1, two.Channel.Fetches);

        two.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.B.PollAsync(Company, Ct)).Kind);
        Assert.Equal(1, two.Channel.Fetches);

        two.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(EInvoiceOutcomeKind.AlreadyReceived, Assert.Single(await two.B.PollAsync(Company, Ct)).Kind);
        Assert.Equal(2, two.Channel.Fetches);
    }

    [Fact]
    public async Task N89_one_instance_alone_keeps_the_two_minute_limit_too()
    {
        // [SCENARIO] N89 / N45 with a lease store: the same instance is throttled as before.
        var two = new Instances();
        await two.A.PollAsync(Company, Ct);

        two.Clock.Advance(TimeSpan.FromSeconds(119));
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.A.PollAsync(Company, Ct)).Kind);

        two.Clock.Advance(TimeSpan.FromSeconds(1));
        await two.A.PollAsync(Company, Ct);
        Assert.Equal(2, two.Channel.Fetches);
    }

    [Fact]
    public async Task N90_while_one_instance_is_fetching_the_other_does_not_poll()
    {
        // [SCENARIO] N90: the throttle alone would let B in at T + 3 min; the lease does not.
        var two = new Instances();
        two.Channel.HoldNextFetch();
        var a = Task.Run(() => two.A.PollAsync(Company, Ct), Ct);
        await two.Channel.FetchEntered.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        two.Clock.Advance(TimeSpan.FromMinutes(3));
        var b = await two.B.PollAsync(Company, Ct);

        Assert.Equal(EInvoiceOutcomeKind.PollInProgress, Assert.Single(b).Kind);
        Assert.Equal(1, two.Channel.Fetches);

        two.Channel.ReleaseFetch();
        Assert.Equal(EInvoiceOutcomeKind.Received, Assert.Single(await a.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Kind);
        Assert.Equal(EInvoiceOutcomeKind.AlreadyReceived, Assert.Single(await two.B.PollAsync(Company, Ct)).Kind);
        Assert.Equal(2, two.Channel.Fetches);
        Assert.Single(Logged<EInvoiceReceived>(two.Rig.Kernel));
    }

    [Fact]
    public async Task N91_a_lease_left_by_a_dead_instance_is_taken_over_once_it_expires()
    {
        // [SCENARIO] N91
        var two = new Instances();
        var dead = await two.Leases.TryBeginAsync(Tenant, Company, "instance-dead", T, EInvoiceInboundWorker.MinimumPollInterval, EInvoiceInboundWorker.PollLeaseDuration, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, dead.Decision);

        two.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(EInvoiceOutcomeKind.PollInProgress, Assert.Single(await two.B.PollAsync(Company, Ct)).Kind);
        Assert.Equal(0, two.Channel.Fetches);

        two.Clock.Now = T + EInvoiceInboundWorker.PollLeaseDuration;
        Assert.Equal(EInvoiceOutcomeKind.Received, Assert.Single(await two.B.PollAsync(Company, Ct)).Kind);
        Assert.Equal(1, two.Channel.Fetches);
        Assert.Equal(TimeSpan.FromMinutes(5), EInvoiceInboundWorker.PollLeaseDuration);
    }

    [Fact]
    public async Task N92_a_failed_fetch_releases_the_lease_and_still_counts_towards_the_limit()
    {
        // [SCENARIO] N92: at T + 1 min the channel is back, but the operator counted the failed call; at T + 2 min the
        // other instance polls (a lease kept after the failure would block it until T + 5 min).
        var two = new Instances();
        two.Rig.Channel.Unavailable = true;
        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => two.A.PollAsync(Company, Ct));
        two.Rig.Channel.Unavailable = false;

        two.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.B.PollAsync(Company, Ct)).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.A.PollAsync(Company, Ct)).Kind);

        two.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(EInvoiceOutcomeKind.Received, Assert.Single(await two.B.PollAsync(Company, Ct)).Kind);
    }

    [Fact]
    public async Task N89_receiving_off_takes_no_lease_and_uses_no_poll()
    {
        // [SCENARIO] N46 with leases: a company that does not receive is never polled, so it does not use up the limit.
        var leases = new InMemoryEInvoicePollLeases();
        var rig = EInvoicingRig.Create(SetUp(receive: false));
        var worker = new EInvoiceInboundWorker(rig.Kernel, rig.Kernel, rig.Content, rig.Providers, [rig.Channel], Tenant, rig.Clock, leases, "instance-a");

        Assert.Empty(await worker.PollAsync(Company, Ct));

        var grant = await leases.TryBeginAsync(Tenant, Company, "instance-b", rig.Clock.Now, EInvoiceInboundWorker.MinimumPollInterval, EInvoiceInboundWorker.PollLeaseDuration, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, grant.Decision);
        Assert.Equal(0, rig.Channel.Fetches);
    }

    // --- The in-memory lease store (open question 36) ---------------------------------------------------------------

    private static readonly TimeSpan Min = EInvoiceInboundWorker.MinimumPollInterval;
    private static readonly TimeSpan Lease = EInvoiceInboundWorker.PollLeaseDuration;

    [Fact]
    public async Task Leases_grant_one_poll_at_a_time_and_record_its_start_and_expiry()
    {
        // [SCENARIO] N89/N90 on the store: a held lease answers Leased, also past the interval.
        var leases = new InMemoryEInvoicePollLeases();

        var first = await leases.TryBeginAsync(Tenant, Company, "a", T, Min, Lease, Ct);

        Assert.Equal(EInvoicePollDecision.Granted, first.Decision);
        var lease = first.Lease!;
        Assert.Equal((Tenant, Company, "a", T, T + Lease), (lease.Tenant, lease.Company, lease.Holder, lease.Started, lease.Expires));
        Assert.NotEqual(Guid.Empty, lease.Token);
        var second = await leases.TryBeginAsync(Tenant, Company, "b", T, Min, Lease, Ct);
        Assert.Equal((EInvoicePollDecision.Leased, (EInvoicePollLease?)null), (second.Decision, second.Lease));
        Assert.Equal(EInvoicePollDecision.Leased, (await leases.TryBeginAsync(Tenant, Company, "a", T + TimeSpan.FromMinutes(3), Min, Lease, Ct)).Decision);
    }

    [Fact]
    public async Task Leases_throttle_from_the_last_start_whoever_polled()
    {
        // [SCENARIO] N89 on the store: ended at T, throttled until T + 2 min exactly.
        var leases = new InMemoryEInvoicePollLeases();
        await leases.EndAsync((await leases.TryBeginAsync(Tenant, Company, "a", T, Min, Lease, Ct)).Lease!, Ct);

        Assert.Equal(EInvoicePollDecision.Throttled, (await leases.TryBeginAsync(Tenant, Company, "b", T + TimeSpan.FromSeconds(119), Min, Lease, Ct)).Decision);
        var granted = await leases.TryBeginAsync(Tenant, Company, "b", T + Min, Min, Lease, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, granted.Decision);
        Assert.Equal(T + Min, granted.Lease!.Started);
        Assert.Equal(EInvoicePollDecision.Leased, (await leases.TryBeginAsync(Tenant, Company, "a", T + Min, Min, Lease, Ct)).Decision);
    }

    [Fact]
    public async Task Leases_of_other_companies_and_tenants_are_independent()
    {
        // [SCENARIO] N93 on the store: the key is the tenant and the company.
        var leases = new InMemoryEInvoicePollLeases();
        await leases.TryBeginAsync(Tenant, Company, "a", T, Min, Lease, Ct);

        Assert.Equal(EInvoicePollDecision.Granted, (await leases.TryBeginAsync(Tenant, new CompanyId(Guid.NewGuid()), "a", T, Min, Lease, Ct)).Decision);
        Assert.Equal(EInvoicePollDecision.Granted, (await leases.TryBeginAsync(TenantWorkerIdsTests.TenantB, Company, "a", T, Min, Lease, Ct)).Decision);
    }

    [Fact]
    public async Task An_expired_lease_is_taken_over_and_the_late_end_of_the_old_one_releases_nothing()
    {
        // [SCENARIO] N91 / N93 on the store: only the token's own grant can end a lease.
        var leases = new InMemoryEInvoicePollLeases();
        var old = (await leases.TryBeginAsync(Tenant, Company, "a", T, Min, Lease, Ct)).Lease!;
        Assert.Equal(EInvoicePollDecision.Leased, (await leases.TryBeginAsync(Tenant, Company, "b", T + Lease - TimeSpan.FromSeconds(1), Min, Lease, Ct)).Decision);

        var takeover = await leases.TryBeginAsync(Tenant, Company, "b", T + Lease, Min, Lease, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, takeover.Decision);
        Assert.NotEqual(old.Token, takeover.Lease!.Token);

        await leases.EndAsync(old, Ct);
        Assert.Equal(EInvoicePollDecision.Leased, (await leases.TryBeginAsync(Tenant, Company, "c", T + Lease + Min + Min, Min, Lease, Ct)).Decision);
        await leases.EndAsync(takeover.Lease, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, (await leases.TryBeginAsync(Tenant, Company, "c", T + Lease + Min + Min, Min, Lease, Ct)).Decision);
    }

    [Fact]
    public async Task Concurrent_requests_at_one_instant_get_one_lease()
    {
        // [INVARIANT] One poll at a time, in one process.
        var leases = new InMemoryEInvoicePollLeases();

        var grants = await Task.WhenAll(Enumerable.Range(0, 16).Select(i => Task.Run(() => leases.TryBeginAsync(Tenant, Company, "i" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), T, Min, Lease, Ct), Ct)));

        Assert.Single(grants, g => g.Decision == EInvoicePollDecision.Granted);
        Assert.All(grants.Where(g => g.Decision != EInvoicePollDecision.Granted), g => Assert.Equal(EInvoicePollDecision.Leased, g.Decision));
    }

    // --- N95: every setup is polled -----------------------------------------------------------------------------------

    [Fact]
    public async Task N95_every_receiving_company_is_listed_also_beyond_500_setups()
    {
        // [SCENARIO] N95: 1,201 setups, every third with receive off; a store honouring after/limit exactly.
        var receiving = new List<CompanyId>();
        var setups = new List<StateRow>();
        for (var i = 0; i < 1201; i++)
        {
            var company = new CompanyId(new Guid(i + 1, 0, 0, new byte[8]));
            var receive = i % 3 != 0;
            setups.Add(new StateRow(EInvoicingStreams.Setup(company), 1, new EInvoicingSetup(FakeChannel.ChannelCode, TestJsonFormat.FormatCode, false, receive, 1)));
            if (receive)
            {
                receiving.Add(company);
            }
        }

        var store = new PagedStateStore(setups);

        var companies = await EInvoiceInboundWorker.CompaniesToPollAsync(store, Tenant, Ct);

        Assert.Equal(800, companies.Count);
        Assert.Equal(receiving.OrderBy(c => c.Value).ToArray(), companies.OrderBy(c => c.Value).ToArray());
        Assert.True(store.Pages >= 2, "The setups must be read in pages, not in one call.");
        Assert.All(store.Limits, l => Assert.InRange(l, 1, QueryDefinition.MaxLimit));
    }

    /// <summary>A state store with only setup records, paging by ordinal key exactly as the contract says.</summary>
    private sealed class PagedStateStore(IReadOnlyList<StateRow> setups) : IStateStore
    {
        private readonly StateRow[] _rows = [.. setups.OrderBy(r => r.Stream.Key, StringComparer.Ordinal)];

        public int Pages { get; private set; }

        public List<int> Limits { get; } = [];

        public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
            Task.FromResult(_rows.FirstOrDefault(r => r.Stream == stream));

        public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
            Pages++;
            Limits.Add(limit);
            IReadOnlyList<StateRow> page = category != EInvoicingStreams.SetupCategory
                ? []
                : [.. _rows
                    .Where(r => r.Stream.Key.StartsWith(keyPrefix, StringComparison.Ordinal) && (after is null || string.CompareOrdinal(r.Stream.Key, after) > 0))
                    .Take(Math.Min(limit, QueryDefinition.MaxLimit))];
            return Task.FromResult(page);
        }
    }
}

/// <summary>
/// A channel in front of <see cref="FakeChannel"/> that counts fetches and can hold the next fetch until released, so
/// a test can poll from another instance while one fetch is running.
/// </summary>
public sealed class GatedChannel(FakeChannel inner) : IEInvoiceChannel
{
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource? _gate;
    private TaskCompletionSource? _held;
    private int _fetches;

    public string Code => inner.Code;

    public int Fetches => _fetches;

    /// <summary>Completes when a held fetch has begun.</summary>
    public Task FetchEntered => _entered.Task;

    public void HoldNextFetch()
    {
        _held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gate = _held;
    }

    public void ReleaseFetch() => _held?.TrySetResult();

    public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default) => inner.SendAsync(message, cancellationToken);

    public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default) =>
        inner.GetStatusAsync(account, messageId, cancellationToken);

    public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) =>
        inner.IsReceiverAsync(account, buyer, cancellationToken);

    public async Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default)
    {
        var messages = await inner.FetchAsync(account, cancellationToken);
        Interlocked.Increment(ref _fetches);
        if (Interlocked.Exchange(ref _gate, null) is { } gate)
        {
            _entered.TrySetResult();
            await gate.Task.WaitAsync(cancellationToken);
        }

        return messages;
    }
}
