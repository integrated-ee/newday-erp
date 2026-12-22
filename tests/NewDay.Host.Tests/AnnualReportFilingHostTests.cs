using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Ledger;
using NewDay.Modules.Reporting;
using NewDay.Modules.Reporting.Tests.AnnualReports;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/annual-report.md AR65, AR66 and AR71 on the real host with identity and the PostgreSQL kernel (needs
/// Docker): the scope <c>annual-report.file</c>, a person files and an agent of the same person does not, and the filed
/// file reads back byte for byte. The generic definition T-AR over the demo company's November invoice.
/// </summary>
public sealed class AnnualReportFilingHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string FilingScope = "annual-report.file";

    private const string PreviewPath = "/annual-reports/T-AR/2026-01-01?on=2027-03-15";

    private const string DownloadPath = "/annual-reports/T-AR/2026-01-01/file?on=2027-03-15";

    private const string RecordPath = "/records/annual-report-year/T-AR:2026-01-01";

    private static readonly Guid Buyer = new("00000000-0000-4000-8000-00000000c0c1");

    private static IModule[] Modules() => [.. SalesModules(), new LedgerModule(), new ReportingModule(), new TestAnnualReportModule()];

    /// <summary>The demo company with one invoice: receivables 434.00, VAT 84.00, revenue 350.00.</summary>
    private async Task<IdentityTestHost> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(kernel, Demo, Customer(Buyer, "Acme OÜ", "10000001"), V1Invoice(Buyer));
        return host;
    }

    private static JsonObject Body(string hash) => Because(new JsonObject
    {
        ["commandId"] = Guid.NewGuid().ToString("D"),
        ["definition"] = "T-AR",
        ["fiscalYearStart"] = "2026-01-01",
        ["on"] = "2027-03-15",
        ["expectedHash"] = hash,
    });

    private static async Task<string> HashAsync(IdentityTestHost host, string token)
    {
        var preview = Obj(await OkAsync(host, PreviewPath, token, DemoId));
        Assert.Empty(Arr(preview["errors"]));
        return Str(Obj(preview["file"])["sha256"])!;
    }

    [Fact]
    public async Task AR65_AR71_a_person_with_the_scope_files_what_was_downloaded_and_reads_it_back_byte_for_byte()
    {
        // [SCENARIO] AR65, AR71 over REST on PostgreSQL: the books change after the filing, the filed file does not.
        await using var host = await StartAsync();
        var token = (await host.SignInWebAsync(DevTenant.Admin, "openid sales.post reporting.read " + FilingScope)).RequireAccessToken();
        var hash = await HashAsync(host, token);
        using var download = await GetAsync(host, DownloadPath, token, DemoId);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        var downloaded = await download.Content.ReadAsByteArrayAsync(Ct);

        var result = await PostCommandAsync(host, token, "annual-report.record-filing", Body(hash), DemoId);
        await GivenAsync(KernelOf(host), Demo, V1Invoice(Buyer));

        var filed = Assert.Single(result.Steps.SelectMany(s => s.Events), e => e.Type == "annual-report.filed-by-hand");
        Assert.Equal((1, hash, "t-12345678-2026.xbrl"), (filed.Data.GetProperty("filingNo").GetInt32(), filed.Data.GetProperty("sha256").GetString(), filed.Data.GetProperty("fileName").GetString()));
        Assert.NotEqual(hash, await HashAsync(host, token));
        var filing = Obj(Assert.Single(Arr(Obj(Obj(await OkAsync(host, RecordPath, token, DemoId))["values"])["filings"])));
        var file = Obj(filing["file"]);
        Assert.Equal((hash, "application/xml"), (Str(file["sha256"]), Str(file["mediaType"])));
        Assert.Equal(downloaded, new UTF8Encoding(false).GetBytes(Str(file["content"])!));
    }

    [Fact]
    public async Task Without_the_scope_the_filing_is_refused_and_reporting_admin_is_not_enough()
    {
        // Commands: new scope annual-report.file. Reading and mapping scopes do not grant the filing.
        await using var host = await StartAsync();
        var token = (await host.SignInWebAsync(DevTenant.Admin, "openid reporting.read reporting.admin")).RequireAccessToken();
        var hash = await HashAsync(host, token);

        using var response = await host.PostCommandAsync("/commands/annual-report.record-filing", token, DemoId, Body(hash).ToJsonString());

        var error = await ErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal((AccessErrorCodes.MissingScope, FilingScope), (error.Code, error.Rule));
        Assert.Empty(await KernelOf(host).ReadStreamAsync(new TenantId(DevTenant.TenantId), AnnualReportStreams.Year(new CompanyId(Demo), "T-AR", new DateOnly(2026, 1, 1)), Ct));
    }

    [Fact]
    public async Task AR66_an_agent_acting_for_a_person_who_may_file_is_refused()
    {
        // [SCENARIO] AR66: the same person's web session files; the agent, whose token has the scope too, does not.
        await using var host = await StartAsync();
        var person = (await host.SignInWebAsync(DevTenant.Admin, "openid reporting.read " + FilingScope)).RequireAccessToken();
        var grant = await host.SignInMcpAsync(DevTenant.Admin, "openid reporting.read " + FilingScope);
        Assert.Contains(FilingScope, grant.Scopes);
        var hash = await HashAsync(host, person);

        using var response = await host.PostCommandAsync("/commands/annual-report.record-filing", grant.RequireAccessToken(), DemoId, Body(hash).ToJsonString());

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"Expected 422; got {(int)response.StatusCode}: {text}");
        var error = Assert.Single(JsonSerializer.Deserialize<CommandResult>(text, ContractJson.Options)!.Errors);
        Assert.Equal((AnnualReportErrors.PersonRequired, (string?)null, "file-by-person"), (error.Code, error.Field, error.Rule));
        Assert.True((await PostCommandAsync(host, person, "annual-report.record-filing", Body(hash), DemoId)).Committed);
    }

    [Fact]
    public async Task The_seeded_accountant_reads_all_the_page_shows_and_may_not_record_a_filing()
    {
        // The Accountant role (Bookkeeping) sees the report, its file, the mapping and the filings, but filing is not
        // among its commands: the token never gets the scope, the page learns it from /me/commands, the command refuses.
        await using var host = await StartAsync();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, "openid reporting.read " + FilingScope)).RequireAccessToken();
        var hash = await HashAsync(host, admin);
        Assert.True((await PostCommandAsync(host, admin, "annual-report.record-filing", Body(hash), DemoId)).Committed);

        var grant = await host.SignInWebAsync(DevTenant.Accountant, "openid reporting.read " + FilingScope);
        var token = grant.RequireAccessToken();

        Assert.Contains("reporting.read", grant.Scopes);
        Assert.DoesNotContain(FilingScope, grant.Scopes);
        Assert.Equal(hash, await HashAsync(host, token));
        var year = Obj(Assert.Single(Arr(Obj(await OkAsync(host, "/annual-reports", token, DemoId))["fiscalYears"]), y => Str(Obj(y)["start"]) == "2026-01-01"));
        Assert.Equal(hash, Str(Obj(Assert.Single(Arr(year["filings"])))["sha256"]));
        Assert.NotEmpty(Arr(Obj(await OkAsync(host, "/annual-reports/T-AR/mapping?fiscalYearStart=2026-01-01", token, DemoId))["accounts"]));
        Assert.Single(Arr(Obj(Obj(await OkAsync(host, RecordPath, token, DemoId))["values"])["filings"]));
        using (var download = await GetAsync(host, DownloadPath, token, DemoId))
        {
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        }

        string?[] adminMay = [.. Arr(Obj(await OkAsync(host, ReadPaths.MyCommands, admin, DemoId))["commands"]).Select(c => (string?)c)];
        string?[] accountantMay = [.. Arr(Obj(await OkAsync(host, ReadPaths.MyCommands, token, DemoId))["commands"]).Select(c => (string?)c)];
        Assert.Contains("annual-report.record-filing", adminMay);
        Assert.DoesNotContain("annual-report.record-filing", accountantMay);

        foreach (var path in new[] { "/commands/annual-report.record-filing", "/commands/annual-report.record-filing/simulate" })
        {
            using var response = await host.PostCommandAsync(path, token, DemoId, Body(hash).ToJsonString());
            var error = await ErrorAsync(response, HttpStatusCode.Forbidden);
            Assert.Equal((AccessErrorCodes.MissingScope, FilingScope), (error.Code, error.Rule));
        }

        Assert.Single(await KernelOf(host).ReadStreamAsync(new TenantId(DevTenant.TenantId), AnnualReportStreams.Year(new CompanyId(Demo), "T-AR", new DateOnly(2026, 1, 1)), Ct));
    }
}
