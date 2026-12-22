using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/custom-fields.md</c> CF66 (decision 14, review of #36): the company overlay of
/// <c>GET /contracts</c>, <c>GET /contracts/openapi.json</c> and MCP <c>tools/list</c> shows a company's custom fields
/// only to a caller who may read that company. Company A has <c>territory</c>, company B has <c>segment</c>; the person may
/// read A only (both the read policy and the company access say so; not the development all-companies stand-ins). Naming
/// B's id answers the static contracts: no field name or label of B leaks. No Docker.
/// </summary>
public sealed class CustomFieldIsolationTests
{
    private static readonly CompanyId CompanyA = DevelopmentCallerContext.Company;

    private static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000000b2"));

    private const string Header = "X-Test-Company";

    private static AddCustomField Field(string name, string en, string et) =>
        new(Guid.NewGuid(), "customer", name, new Dictionary<string, string> { ["en"] = en, ["et"] = et }, CustomFieldType.Text);

    private static string[] CustomPaths(JsonObject metadata) =>
        [.. Arr(Arr(metadata["commands"]).Select(Obj).Single(c => Str(c["name"]) == "customer.create")["fields"])
            .Select(Obj).Select(f => Str(f["path"])).Where(p => p.StartsWith("custom.", StringComparison.Ordinal))];

    [Fact]
    public async Task CF66_naming_a_company_the_caller_cannot_read_shows_none_of_its_fields_on_any_surface()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();

        var ownMetadata = await GetAsync(client, ContractEndpoints.ContractsPath, CompanyA);
        var otherMetadata = await GetAsync(client, ContractEndpoints.ContractsPath, CompanyB);
        var otherOpenApi = await GetAsync(client, ContractEndpoints.CompanyOpenApiPath, CompanyB);

        Assert.Equal(["custom.territory"], CustomPaths(ownMetadata));
        Assert.Empty(CustomPaths(otherMetadata));
        Assert.DoesNotContain("segment", otherMetadata.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Segmendikood", otherMetadata.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("segment", otherOpenApi.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("territory", otherOpenApi.ToJsonString(), StringComparison.Ordinal);

        Assert.True(Obj(Obj(Obj(Obj(Obj(otherOpenApi["components"])["schemas"])["customer.create"])["properties"])["custom"])["properties"] is JsonObject { Count: 0 });

        var http = app.GetTestClient();
        http.DefaultRequestHeaders.Add(Header, CompanyB.Value.ToString("D"));
        await using var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        await using var mcp = await McpClient.CreateAsync(transport, McpTestClient.Options(), null, Ct);
        var listed = await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct);
        var tools = JsonSerializer.Serialize(listed.Tools.Single(t => t.Name == "customer_create").InputSchema);
        Assert.DoesNotContain("segment", tools, StringComparison.Ordinal);
        Assert.DoesNotContain("territory", tools, StringComparison.Ordinal);
    }

    private static async Task<JsonObject> GetAsync(HttpClient client, string path, CompanyId company)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(Header, company.Value.ToString("D"));
        using var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} for another company answers the static contracts (200); got {(int)response.StatusCode}: {text}");
        return Obj(JsonNode.Parse(text));
    }

    private static async Task<WebApplication> StartAsync()
    {
        var modules = global::NewDay.Server.Distribution.Modules().ToArray();
        var kernel = new InMemoryKernel(modules);
        foreach (var (company, field) in new[] { (CompanyA, Field("territory", "Territory", "Territoorium")), (CompanyB, Field("segment", "Segment code", "Segmendikood")) })
        {
            var context = new CommandContext(DevelopmentCallerContext.Tenant, company, new Actor("admin", ActorKind.Person));
            var result = kernel.Execute(context, CommandPlan.Of(field));
            Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
        }

        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICallerContext, HeaderCaller>();
        builder.Services.AddSingleton<ICompanyAccess, OnlyCompanyA>();
        builder.Services.AddSingleton<IReadAccessPolicy, ReadsOnlyCompanyA>();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    /// <summary>The person (REST) or an agent for the person (MCP), in the company the header names (else A).</summary>
    private sealed class HeaderCaller : ICallerContext
    {
        public ValueTask<Caller?> ResolveAsync(HttpContext http, ApiSurface surface, CancellationToken cancellationToken)
        {
            var company = Guid.TryParse(http.Request.Headers[Header].ToString(), out var id) ? new CompanyId(id) : CompanyA;
            var person = new Actor(DevelopmentCallerContext.PersonId, ActorKind.Person);
            var scopes = new HashSet<string>(StringComparer.Ordinal);
            return ValueTask.FromResult<Caller?>(surface == ApiSurface.Mcp
                ? new Caller(new CommandContext(DevelopmentCallerContext.Tenant, company, new Actor(DevelopmentCallerContext.AgentId, ActorKind.Agent), OnBehalfOf: person), scopes, DevelopmentCallerContext.PersonId)
                : new Caller(new CommandContext(DevelopmentCallerContext.Tenant, company, person), scopes));
        }
    }

    private sealed class OnlyCompanyA : ICompanyAccess
    {
        public CompanyScope Readable(Caller caller) => new(false, new HashSet<Guid> { CompanyA.Value });
    }

    private sealed class ReadsOnlyCompanyA : IReadAccessPolicy
    {
        public TypedError? CheckRead(Caller caller) =>
            caller.Context.Company == CompanyA ? null : new TypedError("test.not-a-member", "The caller has no role in this company.", rule: "member");
    }
}
