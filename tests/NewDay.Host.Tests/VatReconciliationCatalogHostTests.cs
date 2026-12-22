using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Reporting;
using NewDay.Modules.TaxReturns;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec docs/specs/standard-reports.md SR70, SR73 and SRG1 (#95, increment G) over REST, on the real host with the
/// PostgreSQL kernel and the token service. Needs Docker.
/// </summary>
public sealed class VatReconciliationCatalogHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string ReaderScopes = AccountantScopes + " reporting.read";

    private async Task<IdentityTestHost> StartAsync(params IModule[] modules)
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. SalesModules(), .. modules, new ReportingModule()]);
        await GivenAsync(KernelOf(host), Demo, EstonianDemoCompany.Plan(Demo, 2026));
        return host;
    }

    private static string[] Kinds(JsonNode catalog) => [.. Assert.IsType<JsonArray>(catalog).Select(e => (string?)e!["kind"] ?? "")];

    [Fact]
    public async Task SR70_the_catalogue_offers_it_with_the_module_to_a_person_with_reporting_read_only()
    {
        // [SCENARIO] SR70, SRG1: last of the standard reports, in both languages; it has no scope of its own.
        await using var host = await StartAsync(new TaxReturnsModule());
        var reader = (await host.SignInWebAsync(DevTenant.Accountant, ReaderScopes)).RequireAccessToken();
        var noRead = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        var catalog = await OkAsync(host, "/reports", reader, DemoId);

        Assert.Equal(["statement", "statement", "statement", "gl-detail", "aged-receivables", "aged-payables", "vat-reconciliation"], Kinds(catalog));
        var entry = catalog[6]!;
        Assert.Equal(("VAT reconciliation", "period"), ((string?)entry["name"], (string?)entry["parameters"]));
        Assert.Null(entry["code"]);
        Assert.Equal("Käibemaksu võrdlus", (string?)Assert.Single(Assert.IsType<JsonArray>(entry["translations"]), t => (string?)t!["language"] == "et")!["text"]);

        var refused = await RefusedAsync(host, "/reports", noRead, DemoId, HttpStatusCode.Forbidden);
        Assert.Equal((AccessErrorCodes.MissingScope, "reporting.read"), (refused.Code, refused.Rule));
    }

    [Fact]
    public async Task SR73_without_the_module_there_is_no_entry_and_the_read_is_a_404_that_is_not_a_refusal_of_the_return()
    {
        // [SCENARIO] SR73, SRG9: the page tells a server without the report from a return the company is not offered.
        await using var host = await StartAsync();
        var reader = (await host.SignInWebAsync(DevTenant.Accountant, ReaderScopes)).RequireAccessToken();

        Assert.DoesNotContain("vat-reconciliation", Kinds(await OkAsync(host, "/reports", reader, DemoId)));

        using var response = await GetAsync(host, "/vat/reconciliation/KMD?from=2026-11-01&to=2026-12-31", reader, DemoId);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("vat.return-unknown", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }
}

/// <summary>SRG7 (#95): a browser lets the web app read a busy server's Retry-After. No Docker.</summary>
public sealed class RetryAfterCorsTests
{
    [Fact]
    public async Task SRG7_the_web_app_s_origin_may_read_Retry_After()
    {
        // [SCENARIO] The web app is served from its own origin: a header that is not exposed does not exist for it, so
        // the page could not say when to try again.
        await using var app = await HostStartsWithoutAzureTests.StartAsync([new FinanceModule()], Cors.AllowedOrigins);
        using var client = app.GetTestClient();

        using var get = await Cors.GetAsync(client, "/", Cors.App);

        Cors.AssertAllowed(get, Cors.App);
        var exposed = (Cors.Header(get, "Access-Control-Expose-Headers") ?? "").Split(',', StringSplitOptions.TrimEntries);
        Assert.Contains("X-Next-After", exposed, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Retry-After", exposed, StringComparer.OrdinalIgnoreCase);
    }
}
