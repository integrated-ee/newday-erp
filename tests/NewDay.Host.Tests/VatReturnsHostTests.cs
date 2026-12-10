using System.Net;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Purchasing;
using NewDay.Modules.TaxReturns;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec docs/specs/vat-returns-web.md VR41: the tax period routes on the real host with the PostgreSQL kernel and the
/// token service: <c>GET /vat/periods</c> and <c>GET /vat/periods/{returnCode}/{periodStart}</c>, the scope
/// <c>reporting.read</c>, and the filing's refusal codes as 404 / 400. Needs Docker.
/// </summary>
public sealed class VatReturnsEndpointTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string ReaderScopes = AccountantScopes + " reporting.read";

    private static readonly Guid Acme = new("00000000-0000-4000-8000-00000000c0c1");

    private static IModule[] Modules() => [.. SalesModules(), new PurchasingModule(), new TaxReturnsModule()];

    private sealed record Started(IdentityTestHost Host, string Reader, string NoRead) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    /// <summary>The demo company (12345678) with Acme and SI-1 (350.00 + 84.00, 5 Nov 2026); the accountant with and without reporting.read.</summary>
    private async Task<Started> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(kernel, Demo, Customer(Acme, "Acme OÜ", "10000001"), V1Invoice(Acme));
        var reader = (await host.SignInWebAsync(DevTenant.Accountant, ReaderScopes)).RequireAccessToken();
        var noRead = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        return new Started(host, reader, noRead);
    }

    [Fact]
    public async Task VR41_tax_periods_and_one_period_over_REST_with_reporting_read()
    {
        await using var started = await StartAsync();
        var host = started.Host;

        var periods = Arr(await OkAsync(host, "/vat/periods", started.Reader, DemoId));
        var november = Obj(periods.Single(p => Str(Obj(p)["returnCode"]) == "KMD" && Str(Obj(p)["start"]) == "2026-11-01"));
        Assert.Equal(("2026-11-30", "2026-12-20", "open"), (Str(november["end"]), Str(november["dueDate"]), Str(november["status"])));

        var detail = Obj(await OkAsync(host, "/vat/periods/KMD/2026-11-01", started.Reader, DemoId));
        Assert.Equal(("KMD", "open", "file"), (Str(detail["returnCode"]), Str(detail["status"]), Str(Obj(detail["preview"])["next"])));
        Assert.Equal("KMD-12345678-2026-11.xml", Str(Obj(Obj(detail["preview"])["file"])["fileName"]));
        var box1 = Obj(Arr(Obj(Obj(detail["preview"])["return"])["boxes"])[0]);
        Assert.Equal(("1", 350.00m), (Str(box1["code"]), Dec(box1["amount"])));
    }

    [Fact]
    public async Task VR41_without_a_token_401_without_reporting_read_403_unknown_return_404_bad_start_400()
    {
        await using var started = await StartAsync();
        var host = started.Host;

        using (var anonymous = await GetAsync(host, "/vat/periods", null, DemoId))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }

        foreach (var path in new[] { "/vat/periods", "/vat/periods/KMD/2026-11-01" })
        {
            var error = await RefusedAsync(host, path, started.NoRead, DemoId, HttpStatusCode.Forbidden);
            Assert.Equal((AccessErrorCodes.MissingScope, "reporting.read"), (error.Code, error.Rule));
        }

        var unknown = await RefusedAsync(host, "/vat/periods/NOPE/2026-11-01", started.Reader, DemoId, HttpStatusCode.NotFound);
        Assert.Equal(("vat.return-unknown", "returnCode"), (unknown.Code, unknown.Field));

        var badStart = await RefusedAsync(host, "/vat/periods/KMD/2026-11-15", started.Reader, DemoId, HttpStatusCode.BadRequest);
        Assert.Equal(("vat.period-start-invalid", "periodStart"), (badStart.Code, badStart.Field));
    }

    [Fact]
    public async Task VR41a_filing_with_the_hash_the_period_page_showed_commits()
    {
        // [SCENARIO] VR41a (review m4): GET the period, then POST vat.file-return with its preview hash.
        await using var started = await StartAsync();
        var host = started.Host;
        var filer = (await host.SignInWebAsync(DevTenant.Admin, "openid reporting.read vat.file")).RequireAccessToken();

        var detail = Obj(await OkAsync(host, "/vat/periods/KMD/2026-11-01", filer, DemoId));
        var hash = Str(Obj(Obj(detail["preview"])["file"])["hash"]);
        Assert.StartsWith("sha256:", hash, StringComparison.Ordinal);

        var result = await PostCommandAsync(
            host,
            filer,
            "vat.file-return",
            new JsonObject { ["commandId"] = Guid.NewGuid().ToString("D"), ["returnCode"] = "KMD", ["periodStart"] = "2026-11-01", ["channel"] = "manual", ["expectedHash"] = hash },
            DemoId);

        var filed = Assert.Single(result.Steps.SelectMany(step => step.Events), e => e.Type == "vat.return-filed");
        Assert.Equal(hash, filed.Data.GetProperty("file").GetProperty("hash").GetString());
        var after = Obj(await OkAsync(host, "/vat/periods/KMD/2026-11-01", filer, DemoId));
        Assert.Equal(("filed", hash), (Str(after["status"]), Str(Obj(Arr(after["filings"])[0])["file"]!["hash"])));
    }
}
