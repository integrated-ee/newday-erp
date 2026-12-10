using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests;

/// <summary>Issue #157: the host starts with no Azure account, no Azure configuration and no database.</summary>
public sealed class HostStartsWithoutAzureTests
{
    internal static async Task<WebApplication> StartAsync(IEnumerable<IModule> modules, params string[] args)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing", .. args], modules);
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    [Fact]
    public async Task The_host_starts_and_reports_healthy_with_no_cloud_configuration()
    {
        await using var app = await StartAsync([new FinanceModule()]);
        using var client = app.GetTestClient();

        var health = await client.GetAsync("/health", TestContext.Current.CancellationToken);
        var alive = await client.GetAsync("/alive", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("Healthy", await health.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
    }

    [Fact]
    public async Task No_Azure_assembly_is_loaded_by_a_running_host()
    {
        await using var app = await StartAsync([new FinanceModule()]);
        using var client = app.GetTestClient();
        await client.GetAsync("/health", TestContext.Current.CancellationToken);

        var azure = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetName().Name ?? "")
            .Where(n => n.StartsWith("Azure.", StringComparison.Ordinal) || n.StartsWith("Microsoft.Azure.", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(azure);
    }

    [Fact]
    public async Task The_host_describes_its_installed_modules_and_country_packs()
    {
        await using var app = await StartAsync([new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        using var client = app.GetTestClient();

        var description = await client.GetFromJsonAsync<ServiceDescription>("/", TestContext.Current.CancellationToken);

        Assert.Equal(["finance", "localization.eu", "localization.ee"], description!.Modules);
        Assert.Equal(["EU", "EE"], description.CountryPacks);
    }

    [Fact]
    public void A_country_pack_without_its_dependency_is_refused_at_startup() =>
        Assert.Throws<ModuleCatalogException>(() => NewDayHost.CreateBuilder([], [new FinanceModule(), new EstonianLocalizationModule()]));
}

public sealed class Postgres : PostgresFixture, IAsyncLifetime;

/// <summary>With a database configured (as Aspire does locally), readiness includes PostgreSQL. Needs Docker.</summary>
public sealed class HostWithDatabaseTests(Postgres postgres) : IClassFixture<Postgres>
{
    [Fact]
    public async Task Readiness_includes_the_database()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var app = await HostStartsWithoutAzureTests.StartAsync([new FinanceModule()], $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}");
        using var client = app.GetTestClient();

        var health = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task Readiness_fails_when_the_database_is_unreachable()
    {
        await using var app = await HostStartsWithoutAzureTests.StartAsync(
            [new FinanceModule()],
            $"--ConnectionStrings:{NewDayHost.DatabaseName}=Host=127.0.0.1;Port=1;Database=none;Username=x;Password=y;Timeout=2");
        using var client = app.GetTestClient();

        var health = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, health.StatusCode);
    }
}
