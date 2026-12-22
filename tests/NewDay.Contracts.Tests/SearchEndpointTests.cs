using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>The state of a record type without a search source.</summary>
public sealed record SearchPlainRecord(string Code);

public sealed record SearchPlainView([Label("en", "Code"), Label("et", "Kood")] string Code);

/// <summary>
/// docs/specs/global-search.md (#122), increment A, over REST and MCP on the real host with the in-memory kernel (no
/// Docker): the wire answer (GS60), the refusals (GS22), the readability seam (GS32, GS33, GS36), hits that open (GS35),
/// the MCP tool beside the route (GS61) and <c>describe_read</c> (GS2). The records are the toy parts and secrets.
/// </summary>
public sealed class SearchEndpointTests
{
    private const string Part = SearchToyModule.PartEntity;

    private const string Secret = SearchToyModule.SecretEntity;

    /// <summary>A record type that no module makes searchable.</summary>
    private const string Plain = "toy-plain";

    private static CancellationToken Ct => ToyHost.Ct;

    private sealed class PlainModule : IModule
    {
        public string Name => Plain;

        public void Register(IModuleBuilder builder) => builder
            .Record<SearchPlainRecord>("toy.plain")
            .RecordRead(RecordReadDefinition.For<SearchPlainView>(Plain, "toy.plain", (_, _, _) => Task.FromResult<RecordSnapshot?>(null)) with { TitleField = "code" });
    }

    /// <summary>A gate that lets the person read everything and the agent only the parts, as increment D's gate might.</summary>
    private sealed class PartsOnlyForAgents : ISearchTypeAccess
    {
        public bool MaySearch(Caller caller, string entity) => caller.Context.Actor.Kind != ActorKind.Agent || entity == Part;
    }

    /// <summary>P-1, P-10 and P-100 "Puit plank", further parts, and SECRET-1 "Puit salajane".</summary>
    private static async Task<WebApplication> StartAsync(ISearchTypeAccess? access = null, params (string Code, string Name)[] more)
    {
        IModule[] modules = [new SearchToyModule(), new PlainModule()];
        var kernel = new InMemoryKernel(modules);
        var context = ReaderCallerContext.CallerOf("P").Context;
        (string Code, string Name)[] parts = [("P-1", "Puit plank"), ("P-10", "Puit plank"), ("P-100", "Puit plank"), .. more];
        var seeded = kernel.Execute(context, CommandPlan.Of(
            new SaveSearchParts(Guid.NewGuid(), [.. parts.Select(p => new SearchPartInput(Guid.NewGuid(), p.Code, p.Name))]),
            new SaveSearchSecrets(Guid.NewGuid(), [new SearchSecretInput("SECRET-1", "Puit salajane")])));
        Assert.True(seeded.Committed && seeded.Succeeded, "The toy records must be seeded: " + KernelJson.Canonical(seeded.Errors));

        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICallerContext, ReaderCallerContext>();
        if (access is not null)
        {
            builder.Services.AddSingleton(access);
        }

        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string path, string reader = "P")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation(ReaderCallerContext.Header, reader);
        return await client.SendAsync(request, Ct);
    }

    private static async Task<JsonObject> OkAsync(HttpClient client, string path, string reader = "P")
    {
        using var response = await GetAsync(client, path, reader);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{reader} GET {path}: {(int)response.StatusCode} {text}");
        return Obj(JsonNode.Parse(text));
    }

    private static async Task<TypedError> RefusedAsync(HttpClient client, string path, string reader = "P")
    {
        using var response = await GetAsync(client, path, reader);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return await ToyHost.SingleErrorAsync(response);
    }

    /// <summary>The answer as "entity:id id +" per group, the plus sign for more.</summary>
    private static string[] Lines(JsonObject answer) =>
        [.. Arr(answer["groups"]).Select(Obj).Select(g => $"{Str(g["entity"])}: {string.Join(' ', Arr(g["hits"]).Select(h => Str(Obj(h)["id"])))}{(Bool(g["more"]) ? " +" : "")}")];

    // ---- GS60 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task GS60_the_wire_answer_is_the_spec_s_and_has_no_paging_headers()
    {
        // [SCENARIO] GS60.
        await using var app = await StartAsync();
        using var client = app.GetTestClient();

        using var response = await GetAsync(client, "/search?q=p-1&limit=2");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var expected = JsonNode.Parse(
            """
            {"groups":[{"entity":"toy-part","hits":[
              {"id":"P-1","title":"P-1","detail":"Puit plank","match":"exact"},
              {"id":"P-10","title":"P-10","detail":"Puit plank","match":"prefix"}],"more":true}]}
            """);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(text)), "GET /search answered " + text);
        Assert.False(response.Headers.Contains(ReadPaths.NextPageHeader));
        Assert.False(response.Headers.Contains(ContractEndpoints.RedactedFieldsHeader));
    }

    [Fact]
    public async Task GS60_without_a_limit_a_type_has_five_hits_and_nothing_found_is_no_group()
    {
        // The default limit (the spec's Model), the highest one, and an answer without groups.
        await using var app = await StartAsync(null, ("P-2", "Kala"), ("P-3", "Kala"), ("P-4", "Kala"), ("P-5", "Kala"));
        using var client = app.GetTestClient();

        Assert.Equal(["toy-part: P-1 P-10 P-100 P-2 P-3 +"], Lines(await OkAsync(client, "/search?q=p-")));
        Assert.Equal(["toy-part: P-1 P-10 P-100 P-2 P-3 P-4 P-5"], Lines(await OkAsync(client, "/search?q=p-&limit=20")));
        Assert.Empty(Arr((await OkAsync(client, "/search?q=zzz"))["groups"]));
    }

    [Fact]
    public async Task Model_a_type_whose_read_stopped_without_a_match_is_an_empty_group_with_more_over_REST_and_MCP()
    {
        // 1 200 owners share MAR and none is called Mart: the read stops at its budget, and both surfaces say so.
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        await using var mcp = await McpAsync(app, "G");
        var kernel = (InMemoryKernel)app.Services.GetRequiredService<IKernel>();
        foreach (var batch in Enumerable.Range(1, 1200).Chunk(600))
        {
            var seeded = kernel.Execute(ReaderCallerContext.CallerOf("P").Context, CommandPlan.Of(new SaveSearchParts(
                Guid.NewGuid(), [.. batch.Select(n => new SearchPartInput(Guid.NewGuid(), FormattableString.Invariant($"M-{n}"), "Tamme uks", FormattableString.Invariant($"Mari {n}")))])));
            Assert.True(seeded.Committed && seeded.Succeeded, KernelJson.Canonical(seeded.Errors));
        }

        var expected = JsonNode.Parse("""{"groups":[{"entity":"toy-part","hits":[],"more":true}]}""");
        foreach (var reader in new[] { "P", "G" })
        {
            var rest = await OkAsync(client, "/search?q=mart", reader);
            Assert.True(JsonNode.DeepEquals(expected, rest), $"GET /search answered {reader} {rest.ToJsonString()}");
        }

        var tool = await CallAsync(mcp, "search", """{"q":"mart"}""");
        Assert.False(tool.IsError == true, McpTestClient.Text(tool));
        Assert.True(JsonNode.DeepEquals(expected, McpTestClient.Structured(tool)), "The tool answered " + McpTestClient.Text(tool));
    }

    // ---- GS22 -----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("", "search.query-too-short", "q")]
    [InlineData("?q=", "search.query-too-short", "q")]
    [InlineData("?q=%20%20%20", "search.query-too-short", "q")]
    [InlineData("?q=p", "search.query-too-short", "q")]
    [InlineData("?q=o%CC%83", "search.query-too-short", "q")] // o and a combining tilde: one letter once folded
    [InlineData("?q=p-1&limit=0", "query.invalid-paging", "limit")]
    [InlineData("?q=p-1&limit=21", "query.invalid-paging", "limit")]
    [InlineData("?q=p-1&limit=x", "query.invalid-paging", "limit")]
    [InlineData("?q=p-1&types=widget", "search.unknown-type", "types")]
    [InlineData("?q=p-1&types=toy-plain", "search.unknown-type", "types")]
    [InlineData("?q=p-1&types=toy-part,widget", "search.unknown-type", "types")]
    [InlineData("?q=p-1&types=toy-part&types=toy-secret", "query.repeated-filter", "types")]
    [InlineData("?q=p-1&sort=x", "query.unknown-filter", "sort")]
    public async Task GS22_a_wrong_request_is_400_with_its_code_and_field(string query, string code, string field)
    {
        // [SCENARIO] GS22.
        await using var app = await StartAsync();
        using var client = app.GetTestClient();

        var error = await RefusedAsync(client, "/search" + query);

        Assert.Equal((code, field), (error.Code, error.Field));
    }

    [Fact]
    public async Task GS22_a_text_of_101_characters_is_too_long_and_one_of_100_is_searched()
    {
        // [SCENARIO] GS22, the upper bound counted in characters, not in UTF-16 units: 100 letters above U+FFFF are 200.
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        var wide = string.Concat(Enumerable.Repeat("\U00010330", 100));

        foreach (var allowed in new[] { new string('p', 100), wide })
        {
            Assert.Empty(Arr((await OkAsync(client, "/search?q=" + Uri.EscapeDataString(allowed)))["groups"]));
        }

        foreach (var refused in new[] { new string('p', 101), wide + "p" })
        {
            var error = await RefusedAsync(client, "/search?q=" + Uri.EscapeDataString(refused));
            Assert.Equal((SearchErrorCodes.QueryTooLong, "q"), (error.Code, error.Field));
        }
    }

    [Fact]
    public async Task GS22_the_refusal_of_an_unknown_type_lists_the_types_the_reader_may_search()
    {
        // [SCENARIO] GS22 and GS33: the person reads both types, the agent only the parts, and the message says no more.
        await using var app = await StartAsync(new PartsOnlyForAgents());
        using var client = app.GetTestClient();

        var person = await RefusedAsync(client, "/search?q=p-1&types=widget");
        var agent = await RefusedAsync(client, "/search?q=p-1&types=widget", "G");

        Assert.Contains(Part, person.Message, StringComparison.Ordinal);
        Assert.Contains(Secret, person.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Plain, person.Message, StringComparison.Ordinal);
        Assert.Contains(Part, agent.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, agent.Message, StringComparison.Ordinal);
    }

    // ---- GS32, GS33, GS36: the seam ---------------------------------------------------------------------------------------

    [Fact]
    public async Task GS32_a_reader_finds_only_the_types_the_host_s_gate_lets_them_read()
    {
        // [SCENARIO] GS32 with a gate in place of the shipped one, asked for the caller of each request.
        await using var app = await StartAsync(new PartsOnlyForAgents());
        using var client = app.GetTestClient();

        Assert.Equal(["toy-part: P-1 P-10 P-100"], Lines(await OkAsync(client, "/search?q=puit", "G")));
        Assert.Equal(["toy-part: P-1 P-10 P-100", "toy-secret: SECRET-1"], Lines(await OkAsync(client, "/search?q=puit")));
    }

    [Fact]
    public async Task GS33_a_type_the_reader_may_not_read_is_refused_exactly_as_one_that_does_not_exist()
    {
        // [SCENARIO] GS33: the whole error is the same, so the answer does not tell that toy-secret exists.
        await using var app = await StartAsync(new PartsOnlyForAgents());
        using var client = app.GetTestClient();

        var hidden = await RefusedAsync(client, "/search?q=puit&types=toy-secret,toy-part", "G");
        var unknown = await RefusedAsync(client, "/search?q=puit&types=no-such-type,toy-part", "G");

        Assert.Equal((SearchErrorCodes.UnknownType, "types"), (hidden.Code, hidden.Field));
        Assert.Equal(ToyHost.Wire(unknown), ToyHost.Wire(hidden));
        Assert.Equal(["toy-part: P-1 P-10 P-100", "toy-secret: SECRET-1"], Lines(await OkAsync(client, "/search?q=puit&types=toy-secret,toy-part")));
        Assert.Equal(["toy-secret: SECRET-1"], Lines(await OkAsync(client, "/search?q=puit&types=toy-secret")));
    }

    [Fact]
    public async Task GS36_the_shipped_gate_allows_every_searchable_type_to_every_reader()
    {
        // [SCENARIO] GS36 on a host with the shipped modules.
        var modules = global::NewDay.Server.Distribution.Modules().ToArray();
        var kernel = new InMemoryKernel(modules);
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        await using var app = builder.Build();

        var access = app.Services.GetRequiredService<ISearchTypeAccess>();

        Assert.IsType<AllSearchTypesReadable>(access);
        var entities = kernel.Catalog.Searches.Select(s => s.Entity).ToArray();
        Assert.Contains("customer", entities);
        Assert.Contains("vendor", entities);
        foreach (var reader in new[] { "P", "G", "S" })
        {
            Assert.All(entities, e => Assert.True(access.MaySearch(ReaderCallerContext.CallerOf(reader), e), $"{reader} may not search {e}."));
        }
    }

    // ---- GS35 -----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("P")]
    [InlineData("G")]
    public async Task GS35_every_hit_opens_with_GET_records_for_the_same_caller(string reader)
    {
        // [SCENARIO] GS35 over REST with the shipped seam; codes with a space, a letter with a mark and a percent sign.
        await using var app = await StartAsync(null, ("PUIT 7", "Laud"), ("PÕÕ-8", "Puit"), ("50%-9", "Puit"));
        using var client = app.GetTestClient();
        var opened = new List<string>();

        foreach (var group in Arr((await OkAsync(client, "/search?q=pui&limit=20", reader))["groups"]).Select(Obj))
        {
            foreach (var hit in Arr(group["hits"]).Select(Obj))
            {
                var record = await OkAsync(client, $"/records/{Str(group["entity"])}/{Uri.EscapeDataString(Str(hit["id"]))}", reader);
                Assert.Equal(Str(hit["title"]), Str(Obj(record["values"])["code"]));
                opened.Add(Str(hit["id"]));
            }
        }

        Assert.Equal(["50%-9", "P-1", "P-10", "P-100", "PUIT 7", "PÕÕ-8", "SECRET-1"], opened.Order(StringComparer.Ordinal).ToArray());
    }

    // ---- GS61, GS2: MCP ---------------------------------------------------------------------------------------------------

    private static async Task<McpClient> McpAsync(WebApplication app, string reader)
    {
        var http = app.GetTestClient();
        http.DefaultRequestHeaders.Add(ReaderCallerContext.Header, reader);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, null, null, Ct);
    }

    private static async Task<CallToolResult> CallAsync(McpClient mcp, string tool, string arguments)
    {
        var args = Obj(JsonNode.Parse(arguments)).ToDictionary(a => a.Key, a => (object?)JsonSerializer.SerializeToElement(a.Value), StringComparer.Ordinal);
        return await mcp.CallToolAsync(tool, args, null, null, Ct);
    }

    [Theory]
    [InlineData("""{"q":"p-1"}""", "?q=p-1")]
    [InlineData("""{"q":"p-1","limit":2}""", "?q=p-1&limit=2")]
    [InlineData("""{"q":"puit","types":"toy-secret,toy-part","limit":1}""", "?q=puit&types=toy-secret,toy-part&limit=1")]
    [InlineData("""{"q":"zzz"}""", "?q=zzz")]
    public async Task GS61_the_tool_answers_what_the_route_answers_the_same_caller(string arguments, string query)
    {
        // [SCENARIO] GS61.
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        await using var mcp = await McpAsync(app, "G");

        var rest = await OkAsync(client, "/search" + query, "G");
        var result = await CallAsync(mcp, "search", arguments);

        Assert.False(result.IsError == true, McpTestClient.Text(result));
        var structured = McpTestClient.Structured(result);
        Assert.True(JsonNode.DeepEquals(rest, structured), $"REST {rest.ToJsonString()}\nMCP  {structured.ToJsonString()}");
        Assert.True(JsonNode.DeepEquals(rest, JsonNode.Parse(McpTestClient.Text(result))), "The text block must hold the same JSON.");
        Assert.Equal(query != "?q=zzz", Arr(rest["groups"]).Count > 0);
    }

    [Theory]
    [InlineData("""{"q":"p"}""", "?q=p", "search.query-too-short")]
    [InlineData("""{"q":"p-1","limit":0}""", "?q=p-1&limit=0", "query.invalid-paging")]
    [InlineData("""{"q":"p-1","limit":21}""", "?q=p-1&limit=21", "query.invalid-paging")]
    [InlineData("""{"q":"p-1","types":"widget"}""", "?q=p-1&types=widget", "search.unknown-type")]
    [InlineData("""{"q":"p-1","types":"toy-secret"}""", "?q=p-1&types=toy-secret", "search.unknown-type")]
    public async Task GS61_the_tool_refuses_what_the_route_refuses_the_same_caller(string arguments, string query, string code)
    {
        // [SCENARIO] GS61, refusals; the last case is the gate's (GS33) and reaches the tool too.
        await using var app = await StartAsync(new PartsOnlyForAgents());
        using var client = app.GetTestClient();
        await using var mcp = await McpAsync(app, "G");

        var rest = await RefusedAsync(client, "/search" + query, "G");
        var result = await CallAsync(mcp, "search", arguments);

        Assert.True(result.IsError == true, "The tool must refuse; got " + McpTestClient.Text(result));
        var tool = Obj(Assert.Single(Arr(McpTestClient.Structured(result)["errors"])));
        Assert.Equal(code, rest.Code);
        Assert.Equal((rest.Code, rest.Field, rest.Rule, rest.Message), ((string?)tool["code"], (string?)tool["field"], (string?)tool["rule"], (string?)tool["message"]));
    }

    [Theory]
    [InlineData(Part, true)]
    [InlineData(Secret, true)]
    [InlineData(Plain, false)]
    public async Task GS2_describe_read_says_whether_a_record_type_is_searchable(string entity, bool searchable)
    {
        // [SCENARIO] GS2, its second half; and GET /contracts says the same to the same reader.
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        await using var mcp = await McpAsync(app, "G");

        var described = await CallAsync(mcp, "describe_read", $$"""{"kind":"record","name":"{{entity}}"}""");
        var contracts = await OkAsync(client, ContractEndpoints.ContractsPath, "G");

        Assert.False(described.IsError == true, McpTestClient.Text(described));
        Assert.Equal(searchable, Bool(McpTestClient.Structured(described)["searchable"]));
        Assert.Equal(searchable, Bool(Assert.Single(Arr(contracts["records"]).Select(Obj), r => Str(r["entity"]) == entity)["searchable"]));
    }
}
