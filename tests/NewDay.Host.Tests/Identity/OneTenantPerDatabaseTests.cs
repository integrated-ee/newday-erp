// PUBLIC_SURFACE (#449, spec docs/specs/tenancy.md). The tests assume exactly this public surface in NewDay.Host:
//
//   namespace NewDay.Host.Identity;
//
//   public static class OneTenantPerDatabase
//   {
//       // Pure: null when a host in this environment may serve these tenants from its one kernel database,
//       // otherwise the refusal. Development and Testing (the environments identity already treats as development)
//       // may serve any number; every other environment name at most one.
//       public static TypedError? Check(string environmentName, IReadOnlyList<TenantRecord> tenants);
//   }
//
//   public static class TenancyErrors
//   {
//       [Text("en", ...)] [Text("et", ...)] [NextStep("en", ...)] [NextStep("et", ...)]
//       public const string OnePerDatabase = "tenant.one-per-database";
//   }
//
// The refusal: code tenant.one-per-database, field "tenant", rule "one-tenant-per-database", a message that names every
// tenant by slug and points to #266. Served requests are refused with HTTP 503 and that TypedError as the body.
// At startup the host throws (from Build, MapNewDay or StartAsync) with a message naming the tenants and #266.
// In Development and Testing the host starts and serves with several tenants and logs a Warning naming them and #266.

using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity.InviteLinks;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec <c>docs/specs/tenancy.md</c> TN1–TN9 (#449, Villem 3 Dec 2026: one database per tenant). The host has one
/// kernel database and the kernel's reads ignore the tenant, so until tenant routing (#266) a host outside Development
/// and Testing refuses to start or to serve when the identity store holds more than one tenant.
/// The <see cref="OneTenantPerDatabase.Check"/> rows need no Docker; the host rows do.
/// </summary>
public sealed partial class OneTenantPerDatabaseTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Rule = "one-tenant-per-database";
    private const string Field = "tenant";
    private const string RoutingIssue = "#266";
    private const string AdminPassword = "Test-Only-Admin-Pw-7f3a";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TenantRecord Tenant(string slug) => new() { Id = Guid.NewGuid(), Slug = slug, Name = slug + " Ltd" };

    // ---- the rule itself (no Docker) ----------------------------------------------------------------------

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Prod")]
    [InlineData("Demo")]
    [InlineData("Sandbox")]
    public void TN2_TN3_outside_development_two_tenants_are_refused_with_the_typed_error(string environment)
    {
        // [SCENARIO] Any environment that is not Development or Testing is treated as production, as identity's dev
        // users are: a deployment named "Prod" or "Demo" holds real data too.
        var refusal = OneTenantPerDatabase.Check(environment, [Tenant("northwind"), Tenant("contoso")]);

        Assert.NotNull(refusal);
        Assert.Equal(TenancyErrors.OnePerDatabase, refusal.Code);
        Assert.Equal("tenant.one-per-database", refusal.Code);
        Assert.Equal(Field, refusal.Field);
        Assert.Equal(Rule, refusal.Rule);
        Assert.Contains("northwind", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("contoso", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(RoutingIssue, refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TN2_three_tenants_are_refused_and_every_one_is_named()
    {
        var refusal = OneTenantPerDatabase.Check("Production", [Tenant("alpha"), Tenant("bravo"), Tenant("charlie")]);

        Assert.NotNull(refusal);
        Assert.All(["alpha", "bravo", "charlie"], slug => Assert.Contains(slug, refusal.Message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Production", 0)]
    [InlineData("Production", 1)]
    [InlineData("Staging", 0)]
    [InlineData("Staging", 1)]
    [InlineData("Demo", 1)]
    [InlineData("Development", 0)]
    [InlineData("Development", 1)]
    [InlineData("Testing", 1)]
    public void TN1_TN7_no_tenant_or_one_tenant_is_served_in_every_environment(string environment, int count)
    {
        var tenants = Enumerable.Range(0, count).Select(i => Tenant("only-" + i)).ToArray();

        Assert.Null(OneTenantPerDatabase.Check(environment, tenants));
    }

    [Theory]
    [InlineData("Development", 2)]
    [InlineData("Development", 5)]
    [InlineData("development", 2)]
    [InlineData("Testing", 2)]
    [InlineData("Testing", 3)]
    public void TN4_TN5_development_and_testing_may_hold_several_tenants(string environment, int count)
    {
        // [SCENARIO] Local demos and the host tests (which run as Testing) use several tenants in one database.
        // Environment names compare as ASP.NET Core does: case-insensitively.
        var tenants = Enumerable.Range(0, count).Select(i => Tenant("local-" + i)).ToArray();

        Assert.Null(OneTenantPerDatabase.Check(environment, tenants));
    }

    [Fact]
    public void TN8_the_refusal_does_not_depend_on_the_order_the_store_returns_the_tenants()
    {
        // [SCENARIO] Deterministic core: the same tenants give the same error, however the identity store orders them.
        TenantRecord a = Tenant("northwind"), b = Tenant("contoso"), c = Tenant("fabrikam");

        var one = OneTenantPerDatabase.Check("Production", [a, b, c]);
        var other = OneTenantPerDatabase.Check("Production", [c, a, b]);

        Assert.NotNull(one);
        Assert.Equal(one, other);
    }

    [Fact]
    public void TN9_the_code_has_a_text_and_a_next_step_in_every_language()
    {
        // [SCENARIO] Like the other refusals, the code carries its message and a next step for people, in English and Estonian.
        var catalog = NextStepCatalog.From([typeof(TenancyErrors).Assembly]);

        Assert.Contains("et", catalog.Languages);
        Assert.Empty(catalog.MissingLanguages(TenancyErrors.OnePerDatabase));
    }

    // ---- the host at startup (Docker) --------------------------------------------------------------------

    [Fact]
    public async Task TN1_production_with_one_tenant_starts_and_serves()
    {
        // [SCENARIO] One tenant works as today. Also the control for TN2: Production is configured well enough to start.
        var database = await DatabaseWithTenantsAsync("northwind-" + Suffix());
        using var entra = new FakeEntra();

        await using var app = await StartAsync("Production", database, entra: entra);
        using var client = app.GetTestClient();

        using var health = await client.GetAsync("/health", Ct);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        using var me = await client.GetAsync(IdentityPaths.Me, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Fact]
    public async Task TN7_production_with_no_tenant_yet_starts()
    {
        // [SCENARIO] A fresh installation has no tenant until the first is provisioned; "at most one" lets it start.
        var database = await DatabaseWithTenantsAsync();
        using var entra = new FakeEntra();

        await using var app = await StartAsync("Production", database, entra: entra);
        using var client = app.GetTestClient();

        using var health = await client.GetAsync("/health", Ct);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task TN2_production_with_two_tenants_refuses_to_start_naming_them_and_the_routing_issue()
    {
        // [SCENARIO] Both tenants' books would be read from one database by reads that ignore the tenant: the
        // deployment must stop at startup with a message an operator can act on.
        var first = "northwind-" + Suffix();
        var second = "contoso-" + Suffix();
        var database = await DatabaseWithTenantsAsync(first, second);
        using var entra = new FakeEntra();

        var message = await StartupRefusalAsync(() => StartAsync("Production", database, entra: entra));

        Assert.Contains(first, message, StringComparison.Ordinal);
        Assert.Contains(second, message, StringComparison.Ordinal);
        Assert.Contains(RoutingIssue, message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TN3_staging_with_two_tenants_refuses_to_start()
    {
        // [SCENARIO] Staging (the Azure dev environment) is not Development: it is on the internet, so the rule holds there too.
        var first = "northwind-" + Suffix();
        var second = "contoso-" + Suffix();
        var database = await DatabaseWithTenantsAsync(first, second);

        var message = await StartupRefusalAsync(() => StartAsync("Staging", database));

        Assert.Contains(first, message, StringComparison.Ordinal);
        Assert.Contains(second, message, StringComparison.Ordinal);
        Assert.Contains(RoutingIssue, message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TN4_development_with_several_tenants_starts_serves_and_warns()
    {
        // [SCENARIO] Local demos keep working with several tenants, but the log says the tenants share one database.
        var first = "northwind-" + Suffix();
        var second = "contoso-" + Suffix();
        var database = await DatabaseWithTenantsAsync(first, second);
        var logs = new CapturedLogs();

        await using var app = await StartAsync("Development", database, logs: logs);
        using var client = app.GetTestClient();

        using var health = await client.GetAsync("/health", Ct);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        var warning = logs.Messages.FirstOrDefault(m => m.StartsWith("[Warning ", StringComparison.Ordinal) && m.Contains(first, StringComparison.Ordinal));
        Assert.True(warning is not null, "Development must log a warning that names the tenants sharing the database");
        Assert.Contains(second, warning, StringComparison.Ordinal);
        Assert.Contains(RoutingIssue, warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TN4_development_with_several_tenants_serves_a_signed_in_request()
    {
        // [SCENARIO] Development is not refused per request either: admin@dev signs in and reads /me.
        var database = await DatabaseWithTenantsAsync("northwind-" + Suffix());

        await using var host = await ConfiguredHost.StartAsync(["--environment=Development", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}"]);
        var token = await host.SignInWebWithoutPasswordAsync(DevTenant.Admin, "openid");
        var me = await host.MeAsync(token.RequireAccessToken());

        Assert.Equal(DevTenant.TenantId, me.Tenant);
    }

    [Fact]
    public async Task TN5_testing_with_two_tenants_starts_and_serves()
    {
        // [SCENARIO] The host tests run as Testing and seed a second tenant (TenantIsolationTests); Testing is development.
        var database = await DatabaseWithTenantsAsync("northwind-" + Suffix());

        await using var host = await IdentityTestHost.StartOnDatabaseAsync(database);
        var token = await host.SignInWebAsync(DevTenant.Admin, "openid");
        var me = await host.MeAsync(token.RequireAccessToken());

        Assert.Equal(DevTenant.TenantId, me.Tenant);
    }

    // ---- the host at run time (Docker) -------------------------------------------------------------------

    [Fact]
    public async Task TN6_a_second_tenant_registered_while_staging_runs_is_refused_with_the_typed_error()
    {
        // [SCENARIO] Startup is not the only door: a tenant row added while the host runs (a provisioning script, a
        // later feature) must not get served from the same database. The next request is refused with HTTP 503 and
        // the typed error; a short cache is allowed, so the test waits up to 15 seconds.
        await using var host = await StartStagingWithPasswordSignInAsync();
        var token = (await PasswordFlow.SignInWebAsync(host, DevTenant.Admin, AdminPassword, "openid")).RequireAccessToken();
        Assert.Equal(DevTenant.TenantId, (await host.MeAsync(token)).Tenant); // one tenant: served as today

        var second = "contoso-" + Suffix();
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            db.Tenants.Add(Tenant(second));
            await db.SaveChangesAsync(Ct);
        }

        var (status, body) = await FirstRefusalAsync(host, token, TimeSpan.FromSeconds(15));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        var error = JsonSerializer.Deserialize<TypedError>(body, IdentityTestHost.Json)
            ?? throw new InvalidOperationException("Empty refusal body.");
        Assert.Equal(TenancyErrors.OnePerDatabase, error.Code);
        Assert.Equal(Field, error.Field);
        Assert.Equal(Rule, error.Rule);
        Assert.Contains(second, error.Message, StringComparison.Ordinal);
        Assert.Matches(DevSlug(), error.Message);
        Assert.Contains(RoutingIssue, error.Message, StringComparison.Ordinal);
    }

    // ---- helpers -----------------------------------------------------------------------------------------

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];

    [GeneratedRegex(@"\bdev\b")]
    private static partial Regex DevSlug();

    /// <summary>
    /// A fresh database with identity's schema and exactly these tenants: a Testing host (allowed several tenants)
    /// creates the schema without seeding the dev tenant, the tenants are added, and the host stops.
    /// </summary>
    private async Task<string> DatabaseWithTenantsAsync(params string[] slugs)
    {
        var database = await postgres.CreateDatabaseAsync();
        await using (var seed = await IdentityTestHost.StartOnDatabaseAsync(database, withServiceSecret: false, settings: ["Identity:SeedDevTenant=false"]))
        {
            if (slugs.Length > 0)
            {
                await seed.UpdateIdentityAsync(db =>
                {
                    foreach (var slug in slugs)
                    {
                        db.Tenants.Add(Tenant(slug));
                    }

                    return Task.CompletedTask;
                });
            }
        }

        return database;
    }

    /// <summary>Builds, maps and starts the host in <paramref name="environment"/> on <paramref name="database"/>.</summary>
    private static async Task<WebApplication> StartAsync(string environment, string database, FakeEntra? entra = null, CapturedLogs? logs = null)
    {
        string[] args = [$"--environment={environment}", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}"];
        if (environment is not ("Development" or "Testing"))
        {
            args = [.. args, .. TestKeys.A.ToArgs()];
        }

        if (entra is not null)
        {
            args = [.. args, .. EntraHost.EntraArgs(entra), "--Identity:WebRedirectUris:0=https://app.example.test/signin-callback"];
        }

        var builder = NewDayHost.CreateBuilder(args, [new FinanceModule()]);
        builder.WebHost.UseTestServer();
        if (entra is not null)
        {
            builder.Services.AddHttpClient(NewDayIdentity.EntraHttpClientName).ConfigurePrimaryHttpMessageHandler(entra.CreateHandler);
        }

        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
            builder.Logging.AddFilter<CapturedLogs>(null, LogLevel.Trace);
        }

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

    /// <summary>Staging with Key Vault keys and dev password sign-in, on a fresh database: the dev tenant is its one tenant.</summary>
    private async Task<ConfiguredHost> StartStagingWithPasswordSignInAsync() =>
        await ConfiguredHost.StartAsync(
            [
                "--environment=Staging",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={await postgres.CreateDatabaseAsync()}",
                .. TestKeys.A.ToArgs(),
                "--Identity:DevPasswordSignIn=true",
                $"--Secrets:identity-dev-password-admin={AdminPassword}",
            ],
            ConfiguredHost.Https);

    /// <summary>The messages of the startup failure, inner exceptions included; fails when the host starts.</summary>
    private static async Task<string> StartupRefusalAsync(Func<Task<WebApplication>> start)
    {
        try
        {
            await using var app = await start();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return string.Join("\n", Flatten(e).Select(x => x.Message));
        }

        Assert.Fail("The host must refuse to start with more than one tenant in its database outside Development and Testing.");
        return "";
    }

    private static IEnumerable<Exception> Flatten(Exception e)
    {
        yield return e;
        var inner = e is AggregateException aggregate ? aggregate.InnerExceptions : e.InnerException is { } one ? [one] : [];
        foreach (var x in inner.SelectMany(Flatten))
        {
            yield return x;
        }
    }

    /// <summary>GETs /me until it is not 200 or the time is up; the last status and body.</summary>
    private static async Task<(HttpStatusCode Status, string Body)> FirstRefusalAsync(ConfiguredHost host, string token, TimeSpan within)
    {
        var until = DateTimeOffset.UtcNow + within;
        while (true)
        {
            using var response = await host.GetAsync(IdentityPaths.Me, token);
            var body = await response.Content.ReadAsStringAsync(Ct);
            if (response.StatusCode != HttpStatusCode.OK || DateTimeOffset.UtcNow >= until)
            {
                return (response.StatusCode, body);
            }

            await Task.Delay(250, Ct);
        }
    }
}
