using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.TestHost;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Reporting;
using NewDay.Modules.TaxReturns;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/home-key-figures.md HK42–HK44 (#403): on the real host with the PostgreSQL kernel and the token service,
/// <c>GET /home/key-figures</c> answers every member (the route operation <c>home.read</c> is a member read), leaves
/// out every financial section (cash included) for a caller without <c>reporting.read</c> instead of refusing, refuses a person without
/// a membership, and the agent's <c>get_key_figures</c> tool answers what the route answers. Needs Docker.
/// </summary>
public sealed class HomeKeyFiguresHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string ReaderScopes = AccountantScopes + " reporting.read";

    private const string AsOf = "2026-11-30";

    private static readonly Guid Acme = new("00000000-0000-4000-8000-00000000c0c1");

    private static readonly string[] ReportingSections = ["cash", "receivables", "payables", "balanceSheet", "profitAndLoss", "vat"];

    private static IModule[] Modules() =>
    [
        .. SalesModules(), new PurchasingModule(), new PurchasePaymentsModule(), new PaymentsModule(), new BankModule(),
        new TaxReturnsModule(), new ReportingModule(), new HomeModule(),
    ];

    /// <summary>The demo company with Acme and SI-1 (434.00, 5 Nov), as the reporting host tests seed it.</summary>
    private async Task<IdentityTestHost> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, Customer(Acme, "Acme OÜ", "10000001"), V1Invoice(Acme));
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    [Fact]
    public async Task HK42_every_member_gets_a_home_page_and_without_reporting_read_only_work()
    {
        // [SCENARIO] HK42: the accountant with reporting.read gets every section; the same person without it gets work
        // only, every financial section (cash included, open question 2) null, never 403. Both see home.read in /me/commands.
        await using var host = await StartAsync();
        var reader = (await host.SignInWebAsync(DevTenant.Accountant, ReaderScopes)).RequireAccessToken();
        var narrow = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        var full = await OkAsync(host, "/home/key-figures?asOf=" + AsOf, reader, DemoId);
        var partial = await OkAsync(host, "/home/key-figures?asOf=" + AsOf, narrow, DemoId);

        Assert.Equal(AsOf, (string?)full["asOf"]);
        Assert.Equal(434.00m, (decimal?)full["receivables"]?["open"]);
        foreach (var section in ReportingSections)
        {
            Assert.NotNull(full[section]);
            Assert.True(partial.AsObject().ContainsKey(section), $"{section} is a member of the answer (null when not permitted).");
            Assert.Null(partial[section]);
        }

        Assert.IsType<JsonArray>(partial["work"]);
        Assert.Equal(AsOf, (string?)partial["asOf"]);

        foreach (var token in new[] { reader, narrow })
        {
            var commands = Assert.IsType<JsonArray>((await OkAsync(host, ReadPaths.MyCommands, token, DemoId))["commands"]).Select(c => (string?)c).ToArray();
            Assert.Contains(KeyFiguresService.Operation, commands);
        }
    }

    [Fact]
    public async Task HK42_without_a_date_the_figures_are_as_of_the_company_s_today()
    {
        await using var host = await StartAsync();
        var reader = (await host.SignInWebAsync(DevTenant.Accountant, ReaderScopes)).RequireAccessToken();

        var figures = await OkAsync(host, "/home/key-figures", reader, DemoId);

        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", (string?)figures["asOf"] ?? string.Empty);
        Assert.Equal("EUR", (string?)figures["currency"]);
    }

    [Fact]
    public async Task HK25_over_REST_a_date_before_1900_is_400_on_asOf()
    {
        await using var host = await StartAsync();
        var reader = (await host.SignInWebAsync(DevTenant.Accountant, ReaderScopes)).RequireAccessToken();

        var error = await RefusedAsync(host, "/home/key-figures?asOf=1899-12-31", reader, DemoId, HttpStatusCode.BadRequest);

        Assert.Equal(("report.period-invalid", "asOf"), (error.Code, error.Field));
    }

    [Fact]
    public async Task HK43_a_person_without_a_membership_is_refused()
    {
        // [SCENARIO] HK43: the accountant's membership suspended → 403 auth.no-membership (a member read is still a read
        // of the company).
        await using var host = await StartAsync();
        var token = (await host.SignInWebAsync(DevTenant.Accountant, ReaderScopes)).RequireAccessToken();
        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<MembershipRecord> all = db.Memberships;
            foreach (var membership in await all.Where(m => m.TenantId == DevTenant.TenantId && m.PersonId == DevTenant.AccountantPersonId).ToListAsync(Ct))
            {
                membership.Status = MembershipStatus.Suspended;
            }
        });

        var error = await RefusedAsync(host, "/home/key-figures", token, DemoId, HttpStatusCode.Forbidden);

        Assert.Equal(AccessErrorCodes.NoMembership, error.Code);
    }

    [Fact]
    public async Task HK44_the_agent_s_get_key_figures_tool_answers_what_the_route_answers()
    {
        // [SCENARIO] HK44: tools/list has get_key_figures (read-only); tools/call { asOf } equals GET ?asOf= (deep equal).
        await using var host = await StartAsync();
        var reader = (await host.SignInWebAsync(DevTenant.Accountant, ReaderScopes)).RequireAccessToken();
        var rest = await OkAsync(host, "/home/key-figures?asOf=" + AsOf, reader, DemoId);

        var agentToken = (await host.SignInMcpAsync(DevTenant.Accountant, ReaderScopes)).RequireAccessToken();
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", agentToken);
        await using var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        await using var mcp = await McpClient.CreateAsync(transport, McpTestOptions.Client(), null, Ct);

        var tool = Assert.Single((await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools, t => t.Name == "get_key_figures");
        Assert.True(tool.Annotations?.ReadOnlyHint, "get_key_figures only reads.");

        var result = await mcp.CallToolAsync("get_key_figures", new Dictionary<string, object?>(StringComparer.Ordinal) { ["asOf"] = JsonSerializer.SerializeToElement(AsOf) }, null, null, Ct);
        Assert.False(result.IsError == true, "get_key_figures must answer.");
        var structured = JsonSerializer.SerializeToNode(result.StructuredContent);
        Assert.True(JsonNode.DeepEquals(rest, structured), $"The tool must answer what the route answers.{Environment.NewLine}REST: {rest.ToJsonString()}{Environment.NewLine}MCP:  {structured?.ToJsonString()}");
    }
}
