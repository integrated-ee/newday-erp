using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Scheduling;
using NewDay.Host.Tests.Identity.InviteLinks;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.ServiceDefaults;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// #449, beyond spec <c>docs/specs/tenancy.md</c> TN6 (orchestrator decision 3, logged on #194): with a second tenant
/// added while a production-like host runs, the host fails closed everywhere, not only on authenticated API requests.
/// MCP and the token service answer 503 with the typed error, readiness is unhealthy while liveness stays up, and the
/// background loops over tenants (the scheduler; the e-invoicing and inbox polls use the same <see cref="TenancyGuard"/>)
/// run nothing and log an error. Development-like hosts keep every tenant. Needs Docker.
/// </summary>
public sealed class OneTenantPerDatabaseFailClosedTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_second_tenant_at_run_time_refuses_mcp_the_token_service_readiness_and_the_workers()
    {
        var logs = new CapturedLogs();
        await using var app = await StartStagingAsync(await postgres.CreateDatabaseAsync(), logs);
        using var client = app.GetTestClient();

        // One tenant (the seeded dev tenant): served as today.
        using (var health = await client.GetAsync(ServiceDefaultsExtensions.HealthPath, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        }

        using (var mcp = await PostMcpAsync(client))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, mcp.StatusCode);
        }

        var second = "contoso-" + Guid.NewGuid().ToString("N")[..8];
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            db.Tenants.Add(new TenantRecord { Id = Guid.NewGuid(), Slug = second, Name = "Contoso Ltd" });
            await db.SaveChangesAsync(Ct);
        }

        // Readiness turns unhealthy within the cache time; liveness stays up.
        var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
        HttpStatusCode ready;
        do
        {
            using var health = await client.GetAsync(ServiceDefaultsExtensions.HealthPath, Ct);
            ready = health.StatusCode;
            if (ready == HttpStatusCode.OK)
            {
                await Task.Delay(250, Ct);
            }
        }
        while (ready == HttpStatusCode.OK && DateTimeOffset.UtcNow < until);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready);
        using (var alive = await client.GetAsync(ServiceDefaultsExtensions.AlivePath, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
        }

        // MCP and the token service are refused before authentication, with the typed error.
        using (var mcp = await PostMcpAsync(client))
        {
            await AssertRefusedAsync(mcp, second);
        }

        using (var token = await client.PostAsync(
            IdentityPaths.Token,
            new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["client_id"] = "nobody" }),
            Ct))
        {
            await AssertRefusedAsync(token, second);
        }

        // The scheduler's tick runs for no tenant and says why.
        var worker = Assert.Single(app.Services.GetServices<IHostedService>().OfType<ScheduleWorker>());
        await worker.TickAsync(Ct);
        var error = logs.Messages.FirstOrDefault(m => m.StartsWith("[Error ", StringComparison.Ordinal) && m.Contains("The scheduler runs nothing", StringComparison.Ordinal));
        Assert.True(error is not null, "The scheduler must log an error while the check fails");
        Assert.Contains(second, error, StringComparison.Ordinal);
        Assert.Contains("#266", error, StringComparison.Ordinal);

        // The e-invoicing and inbox polls ask the same guard.
        Assert.Empty(await app.Services.GetRequiredService<TenancyGuard>().TenantsToServeAsync("A poll", Ct));
    }

    [Fact]
    public async Task In_testing_the_workers_serve_every_tenant()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync());
        var other = Guid.NewGuid();
        await host.UpdateIdentityAsync(db =>
        {
            db.Tenants.Add(new TenantRecord { Id = other, Slug = "northwind-" + other.ToString("N")[..8], Name = "Northwind Ltd" });
            return Task.CompletedTask;
        });

        var tenants = await host.App.Services.GetRequiredService<TenancyGuard>().TenantsToServeAsync("A poll", Ct);

        Assert.Contains(DevTenant.TenantId, tenants);
        Assert.Contains(other, tenants);
        Assert.Null(await host.App.Services.GetRequiredService<TenancyGuard>().RefusalAsync(Ct));
    }

    [Fact]
    public async Task Staging_with_a_customer_tenant_refuses_before_the_dev_seed_adds_its_tenant()
    {
        // Review of #458 (m2): the check runs before the dev seed too, counting the dev tenant it would add, so a
        // production-like database with a customer tenant never gets the dev tenant or its records.
        var database = await postgres.CreateDatabaseAsync();
        var customer = "northwind-" + Guid.NewGuid().ToString("N")[..8];
        await using (var seed = await IdentityTestHost.StartOnDatabaseAsync(database, withServiceSecret: false, settings: ["Identity:SeedDevTenant=false"]))
        {
            await seed.UpdateIdentityAsync(db =>
            {
                db.Tenants.Add(new TenantRecord { Id = Guid.NewGuid(), Slug = customer, Name = "Northwind Ltd" });
                return Task.CompletedTask;
            });
        }

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => StartStagingAsync(database, new CapturedLogs()));
        Assert.Contains(customer, refused.ToString(), StringComparison.Ordinal);
        Assert.Contains("#266", refused.ToString(), StringComparison.Ordinal);

        await using var after = await IdentityTestHost.StartOnDatabaseAsync(database, withServiceSecret: false, settings: ["Identity:SeedDevTenant=false"]);
        await using var scope = after.App.Services.CreateAsyncScope();
        var slugs = scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Tenants.Select(t => t.Slug).ToList();
        Assert.Equal([customer], slugs);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task An_unreadable_identity_store_fails_closed_outside_development(string environment)
    {
        // Review of #458 (M1, m4): an unknown state refuses with tenant.check-unavailable, readiness included, and a
        // failed read is remembered for about a second so an outage does not cost one connect timeout per request.
        var reads = 0;
        var clock = new ManualClock();
        using var services = UnreadableStore(() => reads++);
        using var guard = Guard(services, environment, clock);

        var refusal = await guard.RefusalAsync(Ct);

        Assert.NotNull(refusal);
        Assert.Equal(TenancyErrors.CheckUnavailable, refusal.Code);
        Assert.Equal("tenant", refusal.Field);
        Assert.Equal("one-tenant-per-database", refusal.Rule);
        Assert.Equal(1, reads);

        Assert.Equal(refusal, await guard.RefusalAsync(Ct));
        Assert.Equal(1, reads);

        clock.Advance(TenancyGuard.FailureCacheFor + TimeSpan.FromMilliseconds(1));
        Assert.Equal(refusal, await guard.RefusalAsync(Ct));
        Assert.Equal(2, reads);

        var health = await new TenancyHealthCheck(guard).CheckHealthAsync(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext(), Ct);
        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy, health.Status);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public async Task Development_and_testing_never_read_the_store_for_the_check(string environment)
    {
        var reads = 0;
        using var services = UnreadableStore(() => reads++);
        using var guard = Guard(services, environment, new ManualClock());

        Assert.Null(await guard.RefusalAsync(Ct));
        Assert.Equal(0, reads);
    }

    private static ServiceProvider UnreadableStore(Action read) =>
        new ServiceCollection()
            .AddScoped<IdentityDbContext>(_ =>
            {
                read();
                throw new InvalidOperationException("The identity store is down (test).");
            })
            .BuildServiceProvider();

    private static TenancyGuard Guard(ServiceProvider services, string environment, TimeProvider clock) =>
        new(
            services.GetRequiredService<IServiceScopeFactory>(),
            new TestEnvironment(environment),
            clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TenancyGuard>.Instance);

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string slug)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"Expected 503, got {response.StatusCode}: {body}");
        var error = JsonSerializer.Deserialize<TypedError>(body, IdentityTestHost.Json) ?? throw new InvalidOperationException("Empty refusal body.");
        Assert.Equal(TenancyErrors.OnePerDatabase, error.Code);
        Assert.Equal("tenant", error.Field);
        Assert.Equal("one-tenant-per-database", error.Rule);
        Assert.Contains(slug, error.Message, StringComparison.Ordinal);
    }

    private static Task<HttpResponseMessage> PostMcpAsync(HttpClient client) =>
        client.PostAsync(
            ContractEndpoints.McpPath,
            new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json"),
            Ct);

    /// <summary>Staging with Key Vault keys and the dev tenant seeded (its one tenant), logging into <paramref name="logs"/>.</summary>
    private static async Task<WebApplication> StartStagingAsync(string database, CapturedLogs logs)
    {
        string[] args =
        [
            "--environment=Staging",
            $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}",
            .. TestKeys.A.ToArgs(),
            "--Identity:DevPasswordSignIn=true",
            "--Secrets:identity-dev-password-admin=Test-Only-Admin-Pw-7f3a",
        ];
        var builder = NewDayHost.CreateBuilder(args, [new FinanceModule()]);
        builder.WebHost.UseTestServer();
        builder.Logging.AddProvider(logs);
        builder.Logging.AddFilter<CapturedLogs>(null, LogLevel.Trace);
        var app = builder.Build();
        try
        {
            app.MapNewDay();
            await app.StartAsync(Ct);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }
}
