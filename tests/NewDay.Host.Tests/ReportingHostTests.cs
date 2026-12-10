using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Reporting;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>Spec docs/specs/slice-4/reporting.md R80: the reporting scopes. No Docker.</summary>
public sealed class ReportingScopeTests
{
    [Fact]
    public void R80_define_report_needs_reporting_admin() =>
        Assert.Equal("reporting.admin", ScopeCatalog.Default.ScopeFor("reporting.define-report"));

    [Fact]
    public void R80_both_scopes_are_declared_and_reading_reports_has_its_own()
    {
        Assert.Contains(ScopeCatalog.Default.Scopes, s => s.Name == "reporting.admin");
        var read = Assert.Single(ScopeCatalog.Default.Scopes, s => s.Name == "reporting.read");
        Assert.Equal(["reporting.read"], read.Commands);
        Assert.Equal("reporting.read", ScopeCatalog.Default.ScopeFor("reporting.read"));
        Assert.False(string.IsNullOrWhiteSpace(read.Description));
    }
}

/// <summary>
/// Spec docs/specs/slice-4/reporting.md R81–R86: reports over REST on the real host with the PostgreSQL kernel and the
/// token service: the run route, the read scope, every report route, the dimension parameter and bad input as 400.
/// Needs Docker.
/// </summary>
public sealed class ReportingEndpointTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string ReaderScopes = AccountantScopes + " reporting.read";

    private const string November = "from=2026-11-01&to=2026-11-30";

    private static readonly Guid Acme = new("00000000-0000-4000-8000-00000000c0c1");

    private static IModule[] Modules() =>
        [.. SalesModules(), new PurchasingModule(), new PurchasePaymentsModule(), new PaymentsModule(), new ReportingModule()];

    private sealed record Started(IdentityTestHost Host, string Reader, string NoRead) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    /// <summary>The demo company with Acme and SI-1 (434.00, 5 Nov); the accountant signed in with and without reporting.read.</summary>
    private async Task<Started> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(kernel, Demo, Customer(Acme, "Acme OÜ", "10000001"), V1Invoice(Acme));
        var reader = await host.SignInWebAsync(DevTenant.Accountant, ReaderScopes);
        Assert.Contains("reporting.read", reader.Scopes); // R86: the Bookkeeping permission set grants it
        var noRead = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        return new Started(host, reader.RequireAccessToken(), noRead);
    }

    private static async Task<HttpResponseMessage> PostAsync(IdentityTestHost host, string path, string body, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    private static string PreviewBody(ReportParameters parameters) =>
        JsonSerializer.Serialize(
            new
            {
                definition = new DefineReport(
                    Guid.NewGuid(),
                    "AR",
                    "Receivables",
                    [new ReportRowDefinition("AR", "Receivables", ReportRowType.Accounts, Accounts: EstonianAccounts.Receivables)],
                    [new ReportColumnDefinition("B", "Balance", ReportColumnType.Balance)]),
                parameters,
            },
            ContractJson.Options);

    private static JsonObject CellOf(JsonNode report, string row, string column)
    {
        var rows = Assert.IsType<JsonArray>(report["rows"]);
        var found = Assert.Single(rows, r => (string?)r?["code"] == row);
        return Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(found!["cells"]), c => (string?)c?["column"] == column));
    }

    [Fact]
    public async Task R81_saved_and_standard_reports_run_at_reports_run_code()
    {
        await using var started = await StartAsync();
        var host = started.Host;

        var tb = await OkAsync(host, "/reports/run/TB?" + November, started.Reader, DemoId);

        Assert.Equal("TB", (string?)tb["code"]);
        Assert.Equal("EUR", (string?)tb["currency"]);
        Assert.Equal(434.00m, (decimal?)CellOf(tb, "ACCOUNTS:" + EstonianAccounts.Receivables, "CLOSING")["amount"]);
        Assert.Equal(-350.00m, (decimal?)CellOf(tb, "ACCOUNTS:" + EstonianAccounts.Revenue, "NET")["amount"]);
        Assert.NotNull((string?)tb["knownAt"]); // R45: the read instant is stated
    }

    [Fact]
    public async Task R82_without_a_token_401_an_unknown_report_404_and_without_reporting_read_403_on_every_route()
    {
        await using var started = await StartAsync();
        var host = started.Host;

        using (var anonymous = await GetAsync(host, "/reports/run/TB?" + November, null, DemoId))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }

        Assert.Equal(ReportingErrors.NotFound, (await RefusedAsync(host, "/reports/run/NOPE?" + November, started.Reader, DemoId, HttpStatusCode.NotFound)).Code);

        foreach (var path in new[] { "/reports/run/TB?" + November, "/reports/gl-detail?" + November, "/reports/aged/receivables?asOf=2026-11-30" })
        {
            var error = await RefusedAsync(host, path, started.NoRead, DemoId, HttpStatusCode.Forbidden);
            Assert.Equal((AccessErrorCodes.MissingScope, "reporting.read"), (error.Code, error.Rule));
        }

        var tb = await OkAsync(host, "/reports/run/TB?" + November, started.Reader, DemoId);
        var explainBody = new JsonObject { ["query"] = CellOf(tb, "ACCOUNTS:" + EstonianAccounts.Receivables, "CLOSING")["query"]!.DeepClone(), ["maxLines"] = 10 }.ToJsonString();
        foreach (var (path, body) in new[]
        {
            ("/reports/preview", PreviewBody(new ReportParameters(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)))),
            ("/reports/explain", explainBody),
        })
        {
            using var refused = await PostAsync(host, path, body, started.NoRead);
            var error = await ErrorAsync(refused, HttpStatusCode.Forbidden);
            Assert.Equal((AccessErrorCodes.MissingScope, "reporting.read"), (error.Code, error.Rule));
        }
    }

    [Fact]
    public async Task R83_preview_explain_gl_detail_aged_known_at_and_dimension_over_rest()
    {
        await using var started = await StartAsync();
        var host = started.Host;

        var before = await OkAsync(host, "/reports/run/TB?" + November + "&knownAt=2000-01-01T00:00:00Z", started.Reader, DemoId);
        Assert.DoesNotContain(Assert.IsType<JsonArray>(before["rows"]), r => (string?)r?["code"] == "ACCOUNTS:" + EstonianAccounts.Receivables);
        Assert.Equal(0, (long?)before["journalPosition"]);

        using (var preview = await PostAsync(host, "/reports/preview", PreviewBody(new ReportParameters(null, new DateOnly(2026, 11, 30))), started.Reader))
        {
            var body = await OkBodyAsync(preview, "POST /reports/preview");
            Assert.Equal(434.00m, (decimal?)CellOf(body, "AR", "B")["amount"]);
            Assert.Equal(0, (long?)body["definitionVersion"]);
        }

        var tb = await OkAsync(host, "/reports/run/TB?" + November, started.Reader, DemoId);
        var query = CellOf(tb, "ACCOUNTS:" + EstonianAccounts.Revenue, "NET")["query"]!.DeepClone();
        using (var explain = await PostAsync(host, "/reports/explain", new JsonObject { ["query"] = query, ["maxLines"] = 10 }.ToJsonString(), started.Reader))
        {
            var body = await OkBodyAsync(explain, "POST /reports/explain");
            Assert.Equal(-350.00m, (decimal?)body["amount"]);
            // Slice 1 V1: SI-1 posts revenue as one line, 3000 credit 350.00 (lines group by account and dimensions).
            var line = Assert.Single(Assert.IsType<JsonArray>(body["lines"]))!;
            Assert.Equal((-350.00m, "SI-1"), ((decimal?)line["amount"], (string?)line["documentNo"]));
        }

        var detail = await OkAsync(host, "/reports/gl-detail?" + November + "&accounts=" + EstonianAccounts.Receivables + "&limit=10", started.Reader, DemoId);
        var account = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(detail["accounts"])));
        Assert.Equal((EstonianAccounts.Receivables, 434.00m), ((string?)account["account"], (decimal?)account["closing"]));
        Assert.Equal("SI-1", (string?)Assert.Single(Assert.IsType<JsonArray>(account["lines"]))!["documentNo"]);

        var aged = await OkAsync(host, "/reports/aged/receivables?asOf=2026-11-30&buckets=15,45", started.Reader, DemoId);
        Assert.Equal(434.00m, (decimal?)aged["total"]);
        Assert.Equal(["not-due", "1-15", "16-45", "over-45"], Assert.IsType<JsonArray>(aged["buckets"]).Select(b => (string?)b!["code"]));

        // The dimension parameter is read (an unknown dimension is named), on runs and on the G/L detail alike.
        var unknown = await RefusedAsync(host, "/reports/run/TB?" + November + "&dimension=NOPE:X", started.Reader, DemoId, HttpStatusCode.BadRequest);
        Assert.Equal((ReportingErrors.DimensionNotFound, "dimensions[0].dimension"), (unknown.Code, unknown.Field));
        var second = await RefusedAsync(host, "/reports/gl-detail?" + November + "&dimension=NOPE:X", started.Reader, DemoId, HttpStatusCode.BadRequest);
        Assert.Equal(ReportingErrors.DimensionNotFound, second.Code);
    }

    [Fact]
    public async Task R84_bad_input_is_400_never_500()
    {
        await using var started = await StartAsync();
        var host = started.Host;

        var early = await RefusedAsync(host, "/reports/run/TB?from=0001-01-01&to=2026-11-30", started.Reader, DemoId, HttpStatusCode.BadRequest);
        Assert.Equal((ReportingErrors.PeriodInvalid, "from"), (early.Code, early.Field));

        var huge = await RefusedAsync(host, "/reports/aged/receivables?asOf=2026-11-30&buckets=30," + int.MaxValue, started.Reader, DemoId, HttpStatusCode.BadRequest);
        Assert.Equal((ReportingErrors.BucketsInvalid, "buckets"), (huge.Code, huge.Field));

        var now = Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        var recent = await RefusedAsync(host, "/reports/run/TB?" + November + "&knownAt=" + now, started.Reader, DemoId, HttpStatusCode.BadRequest);
        Assert.Equal((ReportingErrors.KnownAtTooRecent, "knownAt"), (recent.Code, recent.Field));

        var withNull = JsonNode.Parse(PreviewBody(new ReportParameters(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30))))!;
        withNull["parameters"]!["dimensions"] = new JsonArray((JsonNode?)null);
        using var nullDimension = await PostAsync(host, "/reports/preview", withNull.ToJsonString(), started.Reader);
        var error = await ErrorAsync(nullDimension, HttpStatusCode.BadRequest);
        Assert.False(string.IsNullOrEmpty(error.Code));
    }
}
