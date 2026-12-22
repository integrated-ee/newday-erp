using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/year-end-close.md YE29 and YE30 (#71, increment B) over REST and MCP on the real host with identity and the
/// PostgreSQL kernel (needs Docker): <c>year-end.close</c> by an accountant whose token lacks <c>setup.admin</c> is refused
/// 403 <c>auth.missing-scope</c> (rule <c>setup.admin</c>); <c>year-end.reverse-closing</c> is <c>[InternalCommand]</c>, so REST
/// refuses it 403 <c>auth.internal-command</c> even for the admin, on commit and on simulate, MCP refuses the call, nothing
/// is recorded, and the MCP tool list offers the three person-facing year-end tools but not it. The agent half of YE29
/// (<c>year-end.person-only</c>) and the in-process half of YE30 (<c>year-end.nothing-to-reverse</c>) are in
/// NewDay.Modules.Ledger.Tests (YearEndRefusalTests).
/// </summary>
public sealed class YearEndHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminScopes = "openid setup.admin customer.write sales.post purchase.post payment.post";

    /// <summary>The accountant's token without setup.admin (role Accountant, Bookkeeping).</summary>
    private const string AccountantScopes = "openid customer.write sales.post purchase.post payment.post";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IModule[] Modules() =>
        [new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new LedgerModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    private async Task<IdentityTestHost> StartAsync() =>
        await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());

    private static JsonObject Year(Guid commandId) => new() { ["commandId"] = commandId, ["start"] = "2026-01-01" };

    [Fact]
    public async Task YE29_REST_refuses_year_end_close_by_an_accountant_without_setup_admin_as_missing_scope()
    {
        // [SCENARIO] YE29 (REST half)
        await using var host = await StartAsync();
        var signIn = await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes);
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, signIn.Scopes);
        var accountant = signIn.RequireAccessToken();

        var ids = new List<Guid>();
        foreach (var path in new[] { "/commands/year-end.close", "/commands/year-end.close/simulate" })
        {
            var id = Guid.NewGuid();
            ids.Add(id);
            using var response = await host.PostCommandAsync(path, accountant, companyHeader: ReadSurface.DemoId, body: Year(id).ToJsonString());
            var error = await EntraHost.ErrorAsync(response, HttpStatusCode.Forbidden);
            Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.SetupAdmin), (error.Code, error.Rule));
            Assert.Equal("year-end.close", error.Args?["command"]);
        }

        var history = Assert.IsAssignableFrom<IKernelHistory>(host.App.Services.GetRequiredService<IKernel>());
        Assert.Empty(await history.FindAuditAsync(new TenantId(DevTenant.TenantId), ids, Ct));
    }

    [Fact]
    public async Task YE30_REST_refuses_year_end_reverse_closing_as_internal_on_commit_and_simulate_even_for_an_admin()
    {
        // [SCENARIO] YE30 (REST half)
        await using var host = await StartAsync();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();

        var ids = new List<Guid>();
        foreach (var path in new[] { "/commands/year-end.reverse-closing", "/commands/year-end.reverse-closing/simulate" })
        {
            var id = Guid.NewGuid();
            ids.Add(id);
            using var response = await host.PostCommandAsync(path, admin, companyHeader: ReadSurface.DemoId, body: Year(id).ToJsonString());
            var error = await EntraHost.ErrorAsync(response, HttpStatusCode.Forbidden);
            Assert.Equal((AccessErrorCodes.InternalCommand, "internal-command"), (error.Code, error.Rule));
        }

        // The person-facing year-end commands are not refused as internal: the check has teeth.
        using (var close = await host.PostCommandAsync("/commands/year-end.close/simulate", admin, companyHeader: ReadSurface.DemoId, body: Year(Guid.NewGuid()).ToJsonString()))
        {
            var body = await close.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(AccessErrorCodes.InternalCommand, body, StringComparison.Ordinal);
            Assert.DoesNotContain(AccessErrorCodes.MissingScope, body, StringComparison.Ordinal);
            Assert.DoesNotContain(KernelErrorCodes.UnknownCommand, body, StringComparison.Ordinal);
        }

        var history = Assert.IsAssignableFrom<IKernelHistory>(host.App.Services.GetRequiredService<IKernel>());
        Assert.Empty(await history.FindAuditAsync(new TenantId(DevTenant.TenantId), ids, Ct));
    }

    [Fact]
    public async Task YE30_the_MCP_tool_list_offers_close_reopen_and_hard_close_but_not_reverse_closing()
    {
        // [SCENARIO] YE30 (MCP list), section 9
        await using var host = await StartAsync();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();

        await using var mcp = await ConnectMcpAsync(host, admin);
        var tools = (await mcp.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).ToArray();

        Assert.Contains("year_end_close", tools);
        Assert.Contains("year_end_reopen", tools);
        Assert.Contains("year_end_hard_close", tools);
        Assert.DoesNotContain("year_end_reverse_closing", tools);
    }

    [Fact]
    public async Task YE30_calling_reverse_closing_over_MCP_is_refused_as_internal_and_records_nothing()
    {
        // [SCENARIO] YE30 (MCP call)
        await using var host = await StartAsync();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await using var mcp = await ConnectMcpAsync(host, admin);
        var id = Guid.NewGuid();
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["commandId"] = JsonSerializer.SerializeToElement(id),
            ["start"] = JsonSerializer.SerializeToElement("2026-01-01"),
        };

        CallToolResult result;
        try
        {
            result = await mcp.CallToolAsync("year_end_reverse_closing", arguments, null, null, Ct);
        }
        catch (McpException e)
        {
            // A protocol error instead of an error result must still name the internal-command refusal.
            Assert.Contains(AccessErrorCodes.InternalCommand, e.Message, StringComparison.Ordinal);
            return;
        }

        var text = string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));
        Assert.True(result.IsError == true, $"year_end_reverse_closing must be refused; got {text}");
        var codes = (JsonSerializer.SerializeToNode(result.StructuredContent)?["errors"] as JsonArray ?? []).Select(e => (string?)e?["code"]).ToArray();
        Assert.True(codes.Contains(AccessErrorCodes.InternalCommand), $"Expected {AccessErrorCodes.InternalCommand}; got [{string.Join(", ", codes)}] {text}");
        var history = Assert.IsAssignableFrom<IKernelHistory>(host.App.Services.GetRequiredService<IKernel>());
        Assert.Empty(await history.FindAuditAsync(new TenantId(DevTenant.TenantId), [id], Ct));
    }

    private static async Task<McpClient> ConnectMcpAsync(IdentityTestHost host, string accessToken)
    {
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        http.DefaultRequestHeaders.TryAddWithoutValidation(IdentityPaths.CompanyHeader, ReadSurface.DemoId);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        try
        {
            return await McpClient.CreateAsync(transport, McpTestOptions.Client(), null, Ct);
        }
        catch
        {
            await transport.DisposeAsync();
            throw;
        }
    }
}
