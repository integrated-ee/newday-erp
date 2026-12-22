using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/global-search.md (#122), increment A, the generated contract: the <c>search</c> tool (GS61), the
/// <c>GET /search</c> operation (GS62) and <c>records[].searchable</c> (GS2). No host and no Docker.
/// </summary>
public sealed class SearchContractTests
{
    private static ContractSet Of(params IModule[] modules) => ContractSet.Generate(ModuleCatalog.Build(modules));

    private static ContractSet Shipped() => Of([.. global::NewDay.Server.Distribution.Modules()]);

    private static JsonObject SearchTool(ContractSet contracts) =>
        Assert.Single(Arr(contracts.ToMcpTools()["tools"]).Select(Obj), t => Str(t["name"]) == "search");

    private static JsonObject Resolved(JsonObject openApi, JsonNode? schema)
    {
        var node = Obj(schema);
        return node["$ref"] is { } reference ? Obj(openApi["components"]!["schemas"]![Str(reference).Split('/')[^1]]) : node;
    }

    // ---- GS2 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void GS2_searchable_is_true_exactly_for_customer_and_vendor()
    {
        // [SCENARIO] GS2 after increment A. Increment B adds its record types to this list.
        var records = Arr(Shipped().ToUiMetadata()["records"]).Select(Obj).ToArray();

        Assert.True(records.Length > 10);
        Assert.All(records, r => Assert.True(r["searchable"] is JsonValue, $"{Str(r["entity"])} does not say whether it is searchable."));
        Assert.Equal(["customer", "vendor"], records.Where(r => Bool(r["searchable"])).Select(r => Str(r["entity"])).Order(StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GS2_searchable_follows_the_registered_sources_not_a_list_of_names(bool withSearch)
    {
        var records = Arr(Of(new SearchToyModule(withSearch: withSearch)).ToUiMetadata()["records"]).Select(Obj);

        Assert.Equal(
            [("toy-part", withSearch), ("toy-secret", withSearch)],
            records.Select(r => (Str(r["entity"]), Bool(r["searchable"]))).Where(r => r.Item1.StartsWith("toy-", StringComparison.Ordinal)).OrderBy(r => r.Item1, StringComparer.Ordinal).ToArray());
    }

    // ---- GS61: the tool's schema ----------------------------------------------------------------------------------------

    [Fact]
    public void GS61_the_tool_s_input_is_SearchReadInput_with_the_limits_of_the_spec()
    {
        // [SCENARIO] GS61: generated from SearchReadInput; limit is hits per type, 1 to 20.
        var input = Obj(SearchTool(Shipped())["inputSchema"]);
        var properties = Obj(input["properties"]);

        Assert.Equal(McpReadTools.Members(typeof(SearchReadInput)), properties.Select(p => p.Key).ToArray());
        Assert.Equal(["q"], Strings(input["required"]));
        var limit = Obj(properties["limit"]);
        Assert.Equal((1m, 20m), (Num(limit["minimum"]), Num(limit["maximum"])));
        Assert.Contains("integer", Types(limit["type"]));
        Assert.Contains("string", Types(Obj(properties["types"])["type"]));
    }

    [Fact]
    public void GS61_the_description_of_types_lists_the_catalog_s_searchable_types()
    {
        // [SCENARIO] GS61: from the catalog, so the toy catalog lists its own two and not the shipped ones.
        static string Description(ContractSet contracts) => Str(Obj(Obj(SearchTool(contracts)["inputSchema"])["properties"])["types"]!["description"]);

        var shipped = Description(Shipped());
        var toy = Description(Of(new SearchToyModule()));

        Assert.Contains("customer", shipped, StringComparison.Ordinal);
        Assert.Contains("vendor", shipped, StringComparison.Ordinal);
        Assert.DoesNotContain("toy-part", shipped, StringComparison.Ordinal);
        Assert.Contains("toy-part", toy, StringComparison.Ordinal);
        Assert.Contains("toy-secret", toy, StringComparison.Ordinal);
    }

    // ---- GS62 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void GS62_the_OpenAPI_has_GET_search_with_its_parameters_and_refusals()
    {
        // [SCENARIO] GS62.
        var openApi = Obj(Shipped().ToOpenApi());

        var operation = Obj(openApi["paths"]?["/search"]?["get"]);

        Assert.Equal("search", Str(operation["operationId"]));
        var parameters = Arr(operation["parameters"]).Select(Obj).ToArray();
        Assert.Equal(["q", "types", "limit"], parameters.Select(p => Str(p["name"])).ToArray());
        Assert.All(parameters, p => Assert.Equal("query", Str(p["in"])));
        var responses = Obj(operation["responses"]);
        foreach (var status in new[] { "200", "400", "401", "403" })
        {
            Assert.True(responses.ContainsKey(status), $"GET /search does not document {status}.");
        }

        var refusals = Str(responses["400"]!["description"]);
        foreach (var code in new[] { SearchErrorCodes.QueryTooShort, SearchErrorCodes.QueryTooLong, SearchErrorCodes.UnknownType, ContractErrorCodes.QueryInvalidPaging })
        {
            Assert.Contains(code, refusals, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void GS62_the_answer_is_SearchResponse_and_match_is_an_enum_of_exact_prefix_and_word()
    {
        // [SCENARIO] GS61 and GS62: groups of hits as in Wire's records, match one of three words.
        var openApi = Obj(Shipped().ToOpenApi());
        var schema = openApi["paths"]?["/search"]?["get"]?["responses"]?["200"]?["content"]?["application/json"]?["schema"];

        Assert.Equal("#/components/schemas/SearchResponse", Str(Obj(schema)["$ref"]));
        var response = Resolved(openApi, schema);
        var group = Resolved(openApi, response["properties"]!["groups"]!["items"]);
        var hit = Resolved(openApi, group["properties"]!["hits"]!["items"]);

        Assert.Equal(["entity", "hits", "more"], Keys(group["properties"]));
        Assert.Equal(["detail", "id", "match", "title"], Keys(hit["properties"]));
        Assert.Equal(["exact", "prefix", "word"], Strings(Resolved(openApi, hit["properties"]!["match"])["enum"]));
    }

    [Fact]
    public void GS62_the_search_errors_have_their_texts_in_the_metadata()
    {
        // The refusals reach the web through the message catalog, in both languages.
        var metadata = Shipped().ToUiMetadata().ToJsonString();

        foreach (var code in new[] { SearchErrorCodes.QueryTooShort, SearchErrorCodes.QueryTooLong, SearchErrorCodes.UnknownType })
        {
            Assert.Contains("\"" + code + "\"", metadata, StringComparison.Ordinal);
        }
    }
}
