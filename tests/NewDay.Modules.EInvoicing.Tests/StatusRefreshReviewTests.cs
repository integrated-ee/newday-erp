using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using Instances = NewDay.Modules.EInvoicing.Tests.StatusRefreshAcrossInstancesTests.Instances;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec N121–N122 (review of #307, open question 46): the hosted worker's refresh interval is half its poll interval
/// (never under 2 minutes), and what a refresh logs: a lost lease is a warning, a lease that cannot be ended after a
/// successful refresh is not a failed refresh. Two outbound workers over one in-memory lease store, fake clock.
/// </summary>
public sealed class StatusRefreshReviewTests
{
    private static readonly DateTimeOffset T = Start;
    private static readonly TimeSpan Lease = EInvoiceInboundWorker.PollLeaseDuration;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static bool Asked(IReadOnlyList<EInvoiceOutcome> outcomes) =>
        !outcomes.Any(o => o.Kind is EInvoiceOutcomeKind.Throttled or EInvoiceOutcomeKind.PollInProgress);

    // --- N121: the hosted worker's refresh interval -----------------------------------------------------------------

    [Theory]
    [InlineData(10, 5)]
    [InlineData(60, 30)]
    [InlineData(5, 2.5)]
    [InlineData(4, 2)]
    [InlineData(3, 2)]
    [InlineData(2, 2)]
    [InlineData(0.5, 2)]
    public void N121_the_refresh_interval_is_half_the_poll_interval_and_never_under_two_minutes(double pollMinutes, double refreshMinutes)
    {
        // [SCENARIO] N121
        Assert.Equal(TimeSpan.FromMinutes(refreshMinutes), EInvoicingServer.StatusRefreshInterval(TimeSpan.FromMinutes(pollMinutes)));
    }

    [Fact]
    public async Task N121_a_company_reached_late_in_a_slow_cycle_is_refreshed_in_the_next_faster_cycle()
    {
        // [SCENARIO] N121: polls every 10 minutes. In the cycle starting at T the earlier companies' polls were slow, so
        // this company's refresh ran at T + 4 min; the next cycle starts at T + 10 min and is fast, reaching it at
        // T + 10 min 6 s. With the poll interval less a few seconds (9 min 55 s) it would be throttled and skipped for a
        // whole cycle.
        var poll = TimeSpan.FromMinutes(10);
        var two = await Instances.CreateAsync(interval: EInvoicingServer.StatusRefreshInterval(poll));

        two.Clock.Now = T + TimeSpan.FromMinutes(4);
        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await two.A.RefreshStatusesAsync(Company, Ct)).Kind);

        two.Clock.Now = T + poll + TimeSpan.FromSeconds(6);
        Assert.True(Asked(await two.B.RefreshStatusesAsync(Company, Ct)), "The company must be refreshed in the next cycle.");
        Assert.Equal((1, 1), (two.ChannelA.Calls, two.ChannelB.Calls));
    }

    [Fact]
    public async Task N121_within_half_a_poll_interval_another_instance_is_still_throttled()
    {
        // [SCENARIO] N121: the slack does not let every instance in: at T + 4 min 59 s B is throttled, at T + 5 min it asks.
        var two = await Instances.CreateAsync(interval: EInvoicingServer.StatusRefreshInterval(TimeSpan.FromMinutes(10)));
        await two.A.RefreshStatusesAsync(Company, Ct);

        two.Clock.Now = T + TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1);
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.B.RefreshStatusesAsync(Company, Ct)).Kind);
        two.Clock.Now = T + TimeSpan.FromMinutes(5);
        Assert.True(Asked(await two.B.RefreshStatusesAsync(Company, Ct)));
        Assert.Equal((1, 1), (two.ChannelA.Calls, two.ChannelB.Calls));
    }

    // --- N122: what a refresh logs ----------------------------------------------------------------------------------

    [Fact]
    public async Task N122_a_refresh_that_lost_its_lease_logs_one_warning_naming_the_company()
    {
        // [SCENARIO] N122: as N115, A stalls past its lease and B takes over. Stopping silently would hide an instance that
        // keeps overrunning its lease; an error would alarm for a handled case.
        var three = await Instances.CreateAsync(invoices: 3);
        var first = three.ChannelA.Hold(1);
        var a = Task.Run(() => three.A.RefreshStatusesAsync(Company, Ct), Ct);
        await first.Entered.WaitAsync(Wait, Ct);
        three.Clock.Now = T + Lease + TimeSpan.FromMinutes(1);
        await three.B.RefreshStatusesAsync(Company, Ct);
        first.Release();
        await a.WaitAsync(Wait, Ct);

        var lost = Assert.Single(three.LogA.Entries, e => e.Level >= LogLevel.Warning);
        Assert.Equal(LogLevel.Warning, lost.Level);
        Assert.Contains(lost.State, kv => kv.Key == "Company" && (kv.Value?.ToString() == Company.ToString() || kv.Value?.ToString() == Company.Value.ToString()));
        Assert.DoesNotContain(three.LogB.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task N122_refreshes_that_keep_their_lease_or_are_throttled_log_no_warning()
    {
        // [SCENARIO] N122: the warning means a lost lease, nothing else.
        var two = await Instances.CreateAsync();

        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await two.A.RefreshStatusesAsync(Company, Ct)).Kind);
        two.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await two.B.RefreshStatusesAsync(Company, Ct)).Kind);

        Assert.DoesNotContain(two.LogA.Entries, e => e.Level >= LogLevel.Warning);
        Assert.DoesNotContain(two.LogB.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task N122_a_lease_that_cannot_be_ended_after_a_successful_refresh_is_not_a_failed_refresh()
    {
        // [SCENARIO] N122: the statuses were asked and recorded; then ending the lease fails (the database went away). The
        // refresh returns its outcomes (raising would make the hosted worker log "refreshing delivery statuses failed"
        // for a refresh that worked); the failure is a warning, and the lease expires on its own.
        var leases = new FailingEndLeases(new InMemoryEInvoicePollLeases());
        var two = await Instances.CreateAsync(leases: leases);

        var outcomes = await two.A.RefreshStatusesAsync(Company, Ct);

        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(outcomes).Kind);
        Assert.Equal(1, leases.Ends);
        Assert.Single(Logged<EInvoiceDeliveryStatusRecorded>(two.Kernel));
        Assert.DoesNotContain(two.LogA.Entries, e => e.Level >= LogLevel.Error);
        Assert.Contains(two.LogA.Entries, e => e.Level == LogLevel.Warning);

        // The lease was not ended, so it holds until it expires.
        two.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(EInvoiceOutcomeKind.PollInProgress, Assert.Single(await two.B.RefreshStatusesAsync(Company, Ct)).Kind);
        two.Clock.Now = T + Lease;
        Assert.True(Asked(await two.B.RefreshStatusesAsync(Company, Ct)));
    }

    [Fact]
    public async Task N122_a_failed_refresh_raises_its_own_failure_when_ending_the_lease_fails_too()
    {
        // [SCENARIO] N122 / N116: the caller sees the channel's failure, not the failure to end the lease.
        var leases = new FailingEndLeases(new InMemoryEInvoicePollLeases());
        var two = await Instances.CreateAsync(leases: leases);
        two.Rig.Channel.Unavailable = true;

        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => two.A.RefreshStatusesAsync(Company, Ct));
        Assert.Equal(1, leases.Ends);
    }
}

/// <summary>A logger that keeps every entry with its level and structured state.</summary>
public sealed class CapturingLogger : ILogger
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyList<LogEntry> Entries => [.. _entries];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        IReadOnlyList<KeyValuePair<string, object?>> values = state as IReadOnlyList<KeyValuePair<string, object?>> ?? [];
        _entries.Enqueue(new LogEntry(logLevel, eventId, formatter(state, exception), [.. values], exception));
    }

    public sealed record LogEntry(LogLevel Level, EventId EventId, string Message, IReadOnlyList<KeyValuePair<string, object?>> State, Exception? Exception);
}

/// <summary>Leases whose <see cref="EndAsync"/> fails, as when the database goes away after a refresh.</summary>
public sealed class FailingEndLeases(IEInvoicePollLeases inner) : IEInvoicePollLeases
{
    private int _ends;

    public int Ends => Volatile.Read(ref _ends);

    public Task<EInvoicePollGrant> TryBeginAsync(TenantId tenant, CompanyId company, string holder, DateTimeOffset now, TimeSpan minimumInterval, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
        inner.TryBeginAsync(tenant, company, holder, now, minimumInterval, leaseDuration, cancellationToken);

    public Task<EInvoicePollGrant> TryBeginAsync(EInvoiceLeaseKind kind, TenantId tenant, CompanyId company, string holder, DateTimeOffset now, TimeSpan minimumInterval, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
        inner.TryBeginAsync(kind, tenant, company, holder, now, minimumInterval, leaseDuration, cancellationToken);

    public Task<EInvoicePollLease?> RenewAsync(EInvoicePollLease lease, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
        inner.RenewAsync(lease, now, leaseDuration, cancellationToken);

    public Task EndAsync(EInvoicePollLease lease, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _ends);
        throw new IOException("The connection to the database was lost.");
    }
}
