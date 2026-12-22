using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.EInvoicing;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Documents;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using Npgsql;
using static NewDay.Host.Tests.OwnedDatabase;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, "Existing data", with docs/specs/migration-off.md decision 5, as decided on 22 Dec
/// 2026: the tables of the receiver lists and of the waiting sends come to a database that is in use, and a server that may not
/// create tables does not start without them. Each test has its own database and roles. Needs Docker.
/// </summary>
public sealed class EInvoiceTablesMigrationTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Receiver = "e_invoicing.receiver";
    private const string ReceiverSync = "e_invoicing.receiver_sync";
    private const string SendWait = "e_invoicing.send_wait";
    private const string AppPassword = "test-only-app-pw-84f2";

    private static readonly TenantId Tenant = new(DevTenant.TenantId);
    private static readonly DateTimeOffset At = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Missing(string table) => $"the table {table} does not exist";

    [Theory]
    [InlineData(Receiver)]
    [InlineData(ReceiverSync)]
    [InlineData(SendWait)]
    public async Task The_start_check_names_a_missing_table_and_creates_nothing(string table)
    {
        // [SCENARIO] MO12 for the new tables: everything else is there, so the refusal has this one item.
        await using var world = await MigratedAsync();
        await ExecAsync(world.Owner, $"DROP TABLE {table}");

        var refused = await Assert.ThrowsAsync<DatabaseNotMigratedException>(world.CheckAsync);

        Assert.Equal([Missing(table)], refused.Missing);
        Assert.Contains(Missing(table), refused.Message, StringComparison.Ordinal);
        Assert.Contains("NewDay.Server migrate", refused.Message, StringComparison.Ordinal);
        Assert.Null(await ScalarAsync(world.Owner, $"SELECT to_regclass('{table}')::text"));

        await world.MigrateAsync();
        await world.CheckAsync();
    }

    [Fact]
    public async Task Without_the_lease_table_the_check_names_only_that()
    {
        // [SCENARIO] MO9 and MO12: one migration creates all of the module's tables, so a database that never had any is
        // described by the one item there always was.
        await using var world = await MigratedAsync();
        await ExecAsync(world.Owner, "DROP SCHEMA e_invoicing CASCADE");

        var refused = await Assert.ThrowsAsync<DatabaseNotMigratedException>(world.CheckAsync);

        Assert.Equal(["the e-invoicing poll lease table does not exist"], refused.Missing);
    }

    [Fact]
    public async Task A_database_of_the_release_before_is_refused_until_the_job_adds_the_tables_and_keeps_what_is_in_it()
    {
        // [SCENARIO] "Existing data" and the way a new version is deployed: the database has the leases only, with a row in
        // use. The new server, which may not create tables, does not start and names the three; the job adds them, twice as
        // every deployment does; the server starts, its role may write the new tables, and the lease is as it was.
        await using var world = await MigratedAsync();
        await LeavesOnlyAsync(world.Owner);
        var company = new CompanyId(Guid.NewGuid());
        var lease = await new PostgresEInvoicePollLeases(world.App, new FixedClock(At)).TryBeginAsync(
            Tenant, company, "the old server", At, EInvoiceInboundWorker.MinimumPollInterval, EInvoiceInboundWorker.PollLeaseDuration, Ct);
        Assert.Equal(EInvoicePollDecision.Granted, lease.Decision);
        const string Leases = "SELECT string_agg(l::text, ';') FROM e_invoicing.poll_lease l";
        var before = await ScalarAsync(world.Owner, Leases);
        Assert.NotNull(before);

        var refused = Assert.IsType<DatabaseNotMigratedException>(await StartAsync(world));
        Assert.Equal([Missing(Receiver), Missing(ReceiverSync), Missing(SendWait)], refused.Missing);

        await world.MigrateAsync();
        await world.MigrateAsync();

        Assert.Null(await StartAsync(world));
        Assert.Equal(before, await ScalarAsync(world.Owner, Leases));
        await AssertUsableAsync(world.App);
        Assert.Equal(
            "poll_lease,receiver,receiver_sync,send_wait",
            await ScalarAsync(world.Owner, "SELECT string_agg(tablename::text, ',' ORDER BY tablename) FROM pg_tables WHERE schemaname = 'e_invoicing' AND tableowner = $1", world.Db.Owner));
    }

    [Fact]
    public async Task Servers_that_start_at_once_on_an_older_database_add_the_tables_once()
    {
        // [SCENARIO] Local use, where the server creates its tables itself: two instances start at the same moment.
        await using var world = await MigratedAsync();
        await LeavesOnlyAsync(world.Owner);

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(
            async () =>
            {
                await using var instance = world.Db.OwnerSource();
                await EInvoicePollLeaseSchema.MigrateAsync(instance, Ct);
            },
            Ct)));

        await AssertUsableAsync(world.Owner);
    }

    /// <summary>The database as the release before left it: the leases, and nothing of what this change adds.</summary>
    private static Task LeavesOnlyAsync(NpgsqlDataSource owner) => ExecAsync(owner, $"DROP TABLE {Receiver}, {ReceiverSync}, {SendWait}");

    /// <summary>The stores can write, change and remove rows in the new tables.</summary>
    private static async Task AssertUsableAsync(NpgsqlDataSource source)
    {
        var waiting = new PostgresEInvoiceWaitStore(source);
        var row = new EInvoiceWaiting(Tenant, StreamId.For("test", "SI-1"), 1, At, At.AddMinutes(1), 1, "connection refused");
        await waiting.AddAsync(row, Ct);
        await waiting.SaveAsync(row with { Failures = 2 }, Ct);
        Assert.Equal([row with { Failures = 2 }], await waiting.ListAsync(Tenant, Ct));
        await waiting.RemoveAsync(Tenant, row.Stream, row.Version, Ct);
        Assert.Empty(await waiting.ListAsync(Tenant, Ct));

        var register = new PostgresEInvoiceReceiverStore(source);
        await register.ReplaceAsync("fake", EInvoiceEnvironments.Test, ["10000001", "10000002"], At, Ct);
        await register.ReplaceAsync("fake", EInvoiceEnvironments.Test, ["10000002"], At.AddDays(1), Ct);
        Assert.Equal((false, true), (await register.ContainsAsync("fake", EInvoiceEnvironments.Test, "10000001", Ct), await register.ContainsAsync("fake", EInvoiceEnvironments.Test, "10000002", Ct)));
        Assert.Equal(new EInvoiceRegisterStatus(At.AddDays(1), At.AddDays(1), 1, null, null), await register.StatusAsync("fake", EInvoiceEnvironments.Test, Ct));
    }

    /// <summary>Starts a server that may not create tables, as the application role, and stops it; what stopped the start, or null.</summary>
    private static async Task<Exception?> StartAsync(World world)
    {
        var builder = NewDayHost.CreateBuilder(
            [
                "--environment=Staging",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={world.AppConnectionString}",
                $"--{NewDayHost.StartWaitSecondsKey}=2",
                "--Database:MigrateOnStartup=false",
                $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-e-invoice-tables-" + Guid.NewGuid().ToString("N"))}",
                .. TestKeys.A.ToArgs(),
            ],
            [new FinanceModule(), new SalesModule(), new PaymentsModule(), new PurchasingModule(), new DocumentsModule(), new EInvoicingModule()]);
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapNewDay();
        return await Record.ExceptionAsync(() => app.StartAsync(Ct));
    }

    /// <summary>A database the deployment job migrated, seen as its owner and as the server's role.</summary>
    private async Task<World> MigratedAsync()
    {
        var world = new World(await CreateAsync(postgres), new DatabaseAppRole(NewAppRoleName(), AppPassword));
        await world.MigrateAsync();
        await world.CheckAsync();
        return world;
    }

    private sealed class World : IAsyncDisposable
    {
        private readonly DatabaseAppRole _role;

        public World(OwnedDatabase db, DatabaseAppRole role)
        {
            (Db, _role) = (db, role);
            AppConnectionString = db.As(role.Name, role.Password, pooling: true);
            Owner = db.OwnerSource();
            App = NpgsqlDataSource.Create(AppConnectionString);
        }

        public OwnedDatabase Db { get; }

        public string AppConnectionString { get; }

        public NpgsqlDataSource Owner { get; }

        public NpgsqlDataSource App { get; }

        /// <summary>The deployment job.</summary>
        public Task MigrateAsync() => NewDayDatabase.MigrateAsync(Owner, _role, Ct);

        /// <summary>The check a server makes at its start when it may not create tables.</summary>
        public Task CheckAsync() => NewDayDatabase.EnsureMigratedAsync(App, PostgresPersonalDataKeyStore.DefaultConnectionString(AppConnectionString), Ct);

        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            await Owner.DisposeAsync();
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
