using System.Net;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// docs/specs/production-web.md (#517) "Permissions" with persons on the real host (identity, the PostgreSQL kernel, the
/// shipped distribution, the dev seed; each test its own database; needs Docker): the accountant's <c>/me/commands</c>
/// lists no production command, no <c>lot.correct-attributes</c> and no costing method change, but <c>cost.adjust</c> as the
/// exact command (PW3, PW7, PW94, PW132); the admin's lists them; and hiding is navigation only: the WIP reconciliation
/// answers 200 to a token without <c>cost.adjust</c> (PW3's shop-floor person; the dev seed has no shop-floor user, so a
/// token of the accountant signed in without that scope stands in).
/// </summary>
public sealed class ProductionWebPermissionTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static IModule[] Shipped() => [.. global::NewDay.Server.Distribution.Modules()];

    private static async Task<string[]> MyCommandsAsync(IdentityTestHost host, string token)
    {
        var body = (JsonObject)(await OkAsync(host, ReadPaths.MyCommands, token, DemoId));
        return [.. ((JsonArray)body["commands"]!).Select(n => n!.GetValue<string>())];
    }

    [Fact]
    public async Task PW94_PW132_the_accountant_is_offered_no_production_action_and_the_admin_is()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Shipped());

        // Both ask for every scope these commands need; what each gets is the role's (the server stays the judge).
        var scopes = $"openid {NewDayScopes.CostAdjust} {NewDayScopes.ProductionOrder} {NewDayScopes.ProductionPost} {NewDayScopes.ProductionClose} {NewDayScopes.InventorySetup}";
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, scopes)).RequireAccessToken();
        var mine = await MyCommandsAsync(host, accountant);
        Assert.Contains("cost.adjust", mine);
        Assert.DoesNotContain(mine, c => c.StartsWith("production.", StringComparison.Ordinal));
        Assert.DoesNotContain("lot.correct-attributes", mine);
        Assert.DoesNotContain("item.change-costing-method", mine);
        Assert.DoesNotContain("item.reverse-costing-method-change", mine);

        var admin = (await host.SignInWebAsync(DevTenant.Admin, scopes)).RequireAccessToken();
        var theirs = await MyCommandsAsync(host, admin);
        Assert.Contains("production.create-order", theirs);
        Assert.Contains("production.reverse-posting", theirs);
        Assert.Contains("lot.correct-attributes", theirs);
    }

    [Fact]
    public async Task PW3_every_production_list_answers_200_whatever_the_navigation_hides()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Shipped());
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, CompanyPlan(Demo, "Demo OÜ", "12345678"));
        var withoutCostAdjust = (await host.SignInWebAsync(DevTenant.Accountant, "openid")).RequireAccessToken();

        foreach (var query in new[] { "production.order-list", "production.posting-list", "production.wip", "production.wip-reconciliation", "production.absorption" })
        {
            using var response = await GetAsync(host, $"/queries/{query}?limit=5", withoutCostAdjust, DemoId);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET /queries/{query} must answer 200; got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        }
    }
}
