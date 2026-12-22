using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec <c>docs/specs/vat-treatment-person-only.md</c> T72 end to end, on the real host with identity and the PostgreSQL
/// kernel: Claude, connected over MCP as the accountant's agent, cannot change customer C's VAT treatment, but may
/// propose it; the accountant signed in to the web app (a person) accepts it. The actor kind comes from the token,
/// never from the request. Needs Docker.
/// </summary>
public sealed class VatTreatmentMcpTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AgentScopes = "openid customer.write sales.post";

    private const string WebScopes = "openid customer.write sales.post";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");

    private static readonly CommandContext Seed = new(
        new TenantId(DevTenant.TenantId),
        new CompanyId(DevTenant.DemoCompanyId),
        new Actor("seed", ActorKind.System));

    /// <summary>The demo admin, a person: creates customer C so it has a treatment in effect.</summary>
    private static readonly CommandContext Admin = Seed with { Actor = new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person) };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task T72_the_mcp_agent_cannot_change_a_customers_treatment_but_may_propose_it_and_the_signed_in_accountant_accepts()
    {
        var (host, kernel) = await StartSeededAsync();
        await using (host)
        {
            var agent = await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes);
            await using var mcp = await ConnectMcpAsync(host, agent.RequireAccessToken());

            var refused = await CallAsync(mcp, "customer_update", new JsonObject
            {
                ["commandId"] = Guid.NewGuid(),
                ["customerId"] = CustomerC,
                ["vatTreatment"] = "non-eu",
            });

            var body = Structured(refused);
            Assert.True(refused.IsError == true, $"The agent's change must be refused; got {Text(refused)}");
            Assert.NotEqual(true, body["committed"]?.GetValue<bool>());
            var error = Assert.Single(Errors(body), e => e?["code"]?.GetValue<string>() == SalesErrors.CustomerVatTreatmentNeedsPerson);
            Assert.Equal("vatTreatment", error?["field"]?.GetValue<string>());
            Assert.Equal((1L, (PartyVatTreatment?)PartyVatTreatment.Domestic, (PartyVatTreatment?)null), Treatment(await CustomerAsync(kernel)));

            var proposed = await CallAsync(mcp, "customer_propose_vat_treatment", new JsonObject
            {
                ["commandId"] = Guid.NewGuid(),
                ["customerId"] = CustomerC,
                ["vatTreatment"] = "non-eu",
            });
            Assert.False(proposed.IsError == true, $"The agent may propose; got {Text(proposed)}");
            Assert.Equal((2L, (PartyVatTreatment?)PartyVatTreatment.Domestic, (PartyVatTreatment?)PartyVatTreatment.NonEu), Treatment(await CustomerAsync(kernel)));

            var agentAccept = await CallAsync(mcp, "customer_accept_vat_treatment", new JsonObject
            {
                ["commandId"] = Guid.NewGuid(),
                ["customerId"] = CustomerC,
                ["expectedVersion"] = 2,
            });
            Assert.True(agentAccept.IsError == true, $"The agent's acceptance must be refused; got {Text(agentAccept)}");
            Assert.Contains(Errors(Structured(agentAccept)), e => e?["code"]?.GetValue<string>() == SalesErrors.CustomerVatTreatmentNeedsPerson);

            var person = (await host.SignInWebAsync(DevTenant.Accountant, WebScopes)).RequireAccessToken();
            var accepted = await ReadSurface.PostCommandAsync(
                host,
                person,
                "customer.accept-vat-treatment",
                new JsonObject { ["commandId"] = Guid.NewGuid(), ["customerId"] = CustomerC, ["expectedVersion"] = 2 },
                DevTenant.DemoCompanyId.ToString("D"));

            Assert.True(accepted.Committed);
            Assert.Equal((3L, (PartyVatTreatment?)PartyVatTreatment.NonEu, (PartyVatTreatment?)null), Treatment(await CustomerAsync(kernel)));
        }
    }

    private static (long Version, PartyVatTreatment? Treatment, PartyVatTreatment? Pending) Treatment(CustomerState state) =>
        (state.Version, state.VatTreatment, state.PendingVatTreatment);

    private static async Task<CustomerState> CustomerAsync(PostgresKernel kernel)
    {
        var versions = await kernel.ReadRecordVersionsAsync(new TenantId(DevTenant.TenantId), SalesStreams.Customer(new CompanyId(DevTenant.DemoCompanyId), CustomerC), Ct);
        return Assert.IsType<CustomerState>(versions.OrderBy(v => v.Version).Last().State);
    }

    /// <summary>The host on a fresh database with the demo company (pack applied, 2026 open) and customer C created by a person.</summary>
    private async Task<(IdentityTestHost Host, PostgresKernel Kernel)> StartSeededAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: [new FinanceModule(), new SalesModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        try
        {
            var kernel = Assert.IsType<PostgresKernel>(host.App.Services.GetRequiredService<IKernel>());
            var demo = await kernel.ExecuteAsync(Seed, EstonianDemoCompany.Plan(DevTenant.DemoCompanyId, 2026), Ct);
            Assert.True(demo.Committed && demo.Succeeded, "Test setup: the demo company must be seeded; got " + KernelJson.Canonical(demo.Errors));
            var customer = await kernel.ExecuteAsync(
                Admin, CommandPlan.Of(new NewDay.Modules.Sales.CreateCustomer(Guid.NewGuid(), CustomerC, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", VatTreatment: PartyVatTreatment.Domestic)), Ct);
            Assert.True(customer.Committed && customer.Succeeded, "Test setup: customer C must be created; got " + KernelJson.Canonical(customer.Errors));
            return (host, kernel);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task<McpClient> ConnectMcpAsync(IdentityTestHost host, string accessToken)
    {
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath),
                TransportMode = HttpTransportMode.StreamableHttp,
            },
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

    private static async Task<CallToolResult> CallAsync(McpClient mcp, string tool, JsonObject arguments)
    {
        // The MCP caller is an agent, and an agent always gives a reason (#368); explain takes none.
        if (tool != "explain" && !arguments.ContainsKey("provenance"))
        {
            arguments = ReadSurface.Because((JsonObject)arguments.DeepClone());
        }

        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
        {
            args[name] = JsonSerializer.SerializeToElement(value);
        }

        return await mcp.CallToolAsync(tool, args, null, null, Ct);
    }

    private static JsonObject Structured(CallToolResult result) =>
        JsonSerializer.SerializeToNode(result.StructuredContent) as JsonObject
        ?? throw new InvalidOperationException($"The tool result has no structured content: {Text(result)}");

    private static JsonArray Errors(JsonObject body) => body["errors"] as JsonArray ?? [];

    private static string Text(CallToolResult result) =>
        string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));
}
