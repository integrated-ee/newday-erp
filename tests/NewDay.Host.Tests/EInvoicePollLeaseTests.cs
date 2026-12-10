using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Documents;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec e-invoicing N93–N94, N98–N99, N101 and N103 (#290, open questions 36–37): the poll lease and the shared
/// 2-minute throttle in PostgreSQL, in the host's own table <c>e_invoicing.poll_lease</c> (no kernel migration). Each
/// instance is its own <see cref="NpgsqlDataSource"/> (its own connection pool) over one database. Leases and the
/// throttle use the database's clock, never an instance's; the tests move it only through the store's test seam
/// (the constructor taking a <see cref="TimeProvider"/>). Needs Docker.
/// </summary>
public sealed class EInvoicePollLeaseTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AppPassword = "test-only-app-pw-3c9e";
    private const string InsufficientPrivilege = "42501";

    private static readonly DateTimeOffset T = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Min = EInvoiceInboundWorker.MinimumPollInterval;
    private static readonly TimeSpan Lease = EInvoiceInboundWorker.PollLeaseDuration;
    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(6);
    private static readonly TenantId Tenant = new(Guid.NewGuid());
    private static readonly CompanyId Company = new(Guid.NewGuid());

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A fresh database owned by a non-superuser, migrated as the deployment job does.</summary>
    private async Task<OwnedDatabase> MigratedAsync(DatabaseAppRole? appRole = null)
    {
        var db = await OwnedDatabase.CreateAsync(postgres);
        await using var owner = db.OwnerSource();
        await NewDayDatabase.MigrateAsync(owner, appRole, Ct);
        return db;
    }

    [Fact]
    public async Task N93_migrating_creates_the_lease_table_in_the_hosts_own_schema_owned_by_the_owner()
    {
        // [SCENARIO] N93 / open question 37: the table exists after the deployment job, outside the kernel's tables.
        var db = await MigratedAsync();
        await using var owner = db.OwnerSource();

        Assert.Equal("e_invoicing.poll_lease", await OwnedDatabase.ScalarAsync(owner, "SELECT to_regclass('e_invoicing.poll_lease')::text"));
        Assert.Equal(db.Owner, await OwnedDatabase.ScalarAsync(owner, "SELECT tableowner::text FROM pg_tables WHERE schemaname = 'e_invoicing' AND tablename = 'poll_lease'"));
    }

    [Fact]
    public async Task N93_the_app_role_takes_and_ends_leases_but_owns_nothing_and_creates_nothing_in_the_schema()
    {
        // [SCENARIO] N93: the server runs as the app role (no DDL), so the grants must cover the lease table.
        var role = OwnedDatabase.NewAppRoleName();
        var db = await MigratedAsync(new DatabaseAppRole(role, AppPassword));
        await using var owner = db.OwnerSource();
        await using var app = NpgsqlDataSource.Create(db.As(role, AppPassword, pooling: true));
        var clock = new ManualClock(T);
        var leases = new PostgresEInvoicePollLeases(app, clock);

        var grant = await leases.TryBeginAsync(Tenant, Company, "instance-a", T, Min, Lease, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, grant.Decision);
        await leases.EndAsync(grant.Lease!, Ct);
        clock.Now = T + TimeSpan.FromMinutes(1);
        Assert.Equal(EInvoicePollDecision.Throttled, (await leases.TryBeginAsync(Tenant, Company, "instance-a", clock.Now, Min, Lease, Ct)).Decision);

        Assert.Equal(0L, await OwnedDatabase.ScalarAsync(owner, "SELECT count(*) FROM pg_tables WHERE schemaname = 'e_invoicing' AND tableowner = $1", role));
        var refused = await Assert.ThrowsAsync<PostgresException>(() => OwnedDatabase.ExecAsync(app, "CREATE TABLE e_invoicing.app_made (id int)"));
        Assert.Equal(InsufficientPrivilege, refused.SqlState);
    }

    [Fact]
    public async Task N93_eight_instances_racing_for_one_company_get_one_lease()
    {
        // [SCENARIO] N93 / invariant "one poll at a time" across instances: eight connection pools, one instant.
        var db = await MigratedAsync();
        var sources = Enumerable.Range(0, 8).Select(_ => NpgsqlDataSource.Create(db.OwnerConnectionString)).ToArray();
        try
        {
            var clock = new ManualClock(T);
            var instances = sources.Select(s => new PostgresEInvoicePollLeases(s, clock)).ToArray();
            using var start = new Barrier(instances.Length);

            var grants = await Task.WhenAll(instances.Select((leases, i) => Task.Run(
                async () =>
                {
                    start.SignalAndWait(Ct);
                    return await leases.TryBeginAsync(Tenant, Company, "instance-" + i.ToString(CultureInfo.InvariantCulture), T, Min, Lease, Ct);
                },
                Ct)));

            var winner = Assert.Single(grants, g => g.Decision == EInvoicePollDecision.Granted);
            Assert.All(grants.Where(g => g.Decision != EInvoicePollDecision.Granted), g => Assert.Equal((EInvoicePollDecision.Leased, (EInvoicePollLease?)null), (g.Decision, g.Lease)));
            Assert.Equal((Tenant, Company, T, T + Lease), (winner.Lease!.Tenant, winner.Lease.Company, winner.Lease.Started, winner.Lease.Expires));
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
    public async Task N93_the_two_minute_limit_holds_across_two_instances()
    {
        // [SCENARIO] N93: A polls at T and ends; B is throttled at T + 1 min and granted at T + 2 min; A then is leased.
        var db = await MigratedAsync();
        await using var sourceA = NpgsqlDataSource.Create(db.OwnerConnectionString);
        await using var sourceB = NpgsqlDataSource.Create(db.OwnerConnectionString);
        var clock = new ManualClock(T);
        var a = new PostgresEInvoicePollLeases(sourceA, clock);
        var b = new PostgresEInvoicePollLeases(sourceB, clock);

        var first = await a.TryBeginAsync(Tenant, Company, "instance-a", T, Min, Lease, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, first.Decision);
        await a.EndAsync(first.Lease!, Ct);

        clock.Now = T + TimeSpan.FromMinutes(1);
        Assert.Equal(EInvoicePollDecision.Throttled, (await b.TryBeginAsync(Tenant, Company, "instance-b", clock.Now, Min, Lease, Ct)).Decision);
        clock.Now = T + TimeSpan.FromSeconds(119);
        Assert.Equal(EInvoicePollDecision.Throttled, (await b.TryBeginAsync(Tenant, Company, "instance-b", clock.Now, Min, Lease, Ct)).Decision);
        clock.Now = T + Min;
        var second = await b.TryBeginAsync(Tenant, Company, "instance-b", clock.Now, Min, Lease, Ct);
        Assert.Equal((EInvoicePollDecision.Granted, T + Min), (second.Decision, second.Lease!.Started));
        clock.Now = T + TimeSpan.FromMinutes(4);
        Assert.Equal(EInvoicePollDecision.Leased, (await a.TryBeginAsync(Tenant, Company, "instance-a", clock.Now, Min, Lease, Ct)).Decision);
    }

    [Fact]
    public async Task N93_other_companies_and_tenants_are_polled_meanwhile()
    {
        // [SCENARIO] N93: the lease is per tenant and company.
        var db = await MigratedAsync();
        await using var source = NpgsqlDataSource.Create(db.OwnerConnectionString);
        var leases = new PostgresEInvoicePollLeases(source, new ManualClock(T));
        Assert.Equal(EInvoicePollDecision.Granted, (await leases.TryBeginAsync(Tenant, Company, "a", T, Min, Lease, Ct)).Decision);

        Assert.Equal(EInvoicePollDecision.Granted, (await leases.TryBeginAsync(Tenant, new CompanyId(Guid.NewGuid()), "a", T, Min, Lease, Ct)).Decision);
        Assert.Equal(EInvoicePollDecision.Granted, (await leases.TryBeginAsync(new TenantId(Guid.NewGuid()), Company, "a", T, Min, Lease, Ct)).Decision);
        Assert.Equal(EInvoicePollDecision.Leased, (await leases.TryBeginAsync(Tenant, Company, "b", T, Min, Lease, Ct)).Decision);
    }

    [Fact]
    public async Task N93_an_expired_lease_is_taken_over_and_the_old_holders_late_end_releases_nothing()
    {
        // [SCENARIO] N91/N93: instance A overran its lease; B took it over; A's end must not free B's lease.
        var db = await MigratedAsync();
        await using var sourceA = NpgsqlDataSource.Create(db.OwnerConnectionString);
        await using var sourceB = NpgsqlDataSource.Create(db.OwnerConnectionString);
        var clock = new ManualClock(T);
        var a = new PostgresEInvoicePollLeases(sourceA, clock);
        var b = new PostgresEInvoicePollLeases(sourceB, clock);
        var old = (await a.TryBeginAsync(Tenant, Company, "instance-a", T, Min, Lease, Ct)).Lease!;

        clock.Now = T + Lease - TimeSpan.FromSeconds(1);
        Assert.Equal(EInvoicePollDecision.Leased, (await b.TryBeginAsync(Tenant, Company, "instance-b", clock.Now, Min, Lease, Ct)).Decision);
        clock.Now = T + Lease;
        var takeover = await b.TryBeginAsync(Tenant, Company, "instance-b", clock.Now, Min, Lease, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, takeover.Decision);

        await a.EndAsync(old, Ct);

        clock.Now = T + Lease + Min + Min;
        Assert.Equal(EInvoicePollDecision.Leased, (await a.TryBeginAsync(Tenant, Company, "instance-a", clock.Now, Min, Lease, Ct)).Decision);
        await b.EndAsync(takeover.Lease!, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, (await a.TryBeginAsync(Tenant, Company, "instance-a", clock.Now, Min, Lease, Ct)).Decision);
    }

    // --- N98–N99: the database's clock, not the instances' ---------------------------------------------------------

    [Fact]
    public async Task N98_instances_with_skewed_clocks_never_hold_the_lease_together_nor_poll_within_two_minutes()
    {
        // [SCENARIO] N98 at the store: A's clock is 6 minutes behind the database, B's 6 minutes ahead. By the instances'
        // clocks A's lease would have expired at T - 1 min, and B would be 13 minutes past A's start.
        var db = await MigratedAsync();
        await using var sourceA = NpgsqlDataSource.Create(db.OwnerConnectionString);
        await using var sourceB = NpgsqlDataSource.Create(db.OwnerConnectionString);
        var clock = new ManualClock(T);
        var a = new PostgresEInvoicePollLeases(sourceA, clock);
        var b = new PostgresEInvoicePollLeases(sourceB, clock);

        var held = await a.TryBeginAsync(Tenant, Company, "instance-a", clock.Now - Skew, Min, Lease, Ct);
        Assert.Equal((EInvoicePollDecision.Granted, T, T + Lease), (held.Decision, held.Lease!.Started, held.Lease.Expires));
        clock.Now = T + TimeSpan.FromMinutes(1);
        Assert.Equal(EInvoicePollDecision.Leased, (await b.TryBeginAsync(Tenant, Company, "instance-b", clock.Now + Skew, Min, Lease, Ct)).Decision);

        await a.EndAsync(held.Lease, Ct);
        Assert.Equal(EInvoicePollDecision.Throttled, (await b.TryBeginAsync(Tenant, Company, "instance-b", clock.Now + Skew, Min, Lease, Ct)).Decision);
        clock.Now = T + Min;
        var next = await b.TryBeginAsync(Tenant, Company, "instance-b", clock.Now + Skew, Min, Lease, Ct);
        Assert.Equal((EInvoicePollDecision.Granted, T + Min), (next.Decision, next.Lease!.Started));
        await b.EndAsync(next.Lease, Ct);
        clock.Now = T + Min + TimeSpan.FromMinutes(1);
        Assert.Equal(EInvoicePollDecision.Throttled, (await a.TryBeginAsync(Tenant, Company, "instance-a", clock.Now - Skew, Min, Lease, Ct)).Decision);
    }

    [Fact]
    public async Task N98_two_inbound_workers_with_skewed_clocks_poll_one_at_a_time_and_two_minutes_apart()
    {
        // [SCENARIO] N98 through the workers: each worker's own clock is skewed; only the database's moves.
        var db = await MigratedAsync();
        await using var sourceA = NpgsqlDataSource.Create(db.OwnerConnectionString);
        await using var sourceB = NpgsqlDataSource.Create(db.OwnerConnectionString);
        var clock = new ManualClock(T);
        var (kernel, modules, company) = SetUpCompany();
        var channel = new CountingChannel(EstonianOperator.ChannelCode);
        var a = Worker(kernel, modules, channel, new ManualClock(T - Skew), new PostgresEInvoicePollLeases(sourceA, clock), "instance-a");
        var b = Worker(kernel, modules, channel, new ManualClock(T + Skew), new PostgresEInvoicePollLeases(sourceB, clock), "instance-b");

        channel.HoldNextFetch();
        var polling = Task.Run(() => a.PollAsync(company, Ct), Ct);
        await channel.FetchEntered.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        clock.Now = T + TimeSpan.FromMinutes(1);
        Assert.Equal(EInvoiceOutcomeKind.PollInProgress, Assert.Single(await b.PollAsync(company, Ct)).Kind);
        channel.ReleaseFetch();
        await polling.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(EInvoiceOutcomeKind.Throttled, Assert.Single(await b.PollAsync(company, Ct)).Kind);
        clock.Now = T + Min;
        Assert.Empty(await b.PollAsync(company, Ct));
        Assert.Equal(2, channel.Fetches);
        Assert.Equal(1, channel.MostAtOnce);
    }

    [Fact]
    public async Task N99_the_production_store_ignores_the_callers_clock()
    {
        // [SCENARIO] N99 with the database's own now(): an instance whose clock is years off is still throttled and
        // still sees the lease another instance holds; the lease's times are the database's.
        var db = await MigratedAsync();
        await using var sourceA = NpgsqlDataSource.Create(db.OwnerConnectionString);
        await using var sourceB = NpgsqlDataSource.Create(db.OwnerConnectionString);
        var a = new PostgresEInvoicePollLeases(sourceA);
        var b = new PostgresEInvoicePollLeases(sourceB);
        var past = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var future = new DateTimeOffset(2035, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var first = await a.TryBeginAsync(Tenant, Company, "instance-a", past, Min, Lease, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, first.Decision);
        Assert.InRange(first.Lease!.Started, DateTimeOffset.UtcNow - TimeSpan.FromMinutes(5), DateTimeOffset.UtcNow + TimeSpan.FromMinutes(5));
        Assert.Equal(EInvoicePollDecision.Leased, (await b.TryBeginAsync(Tenant, Company, "instance-b", future, Min, Lease, Ct)).Decision);
        await a.EndAsync(first.Lease, Ct);
        Assert.Equal(EInvoicePollDecision.Throttled, (await b.TryBeginAsync(Tenant, Company, "instance-b", future, Min, Lease, Ct)).Decision);
    }

    // --- N101: renewing on PostgreSQL ------------------------------------------------------------------------------

    [Fact]
    public async Task N101_a_renewed_lease_keeps_another_instance_out_and_a_lost_one_cannot_be_renewed()
    {
        // [SCENARIO] N101 on PostgreSQL; the caller's now is skewed and ignored.
        var db = await MigratedAsync();
        await using var sourceA = NpgsqlDataSource.Create(db.OwnerConnectionString);
        await using var sourceB = NpgsqlDataSource.Create(db.OwnerConnectionString);
        var clock = new ManualClock(T);
        var a = new PostgresEInvoicePollLeases(sourceA, clock);
        var b = new PostgresEInvoicePollLeases(sourceB, clock);
        var granted = (await a.TryBeginAsync(Tenant, Company, "instance-a", T, Min, Lease, Ct)).Lease!;

        clock.Now = T + TimeSpan.FromMinutes(4);
        var renewed = await a.RenewAsync(granted, clock.Now - Skew, Lease, Ct);
        Assert.NotNull(renewed);
        Assert.Equal((granted.Token, T, T + TimeSpan.FromMinutes(4) + Lease), (renewed.Token, renewed.Started, renewed.Expires));
        clock.Now = T + TimeSpan.FromMinutes(6);
        Assert.Equal(EInvoicePollDecision.Leased, (await b.TryBeginAsync(Tenant, Company, "instance-b", clock.Now, Min, Lease, Ct)).Decision);

        clock.Now = renewed.Expires;
        var takeover = (await b.TryBeginAsync(Tenant, Company, "instance-b", clock.Now, Min, Lease, Ct)).Lease!;
        Assert.Null(await a.RenewAsync(renewed, clock.Now, Lease, Ct));
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(EInvoicePollDecision.Leased, (await a.TryBeginAsync(Tenant, Company, "instance-a", clock.Now, Min, Lease, Ct)).Decision);
        await b.EndAsync(takeover, Ct);
        Assert.Null(await b.RenewAsync(takeover, clock.Now, Lease, Ct));
    }

    // --- N94: two workers racing ---------------------------------------------------------------------------------

    [Fact]
    public async Task N94_two_inbound_workers_racing_to_poll_one_company_fetch_once()
    {
        // [SCENARIO] N94: two pollers (each with its own pool and lease store, the database's own clock) race at the
        // same instant; the channel answers slowly so their polls overlap. The channel is fetched exactly once.
        var db = await MigratedAsync();
        await using var sourceA = NpgsqlDataSource.Create(db.OwnerConnectionString);
        await using var sourceB = NpgsqlDataSource.Create(db.OwnerConnectionString);
        var (kernel, modules, company) = SetUpCompany();
        var channel = new CountingChannel(EstonianOperator.ChannelCode, TimeSpan.FromMilliseconds(500));
        var clock = new ManualClock(T);
        var a = Worker(kernel, modules, channel, clock, new PostgresEInvoicePollLeases(sourceA), "instance-a");
        var b = Worker(kernel, modules, channel, clock, new PostgresEInvoicePollLeases(sourceB), "instance-b");
        using var start = new Barrier(2);

        var outcomes = await Task.WhenAll(new[] { a, b }.Select(worker => Task.Run(
            async () =>
            {
                start.SignalAndWait(Ct);
                return await worker.PollAsync(company, Ct);
            },
            Ct)));

        Assert.Equal(1, channel.Fetches);
        var refused = Assert.Single(outcomes, o => o.Count == 1);
        Assert.Contains(Assert.Single(refused).Kind, new[] { EInvoiceOutcomeKind.PollInProgress, EInvoiceOutcomeKind.Throttled });
        Assert.Single(outcomes, o => o.Count == 0);
    }

    // --- N103: the hosted worker ---------------------------------------------------------------------------------

    private static IModule[] HostModules() =>
    [
        new FinanceModule(), new SalesModule(), new PaymentsModule(), new PurchasingModule(), new DocumentsModule(),
        new EInvoicingModule(), new EuLocalizationModule(), new EstonianLocalizationModule(),
    ];

    /// <summary>The host as the server composes it, with <paramref name="channel"/> as the channel's I/O (the composition root registers it); none when null.</summary>
    private static async Task<WebApplication> StartHostAsync(string database, IEInvoiceChannel? channel = null)
    {
        var builder = NewDayHost.CreateBuilder(
            [
                "--environment=Testing",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}",
                $"--{EInvoicingServer.PollIntervalKey}=00:00:01",
            ],
            HostModules());
        if (channel is not null)
        {
            builder.Services.AddSingleton(channel);
        }

        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    [Fact]
    public async Task N103_the_host_creates_the_lease_table_when_it_migrates_on_startup()
    {
        // [SCENARIO] N103 / open question 37: locally (Database:MigrateOnStartup on) nobody runs the deployment job. No
        // channel is registered, so the worker never polls: the table must come from startup, not from a first poll.
        var database = await postgres.CreateDatabaseAsync();
        await using var app = await StartHostAsync(database);
        await using var source = NpgsqlDataSource.Create(database);

        Assert.Equal("e_invoicing.poll_lease", await OwnedDatabase.ScalarAsync(source, "SELECT to_regclass('e_invoicing.poll_lease')::text"));
    }

    [Fact]
    public async Task N103_the_hosted_worker_polls_every_receiving_company_past_one_page_of_setups()
    {
        // [SCENARIO] N103 / N95: 501 companies set up to receive (more than any page of at most 500); the hosted worker
        // polls each, so each gets its row in the lease table (one row per tenant and company, kept after the poll).
        const int Companies = 501;
        var database = await postgres.CreateDatabaseAsync();
        var tenant = new TenantId(DevTenant.TenantId);
        var companies = new HashSet<CompanyId>();
        await using (var kernel = await PostgresKernel.CreateAsync(database, HostModules(), new PostgresKernelOptions(), Ct))
        {
            for (var i = 0; i < Companies; i++)
            {
                var company = new CompanyId(Guid.NewGuid());
                companies.Add(company);
                var context = new CommandContext(tenant, company, new Actor("seed", ActorKind.System));
                foreach (var command in new Command[]
                {
                    new CreateCompany(Guid.NewGuid(), company.Value, "Company " + i.ToString(CultureInfo.InvariantCulture), (20000000 + i).ToString(CultureInfo.InvariantCulture), "EUR", "EE", new DateOnly(2026, 1, 1)),
                    new SetUpEInvoicing(Guid.NewGuid(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, AutoSend: false, Receive: true),
                })
                {
                    var given = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
                    Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(given.Errors)}");
                }
            }
        }

        var channel = new RecordingChannel(EstonianOperator.ChannelCode);
        await using var app = await StartHostAsync(database, channel);
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(120);
        while (DateTimeOffset.UtcNow < deadline && !companies.IsSubsetOf(channel.Fetched.Keys))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        }

        Assert.Equal(Companies, companies.Count(c => channel.Fetched.ContainsKey(c)));
        Assert.All(channel.Fetched.Keys, c => Assert.Contains(c, companies));
        await using var source = NpgsqlDataSource.Create(database);
        Assert.Equal((long)Companies, await OwnedDatabase.ScalarAsync(source, "SELECT count(*) FROM e_invoicing.poll_lease"));
    }

    // --- Helpers ----------------------------------------------------------------------------------------------------

    private static (InMemoryKernel Kernel, IModule[] Modules, CompanyId Company) SetUpCompany()
    {
        var modules = HostModules();
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), new ManualClock(T));
        var person = TestContexts.Default;
        foreach (var command in new Command[]
        {
            new CreateCompany(Guid.NewGuid(), person.Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et),
            new SetCompanyDetails(Guid.NewGuid(), "Demo OÜ", "12345678", "EE123456780", new PostalAddress("Narva mnt 5", PostalCode: "10117", City: "Tallinn")), // #282
            new SetUpEInvoicing(Guid.NewGuid(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, AutoSend: false, Receive: true),
        })
        {
            // company.set-details (#282) is a step-up command: the person signed in just now.
            var given = kernel.Execute(command is SetCompanyDetails ? person with { SignedInAt = T } : person, CommandPlan.Of(command));
            Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(given.Errors)}");
        }

        return (kernel, modules, person.Company);
    }

    private static EInvoiceInboundWorker Worker(InMemoryKernel kernel, IModule[] modules, IEInvoiceChannel channel, TimeProvider instanceClock, IEInvoicePollLeases leases, string holder) =>
        new(
            kernel,
            kernel,
            new ContentStore(new LocalFolderBlobStore(Path.Combine(Path.GetTempPath(), "nd-poll-" + Guid.NewGuid().ToString("N")))),
            EInvoiceProviders.Of(modules),
            [channel],
            TestContexts.Default.Tenant,
            instanceClock,
            leases,
            holder);

    /// <summary>A receiving channel with an empty mailbox that records which companies were fetched.</summary>
    private sealed class RecordingChannel(string code) : IEInvoiceChannel
    {
        public System.Collections.Concurrent.ConcurrentDictionary<CompanyId, int> Fetched { get; } = new();

        public string Code => code;

        public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Not sending in this test.");

        public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default) =>
            Task.FromResult<EInvoiceDeliveryReport?>(null);

        public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(account);
            Fetched.AddOrUpdate(account.Company, 1, (_, n) => n + 1);
            return Task.FromResult<IReadOnlyList<EInvoiceInboundMessage>>([]);
        }
    }

    /// <summary>A clock the test moves: the database's (through the store's seam) or an instance's.</summary>
    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>A receiving channel with an empty mailbox: counts fetches and how many ran at once; can hold one.</summary>
    private sealed class CountingChannel(string code, TimeSpan? delay = null) : IEInvoiceChannel
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource? _gate;
        private TaskCompletionSource? _held;
        private int _fetches;
        private int _running;
        private int _mostAtOnce;

        public string Code => code;

        public int Fetches => _fetches;

        public int MostAtOnce => _mostAtOnce;

        public Task FetchEntered => _entered.Task;

        public void HoldNextFetch()
        {
            _held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _gate = _held;
        }

        public void ReleaseFetch() => _held?.TrySetResult();

        public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Not sending in this test.");

        public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default) =>
            Task.FromResult<EInvoiceDeliveryReport?>(null);

        public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public async Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _fetches);
            var running = Interlocked.Increment(ref _running);
            int most;
            while (running > (most = Volatile.Read(ref _mostAtOnce)) && Interlocked.CompareExchange(ref _mostAtOnce, running, most) != most)
            {
            }

            try
            {
                if (Interlocked.Exchange(ref _gate, null) is { } gate)
                {
                    _entered.TrySetResult();
                    await gate.Task.WaitAsync(cancellationToken);
                }

                if (delay is { } wait)
                {
                    await Task.Delay(wait, cancellationToken);
                }

                return [];
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }
}
