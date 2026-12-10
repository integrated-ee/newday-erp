using System.Globalization;
using NewDay.Host.EInvoicing;
using NewDay.Kernel;
using Npgsql;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec N114 and N118 (#307, open question 46): delivery-status leases on PostgreSQL, in the host's table
/// <see cref="EInvoicePollLeaseSchema.Table"/> next to the inbound poll leases. Each instance is its own
/// <see cref="NpgsqlDataSource"/> (its own connection pool) over one database. Needs Docker.
/// </summary>
public sealed class StatusRefreshPostgresTests(EInvoicingPostgres postgres) : IClassFixture<EInvoicingPostgres>
{
    private static readonly DateTimeOffset T = Start;
    private static readonly TimeSpan Min = EInvoiceWorkerOptions.DefaultStatusRefreshInterval;
    private static readonly TimeSpan Lease = EInvoiceInboundWorker.PollLeaseDuration;

    /// <summary>A fresh database with the lease table, as <c>NewDayDatabase.MigrateAsync</c> leaves it.</summary>
    private async Task<string> MigratedAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var owner = NpgsqlDataSource.Create(database);
        await EInvoicePollLeaseSchema.MigrateAsync(owner, Ct);
        return database;
    }

    [Fact]
    public async Task N114_leases_of_each_kind_are_independent_on_postgres()
    {
        // [SCENARIO] N114 on PostgreSQL (the database's clock through the store's seam): one row per kind, or a kind
        // column in the key; never one lease for both.
        var database = await MigratedAsync();
        await using var source = NpgsqlDataSource.Create(database);
        var clock = new TestClock(T);

        await LeaseKindChecks.KindsAreIndependentAsync(new PostgresEInvoicePollLeases(source, clock), clock, Tenant, Company);
    }

    [Fact]
    public async Task N118_eight_instances_racing_for_the_status_lease_get_one_while_the_inbound_lease_is_held()
    {
        // [SCENARIO] N118: an instance is polling the company (inbound lease held); eight instances ask for its status
        // lease at the same instant. Exactly one is granted; the inbound lease is untouched.
        var database = await MigratedAsync();
        var sources = Enumerable.Range(0, 8).Select(_ => NpgsqlDataSource.Create(database)).ToArray();
        try
        {
            var clock = new TestClock(T);
            var instances = sources.Select(s => new PostgresEInvoicePollLeases(s, clock)).ToArray();
            var polling = await instances[0].TryBeginAsync(Tenant, Company, "poller", T, EInvoiceInboundWorker.MinimumPollInterval, Lease, Ct);
            Assert.Equal(EInvoicePollDecision.Granted, polling.Decision);
            using var start = new Barrier(instances.Length);

            var grants = await Task.WhenAll(instances.Select((leases, i) => Task.Run(
                async () =>
                {
                    start.SignalAndWait(Ct);
                    return await leases.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, Tenant, Company, "instance-" + i.ToString(CultureInfo.InvariantCulture), T, Min, Lease, Ct);
                },
                Ct)));

            var winner = Assert.Single(grants, g => g.Decision == EInvoicePollDecision.Granted);
            Assert.All(grants.Where(g => g.Decision != EInvoicePollDecision.Granted), g => Assert.Equal((EInvoicePollDecision.Leased, (EInvoicePollLease?)null), (g.Decision, g.Lease)));
            Assert.Equal((EInvoiceLeaseKind.DeliveryStatus, T, T + Lease), (winner.Lease!.Kind, winner.Lease.Started, winner.Lease.Expires));
            await instances[1].EndAsync(winner.Lease, Ct);
            Assert.Equal(EInvoicePollDecision.Leased, (await instances[2].TryBeginAsync(Tenant, Company, "poller-2", T, EInvoiceInboundWorker.MinimumPollInterval, Lease, Ct)).Decision);
        }
        finally
        {
            foreach (var source in sources)
            {
                await source.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task N118_two_outbound_workers_racing_to_refresh_one_company_ask_the_operator_once()
    {
        // [SCENARIO] N118: two instances (each its own pool and lease store, the database's own clock) refresh one
        // company at the same instant; the operator answers slowly so their refreshes overlap.
        var database = await MigratedAsync();
        await using var sourceA = NpgsqlDataSource.Create(database);
        await using var sourceB = NpgsqlDataSource.Create(database);
        var two = await StatusRefreshAcrossInstancesTests.Instances.CreateAsync();
        var channelA = new StatusChannel(two.Rig.Channel, TimeSpan.FromMilliseconds(500));
        var channelB = new StatusChannel(two.Rig.Channel, TimeSpan.FromMilliseconds(500));
        var options = new EInvoiceWorkerOptions(AttachPdf: false, Time: two.Clock);
        var a = new EInvoiceOutboundWorker(two.Kernel, two.Kernel, two.Rig.Content, two.Rig.Providers, [channelA], Tenant, options, new PostgresEInvoicePollLeases(sourceA), "instance-a");
        var b = new EInvoiceOutboundWorker(two.Kernel, two.Kernel, two.Rig.Content, two.Rig.Providers, [channelB], Tenant, options, new PostgresEInvoicePollLeases(sourceB), "instance-b");
        using var start = new Barrier(2);

        var outcomes = await Task.WhenAll(new[] { a, b }.Select(worker => Task.Run(
            async () =>
            {
                start.SignalAndWait(Ct);
                return await worker.RefreshStatusesAsync(Company, Ct);
            },
            Ct)));

        Assert.Equal(1, channelA.Calls + channelB.Calls);
        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(Assert.Single(outcomes, o => o.Any(x => x.Kind == EInvoiceOutcomeKind.StatusRecorded))).Kind);
        var refused = Assert.Single(outcomes, o => !o.Any(x => x.Kind == EInvoiceOutcomeKind.StatusRecorded));
        Assert.Contains(Assert.Single(refused).Kind, new[] { EInvoiceOutcomeKind.PollInProgress, EInvoiceOutcomeKind.Throttled });
        Assert.Single(Logged<EInvoiceDeliveryStatusRecorded>(two.Kernel));
    }

    [Fact]
    public async Task N118_a_status_refresh_on_postgres_takes_its_own_row_and_leaves_the_inbound_throttle_alone()
    {
        // [SCENARIO] N118 / N114 through the workers on PostgreSQL: a refresh at database time T does not throttle an
        // inbound poll at T; at T + 1 min each kind is throttled by its own start, at T + 2 min the refresh asks again.
        var database = await MigratedAsync();
        await using var sourceA = NpgsqlDataSource.Create(database);
        await using var sourceB = NpgsqlDataSource.Create(database);
        var dbClock = new TestClock(T);
        var two = await StatusRefreshAcrossInstancesTests.Instances.CreateAsync();
        var channelA = new StatusChannel(two.Rig.Channel);
        var channelB = new StatusChannel(two.Rig.Channel);
        var options = new EInvoiceWorkerOptions(AttachPdf: false, Time: two.Clock);
        var leasesA = new PostgresEInvoicePollLeases(sourceA, dbClock);
        var leasesB = new PostgresEInvoicePollLeases(sourceB, dbClock);
        var a = new EInvoiceOutboundWorker(two.Kernel, two.Kernel, two.Rig.Content, two.Rig.Providers, [channelA], Tenant, options, leasesA, "instance-a");
        var b = new EInvoiceOutboundWorker(two.Kernel, two.Kernel, two.Rig.Content, two.Rig.Providers, [channelB], Tenant, options, leasesB, "instance-b");
        var inboundB = new EInvoiceInboundWorker(two.Kernel, two.Kernel, two.Rig.Content, two.Rig.Providers, [two.Rig.Channel], Tenant, two.Clock, leasesB, "instance-b");

        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await a.RefreshStatusesAsync(Company, Ct)).Kind);
        Assert.Empty(await inboundB.PollAsync(Company, Ct));
        Assert.Equal(1, two.Rig.Channel.Fetches);

        dbClock.Now = T + TimeSpan.FromMinutes(1);
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await b.RefreshStatusesAsync(Company, Ct)).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await inboundB.PollAsync(Company, Ct)).Kind);
        Assert.Equal((1, 0), (channelA.Calls, channelB.Calls));
        Assert.Equal(1, two.Rig.Channel.Fetches);

        dbClock.Now = T + Min;
        Assert.DoesNotContain(await b.RefreshStatusesAsync(Company, Ct), o => o.Kind is EInvoiceOutcomeKind.Throttled or EInvoiceOutcomeKind.PollInProgress);
        Assert.Equal((1, 1), (channelA.Calls, channelB.Calls));
    }
}
