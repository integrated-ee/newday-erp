using System.Net;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Reporting;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec docs/specs/reports-and-navigation-ui.md RN3 (#365): the report catalogue over REST on the real host with the
/// PostgreSQL kernel and the token service, behind the same scope as every report route. Needs Docker.
/// </summary>
public sealed class ReportCatalogEndpointTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string ReaderScopes = AccountantScopes + " reporting.read";

    private static IModule[] Modules() => [.. SalesModules(), new ReportingModule()];

    [Fact]
    public async Task RN3_get_reports_answers_the_catalogue_401_without_a_token_and_403_without_reporting_read()
    {
        // [SCENARIO] RN3: GET /reports is the web app's list of reports; kinds and parameters are kebab-case.
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());
        await GivenAsync(KernelOf(host), Demo, EstonianDemoCompany.Plan(Demo, 2026));
        var reader = (await host.SignInWebAsync(DevTenant.Accountant, ReaderScopes)).RequireAccessToken();
        var noRead = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        var catalog = Assert.IsType<JsonArray>(await OkAsync(host, "/reports", reader, DemoId));

        Assert.Equal(
            ["statement:TB:period", "statement:BS:as-of", "statement:IS:period", "gl-detail::period", "aged-receivables::as-of", "aged-payables::as-of"],
            catalog.Select(e => $"{(string?)e!["kind"]}:{(string?)e["code"]}:{(string?)e["parameters"]}").ToArray());
        Assert.Equal("Trial balance", (string?)catalog[0]!["name"]);
        Assert.Equal("Proovibilanss", (string?)Assert.Single(Assert.IsType<JsonArray>(catalog[0]!["translations"]), t => (string?)t!["language"] == "et")!["text"]);

        using (var anonymous = await GetAsync(host, "/reports", null, DemoId))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }

        var refused = await RefusedAsync(host, "/reports", noRead, DemoId, HttpStatusCode.Forbidden);
        Assert.Equal((AccessErrorCodes.MissingScope, "reporting.read"), (refused.Code, refused.Rule));
    }
}
