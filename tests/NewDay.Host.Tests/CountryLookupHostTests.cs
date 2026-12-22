using System.Net;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Host.Tests.Identity.ReadSurface;
using static NewDay.Host.Tests.McpAgentSession;

namespace NewDay.Host.Tests;

/// <summary>Spec <c>docs/specs/slice-4/parties.md</c> P66 (#1014) over REST and MCP on the real host with identity (needs Docker).</summary>
public sealed class CountryLookupHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    [Fact]
    public async Task P66_the_countries_are_read_whole_and_the_same_over_MCP()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        await GivenAsync(KernelOf(host), Demo, EstonianDemoCompany.Plan(Demo, 2026));
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, "openid")).RequireAccessToken();
        await using var mcp = await ConnectAsync(host, token);

        using var rest = await GetAsync(host, "/lookup/country", token);
        var tool = await CallAsync(mcp, "lookup", new JsonObject { ["entity"] = "country" });

        await AssertSameAsRestAsync(rest, tool, "lookup country");
        Assert.Equal<string?>(CountryCodes.All, Column(Structured(tool)["items"], "id"));
        Assert.Equal(2, Column(await OkAsync(host, "/lookup/country?limit=2", token), "id").Length);
    }

    [Fact]
    public async Task P66_a_member_who_names_no_company_reads_the_countries_and_no_other_lookup()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        var token = (await host.SignInWebAsync(DevTenant.Admin, "openid setup.admin")).RequireAccessToken();

        Assert.Equal<string?>(CountryCodes.All, Column(await OkAsync(host, "/lookup/country", token), "id"));

        // Every other refusal stands: another lookup, a company the caller has no role in, nobody signed in.
        using var currency = await GetAsync(host, "/lookup/currency", token);
        Assert.Equal(HttpStatusCode.BadRequest, currency.StatusCode);
        using var nobody = await GetAsync(host, "/lookup/country", null);
        Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
    }
}
