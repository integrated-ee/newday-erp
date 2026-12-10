using NewDay.Kernel;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec N100–N101 (#290, review, open question 36): a poll that runs longer than <see cref="EInvoiceInboundWorker.PollLeaseDuration"/>
/// renews its lease before recording each message, so no second instance takes the company over while it works; a
/// poll whose lease was lost stops. Fake clock; two inbound workers sharing one in-memory lease store.
/// </summary>
public sealed class PollLeaseRenewalTests
{
    private static readonly DateTimeOffset T = Start;
    private static readonly TimeSpan Min = EInvoiceInboundWorker.MinimumPollInterval;
    private static readonly TimeSpan Lease = EInvoiceInboundWorker.PollLeaseDuration;

    /// <summary>Three files with three numbers in the channel; instance A records through a kernel the test can hold.</summary>
    private sealed class LongPoll
    {
        public LongPoll()
        {
            Rig = EInvoicingRig.Create(SetUp());
            foreach (var n in new[] { "1", "2", "3" })
            {
                Rig.Channel.Inbox.Add(new EInvoiceInboundMessage("m-" + n, Bytes(D1("L-" + n), "m-" + n), null));
            }

            Held = new HoldingKernel(Rig.Kernel);
            A = new EInvoiceInboundWorker(Held, Rig.Kernel, Rig.Content, Rig.Providers, [Rig.Channel], Tenant, Rig.Clock, Leases, "instance-a");
            B = new EInvoiceInboundWorker(Rig.Kernel, Rig.Kernel, Rig.Content, Rig.Providers, [Rig.Channel], Tenant, Rig.Clock, Leases, "instance-b");
        }

        public EInvoicingRig Rig { get; }

        public InMemoryEInvoicePollLeases Leases { get; } = new();

        public HoldingKernel Held { get; }

        public EInvoiceInboundWorker A { get; }

        public EInvoiceInboundWorker B { get; }
    }

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task N100_a_long_poll_renews_its_lease_so_another_instance_cannot_take_the_company()
    {
        // [SCENARIO] N100: A begins at T. Its first message is recorded at T + 4 min, the second is still being recorded
        // at T + 6 min: past the first lease (T + 5 min), but A renewed it before the second message. B is refused.
        var poll = new LongPoll();
        var first = poll.Held.Hold(1);
        var second = poll.Held.Hold(2);
        var a = Task.Run(() => poll.A.PollAsync(Company, Ct), Ct);

        await first.Entered.WaitAsync(Wait, Ct);
        poll.Rig.Clock.Now = T + TimeSpan.FromMinutes(4);
        first.Release();
        await second.Entered.WaitAsync(Wait, Ct);
        poll.Rig.Clock.Now = T + TimeSpan.FromMinutes(6);

        var b = await poll.B.PollAsync(Company, Ct);

        Assert.Equal(EInvoiceOutcomeKind.PollInProgress, Assert.Single(b).Kind);
        Assert.Equal(1, poll.Rig.Channel.Fetches);
        second.Release();
        var outcomes = await a.WaitAsync(Wait, Ct);
        Assert.Equal(["m-1", "m-2", "m-3"], outcomes.Where(o => o.Kind == EInvoiceOutcomeKind.Received).Select(o => o.MessageId).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task N100_a_poll_that_lost_its_lease_stops_and_leaves_the_rest_to_the_next_poll()
    {
        // [SCENARIO] N100: A stalls on its first message past the lease; B takes the company over and records everything.
        // A then cannot renew, so it records nothing more; nothing is recorded twice.
        var poll = new LongPoll();
        var first = poll.Held.Hold(1);
        var a = Task.Run(() => poll.A.PollAsync(Company, Ct), Ct);
        await first.Entered.WaitAsync(Wait, Ct);
        poll.Rig.Clock.Now = T + Lease + TimeSpan.FromMinutes(1);

        var b = await poll.B.PollAsync(Company, Ct);

        Assert.Equal(3, b.Count(o => o.Kind == EInvoiceOutcomeKind.Received));
        first.Release();
        var outcomes = await a.WaitAsync(Wait, Ct);
        Assert.DoesNotContain(outcomes, o => o.MessageId is "m-2" or "m-3");
        Assert.Equal(1, poll.Held.Executions);
        Assert.Equal(3, Logged<EInvoiceReceived>(poll.Rig.Kernel).Count);
    }

    [Fact]
    public async Task N101_renewing_extends_the_lease_from_now_and_keeps_its_token()
    {
        // [SCENARIO] N101 on the in-memory store.
        var leases = new InMemoryEInvoicePollLeases();
        var granted = (await leases.TryBeginAsync(Tenant, Company, "a", T, Min, Lease, Ct)).Lease!;

        var renewed = await leases.RenewAsync(granted, T + TimeSpan.FromMinutes(4), Lease, Ct);

        Assert.NotNull(renewed);
        Assert.Equal((granted.Token, T, T + TimeSpan.FromMinutes(4) + Lease), (renewed.Token, renewed.Started, renewed.Expires));
        Assert.Equal(EInvoicePollDecision.Leased, (await leases.TryBeginAsync(Tenant, Company, "b", T + TimeSpan.FromMinutes(6), Min, Lease, Ct)).Decision);
        Assert.Equal(EInvoicePollDecision.Granted, (await leases.TryBeginAsync(Tenant, Company, "b", T + TimeSpan.FromMinutes(4) + Lease, Min, Lease, Ct)).Decision);
    }

    [Fact]
    public async Task N101_a_lease_that_was_ended_or_taken_over_cannot_be_renewed()
    {
        // [SCENARIO] N101: renew answers null, and the successor's lease is untouched.
        var leases = new InMemoryEInvoicePollLeases();
        var ended = (await leases.TryBeginAsync(Tenant, Company, "a", T, Min, Lease, Ct)).Lease!;
        await leases.EndAsync(ended, Ct);
        Assert.Null(await leases.RenewAsync(ended, T + TimeSpan.FromMinutes(1), Lease, Ct));
        Assert.Equal(EInvoicePollDecision.Granted, (await leases.TryBeginAsync(Tenant, Company, "b", T + Min, Min, Lease, Ct)).Decision);

        var other = new CompanyId(Guid.NewGuid());
        var old = (await leases.TryBeginAsync(Tenant, other, "a", T, Min, Lease, Ct)).Lease!;
        var successor = (await leases.TryBeginAsync(Tenant, other, "b", T + Lease, Min, Lease, Ct)).Lease!;
        Assert.Null(await leases.RenewAsync(old, T + Lease + TimeSpan.FromMinutes(1), Lease, Ct));
        Assert.Equal(EInvoicePollDecision.Leased, (await leases.TryBeginAsync(Tenant, other, "c", successor.Expires - TimeSpan.FromSeconds(1), Min, Lease, Ct)).Decision);
    }
}

/// <summary>A kernel in front of another that can hold its n-th execution until the test releases it.</summary>
public sealed class HoldingKernel(IKernel inner) : IKernel
{
    private readonly Dictionary<int, Hold> _holds = [];
    private int _executions;

    /// <summary>How many executions began.</summary>
    public int Executions => _executions;

    /// <summary>Holds the <paramref name="execution"/>-th execution (from 1) before it reaches the inner kernel.</summary>
    public Hold Hold(int execution)
    {
        var hold = new Hold();
        lock (_holds)
        {
            _holds[execution] = hold;
        }

        return hold;
    }

    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    public async Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        var n = Interlocked.Increment(ref _executions);
        Hold? hold;
        lock (_holds)
        {
            _holds.TryGetValue(n, out hold);
        }

        if (hold is not null)
        {
            await hold.WaitAsync(cancellationToken);
        }

        return await inner.ExecuteAsync(context, plan, cancellationToken);
    }
}

/// <summary>One held execution: <see cref="Entered"/> completes when it is held; <see cref="Release"/> lets it go on.</summary>
public sealed class Hold
{
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Entered => _entered.Task;

    public void Release() => _released.TrySetResult();

    internal Task WaitAsync(CancellationToken cancellationToken)
    {
        _entered.TrySetResult();
        return _released.Task.WaitAsync(cancellationToken);
    }
}
