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
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/internal-commands.md</c> IC4 and IC5 (#280) on the real host with identity and the PostgreSQL
/// kernel: the worker commands of the documents and tax returns modules are internal, so REST refuses them with
/// <c>auth.internal-command</c> even for the admin (role Everything, every scope), on commit and on simulate, records
/// nothing, and the MCP tool list does not offer them. Needs Docker.
/// </summary>
public sealed class InternalCommandHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminScopes = "openid setup.admin customer.write sales.post purchase.post documents.admin documents.write vat.file";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IModule[] Modules() =>
        [new FinanceModule(), new SalesModule(), new PurchasingModule(), new TaxReturnsModule(), new DocumentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    /// <summary>Payloads a forger would send: well-formed, so only the internal-command rule can refuse them.</summary>
    private static (string Name, JsonObject Body)[] WorkerCommands() =>
    [
        ("documents.record-rendering", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["documentType"] = "sales-invoice",
            ["documentNo"] = "SI-1",
            ["template"] = new JsonObject { ["source"] = "System", ["code"] = "x", ["version"] = 1, ["language"] = "en" },
            ["contractVersion"] = "1.0.0",
            ["rendererVersion"] = "forged",
            ["sha256"] = new string('a', 64),
            ["length"] = 10,
            ["renderedAt"] = "2026-11-05T10:00:00Z",
            ["htmlSha256"] = new string('b', 64),
        }),
        ("documents.record-render-failure", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["documentType"] = "sales-invoice",
            ["documentNo"] = "SI-1",
            ["code"] = "template.limit-exceeded",
            ["message"] = "forged",
            ["fromPosting"] = true,
        }),
        ("vat.record-filing-result", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["returnCode"] = "KMD",
            ["periodStart"] = "2026-11-01",
            ["filingNo"] = 1,
            ["outcome"] = "accepted",
            ["reference"] = "FORGED-1",
        }),
    ];

    private async Task<IdentityTestHost> StartAsync() =>
        await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());

    [Fact]
    public async Task IC4_REST_refuses_each_worker_command_as_internal_on_commit_and_simulate_even_for_an_admin()
    {
        await using var host = await StartAsync();
        var signIn = await host.SignInWebAsync(DevTenant.Admin, AdminScopes);
        Assert.Contains(NewDayScopes.VatFile, signIn.Scopes);
        Assert.Contains(NewDayScopes.DocumentsWrite, signIn.Scopes);
        var admin = signIn.RequireAccessToken();

        var refusals = new List<string>();
        var commandIds = new List<Guid>();
        foreach (var (name, body) in WorkerCommands())
        {
            commandIds.Add(body["commandId"]!.GetValue<Guid>());
            foreach (var path in new[] { "/commands/" + name, "/commands/" + name + "/simulate" })
            {
                using var response = await host.PostCommandAsync(path, admin, companyHeader: ReadSurface.DemoId, body: body.ToJsonString());
                var error = await EntraHost.ErrorAsync(response, HttpStatusCode.Forbidden);
                if ((error.Code, error.Rule) != (AccessErrorCodes.InternalCommand, "internal-command"))
                {
                    refusals.Add($"{path}: {error.Code} (rule {error.Rule})");
                }
            }
        }

        Assert.True(refusals.Count == 0, "Expected 403 auth.internal-command (rule internal-command); got " + string.Join("; ", refusals));

        // Nothing was recorded under any of the forged command ids.
        var history = Assert.IsAssignableFrom<IKernelHistory>(host.App.Services.GetRequiredService<IKernel>());
        Assert.Empty(await history.FindAuditAsync(new TenantId(DevTenant.TenantId), commandIds, Ct));
    }

    [Fact]
    public async Task IC5_the_MCP_tool_list_offers_the_public_documents_and_vat_commands_but_no_worker_command()
    {
        await using var host = await StartAsync();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();

        await using var mcp = await ConnectMcpAsync(host, admin);
        var tools = (await mcp.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).ToArray();

        Assert.Contains("documents_request_render", tools);
        Assert.Contains("vat_file_return", tools);
        Assert.DoesNotContain("documents_record_rendering", tools);
        Assert.DoesNotContain("documents_record_render_failure", tools);
        Assert.DoesNotContain("vat_record_filing_result", tools);
    }

    [Fact]
    public async Task IC24_a_plan_with_an_internal_step_is_refused_as_internal_and_no_step_runs()
    {
        await using var host = await StartAsync();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var request = Guid.NewGuid();
        var (_, rendering) = WorkerCommands()[0];
        var plan = new JsonObject
        {
            ["steps"] = new JsonArray(
                new JsonObject
                {
                    ["command"] = "documents.request-render",
                    ["input"] = new JsonObject { ["commandId"] = request, ["documentType"] = "sales-invoice", ["documentNo"] = "SI-1", ["reason"] = "again" },
                },
                new JsonObject { ["command"] = "documents.record-rendering", ["input"] = rendering }),
        };

        using var response = await host.PostCommandAsync("/plans", admin, companyHeader: ReadSurface.DemoId, body: plan.ToJsonString());

        var error = await EntraHost.ErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal((AccessErrorCodes.InternalCommand, "internal-command"), (error.Code, error.Rule));
        var history = Assert.IsAssignableFrom<IKernelHistory>(host.App.Services.GetRequiredService<IKernel>());
        Assert.Empty(await history.FindAuditAsync(new TenantId(DevTenant.TenantId), [request, rendering["commandId"]!.GetValue<Guid>()], Ct));
    }

    [Fact]
    public async Task IC25_calling_an_internal_tool_over_MCP_is_refused_as_internal_and_records_nothing()
    {
        await using var host = await StartAsync();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var (_, rendering) = WorkerCommands()[0];
        await using var mcp = await ConnectMcpAsync(host, admin);

        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in rendering)
        {
            arguments[name] = JsonSerializer.SerializeToElement(value);
        }

        CallToolResult result;
        try
        {
            result = await mcp.CallToolAsync("documents_record_rendering", arguments, null, null, Ct);
        }
        catch (McpException e)
        {
            // A protocol error instead of an error result must still name the internal-command refusal.
            Assert.Contains(AccessErrorCodes.InternalCommand, e.Message, StringComparison.Ordinal);
            return;
        }

        var text = string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));
        Assert.True(result.IsError == true, $"documents_record_rendering must be refused; got {text}");
        var codes = (JsonSerializer.SerializeToNode(result.StructuredContent)?["errors"] as JsonArray ?? []).Select(e => (string?)e?["code"]).ToArray();
        Assert.True(codes.Contains(AccessErrorCodes.InternalCommand), $"Expected {AccessErrorCodes.InternalCommand}; got [{string.Join(", ", codes)}] {text}");
        var history = Assert.IsAssignableFrom<IKernelHistory>(host.App.Services.GetRequiredService<IKernel>());
        Assert.Empty(await history.FindAuditAsync(new TenantId(DevTenant.TenantId), [rendering["commandId"]!.GetValue<Guid>()], Ct));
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
