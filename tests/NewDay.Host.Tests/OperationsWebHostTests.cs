using System.Net;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/operations-web.md (#504) on the real host with the PostgreSQL kernel and the token service: OW4 (hiding an
/// entry is navigation only: the accountant without <c>manufacturing.setup</c> reads <c>bom.list</c>) and OW59 (the UI
/// metadata's <c>limits.planMaxSteps</c> is the running kernel's configured plan limit, never a copied number). Needs Docker.
/// </summary>
public sealed class OperationsWebHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminWebScopes = AdminScopes + " reporting.read";

    private static IModule[] Modules() => [.. global::NewDay.Server.Distribution.Modules()];

    [Fact]
    public async Task OW4_the_accountant_reads_bom_list_though_its_entry_is_hidden_from_her()
    {
        // [SCENARIO] OW4: GET /queries/bom.list with her token answers 200 (U48: hiding is navigation only).
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());
        await GivenAsync(KernelOf(host), Demo, EstonianDemoCompany.Plan(Demo, 2026));
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        var rows = await OkAsync(host, "/queries/bom.list", accountant, DemoId);
        Assert.IsType<JsonArray>(rows);
        var setup = await OkAsync(host, "/queries/inventory-posting-setup.list", accountant, DemoId);
        Assert.IsType<JsonArray>(setup);
    }

    [Fact]
    public async Task OW59_limits_planMaxSteps_is_the_configured_kernels_limit()
    {
        // [SCENARIO] OW59: the kernel configured with its own MaxSteps → limits.planMaxSteps is that number. The host's
        // kernel takes no MaxSteps from configuration today; the test names the proposed setting Kernel:MaxSteps
        // (SIGNATURES.md). The spec says 100; the test configures 400 (also not the default 250) so that no setup plan of
        // the host (dev users) can hit the limit; it proves the same: the number is the running kernel's (SCENARIOS.md).
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules(), settings: ["Kernel:MaxSteps=400"]);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminWebScopes)).RequireAccessToken();

        using var response = await GetAsync(host, "/contracts", admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var metadata = Assert.IsType<JsonObject>(JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct)));

        var limits = Assert.IsType<JsonObject>(metadata["limits"]);
        Assert.Equal(400, limits["planMaxSteps"]!.GetValue<int>());
        Assert.NotEqual(CommandPlan.DefaultMaxSteps, limits["planMaxSteps"]!.GetValue<int>());
    }

    [Fact]
    public async Task OW59_without_configuration_limits_planMaxSteps_is_the_default()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminWebScopes)).RequireAccessToken();

        using var response = await GetAsync(host, "/contracts", admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var metadata = Assert.IsType<JsonObject>(JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct)));

        Assert.Equal(CommandPlan.DefaultMaxSteps, Assert.IsType<JsonObject>(metadata["limits"])["planMaxSteps"]!.GetValue<int>());
    }
}
