using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Localization.EE.Tests.AnnualReports.EeAnnualReportKit;

namespace NewDay.Localization.EE.Tests.AnnualReports;

/// <summary>
/// The file route (docs/specs/annual-report.md section 6) on the real host (TestServer) with the in-memory kernel: the file
/// of the read with the test values (EE12) and as shipped (EE19); no file for books in another currency (EE17).
/// </summary>
public sealed class EeAnnualReportRouteTests
{
    private const string FilePath = "/annual-reports/EE-ANNUAL/2026-01-01/file?on=2027-03-15";

    private static async Task<WebApplication> StartAsync(bool asShipped, Func<CommandContext, InMemoryKernel>? books = null)
    {
        var context = TestContexts.Default with { Tenant = DevelopmentCallerContext.Tenant, Company = DevelopmentCallerContext.Company };
        var kernel = books?.Invoke(context) ?? Givens(asShipped: asShipped, context: context);
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], ModulesWith(asShipped ? null : TestPortal));
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    [Fact]
    public async Task EE19_as_shipped_the_file_route_answers_the_file_of_the_read()
    {
        // [SCENARIO] EE19, the file route. Until E15 the shipped format refused here with 400 (EE12).
        await using var app = await StartAsync(asShipped: true);
        using var client = app.GetTestClient();
        var expected = (await Report(Givens(asShipped: true))).File;

        using var response = await client.GetAsync(new Uri(FilePath, UriKind.Relative), Ct);
        var content = new UTF8Encoding(false).GetString(await response.Content.ReadAsByteArrayAsync(Ct));

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Expected 200; got {(int)response.StatusCode}: {content}");
        Assert.Equal(expected?.Content, content);
        Assert.Contains(" scheme=\"http://xbrl.eesti.ee/estonian_commercial_register\">12345678<", content, StringComparison.Ordinal);
        Assert.Equal("aastaaruanne-12345678-2026.xbrl", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal("application/xml", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task EE12_with_the_test_values_the_file_route_answers_the_file_of_EE3()
    {
        // [SCENARIO] EE12, last sentence.
        await using var app = await StartAsync(asShipped: false);
        using var client = app.GetTestClient();
        var expected = (await Report(Givens())).File;
        Assert.NotNull(expected);

        using var response = await client.GetAsync(new Uri(FilePath, UriKind.Relative), Ct);
        var bytes = await response.Content.ReadAsByteArrayAsync(Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Expected 200; got {(int)response.StatusCode}: {Encoding.UTF8.GetString(bytes)}");
        Assert.Equal(expected.Content, new UTF8Encoding(false).GetString(bytes));
        Assert.Equal("aastaaruanne-12345678-2026.xbrl", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal("application/xml", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task EE17_the_file_route_answers_400_when_the_books_are_not_in_euros()
    {
        // [SCENARIO] EE17, the file route: the error and no byte of a file.
        await using var app = await StartAsync(asShipped: false, context => EeAnnualReportCurrencyTests.SwedishBooks(context: context));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(new Uri(FilePath, UriKind.Relative), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"Expected 400; got {(int)response.StatusCode}: {body}");
        var error = Assert.Single(Assert.IsType<JsonArray>(JsonNode.Parse(body)?["errors"], exactMatch: false));
        Assert.Equal((EeAnnualReportCurrencyTests.CurrencyNotEur, "baseCurrency", "SEK"), ((string?)error?["code"], (string?)error?["field"], (string?)error?["args"]?["currency"]));
    }
}
