using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Kernel;
using NewDay.Localization.EE;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/mcp-parity.md decisions 3 and 4 over the real host with the in-memory kernel and every shipped module (no
/// Docker): the generic read tools run the routes' own handlers. G-READ is agent-redaction's G-BANK (<see cref="BankWorld"/>)
/// on the demo company with its demo customers (Põhja Puit OÜ among them). P reads over REST, G (the agent acting for P)
/// over MCP and over REST with its own caller (<see cref="ReaderCallerContext"/>), P-MCP is P's own token on MCP. Proves
/// MP4 (order on the shipped host), MP10–MP16, MP16a, MP101 (the generic reads), MP103 (MapRead) and MP107 (serving).
/// </summary>
public sealed class McpReadToolServingTests
{
    private static CancellationToken Ct => ToyHost.Ct;

    private static readonly string[] Untrusted = ["counterpartyName", "remittanceText"];

    private const string EntryList = "bank-entry.list";

    private sealed record World(BankWorld Bank, WebApplication App, HttpClient Client) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    /// <summary>G-READ: G-BANK plus the demo company's demo customers.</summary>
    private static async Task<World> StartAsync()
    {
        var bank = BankWorld.Build();
        var system = new CommandContext(BankWorld.Tenant, BankWorld.Company, new Actor("seed", ActorKind.System));
        var demo = bank.Kernel.Execute(system, EstonianDemoCompany.DemoDataPlan(BankWorld.Company.Value));
        Assert.True(demo.Committed && demo.Succeeded, "The demo customers must be seeded: " + KernelJson.Canonical(demo.Errors));
        var app = await bank.StartAsync();
        return new World(bank, app, app.GetTestClient());
    }

    // ---- REST -------------------------------------------------------------------------------------------------------------

    private sealed record Rest(HttpStatusCode Status, JsonNode? Body, string? Next, string? Redacted, string Text);

    private static async Task<Rest> GetAsync(HttpClient client, string path, string reader)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation(ReaderCallerContext.Header, reader);
        using var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        string? Header(string name) => response.Headers.TryGetValues(name, out var v) ? string.Join(",", v) : null;
        return new Rest(response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text), Header(ReadPaths.NextPageHeader), Header("X-Redacted-Fields"), text);
    }

    private static async Task<Rest> OkAsync(HttpClient client, string path, string reader)
    {
        var rest = await GetAsync(client, path, reader);
        Assert.True(rest.Status == HttpStatusCode.OK, $"{reader} GET {path}: {(int)rest.Status} {rest.Text}");
        return rest;
    }

    private static string[] Sorted(IEnumerable<string> values) => [.. values.Order(StringComparer.Ordinal)];

    private static string[] HeaderList(string? value) =>
        value is null ? [] : Sorted(value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The rows with the named top-level members null where they exist: agent-redaction's projection of a list.</summary>
    private static JsonNode NullMembers(JsonNode rows, IEnumerable<string> members)
    {
        var copy = rows.DeepClone();
        foreach (var row in Arr(copy).Select(Obj))
        {
            foreach (var member in members.Where(row.ContainsKey))
            {
                row[member] = null;
            }
        }

        return copy;
    }

    // ---- MCP --------------------------------------------------------------------------------------------------------------

    private static async Task<McpClient> McpAsync(WebApplication app, string reader = "G")
    {
        var http = app.GetTestClient();
        http.DefaultRequestHeaders.Add(ReaderCallerContext.Header, reader);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, McpTestClient.Options(), null, Ct);
    }

    private static async Task<CallToolResult> CallAsync(McpClient mcp, string tool, JsonObject arguments)
    {
        var args = arguments.ToDictionary(kv => kv.Key, kv => (object?)JsonSerializer.SerializeToElement(kv.Value), StringComparer.Ordinal);
        return await mcp.CallToolAsync(tool, args, null, null, Ct);
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static JsonObject Structured(CallToolResult result) => Obj(JsonSerializer.SerializeToNode(result.StructuredContent));

    private static JsonObject Ok(CallToolResult result, string what)
    {
        Assert.False(result.IsError == true, $"{what} must answer; got {Text(result)}");
        return Structured(result);
    }

    private static JsonObject Params(params (string Key, string[] Values)[] entries)
    {
        var map = new JsonObject();
        foreach (var (key, values) in entries)
        {
            map[key] = new JsonArray([.. values.Select(v => (JsonNode)JsonValue.Create(v))]);
        }

        return map;
    }

    /// <summary>
    /// MP101: the tool's structured content is the route's answer (decision 4): an object as it is; an array as
    /// <c>items</c>, with <c>next</c> from <c>X-Next-After</c> and <c>redacted</c> from <c>X-Redacted-Fields</c> when the
    /// route sent them; and the text block holds the same JSON.
    /// </summary>
    private static void AssertSameAsRest(Rest rest, CallToolResult result, string what)
    {
        Assert.True(rest.Status == HttpStatusCode.OK, $"{what}: REST must answer 200; got {(int)rest.Status} {rest.Text}");
        var structured = Ok(result, what);
        if (rest.Body is JsonArray rows)
        {
            var expected = new List<string> { "items" };
            if (rest.Next is not null)
            {
                expected.Add("next");
            }

            if (rest.Redacted is not null)
            {
                expected.Add("redacted");
            }

            Assert.Equal(Sorted(expected), Keys(structured));
            Assert.True(JsonNode.DeepEquals(rows, structured["items"]), $"{what}: items must equal the REST rows.\nREST {rows.ToJsonString()}\nMCP  {structured["items"]?.ToJsonString()}");
            if (rest.Next is not null)
            {
                Assert.Equal(rest.Next, Str(structured["next"]));
            }

            if (rest.Redacted is not null)
            {
                Assert.Equal(HeaderList(rest.Redacted), Sorted(Strings(structured["redacted"])));
            }
        }
        else
        {
            Assert.True(JsonNode.DeepEquals(rest.Body, structured), $"{what}: the tool must answer what the route answers.\nREST {rest.Text}\nMCP  {structured.ToJsonString()}");
        }

        Assert.True(JsonNode.DeepEquals(structured, JsonNode.Parse(Text(result))), $"{what}: the text block must hold the same JSON as the structured content; got {Text(result)}");
    }

    /// <summary>MP101: an error result carries the route's refusal (code, field, rule).</summary>
    private static JsonObject AssertSameRefusal(Rest rest, CallToolResult result, string what)
    {
        Assert.True(rest.Status != HttpStatusCode.OK, $"{what}: REST must refuse; got {rest.Text}");
        Assert.True(result.IsError == true, $"{what}: the tool must be an error result; got {Text(result)}");
        var restError = Obj(Assert.Single(Arr(Obj(rest.Body)["errors"])));
        var toolError = Obj(Assert.Single(Arr(Structured(result)["errors"])));
        Assert.Equal(
            ((string?)restError["code"], (string?)restError["field"], (string?)restError["rule"]),
            ((string?)toolError["code"], (string?)toolError["field"], (string?)toolError["rule"]));
        return toolError;
    }

    /// <summary>Every string value in a JSON tree (decoded, so escaping in the text form does not matter).</summary>
    private static List<string> StringsIn(JsonNode? node)
    {
        var found = new List<string>();
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var (_, value) in o)
                    {
                        Walk(value);
                    }

                    break;
                case JsonArray a:
                    foreach (var item in a)
                    {
                        Walk(item);
                    }

                    break;
                case JsonValue v when v.TryGetValue<string>(out var text):
                    found.Add(text);
                    break;
            }
        }

        Walk(node);
        return found;
    }

    private static string RecordPath(Guid id, string entity = "bank-entry") => $"/records/{entity}/{id:D}";

    private static string?[] Ids(JsonNode? rows) => [.. Arr(rows).Select(r => (string?)Obj(r)["id"])];

    // ==== MP10, MP11 ===========================================================================================================

    [Fact]
    public async Task MP10_query_answers_items_next_and_redacted_as_the_route_answers_G_and_as_Ps_rows_redacted()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        const string path = "/queries/bank-entry.list?bankAccount=LHV&limit=2";
        var p = await OkAsync(world.Client, path, "P");
        var g = await OkAsync(world.Client, path, "G");

        var result = await CallAsync(mcp, "query", new JsonObject { ["name"] = EntryList, ["params"] = Params(("bankAccount", [BankWorld.Lhv])), ["limit"] = 2 });

        var structured = Ok(result, "query bank-entry.list");
        Assert.Equal(["items", "next", "redacted"], Keys(structured));
        Assert.Equal(2, Arr(structured["items"]).Count);
        Assert.True(JsonNode.DeepEquals(NullMembers(p.Body!, Untrusted), structured["items"]), $"G's items are P's rows with the untrusted members null.\nP   {p.Text}\nMCP {structured["items"]?.ToJsonString()}");
        Assert.NotNull(p.Next);
        Assert.Equal(p.Next, Str(structured["next"]));
        Assert.Equal(Untrusted, Sorted(Strings(structured["redacted"])));
        Assert.DoesNotContain("Maasikas", Text(result), StringComparison.Ordinal);
        Assert.DoesNotContain("Kliendi", Text(result), StringComparison.Ordinal);
        AssertSameAsRest(g, result, "MP101 query bank-entry.list");
    }

    [Fact]
    public async Task MP11_the_next_page_from_next_is_the_rest_of_the_list_with_no_next()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var arguments = new JsonObject { ["name"] = EntryList, ["params"] = Params(("bankAccount", [BankWorld.Lhv])), ["limit"] = 2 };
        var first = Ok(await CallAsync(mcp, "query", arguments), "page 1");
        var next = Str(first["next"]);
        var all = await OkAsync(world.Client, "/queries/bank-entry.list?bankAccount=LHV", "P");
        var p = await OkAsync(world.Client, "/queries/bank-entry.list?bankAccount=LHV&limit=2&after=" + Uri.EscapeDataString(next), "P");
        var g = await OkAsync(world.Client, "/queries/bank-entry.list?bankAccount=LHV&limit=2&after=" + Uri.EscapeDataString(next), "G");

        var secondArguments = Obj(arguments.DeepClone());
        secondArguments["after"] = next;
        var result = await CallAsync(mcp, "query", secondArguments);

        var second = Ok(result, "page 2");
        Assert.Equal(["items", "redacted"], Keys(second));
        Assert.Null(p.Next);
        Assert.True(JsonNode.DeepEquals(NullMembers(p.Body!, Untrusted), second["items"]));
        Assert.Equal(Ids(all.Body), Ids(first["items"]).Concat(Ids(second["items"])).ToArray());
        AssertSameAsRest(g, result, "MP101 query page 2");
    }

    // ==== MP12 ================================================================================================================

    [Fact]
    public async Task MP12_a_range_in_params_and_a_descending_sort_give_L2_L4_L3_as_the_route_does()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var g = await OkAsync(world.Client, "/queries/bank-entry.list?bookingDateFrom=2026-11-11&sort=-amount", "G");

        var result = await CallAsync(mcp, "query", new JsonObject { ["name"] = EntryList, ["params"] = Params(("bookingDateFrom", ["2026-11-11"])), ["sort"] = "-amount" });

        var structured = Ok(result, "query with a range and a sort");
        Assert.Equal([BankWorld.Entry(2).ToString("D"), BankWorld.Entry(4).ToString("D"), BankWorld.Entry(3).ToString("D")], Ids(structured["items"]));
        Assert.Equal([124.00m, -2.50m, -1000.00m], Arr(structured["items"]).Select(r => Num(Obj(r)["amount"])).ToArray());
        AssertSameAsRest(g, result, "MP101 query with a range and a sort");
    }

    [Fact]
    public async Task MP12_a_limit_over_500_is_the_routes_invalid_paging_on_limit()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var g = await GetAsync(world.Client, "/queries/bank-entry.list?limit=501", "G");

        var error = AssertSameRefusal(g, await CallAsync(mcp, "query", new JsonObject { ["name"] = EntryList, ["limit"] = 501 }), "limit 501");

        Assert.Equal((ContractErrorCodes.QueryInvalidPaging, "limit"), ((string?)error["code"], (string?)error["field"]));
    }

    [Fact]
    public async Task MP12_an_unknown_filter_in_params_is_the_routes_unknown_filter()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var g = await GetAsync(world.Client, "/queries/bank-entry.list?colour=red", "G");

        var error = AssertSameRefusal(g, await CallAsync(mcp, "query", new JsonObject { ["name"] = EntryList, ["params"] = Params(("colour", ["red"])) }), "params colour");

        Assert.Equal(ContractErrorCodes.QueryUnknownFilter, (string?)error["code"]);
        Assert.Contains("colour", error.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MP12_an_unknown_query_name_is_the_routes_not_found()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var g = await GetAsync(world.Client, "/queries/no.such", "G");

        var error = AssertSameRefusal(g, await CallAsync(mcp, "query", new JsonObject { ["name"] = "no.such" }), "name no.such");

        Assert.Equal(ContractErrorCodes.QueryNotFound, (string?)error["code"]);
    }

    [Fact]
    public async Task MP12_a_repeated_filter_is_sent_as_several_values_exactly_as_REST_sends_it()
    {
        // Decision 3: a params entry with several values is a repeated query parameter, so REST and MCP accept and
        // refuse the same things. Whatever the route says to bankAccount=LHV&bankAccount=SEB, the tool says too.
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var g = await GetAsync(world.Client, "/queries/bank-entry.list?bankAccount=LHV&bankAccount=SEB", "G");

        var result = await CallAsync(mcp, "query", new JsonObject { ["name"] = EntryList, ["params"] = Params(("bankAccount", [BankWorld.Lhv, "SEB"])) });

        if (g.Status == HttpStatusCode.OK)
        {
            AssertSameAsRest(g, result, "repeated filter");
        }
        else
        {
            AssertSameRefusal(g, result, "repeated filter");
        }
    }

    // ==== MP13 ================================================================================================================

    [Fact]
    public async Task MP13_get_record_of_L2_is_the_redacted_record_with_redacted_as_AR11_says()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var p = Obj((await OkAsync(world.Client, RecordPath(BankWorld.Entry(2)), "P")).Body);
        var g = await OkAsync(world.Client, RecordPath(BankWorld.Entry(2)), "G");

        var result = await CallAsync(mcp, "get_record", new JsonObject { ["entity"] = "bank-entry", ["id"] = BankWorld.Entry(2).ToString("D") });

        var record = Ok(result, "get_record bank-entry L2");
        Assert.Equal(Untrusted, Sorted(Strings(record["redacted"])));
        var values = Obj(record["values"]);
        Assert.True(values.ContainsKey("counterpartyName") && values["counterpartyName"] is null);
        Assert.True(values.ContainsKey("remittanceText") && values["remittanceText"] is null);
        var expected = Obj(p.DeepClone());
        Obj(expected["values"])["counterpartyName"] = null;
        Obj(expected["values"])["remittanceText"] = null;
        var bare = Obj(record.DeepClone());
        bare.Remove("redacted");
        Assert.True(JsonNode.DeepEquals(expected, bare), $"Every other member equals P's.\nP projected {expected.ToJsonString()}\nMCP         {bare.ToJsonString()}");
        Assert.DoesNotContain("Maasikas", Text(result), StringComparison.Ordinal);
        AssertSameAsRest(g, result, "MP101 get_record bank-entry L2");
    }

    [Fact]
    public async Task MP13_get_record_of_customer_C_equals_Ps_REST_answer_with_nothing_redacted()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var p = await OkAsync(world.Client, RecordPath(BankWorld.CustomerC, "customer"), "P");
        var g = await OkAsync(world.Client, RecordPath(BankWorld.CustomerC, "customer"), "G");

        var result = await CallAsync(mcp, "get_record", new JsonObject { ["entity"] = "customer", ["id"] = BankWorld.CustomerC.ToString("D") });

        AssertSameAsRest(p, result, "get_record customer C (P)");
        AssertSameAsRest(g, result, "MP101 get_record customer C");
        Assert.False(Structured(result).ContainsKey("redacted"), "Nothing of a customer is untrusted.");
        Assert.Contains(BankWorld.CustomerName, StringsIn(Structured(result)));
    }

    [Fact]
    public async Task MP13_get_record_with_an_unknown_id_is_the_routes_not_found()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var unknown = Guid.NewGuid();
        var g = await GetAsync(world.Client, RecordPath(unknown, "customer"), "G");
        Assert.Equal(HttpStatusCode.NotFound, g.Status);

        AssertSameRefusal(g, await CallAsync(mcp, "get_record", new JsonObject { ["entity"] = "customer", ["id"] = unknown.ToString("D") }), "get_record unknown customer");
    }

    // ==== MP14 ================================================================================================================

    [Fact]
    public async Task MP14_lookup_customer_by_Poh_finds_Pohja_Puit_and_equals_the_REST_lookup()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var path = "/lookup/customer?q=" + Uri.EscapeDataString("Põh");
        var p = await OkAsync(world.Client, path, "P");
        var g = await OkAsync(world.Client, path, "G");

        var result = await CallAsync(mcp, "lookup", new JsonObject { ["entity"] = "customer", ["q"] = "Põh" });

        Assert.Contains("Põhja Puit OÜ", StringsIn(p.Body));
        Assert.Contains("Põhja Puit OÜ", StringsIn(Structured(result)));
        AssertSameAsRest(p, result, "lookup customer Põh (P)");
        AssertSameAsRest(g, result, "MP101 lookup customer Põh");
    }

    [Fact]
    public async Task MP14_lookup_open_items_filtered_by_party_in_params_equals_the_filtered_REST_lookup()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var path = "/lookup/open-item?partyId=" + BankWorld.CustomerC.ToString("D");
        var p = await OkAsync(world.Client, path, "P");
        var unfiltered = await OkAsync(world.Client, "/lookup/open-item", "P");

        var result = await CallAsync(mcp, "lookup", new JsonObject { ["entity"] = "open-item", ["params"] = Params(("partyId", [BankWorld.CustomerC.ToString("D")])) });

        Assert.NotEmpty(Arr(p.Body));
        Assert.True(Arr(unfiltered.Body).Count > Arr(p.Body).Count, "The filter must matter: V's payment PM-1 is an open item of another party.");
        AssertSameAsRest(p, result, "lookup open-item partyId C");
    }

    // ==== ui-polish U39a, U39b (#267): the Apply credit memo picker over REST and MCP ================================

    private static string[] Ids(Rest rest) => [.. Arr(rest.Body).Select(o => Str(Obj(o)["id"]))];

    [Fact]
    public async Task U39b_partyOf_a_credit_memo_offers_its_partys_other_open_items_and_MCP_equals_REST()
    {
        // [SCENARIO] U39b over REST and MCP: customer A's (BankWorld.CustomerC) standalone credit memo; the Apply credit memo form's Applies to asks
        // lookup/open-item?partyOf={its number}. A's other open items, never the demo customers' or V's.
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var party = "/lookup/open-item?partyId=" + BankWorld.CustomerC.ToString("D");
        var before = Ids(await OkAsync(world.Client, party, "P"));
        var system = new CommandContext(BankWorld.Tenant, BankWorld.Company, new Actor("seed", ActorKind.System));
        var memo = world.Bank.Kernel.Execute(system, CommandPlan.Of(new NewDay.Modules.Sales.PostStandaloneSalesCreditMemo(
            Guid.NewGuid(), BankWorld.CustomerC, new DateOnly(2026, 11, 20), "2025-0142",
            [new NewDay.Modules.Sales.SalesLine("Discount", 1m, 124.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Exempt)])));
        Assert.True(memo.Committed && memo.Succeeded, "C's standalone credit memo must post: " + KernelJson.Canonical(memo.Errors));
        var cItems = Ids(await OkAsync(world.Client, party, "P"));
        var creditMemo = Assert.Single(cItems.Except(before));
        var all = Ids(await OkAsync(world.Client, "/lookup/open-item?limit=100", "P"));

        var path = "/lookup/open-item?limit=100&partyOf=" + Uri.EscapeDataString(creditMemo);
        var p = await OkAsync(world.Client, path, "P");
        var result = await CallAsync(mcp, "lookup", new JsonObject { ["entity"] = "open-item", ["limit"] = 100, ["params"] = Params(("partyOf", [creditMemo])) });

        Assert.NotEmpty(Ids(p));
        Assert.Equal(cItems.Where(i => i != creditMemo), Ids(p));
        Assert.True(all.Except(cItems).Any(), "The filter must matter: other parties have open items too.");
        Assert.Empty(Ids(p).Except(cItems));
        AssertSameAsRest(p, result, "lookup open-item partyOf " + creditMemo);
    }

    [Fact]
    public async Task U39a_GET_views_ships_the_apply_credit_memo_form_scoped_by_partyOf_creditMemoNo()
    {
        // [SCENARIO] U39a over REST: the web reads its designed forms from GET /views; without this form the command's
        // generated form has a company-wide Applies to picker.
        await using var world = await StartAsync();

        var views = Arr((await OkAsync(world.Client, "/views", "P")).Body).Select(Obj).ToArray();

        var view = Assert.Single(views, v => v["id"]?.GetValue<string>() == "settlement.apply-credit-memo");
        Assert.Equal("settlement.apply-credit-memo", Str(view["command"]));
        var filter = Obj(view["fieldHints"]?["applications[].documentNo"]?["lookupFilter"]);
        Assert.Equal(["partyOf"], Keys(filter));
        Assert.Equal("$creditMemoNo", Str(filter["partyOf"]));
    }

    [Fact]
    public async Task U39e_GET_views_ships_the_propose_match_form_scoped_by_partyId()
    {
        // [SCENARIO] U39e over REST: without this form bank-entry.propose has a generated form with a company-wide
        // Applies to picker.
        await using var world = await StartAsync();

        var views = Arr((await OkAsync(world.Client, "/views", "P")).Body).Select(Obj).ToArray();

        var view = Assert.Single(views, v => v["id"]?.GetValue<string>() == "bank-entry.propose");
        Assert.Equal("bank-entry.propose", Str(view["command"]));
        var filter = Obj(view["fieldHints"]?["applications[].documentNo"]?["lookupFilter"]);
        Assert.Equal(["partyId"], Keys(filter));
        Assert.Equal("$partyId", Str(filter["partyId"]));
    }

    [Fact]
    public async Task MP14_a_params_key_named_like_the_tools_own_limit_is_refused_reserved_parameter()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);

        var result = await CallAsync(mcp, "query", new JsonObject { ["name"] = EntryList, ["params"] = Params(("limit", ["5"])) });

        Assert.True(result.IsError == true, "A reserved params key is an error result; got " + Text(result));
        var error = Obj(Assert.Single(Arr(Structured(result)["errors"])));
        Assert.Equal((ContractErrorCodes.InvalidPayload, "params.limit", "reserved-parameter"), ((string?)error["code"], (string?)error["field"], (string?)error["rule"]));
    }

    // ==== MP107 (serving) =====================================================================================================

    [Theory]
    [InlineData("query", "name")]
    [InlineData("query", "q")]
    [InlineData("query", "sort")]
    [InlineData("query", "limit")]
    [InlineData("query", "after")]
    [InlineData("lookup", "entity")]
    [InlineData("lookup", "q")]
    [InlineData("lookup", "limit")]
    public async Task MP107_every_params_key_equal_to_a_member_or_path_parameter_is_refused_reserved_parameter(string tool, string key)
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var arguments = tool == "query"
            ? new JsonObject { ["name"] = EntryList }
            : new JsonObject { ["entity"] = "customer" };
        arguments["params"] = Params((key, ["1"]));

        var result = await CallAsync(mcp, tool, arguments);

        Assert.True(result.IsError == true, $"{tool} params.{key} must be refused; got {Text(result)}");
        var error = Obj(Assert.Single(Arr(Structured(result)["errors"])));
        Assert.Equal((ContractErrorCodes.InvalidPayload, "params." + key, "reserved-parameter"), ((string?)error["code"], (string?)error["field"], (string?)error["rule"]));
    }

    [Theory]
    [InlineData("query", "LIMIT")]
    [InlineData("query", "After")]
    [InlineData("lookup", "Q")]
    public async Task MP107_a_params_key_that_differs_from_a_member_only_in_case_is_refused_reserved_parameter(string tool, string key)
    {
        // The route reads query keys regardless of case: params {"LIMIT": ["500"]} would otherwise override paging.
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var arguments = tool == "query"
            ? new JsonObject { ["name"] = EntryList }
            : new JsonObject { ["entity"] = "customer" };
        arguments["params"] = Params((key, ["500"]));

        var result = await CallAsync(mcp, tool, arguments);

        Assert.True(result.IsError == true, $"{tool} params.{key} must be refused; got {Text(result)}");
        var error = Obj(Assert.Single(Arr(Structured(result)["errors"])));
        Assert.Equal((ContractErrorCodes.InvalidPayload, "params." + key, "reserved-parameter"), ((string?)error["code"], (string?)error["field"], (string?)error["rule"]));
    }

    [Fact]
    public async Task MP107_every_member_sent_alone_with_a_valid_target_is_accepted_and_answers_as_REST()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var cursor = (await OkAsync(world.Client, "/queries/bank-entry.list?limit=1", "G")).Next;
        Assert.NotNull(cursor);

        var cases = new (string Tool, JsonObject Arguments, string Path)[]
        {
            ("query", new JsonObject { ["name"] = EntryList, ["q"] = "A2" }, "/queries/bank-entry.list?q=A2"),
            ("query", new JsonObject { ["name"] = EntryList, ["sort"] = "amount" }, "/queries/bank-entry.list?sort=amount"),
            ("query", new JsonObject { ["name"] = EntryList, ["limit"] = 1 }, "/queries/bank-entry.list?limit=1"),
            ("query", new JsonObject { ["name"] = EntryList, ["after"] = cursor }, "/queries/bank-entry.list?after=" + Uri.EscapeDataString(cursor)),
            ("query", new JsonObject { ["name"] = EntryList, ["params"] = new JsonObject() }, "/queries/bank-entry.list"),
            ("lookup", new JsonObject { ["entity"] = "customer", ["q"] = "Kl" }, "/lookup/customer?q=Kl"),
            ("lookup", new JsonObject { ["entity"] = "customer", ["limit"] = 2 }, "/lookup/customer?limit=2"),
            ("lookup", new JsonObject { ["entity"] = "customer", ["params"] = new JsonObject() }, "/lookup/customer"),
            ("get_queue", new JsonObject { ["limit"] = 1 }, "/queue?limit=1"),
            ("get_queue", new JsonObject(), "/queue"),
        };

        foreach (var (tool, arguments, path) in cases)
        {
            var g = await GetAsync(world.Client, path, "G");
            AssertSameAsRest(g, await CallAsync(mcp, tool, arguments), $"{tool} {arguments.ToJsonString()}");
        }
    }

    // ==== MP15 ================================================================================================================

    private static JsonObject Named(JsonNode metadata, string list, string key, string name) =>
        Arr(metadata[list]).Select(Obj).SingleOrDefault(q => (string?)q[key] == name) ?? throw new Xunit.Sdk.XunitException($"No {list} {name}.");

    [Theory]
    [InlineData("query", "queries", "name", EntryList)]
    [InlineData("record", "records", "entity", "bank-entry")]
    [InlineData("lookup", "lookups", "entity", "customer")]
    [InlineData("query", "queries", "name", "inbox.items")]
    public async Task MP15_describe_read_answers_the_entry_of_Gs_contracts_document(string kind, string list, string key, string name)
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var contracts = (await OkAsync(world.Client, ContractEndpoints.ContractsPath, "G")).Body!;

        var result = await CallAsync(mcp, "describe_read", new JsonObject { ["kind"] = kind, ["name"] = name });

        var entry = Ok(result, $"describe_read {kind} {name}");
        var expected = Named(contracts, list, key, name);
        Assert.True(JsonNode.DeepEquals(expected, entry), $"describe_read {kind} {name} must be G's /contracts entry.\n/contracts {expected.ToJsonString()}\ntool       {entry.ToJsonString()}");
    }

    [Fact]
    public async Task MP15_describe_read_flags_the_untrusted_columns_and_leaves_them_out_of_search_as_AR2()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var person = Named((await OkAsync(world.Client, ContractEndpoints.ContractsPath, "P")).Body!, "queries", "name", EntryList);

        var entry = Ok(await CallAsync(mcp, "describe_read", new JsonObject { ["kind"] = "query", ["name"] = EntryList }), "describe_read");

        var search = Strings(entry["search"]);
        Assert.DoesNotContain("counterpartyName", search);
        Assert.DoesNotContain("remittanceText", search);
        Assert.Contains("counterpartyName", Strings(person["search"]));
        foreach (var column in Untrusted)
        {
            var c = Arr(entry["columns"]).Select(Obj).Single(x => Str(x["name"]) == column);
            Assert.True((bool?)c["untrusted"] == true, $"{column} must be flagged untrusted.");
        }
    }

    [Theory]
    [InlineData("""{"kind":"query"}""", "name")]
    [InlineData("""{"kind":"query","name":""}""", "name")]
    [InlineData("""{"kind":"record","name":"   "}""", "name")]
    [InlineData("""{"name":"customer"}""", "kind")]
    [InlineData("""{"kind":"","name":"customer"}""", "kind")]
    public async Task MP15_describe_read_without_a_kind_or_name_is_refused_required_not_looked_up(string arguments, string field)
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);

        var result = await CallAsync(mcp, "describe_read", Obj(JsonNode.Parse(arguments)));

        Assert.True(result.IsError == true, $"describe_read {arguments} must be refused; got {Text(result)}");
        var error = Obj(Assert.Single(Arr(Structured(result)["errors"])));
        Assert.Equal((ContractErrorCodes.InvalidPayload, field, "required"), ((string?)error["code"], (string?)error["field"], (string?)error["rule"]));
    }

    // ==== MP16 ================================================================================================================

    [Fact]
    public async Task MP16_get_queue_list_companies_and_get_principal_answer_as_their_routes_answer_G()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);

        AssertSameAsRest(await GetAsync(world.Client, ReadPaths.Queue, "G"), await CallAsync(mcp, "get_queue", new JsonObject()), "get_queue");

        var companies = await GetAsync(world.Client, ReadPaths.Companies, "G");
        var listed = await CallAsync(mcp, "list_companies", new JsonObject());
        AssertSameAsRest(companies, listed, "list_companies");
        Assert.Contains(BankWorld.Company.Value.ToString("D"), StringsIn(Structured(listed)));

        var principal = await GetAsync(world.Client, "/principals/" + ReaderCallerContext.P.Id, "G");
        var tool = await CallAsync(mcp, "get_principal", new JsonObject { ["id"] = ReaderCallerContext.P.Id });
        if (principal.Status == HttpStatusCode.OK)
        {
            AssertSameAsRest(principal, tool, "get_principal P");
        }
        else
        {
            AssertSameRefusal(principal, tool, "get_principal P");
        }
    }

    [Fact]
    public async Task MP16_get_history_of_L2_is_the_routes_history_with_the_payload_redacted_as_AR18()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var stream = Str(Obj((await OkAsync(world.Client, RecordPath(BankWorld.Entry(2)), "P")).Body)["stream"]);
        var slash = stream.IndexOf('/', StringComparison.Ordinal);
        var (category, key) = (stream[..slash], stream[(slash + 1)..]);
        var g = await OkAsync(world.Client, $"/history/{category}/{Uri.EscapeDataString(key)}", "G");
        var p = await OkAsync(world.Client, $"/history/{category}/{Uri.EscapeDataString(key)}?includeFreeText=true", "P");

        var result = await CallAsync(mcp, "get_history", new JsonObject { ["category"] = category, ["key"] = key });

        AssertSameAsRest(g, result, "MP101 get_history L2");
        Assert.Contains("Maasikas", p.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Maasikas", Text(result), StringComparison.Ordinal);
        Assert.DoesNotContain("viitenumber", Text(result), StringComparison.Ordinal);
        Assert.DoesNotContain(BankWorld.ImportReason, Text(result), StringComparison.Ordinal);
        var change = Obj(Arr(Structured(result)["changes"])[0]);
        Assert.Null(Obj(Obj(change["after"])["entry"])["counterpartyName"]);
        Assert.Equal("A2", Str(Obj(Obj(change["after"])["entry"])["bankReference"]));
    }

    // ==== MP16a ===============================================================================================================

    [Fact]
    public async Task MP16a_P_on_MCP_gets_the_activity_log_and_history_without_reasons_or_source_labels()
    {
        // P-MCP (P's own token on MCP) is a redacted reader like G (agent-redaction decision 1, AR62).
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App, "PMCP");
        var p = await OkAsync(world.Client, "/queries/activity.list?command=bank-statement.import", "P");
        Assert.Equal(BankWorld.ImportReason, Str(Obj(Arr(p.Body)[0])["reason"]));

        var activity = Ok(await CallAsync(mcp, "query", new JsonObject { ["name"] = "activity.list", ["params"] = Params(("command", ["bank-statement.import"])) }), "P-MCP activity.list");

        var row = Obj(Assert.Single(Arr(activity["items"])));
        Assert.Null(row["reason"]);
        var source = Obj(Assert.Single(Arr(row["sources"])));
        Assert.True(source.ContainsKey("label") && source["label"] is null, "The source label is kept and null.");
        Assert.Equal(("file", "blob-s1"), (Str(source["kind"]), Str(source["id"])));
        var redacted = Strings(activity["redacted"]);
        Assert.Contains("reason", redacted);
        Assert.Contains("sources[].label", redacted);
        Assert.DoesNotContain(BankWorld.ImportReason, activity.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("⟦label⟧", activity.ToJsonString(), StringComparison.Ordinal);

        var stream = Str(Obj((await OkAsync(world.Client, RecordPath(BankWorld.Entry(1)), "P")).Body)["stream"]);
        var slash = stream.IndexOf('/', StringComparison.Ordinal);
        var history = await CallAsync(mcp, "get_history", new JsonObject { ["category"] = stream[..slash], ["key"] = stream[(slash + 1)..] });
        var changes = Arr(Ok(history, "P-MCP get_history L1")["changes"]);
        Assert.Null(Obj(changes[0])["reason"]);
        Assert.DoesNotContain(BankWorld.ImportReason, Text(history), StringComparison.Ordinal);
        Assert.DoesNotContain("Kliendi", Text(history), StringComparison.Ordinal);
    }

    // ==== MP4 (order on the shipped host) =====================================================================================

    [Fact]
    public async Task MP4_on_the_shipped_host_G_sees_the_generic_reads_and_describe_read_after_the_declared_endpoint_tools()
    {
        await using var world = await StartAsync();
        await using var mcp = await McpAsync(world.App);
        var catalog = world.App.Services.GetRequiredService<ModuleCatalog>();
        var order = catalog.Endpoints.Select(e => e.Contract.OperationId).ToList();

        var names = (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools.Select(t => t.Name).ToArray();

        var afterPlan = names.SkipWhile(n => n != "execute_plan").Skip(1).ToArray();
        Assert.Equal(McpReadTools.Generic, afterPlan.TakeLast(McpReadTools.Generic.Length).ToArray());
        var declared = afterPlan.SkipLast(McpReadTools.Generic.Length).ToArray();
        Assert.All(declared, n => Assert.Contains(n, order));
        Assert.Equal(declared.OrderBy(order.IndexOf).ToArray(), declared);
        Assert.Contains("get_document_status", declared);
        Assert.Contains("get_attachment_content", declared);
    }

    // ==== MP103 (MapRead) =====================================================================================================

    [Fact]
    public async Task MP103_each_ReadRoute_is_served_at_its_template_with_its_method_and_named_by_its_tool()
    {
        await using var world = await StartAsync();
        IEndpointRouteBuilder routes = world.App;
        var endpoints = routes.DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().ToArray();

        foreach (var route in ReadRoutes.All)
        {
            var endpoint = Assert.Single(endpoints, e => e.RoutePattern.RawText == route.Path && (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(route.Method) ?? false));
            Assert.Equal(route.ToolName, endpoint.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName);
        }

        Assert.DoesNotContain(endpoints, e => e.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName == "run_query");
    }

    [Fact]
    public async Task MP103_MapRead_maps_the_handler_at_the_declarations_template_and_method_named_by_the_tool()
    {
        var route = new ReadRoute("GET", "/toy/read/{id}", "get_toy_read", "Toy read", "Reads a toy.", typeof(PrincipalReadInput), typeof(PrincipalResponse));
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapRead(route, (string id) => Results.Text("toy " + id));
        await app.StartAsync(Ct);
        using var client = app.GetTestClient();

        using var get = await client.GetAsync("/toy/read/7", Ct);
        using var post = await client.PostAsync("/toy/read/7", new StringContent("", Encoding.UTF8, "text/plain"), Ct);

        Assert.Equal("toy 7", await get.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
        IEndpointRouteBuilder routes = app;
        var endpoint = Assert.Single(routes.DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>());
        Assert.Equal(("/toy/read/{id}", "get_toy_read"), (endpoint.RoutePattern.RawText, endpoint.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName));
    }
}

/// <summary>
/// docs/specs/mcp-parity.md decision 4, MP4's third caller and MP20 on the toy host (no Docker): the company-scoped generic
/// reads and <c>describe_read</c> are listed only when <see cref="IReadAccessPolicy.CheckRead"/> passes, and a call is
/// refused with the read policy's refusal, as the route refuses the same caller; <c>list_companies</c> is listed for every
/// authenticated caller.
/// </summary>
public sealed class McpReadToolAuthorizationTests
{
    /// <summary>A read policy that refuses every company read with its own code (as a caller with several companies and no X-Company-Id, or no membership, is refused).</summary>
    private sealed class RefusingReadAccess : IReadAccessPolicy
    {
        public const string Code = "toy.read-refused";

        public int Checks;

        public TypedError? CheckRead(Caller caller)
        {
            Interlocked.Increment(ref Checks);
            return new TypedError(Code, "This caller may not read in this company.", rule: "membership");
        }
    }

    private static async Task<WebApplication> StartAsync(IReadAccessPolicy? reads) =>
        await ToyHost.StartAsync(ToyHost.ToyKernel(), s =>
        {
            s.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson());
            if (reads is not null)
            {
                s.AddSingleton(reads);
            }
        });

    [Fact]
    public async Task Decision_4_an_agent_that_may_read_sees_every_generic_read_and_describe_read_last()
    {
        await using var app = await StartAsync(null);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var names = (await mcp.ListToolsAsync()).Select(t => t.Name).ToArray();

        Assert.Equal(["toy_deposit", "toy_issue_invoice", "toy_open_account", "simulate", "explain", "execute_plan", .. McpReadTools.Generic], names);
    }

    [Fact]
    public async Task MP4_a_caller_the_read_check_refuses_sees_list_companies_and_no_company_read_or_describe_read()
    {
        await using var app = await StartAsync(new RefusingReadAccess());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var names = (await mcp.ListToolsAsync()).Select(t => t.Name).ToArray();

        Assert.Equal(["toy_deposit", "toy_issue_invoice", "toy_open_account", "simulate", "explain", "execute_plan", "list_companies"], names);
    }

    [Theory]
    [InlineData("query", "/queries/activity.list", """{"name":"activity.list"}""")]
    [InlineData("get_record", "/records/customer/00000000-0000-4000-8000-0000000576c1", """{"entity":"customer","id":"00000000-0000-4000-8000-0000000576c1"}""")]
    [InlineData("lookup", "/lookup/customer", """{"entity":"customer"}""")]
    [InlineData("get_queue", "/queue", "{}")]
    [InlineData("get_history", "/history/customer/x", """{"category":"customer","key":"x"}""")]
    [InlineData("search", "/search?q=mari", """{"q":"mari"}""")]
    [InlineData("get_approval", "/approvals/5a1e0000-0000-4000-8000-000000000116", """{"approvalId":"5a1e0000-0000-4000-8000-000000000116"}""")]
    public async Task MP20_a_call_the_read_check_refuses_is_the_read_policys_refusal_as_the_route_gives_it(string tool, string path, string arguments)
    {
        var reads = new RefusingReadAccess();
        await using var app = await StartAsync(reads);
        using var client = app.GetTestClient();
        using var rest = await client.GetAsync(path, ToyHost.Ct);
        var restText = await rest.Content.ReadAsStringAsync(ToyHost.Ct);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync(tool, Obj(JsonNode.Parse(arguments)));

        Assert.True(rest.StatusCode != HttpStatusCode.OK, $"REST must refuse; got {restText}");
        Assert.True(result.IsError == true, $"{tool} must be refused; got {McpTestClient.Text(result)}");
        var restError = Obj(Assert.Single(Arr(Obj(JsonNode.Parse(restText))["errors"])));
        var toolError = Obj(Assert.Single(Arr(McpTestClient.Structured(result)["errors"])));
        Assert.Equal(RefusingReadAccess.Code, (string?)toolError["code"]);
        Assert.Equal(((string?)restError["code"], (string?)restError["rule"]), ((string?)toolError["code"], (string?)toolError["rule"]));
    }
}
