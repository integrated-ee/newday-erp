using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;

namespace NewDay.Host.Tests;

/// <summary>
/// The dev MCP agent on the real host with identity (docs/specs/mcp-parity.md, #578): connects with an agent token
/// (optionally naming a company in <c>X-Company-Id</c>), calls tools, and compares a tool's answer with the REST route's
/// answer to the same caller (MP101).
/// </summary>
internal static class McpAgentSession
{
    /// <summary>The generic read tools in decision 3's order, then <c>describe_read</c> (decision 10).</summary>
    public static readonly string[] GenericReads =
        ["list_companies", "get_queue", "query", "get_record", "lookup", "get_principal", "get_history", "search", "get_approval", "describe_read"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<McpClient> ConnectAsync(IdentityTestHost host, string token, string? company = null)
    {
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (company is not null)
        {
            http.DefaultRequestHeaders.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        }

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

    public static async Task<string[]> ToolNamesAsync(McpClient mcp) =>
        [.. (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools.Select(t => t.Name)];

    public static async Task<CallToolResult> CallAsync(McpClient mcp, string tool, JsonObject arguments)
    {
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
        {
            args[name] = JsonSerializer.SerializeToElement(value);
        }

        return await mcp.CallToolAsync(tool, args, null, null, Ct);
    }

    public static string Text(CallToolResult result) =>
        string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    public static JsonObject Structured(CallToolResult result) =>
        Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(result.StructuredContent));

    /// <summary>The result as MCP sends it (content blocks with their <c>type</c>).</summary>
    public static JsonObject Wire(CallToolResult result) =>
        Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(result, ModelContextProtocol.McpJsonUtilities.DefaultOptions));

    /// <summary>MP101: the error result carries the REST refusal's code, field and rule.</summary>
    public static async Task<JsonObject> AssertSameRefusalAsync(HttpResponseMessage rest, CallToolResult result, string what)
    {
        var text = await rest.Content.ReadAsStringAsync(Ct);
        Assert.True(rest.StatusCode != HttpStatusCode.OK, $"{what}: REST must refuse; got {text}");
        Assert.True(result.IsError == true, $"{what}: the tool must be an error result; got {Text(result)}");
        var restError = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(JsonNode.Parse(text)!["errors"])));
        var toolError = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(Structured(result)["errors"])));
        Assert.Equal(
            ((string?)restError["code"], (string?)restError["field"], (string?)restError["rule"]),
            ((string?)toolError["code"], (string?)toolError["field"], (string?)toolError["rule"]));
        return toolError;
    }

    /// <summary>MP101: the structured content deep equals the route's JSON answer (an array as <c>items</c>).</summary>
    public static async Task AssertSameAsRestAsync(HttpResponseMessage rest, CallToolResult result, string what)
    {
        var text = await rest.Content.ReadAsStringAsync(Ct);
        Assert.True(rest.StatusCode == HttpStatusCode.OK, $"{what}: REST must answer 200; got {(int)rest.StatusCode} {text}");
        Assert.False(result.IsError == true, $"{what}: the tool must answer; got {Text(result)}");
        var body = JsonNode.Parse(text);
        var structured = Structured(result);
        var expected = body is JsonArray ? structured["items"] : structured;
        Assert.True(JsonNode.DeepEquals(body, expected), $"{what}: the tool must answer what the route answers.\nREST {text}\nMCP  {structured.ToJsonString()}");
    }

    /// <summary>Test setup only (as agent-redaction AR52's grant): the dev MCP agent's allow-list is changed in the identity store.</summary>
    public static async Task SetAgentCommandsAsync(IdentityTestHost host, Func<List<string>, List<string>> change) =>
        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<AgentPrincipalRecord> agents = db.AgentPrincipals;
            var agent = await agents.SingleAsync(a => a.Id == DevTenant.McpAgentId, Ct);
            agent.Commands = change([.. agent.Commands]);
        });
}
