using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Reporting;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/generated-module-routes.md GR1–GR8 (#376): a module declares its routes with their query records, the
/// operation that authorizes them and whether agents may read through them; the generator puts them into the OpenAPI
/// from the C# records and makes agent-readable routes MCP read tools. No Docker.
/// </summary>
public sealed class GeneratedModuleRouteDeclarationTests
{
    private static JsonObject Obj(JsonNode? node, string what) =>
        node as JsonObject ?? throw new InvalidOperationException($"{what} must be a JSON object; got {node?.ToJsonString() ?? "nothing"}");

    private static JsonArray Arr(JsonNode? node, string what) =>
        node as JsonArray ?? throw new InvalidOperationException($"{what} must be a JSON array; got {node?.ToJsonString() ?? "nothing"}");

    private static string[] Types(JsonNode? schema) => schema?["type"] switch
    {
        JsonArray many => [.. many.Select(t => t!.GetValue<string>())],
        JsonValue one => [one.GetValue<string>()],
        _ => [],
    };

    private static string[] EnumValues(JsonNode? schema) =>
        schema?["enum"] is JsonArray values ? [.. values.Where(v => v is not null).Select(v => v!.GetValue<string>())] : [];

    private static bool Required(JsonNode? parameter) => parameter?["required"]?.GetValue<bool>() ?? false;

    private static JsonObject OpenApi(params IModule[] modules) => ContractSet.Generate(ModuleCatalog.Build(modules)).ToOpenApi();

    private static JsonObject Operation(JsonObject openApi, string path, string method) =>
        Obj(openApi["paths"]?[path]?[method], $"paths.{path}.{method}");

    private static JsonObject Parameter(JsonObject operation, string name) =>
        Obj(Arr(operation["parameters"], "parameters").SingleOrDefault(p => p?["name"]?.GetValue<string>() == name), "parameter " + name);

    private static JsonObject[] Tools(ContractSet contracts) =>
        [.. Arr(contracts.ToMcpTools()["tools"], "tools").Select(t => Obj(t, "tool"))];

    private static JsonObject Tool(ContractSet contracts, string name) =>
        Tools(contracts).SingleOrDefault(t => t["name"]?.GetValue<string>() == name) ?? throw new InvalidOperationException($"No MCP tool {name}; tools: {string.Join(", ", Tools(contracts).Select(t => t["name"]))}");

    // ---- GR1: query parameters from the Query record ------------------------------------------------------------------

    [Fact]
    public void GR1_query_parameters_come_from_the_query_record_in_member_order_after_the_path_parameter()
    {
        var get = Operation(OpenApi(new DeclaringModule("toy.ledger", ToyLedgerEndpoints.Ledger())), ToyLedgerEndpoints.LedgerPath, "get");

        var parameters = Arr(get["parameters"], "parameters").Select(p => (Name: p!["name"]!.GetValue<string>(), In: p["in"]!.GetValue<string>(), Required: Required(p))).ToArray();
        Assert.Equal(
            [("account", "path", true), ("from", "query", true), ("to", "query", false), ("knownAt", "query", false), ("dimension", "query", false), ("limit", "query", false), ("kind", "query", false)],
            parameters);
    }

    [Fact]
    public void GR1_query_parameter_schemas_follow_the_member_types()
    {
        var get = Operation(OpenApi(new DeclaringModule("toy.ledger", ToyLedgerEndpoints.Ledger())), ToyLedgerEndpoints.LedgerPath, "get");

        var from = Parameter(get, "from")["schema"];
        Assert.Equal(["string"], Types(from));
        Assert.Equal("date", from?["format"]?.GetValue<string>());

        var to = Parameter(get, "to")["schema"];
        Assert.Contains("string", Types(to));
        Assert.Equal("date", to?["format"]?.GetValue<string>());

        var knownAt = Parameter(get, "knownAt")["schema"];
        Assert.Contains("string", Types(knownAt));
        Assert.Equal("date-time", knownAt?["format"]?.GetValue<string>());

        var dimension = Parameter(get, "dimension");
        Assert.Contains("array", Types(dimension["schema"]));
        Assert.Contains("string", Types(dimension["schema"]?["items"]));
        Assert.True(dimension["explode"]?.GetValue<bool>(), "A list member is repeatable: dimension=a&dimension=b (explode).");
        Assert.Equal("form", dimension["style"]?.GetValue<string>());

        Assert.Contains("integer", Types(Parameter(get, "limit")["schema"]));
        Assert.Equal(["opening", "closing-balance"], EnumValues(Parameter(get, "kind")["schema"]));
    }

    [Fact]
    public void GR1_a_GET_with_a_query_record_has_no_body_and_the_query_record_is_no_component_schema()
    {
        var openApi = OpenApi(new DeclaringModule("toy.ledger", ToyLedgerEndpoints.Ledger()));
        var get = Operation(openApi, ToyLedgerEndpoints.LedgerPath, "get");

        Assert.Null(get["requestBody"]);
        Assert.Null(openApi["components"]?["schemas"]?[nameof(ToyLedgerQuery)]);
        Assert.Equal("#/components/schemas/" + nameof(ToyLedgerPage), get["responses"]?["200"]?["content"]?["application/json"]?["schema"]?["$ref"]?.GetValue<string>());
    }

    // ---- GR2: a list answer ---------------------------------------------------------------------------------------------

    [Fact]
    public void GR2_a_list_answer_is_an_array_of_the_element_record()
    {
        var openApi = OpenApi(new DeclaringModule("toy.ledger", ToyLedgerEndpoints.Accounts()));
        var schema = Obj(Operation(openApi, ToyLedgerEndpoints.AccountsPath, "get")["responses"]?["200"]?["content"]?["application/json"]?["schema"], "200 schema");

        Assert.Equal(["array"], Types(schema));
        Assert.Equal("#/components/schemas/" + nameof(ToyLedgerLine), schema["items"]?["$ref"]?.GetValue<string>());

        var line = Obj(openApi["components"]?["schemas"]?[nameof(ToyLedgerLine)], "components.schemas.ToyLedgerLine");
        Assert.Equal(["account", "amount", "postingDate"], Obj(line["properties"], "properties").Select(p => p.Key).ToArray());
        Assert.Equal(["account", "amount", "postingDate"], Arr(line["required"], "required").Select(r => r!.GetValue<string>()).Order(StringComparer.Ordinal).ToArray());
        Assert.False(line["additionalProperties"]?.GetValue<bool>() ?? true, "No additional properties.");
    }

    // ---- GR3: the operation and its scope --------------------------------------------------------------------------------

    [Fact]
    public void GR3_the_declared_operation_and_its_scope_are_on_the_operation()
    {
        var with = ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.ledger", ToyLedgerEndpoints.Ledger())]))
            .WithCommandScopes(name => name == ToyLedgerEndpoints.Operation ? "toy.reader" : null);
        var get = Operation(with.ToOpenApi(), ToyLedgerEndpoints.LedgerPath, "get");

        Assert.Equal("toy.read", get["x-operation"]?.GetValue<string>());
        Assert.Equal("toy.reader", get["x-scope"]?.GetValue<string>());
    }

    [Fact]
    public void GR3_without_an_operation_neither_key_is_written()
    {
        var without = ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.ledger", ToyLedgerEndpoints.Ledger(operation: null, agentReadable: false))]))
            .WithCommandScopes(_ => "toy.reader");
        var get = Operation(without.ToOpenApi(), ToyLedgerEndpoints.LedgerPath, "get");

        Assert.Null(get["x-operation"]);
        Assert.Null(get["x-scope"]);
    }

    // ---- GR4: an enum path parameter -------------------------------------------------------------------------------------

    [Fact]
    public void GR4_an_enum_path_parameter_lists_its_kebab_case_values()
    {
        var summary = new EndpointContract(
            "GET", "/toy/ledger/{kind}/summary", "get_toy_summary", "Toy summary", "Sums toy lines by kind.", null, typeof(ToyLedgerPage), "The summary.",
            [new EndpointParameter("kind", typeof(ToyLedgerKind), "Opening or closing balances.")], []);

        var kind = Parameter(Operation(OpenApi(new DeclaringModule("toy.ledger", summary)), "/toy/ledger/{kind}/summary", "get"), "kind");

        Assert.Equal(["string"], Types(kind["schema"]));
        Assert.Equal(["opening", "closing-balance"], EnumValues(kind["schema"]));
        Assert.True(Required(kind));
    }

    // ---- GR5: inconsistent declarations are catalog problems ------------------------------------------------------------

    private static ModuleCatalogException Refused(EndpointContract endpoint) =>
        Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new DeclaringModule("toy.bad", endpoint)]));

    private static void AssertNamed(ModuleCatalogException error, string culprit) =>
        Assert.True(
            error.Problems.Any(p => p.Contains("toy.bad", StringComparison.Ordinal) && p.Contains(culprit, StringComparison.Ordinal)),
            $"A problem must name toy.bad and {culprit}; got: {string.Join(" | ", error.Problems)}");

    /// <summary>A query record with a member named like the ledger path's parameter.</summary>
    public sealed record ToyQueryWithAccount(DateOnly From, string? Account);

    /// <summary>A query record with a member named like the explain body's member.</summary>
    public sealed record ToyQueryWithLimit(int? MaxLines);

    [Fact]
    public void GR5_a_query_member_named_like_a_path_parameter_is_refused()
    {
        var error = Refused(ToyLedgerEndpoints.Ledger() with { Query = typeof(ToyQueryWithAccount) });

        AssertNamed(error, "account");
    }

    [Fact]
    public void GR5_a_blank_operation_is_refused()
    {
        var error = Refused(ToyLedgerEndpoints.Ledger(agentReadable: false) with { Operation = " " });

        AssertNamed(error, "get_toy_ledger");
    }

    [Fact]
    public void GR5_an_agent_readable_DELETE_is_refused()
    {
        var error = Refused(ToyLedgerEndpoints.Ledger() with { Method = "DELETE", Query = null });

        AssertNamed(error, "DELETE");
    }

    [Fact]
    public void GR5_an_agent_readable_endpoint_without_an_operation_or_a_command_is_refused()
    {
        // mcp-parity decision 8: "without Operation" became "without one of Operation and Command".
        var error = Refused(ToyLedgerEndpoints.Ledger(operation: null, agentReadable: true));

        AssertNamed(error, "get_toy_ledger");
    }

    [Fact]
    public void GR5_an_agent_readable_endpoint_whose_operation_id_is_no_tool_name_is_refused()
    {
        var error = Refused(ToyLedgerEndpoints.Ledger() with { OperationId = "Get-Toy" });

        AssertNamed(error, "Get-Toy");
    }

    [Fact]
    public void GR5_an_agent_readable_POST_whose_body_and_query_share_a_member_is_refused()
    {
        var error = Refused(ToyLedgerEndpoints.Explain() with { Query = typeof(ToyQueryWithLimit) });

        AssertNamed(error, "maxLines");
    }

    [Fact]
    public void GR5_the_same_declarations_without_the_conflict_are_accepted()
    {
        // Guards against refusing every query record or every agent-readable endpoint.
        var catalog = ModuleCatalog.Build([new DeclaringModule("toy.ledger", ToyLedgerEndpoints.All())]);

        Assert.Equal(["get_toy_ledger", "list_toy_accounts", "explain_toy_line", "preview_toy_ledger"], catalog.Endpoints.Select(e => e.Contract.OperationId).ToArray());
        Assert.Equal(typeof(ToyLedgerQuery), catalog.Endpoints[0].Contract.Query);
        Assert.True(catalog.Endpoints[0].Contract.AgentReadable);
    }

    // ---- GR6–GR8: MCP read tools -----------------------------------------------------------------------------------------

    [Fact]
    public void GR6_an_agent_readable_route_is_a_read_tool_after_simulate_explain_and_execute_plan_and_a_route_for_people_is_none()
    {
        // mcp-parity decision 10: the declared tools come after execute_plan.
        var contracts = ContractSet.Generate(ModuleCatalog.Build([new ToyModule(), new DeclaringModule("toy.ledger", ToyLedgerEndpoints.Ledger(), ToyLedgerEndpoints.Preview())]));

        Assert.Equal(
            ["toy_deposit", "toy_issue_invoice", "toy_open_account", "simulate", "explain", "execute_plan", "get_toy_ledger", .. McpReadTools.Generic],
            Tools(contracts).Select(t => t["name"]!.GetValue<string>()).ToArray());
        Assert.DoesNotContain("preview_toy_ledger", contracts.ToMcpTools().ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void GR6_the_read_tool_has_the_summary_the_description_and_read_only_annotations()
    {
        var tool = Tool(ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.ledger", ToyLedgerEndpoints.Ledger())])), "get_toy_ledger");

        Assert.Equal("Toy ledger", tool["title"]?.GetValue<string>());
        Assert.Contains("Reads a toy account's ledger lines.", tool["description"]?.GetValue<string>() ?? "", StringComparison.Ordinal);
        var annotations = Obj(tool["annotations"], "annotations");
        Assert.Equal(
            (true, false, true, false),
            (annotations["readOnlyHint"]?.GetValue<bool>(), annotations["destructiveHint"]?.GetValue<bool>(), annotations["idempotentHint"]?.GetValue<bool>(), annotations["openWorldHint"]?.GetValue<bool>()));
    }

    [Fact]
    public void GR6_the_read_tool_takes_the_path_and_query_parameters_as_flat_arguments()
    {
        var tool = Tool(ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.ledger", ToyLedgerEndpoints.Ledger())])), "get_toy_ledger");
        var input = Obj(tool["inputSchema"], "inputSchema");

        Assert.Equal(["object"], Types(input));
        Assert.Equal(["account", "from", "to", "knownAt", "dimension", "limit", "kind"], Obj(input["properties"], "properties").Select(p => p.Key).ToArray());
        Assert.Equal(["account", "from"], Arr(input["required"], "required").Select(r => r!.GetValue<string>()).Order(StringComparer.Ordinal).ToArray());
        Assert.False(input["additionalProperties"]?.GetValue<bool>() ?? true, "Unknown arguments are refused.");
        Assert.Equal("date", input["properties"]?["from"]?["format"]?.GetValue<string>());
        Assert.Contains("array", Types(input["properties"]?["dimension"]));
        ProviderSchema.AssertSafe(input, "get_toy_ledger");
    }

    [Fact]
    public void GR7_an_agent_readable_POST_takes_the_body_records_members()
    {
        var tool = Tool(ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.ledger", ToyLedgerEndpoints.Explain())])), "explain_toy_line");
        var input = Obj(tool["inputSchema"], "inputSchema");

        Assert.Equal(["line", "maxLines"], Obj(input["properties"], "properties").Select(p => p.Key).ToArray());
        Assert.Equal(["line"], Arr(input["required"], "required").Select(r => r!.GetValue<string>()).ToArray());
        var line = Obj(input["properties"]?["line"], "line");
        Assert.Contains("object", Types(line));
        Assert.Equal(["account", "amount", "postingDate"], Obj(line["properties"], "line.properties").Select(p => p.Key).ToArray());
        ProviderSchema.AssertSafe(input, "explain_toy_line");
    }

    [Fact]
    public void GR8_endpoint_tools_follow_execute_plan_in_module_order()
    {
        var a = new EndpointContract("GET", "/toy/a", "get_toy_a", "A", "Reads A.", null, typeof(ToyLedgerPage), "A.", [], []) { Operation = "toy.read", AgentReadable = true };
        var b = new EndpointContract("GET", "/toy/b", "get_toy_b", "B", "Reads B.", null, typeof(ToyLedgerPage), "B.", [], []) { Operation = "toy.read", AgentReadable = true };
        var contracts = ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.a", a), new DeclaringModule("toy.b", b)]));

        var names = Tools(contracts).Select(t => t["name"]!.GetValue<string>()).ToArray();

        Assert.Equal(["simulate", "explain", "execute_plan", "get_toy_a", "get_toy_b", .. McpReadTools.Generic], names);
    }

    [Fact]
    public void GR6_endpoint_tools_and_records_are_not_UI_metadata()
    {
        var ui = ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.ledger", ToyLedgerEndpoints.All())])).ToUiMetadata().ToJsonString();

        Assert.DoesNotContain("get_toy_ledger", ui, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(ToyLedgerQuery), ui, StringComparison.Ordinal);
    }
}

/// <summary>
/// docs/specs/generated-module-routes.md GR20–GR22 (#376): the reporting module's six routes are declared and
/// generated into the OpenAPI from the C# records; all six are MCP read tools (preview_report since mcp-parity decision 7). No Docker.
/// </summary>
public sealed class ReportRouteContractTests
{
    private const string Reporting = "reporting";

    private static ContractSet Shipped() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels);

    private static JsonObject Obj(JsonNode? node, string what) =>
        node as JsonObject ?? throw new InvalidOperationException($"{what} must be a JSON object; got {node?.ToJsonString() ?? "nothing"}");

    private static JsonArray Arr(JsonNode? node, string what) =>
        node as JsonArray ?? throw new InvalidOperationException($"{what} must be a JSON array; got {node?.ToJsonString() ?? "nothing"}");

    private static string[] Types(JsonNode? schema) => schema?["type"] switch
    {
        JsonArray many => [.. many.Select(t => t!.GetValue<string>())],
        JsonValue one => [one.GetValue<string>()],
        _ => [],
    };

    private static string[] EnumValues(JsonNode? schema) =>
        schema?["enum"] is JsonArray values ? [.. values.Where(v => v is not null).Select(v => v!.GetValue<string>())] : [];

    private static string? Ref(JsonNode? content) => content?["application/json"]?["schema"]?["$ref"]?.GetValue<string>();

    private static string CamelCase(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    /// <summary>The route table of the spec: path, method, operation id, the 200 record (null for the catalogue array), the body record name.</summary>
    public static TheoryData<string, string, string> Routes() => new()
    {
        { "/reports", "get", "list_reports" },
        { "/reports/run/{code}", "get", "run_report" },
        { "/reports/gl-detail", "get", "get_gl_detail" },
        { "/reports/aged/{kind}", "get", "get_aged_report" },
        { "/reports/preview", "post", "preview_report" },
        { "/reports/explain", "post", "explain_report_cell" },
    };

    private static JsonObject Operation(JsonObject openApi, string path, string method)
    {
        var item = Obj(openApi["paths"]?[path], "paths." + path);
        Assert.Equal([method], item.Select(p => p.Key).ToArray());
        return Obj(item[method], $"paths.{path}.{method}");
    }

    // ---- GR20: the routes ---------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Routes))]
    public void GR20_each_report_route_is_in_the_OpenAPI_with_its_operation_tag_and_permission(string path, string method, string operationId)
    {
        var operation = Operation(Shipped().ToOpenApi(), path, method);

        Assert.Equal(operationId, operation["operationId"]?.GetValue<string>());
        Assert.Equal([Reporting], Arr(operation["tags"], "tags").Select(t => t!.GetValue<string>()).ToArray());
        Assert.Equal(NewDayScopes.ReportingRead, operation["x-operation"]?.GetValue<string>());
        Assert.Equal(NewDayScopes.ReportingRead, operation["x-scope"]?.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(operation["summary"]?.GetValue<string>()), "Each route needs a summary.");
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public void GR20_each_report_route_declares_its_typed_refusals(string path, string method, string operationId)
    {
        var responses = Obj(Operation(Shipped().ToOpenApi(), path, method)["responses"], "responses");

        string[] statuses = operationId == "run_report" ? ["400", "401", "403", "404", "503"] : ["400", "401", "403", "503"];
        foreach (var status in statuses)
        {
            Assert.True(responses.ContainsKey(status), $"{operationId} must declare {status}; has {string.Join(", ", responses.Select(r => r.Key))}");
            Assert.Equal("#/components/schemas/ErrorResponse", Ref(responses[status]?["content"]));
        }

        Assert.Contains(AccessErrorCodes.MissingScope, responses["403"]?["description"]?.GetValue<string>() ?? "", StringComparison.Ordinal);
        if (operationId == "run_report")
        {
            Assert.Contains(ReportingErrors.NotFound, responses["404"]?["description"]?.GetValue<string>() ?? "", StringComparison.Ordinal);
        }
    }

    [Fact]
    public void GR20_the_answers_and_bodies_are_the_report_records()
    {
        var openApi = Shipped().ToOpenApi();
        string? Answer(string path, string method) => Ref(Operation(openApi, path, method)["responses"]?["200"]?["content"]);

        Assert.Equal("#/components/schemas/" + nameof(ReportResult), Answer("/reports/run/{code}", "get"));
        Assert.Equal("#/components/schemas/" + nameof(GlDetailPage), Answer("/reports/gl-detail", "get"));
        Assert.Equal("#/components/schemas/" + nameof(AgedReport), Answer("/reports/aged/{kind}", "get"));
        Assert.Equal("#/components/schemas/" + nameof(ReportResult), Answer("/reports/preview", "post"));
        Assert.Equal("#/components/schemas/" + nameof(CellExplanation), Answer("/reports/explain", "post"));

        var catalogue = Obj(Operation(openApi, "/reports", "get")["responses"]?["200"]?["content"]?["application/json"]?["schema"], "catalogue schema");
        Assert.Equal(["array"], Types(catalogue));
        Assert.Equal("#/components/schemas/" + nameof(ReportCatalogEntry), catalogue["items"]?["$ref"]?.GetValue<string>());

        foreach (var (path, method) in new[] { ("/reports", "get"), ("/reports/run/{code}", "get"), ("/reports/gl-detail", "get"), ("/reports/aged/{kind}", "get") })
        {
            Assert.Null(Operation(openApi, path, method)["requestBody"]);
        }

        var preview = Operation(openApi, "/reports/preview", "post")["requestBody"];
        Assert.True(preview?["required"]?.GetValue<bool>(), "The preview body is required.");
        Assert.Equal("#/components/schemas/PreviewReportRequest", Ref(preview?["content"]));
        var explain = Operation(openApi, "/reports/explain", "post")["requestBody"];
        Assert.True(explain?["required"]?.GetValue<bool>(), "The explain body is required.");
        Assert.Equal("#/components/schemas/ExplainReportCellRequest", Ref(explain?["content"]));
    }

    public static TheoryData<string, string[]> Parameters() => new()
    {
        // name:in:required:type[:format]
        { "/reports", [] },
        { "/reports/run/{code}", ["code:path:true:string", "from:query:false:string:date", "to:query:true:string:date", "knownAt:query:false:string:date-time", "dimension:query:false:array"] },
        { "/reports/gl-detail", ["from:query:true:string:date", "to:query:true:string:date", "accounts:query:false:string", "knownAt:query:false:string:date-time", "dimension:query:false:array", "limit:query:false:integer", "after:query:false:string"] },
        { "/reports/aged/{kind}", ["kind:path:true:string", "asOf:query:true:string:date", "buckets:query:false:string"] },
    };

    [Theory]
    [MemberData(nameof(Parameters))]
    public void GR20_the_GET_routes_have_exactly_their_path_and_query_parameters(string path, string[] expected)
    {
        var operation = Operation(Shipped().ToOpenApi(), path, "get");
        var parameters = operation["parameters"] is JsonArray list ? list.Select(p => Obj(p, "parameter")).ToArray() : [];

        Assert.Equal(expected.Select(e => string.Join(":", e.Split(':').Take(3))).ToArray(), parameters.Select(p => $"{p["name"]}:{p["in"]}:{(p["required"]?.GetValue<bool>() ?? false).ToString().ToLowerInvariant()}").ToArray());
        foreach (var (spec, parameter) in expected.Zip(parameters))
        {
            var parts = spec.Split(':');
            Assert.True(Types(parameter["schema"]).Contains(parts[3]), $"{path} {parts[0]} must be {parts[3]}; got {parameter["schema"]?.ToJsonString()}");
            if (parts.Length > 4)
            {
                Assert.Equal(parts[4], parameter["schema"]?["format"]?.GetValue<string>());
            }
        }
    }

    [Fact]
    public void GR20_the_aged_kind_is_receivables_or_payables_and_dimension_repeats()
    {
        var openApi = Shipped().ToOpenApi();
        var aged = Arr(Operation(openApi, "/reports/aged/{kind}", "get")["parameters"], "parameters");
        Assert.Equal(["receivables", "payables"], EnumValues(aged.Single(p => p?["name"]?.GetValue<string>() == "kind")?["schema"]));

        var dimension = Obj(Arr(Operation(openApi, "/reports/run/{code}", "get")["parameters"], "parameters").Single(p => p?["name"]?.GetValue<string>() == "dimension"), "dimension");
        Assert.True(dimension["explode"]?.GetValue<bool>(), "dimension=DEPT:ADMIN&dimension=AREA:N");
        Assert.Contains("string", Types(dimension["schema"]?["items"]));
    }

    [Fact]
    public void GR20_the_checked_in_OpenAPI_has_the_report_routes()
    {
        var checkedIn = JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", ContractFiles.OpenApi)))!;

        foreach (var (path, method, operationId) in new[]
        {
            ("/reports", "get", "list_reports"), ("/reports/run/{code}", "get", "run_report"), ("/reports/gl-detail", "get", "get_gl_detail"),
            ("/reports/aged/{kind}", "get", "get_aged_report"), ("/reports/preview", "post", "preview_report"), ("/reports/explain", "post", "explain_report_cell"),
        })
        {
            Assert.Equal(operationId, checkedIn["paths"]?[path]?[method]?["operationId"]?.GetValue<string>());
        }

        Assert.NotNull(checkedIn["components"]?["schemas"]?[nameof(ReportResult)]);
    }

    // ---- GR21: the record schemas -------------------------------------------------------------------------------------------

    /// <summary>The record's wire members: its public instance properties in declaration order (positional, then init-only).</summary>
    private static string[] WireMembers(Type record) =>
        [.. record.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(p => p.MetadataToken).Select(p => CamelCase(p.Name))];

    [Theory]
    [InlineData(typeof(ReportCatalogEntry))]
    [InlineData(typeof(ReportResult))]
    [InlineData(typeof(GlDetailPage))]
    [InlineData(typeof(AgedReport))]
    [InlineData(typeof(CellExplanation))]
    public void GR21_each_answer_schema_is_made_from_its_record(Type record)
    {
        var schema = Obj(Shipped().ToOpenApi()["components"]?["schemas"]?[record.Name], "components.schemas." + record.Name);
        var properties = Obj(schema["properties"], record.Name + ".properties");

        Assert.Equal(WireMembers(record).Order(StringComparer.Ordinal), properties.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal(WireMembers(record).Order(StringComparer.Ordinal), Arr(schema["required"], "required").Select(r => r!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.False(schema["additionalProperties"]?.GetValue<bool>() ?? true, $"{record.Name} must not allow additional properties");
    }

    [Fact]
    public void GR21_the_result_carries_its_translations_and_amounts_as_numbers()
    {
        var result = Obj(Shipped().ToOpenApi()["components"]?["schemas"]?[nameof(ReportResult)], nameof(ReportResult));

        Assert.NotNull(result["properties"]?["translations"]);
        Assert.Contains("integer", Types(result["properties"]?["journalPosition"]));
        Assert.Equal("date", result["properties"]?["from"]?["format"]?.GetValue<string>());
    }

    [Fact]
    public void GR21_the_catalogue_entry_enums_are_kebab_case()
    {
        var entry = Obj(Shipped().ToOpenApi()["components"]?["schemas"]?[nameof(ReportCatalogEntry)], nameof(ReportCatalogEntry));

        Assert.Equal(["statement", "gl-detail", "aged-receivables", "aged-payables", "vat-reconciliation"], EnumValues(entry["properties"]?["kind"]));
        Assert.Equal(["period", "as-of"], EnumValues(entry["properties"]?["parameters"]));
    }

    [Fact]
    public void GR21_the_request_bodies_are_the_named_records()
    {
        var schemas = Obj(Shipped().ToOpenApi()["components"]?["schemas"], "components.schemas");

        var preview = Obj(schemas["PreviewReportRequest"], "PreviewReportRequest");
        Assert.Equal(["definition", "parameters"], Obj(preview["properties"], "properties").Select(p => p.Key).ToArray());
        Assert.False(preview["additionalProperties"]?.GetValue<bool>() ?? true, "No additional properties.");

        var explain = Obj(schemas["ExplainReportCellRequest"], "ExplainReportCellRequest");
        Assert.Equal(["query", "maxLines"], Obj(explain["properties"], "properties").Select(p => p.Key).ToArray());
        Assert.Contains("integer", Types(explain["properties"]?["maxLines"]));
        Assert.False(explain["additionalProperties"]?.GetValue<bool>() ?? true, "No additional properties.");

        Assert.Null(schemas["PreviewBody"]);
        Assert.Null(schemas["ExplainBody"]);
    }

    // ---- GR22: MCP read tools -------------------------------------------------------------------------------------------

    // mcp-parity decision 7: preview_report is a read tool too.
    private static readonly string[] ReportTools = ["list_reports", "run_report", "get_gl_detail", "get_aged_report", "preview_report", "explain_report_cell"];

    private static JsonObject[] ToolsOf(JsonNode mcp) => [.. Arr(mcp["tools"], "tools").Select(t => Obj(t, "tool"))];

    [Fact]
    public void GR22_the_six_report_tools_are_among_the_declared_endpoint_tools_after_execute_plan()
    {
        var tools = ToolsOf(Shipped().ToMcpTools()).Select(t => t["name"]!.GetValue<string>()).ToList();
        var executePlan = tools.IndexOf("execute_plan");

        Assert.True(executePlan >= 0, "execute_plan must be listed.");
        Assert.Equal(ReportTools, tools.Where(ReportTools.Contains).ToArray());
        Assert.All(ReportTools, name => Assert.True(tools.IndexOf(name) > executePlan, $"{name} must follow execute_plan."));
        Assert.Contains("preview_report", tools);
    }

    public static TheoryData<string, string[], string[]> ToolArguments() => new()
    {
        { "list_reports", [], [] },
        { "run_report", ["code", "from", "to", "knownAt", "dimension"], ["code", "to"] },
        { "get_gl_detail", ["from", "to", "accounts", "knownAt", "dimension", "limit", "after"], ["from", "to"] },
        { "get_aged_report", ["kind", "asOf", "buckets"], ["asOf", "kind"] },
        { "preview_report", ["definition", "parameters"], ["definition", "parameters"] },
        { "explain_report_cell", ["query", "maxLines"], ["query"] },
    };

    [Theory]
    [MemberData(nameof(ToolArguments))]
    public void GR22_each_report_tool_takes_its_route_inputs_and_is_read_only(string name, string[] properties, string[] required)
    {
        var tool = ToolsOf(Shipped().ToMcpTools()).Single(t => t["name"]?.GetValue<string>() == name);
        var input = Obj(tool["inputSchema"], name + ".inputSchema");

        Assert.Equal(properties, (input["properties"] as JsonObject)?.Select(p => p.Key).ToArray() ?? []);
        Assert.Equal(required, (input["required"] as JsonArray)?.Select(r => r!.GetValue<string>()).Order(StringComparer.Ordinal).ToArray() ?? []);
        Assert.False(input["additionalProperties"]?.GetValue<bool>() ?? true, "Unknown arguments are refused.");
        Assert.True(tool["annotations"]?["readOnlyHint"]?.GetValue<bool>(), $"{name} only reads.");
        Assert.False(tool["annotations"]?["destructiveHint"]?.GetValue<bool>() ?? true, $"{name} destroys nothing.");
        ProviderSchema.AssertSafe(input, name);
    }

    [Fact]
    public void GR22_the_aged_tool_names_the_two_kinds()
    {
        var tool = ToolsOf(Shipped().ToMcpTools()).Single(t => t["name"]?.GetValue<string>() == "get_aged_report");

        Assert.Equal(["receivables", "payables"], EnumValues(tool["inputSchema"]?["properties"]?["kind"]));
        Assert.Equal("date", tool["inputSchema"]?["properties"]?["asOf"]?["format"]?.GetValue<string>());
    }

    [Fact]
    public void GR22_the_checked_in_tools_have_the_report_tools_and_the_UI_metadata_has_no_report_route()
    {
        var checkedIn = JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", ContractFiles.McpTools)))!;
        Assert.Equal(ReportTools, ToolsOf(checkedIn).Select(t => t["name"]!.GetValue<string>()).Where(ReportTools.Contains).ToArray());

        var ui = Shipped().ToUiMetadata().ToJsonString();
        foreach (var text in new[] { "run_report", "get_gl_detail", "explain_report_cell", "PreviewReportRequest", "/reports/run/" })
        {
            Assert.DoesNotContain(text, ui, StringComparison.Ordinal);
        }
    }
}

/// <summary>An answer whose server leaves some members out (spec GR33).</summary>
/// <param name="Name">Always written.</param>
/// <param name="Plain">Nullable but always written (as null).</param>
/// <param name="Note">Left out when not given.</param>
/// <param name="Remark">Left out when null.</param>
/// <param name="Count">Left out when 0.</param>
public sealed record ToyAnswerWithOmissions(
    string Name,
    string? Plain,
    Optional<string?>? Note,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Remark,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int Count);

/// <summary>A record used both as a request and as an answer (spec GR34).</summary>
/// <param name="Text">The text.</param>
/// <param name="Note">An optional note.</param>
public sealed record ToyEcho(string Text, string? Note);

/// <summary>
/// docs/specs/generated-module-routes.md GR33–GR35 (review of #376): an answer schema requires only what the server
/// always writes; a record cannot be both a request and an answer; query parameters carry their hints as descriptions,
/// and every query parameter of the report routes has one. No Docker.
/// </summary>
public sealed class GeneratedModuleRouteReviewTests
{
    private static JsonObject Obj(JsonNode? node, string what) =>
        node as JsonObject ?? throw new InvalidOperationException($"{what} must be a JSON object; got {node?.ToJsonString() ?? "nothing"}");

    private static JsonArray Arr(JsonNode? node, string what) =>
        node as JsonArray ?? throw new InvalidOperationException($"{what} must be a JSON array; got {node?.ToJsonString() ?? "nothing"}");

    private static ContractSet Shipped() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels);

    // ---- GR33: what an answer schema requires ----------------------------------------------------------------------------

    [Fact]
    public void GR33_an_answer_requires_only_the_members_the_server_always_writes()
    {
        var endpoint = new EndpointContract("GET", "/toy/omissions", "get_toy_omissions", "Omissions", "An answer with members left out.", null, typeof(ToyAnswerWithOmissions), "The answer.", [], []);
        var schema = Obj(ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.omissions", endpoint)])).ToOpenApi()["components"]?["schemas"]?[nameof(ToyAnswerWithOmissions)], nameof(ToyAnswerWithOmissions));

        Assert.Equal(["count", "name", "note", "plain", "remark"], Obj(schema["properties"], "properties").Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["name", "plain"], Arr(schema["required"], "required").Select(r => r!.GetValue<string>()).Order(StringComparer.Ordinal).ToArray());
    }

    // ---- GR34: a record is a request or an answer, not both ---------------------------------------------------------------

    [Fact]
    public void GR34_a_record_used_as_a_request_and_as_an_answer_is_a_generation_problem()
    {
        var post = new EndpointContract("POST", "/toy/echo", "post_toy_echo", "Echo", "Takes an echo.", typeof(ToyEcho), typeof(ToyLedgerPage), "Taken.", [], []);
        var get = new EndpointContract("GET", "/toy/echo/last", "get_toy_echo", "Last echo", "Answers the last echo.", null, typeof(ToyEcho), "The echo.", [], []);

        var error = Assert.Throws<ContractGenerationException>(() => ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.echo", post, get)])).ToOpenApi());

        var text = error.Message + "\n" + string.Join("\n", error.Problems);
        Assert.Contains(nameof(ToyEcho), text, StringComparison.Ordinal);
        Assert.Contains("post_toy_echo", text, StringComparison.Ordinal);
        Assert.Contains("get_toy_echo", text, StringComparison.Ordinal);
    }

    [Fact]
    public void GR34_the_same_record_as_the_answer_of_two_routes_is_fine()
    {
        // ReportResult answers both run_report and preview_report.
        var first = new EndpointContract("GET", "/toy/echo/a", "get_toy_echo_a", "A", "A.", null, typeof(ToyEcho), "A.", [], []);
        var second = new EndpointContract("GET", "/toy/echo/b", "get_toy_echo_b", "B", "B.", null, typeof(ToyEcho), "B.", [], []);

        var openApi = ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.echo", first, second)])).ToOpenApi();

        Assert.NotNull(openApi["components"]?["schemas"]?[nameof(ToyEcho)]);
    }

    // ---- GR35: parameter descriptions ------------------------------------------------------------------------------------

    [Fact]
    public void GR35_a_query_members_hint_is_the_parameters_and_the_tool_propertys_description()
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.ledger", ToyLedgerEndpoints.Ledger())]));

        var parameter = Arr(contracts.ToOpenApi()["paths"]?[ToyLedgerEndpoints.LedgerPath]?["get"]?["parameters"], "parameters")
            .Single(p => p?["name"]?.GetValue<string>() == "dimension");
        Assert.Equal(ToyLedgerQuery.DimensionHint, parameter?["description"]?.GetValue<string>());

        var tool = Arr(contracts.ToMcpTools()["tools"], "tools").Single(t => t?["name"]?.GetValue<string>() == "get_toy_ledger");
        Assert.Equal(ToyLedgerQuery.DimensionHint, tool?["inputSchema"]?["properties"]?["dimension"]?["description"]?.GetValue<string>());
    }

    public static TheoryData<string, string> ReportGetRoutes() => new()
    {
        { "/reports/run/{code}", "run_report" },
        { "/reports/gl-detail", "get_gl_detail" },
        { "/reports/aged/{kind}", "get_aged_report" },
    };

    [Theory]
    [MemberData(nameof(ReportGetRoutes))]
    public void GR35_every_parameter_of_the_report_routes_has_a_description_in_the_OpenAPI_and_the_tool(string path, string tool)
    {
        var contracts = Shipped();
        var parameters = Arr(contracts.ToOpenApi()["paths"]?[path]?["get"]?["parameters"], path + " parameters").Select(p => Obj(p, "parameter")).ToArray();
        var properties = Obj(Arr(contracts.ToMcpTools()["tools"], "tools").Select(t => Obj(t, "tool")).Single(t => t["name"]?.GetValue<string>() == tool)["inputSchema"]?["properties"], tool + " properties");

        Assert.NotEmpty(parameters);
        foreach (var parameter in parameters)
        {
            var name = parameter["name"]!.GetValue<string>();
            Assert.False(string.IsNullOrWhiteSpace(parameter["description"]?.GetValue<string>()), $"{path} parameter {name} needs a description.");
            Assert.False(string.IsNullOrWhiteSpace(properties[name]?["description"]?.GetValue<string>()), $"{tool} argument {name} needs a description.");
        }
    }

    [Fact]
    public void GR35_the_dimension_and_buckets_descriptions_say_their_format()
    {
        var openApi = Shipped().ToOpenApi();
        string Description(string path, string name) =>
            Arr(openApi["paths"]?[path]?["get"]?["parameters"], path).Single(p => p?["name"]?.GetValue<string>() == name)?["description"]?.GetValue<string>() ?? "";

        Assert.Contains("CODE:VALUE", Description("/reports/run/{code}", "dimension"), StringComparison.Ordinal);
        Assert.Contains("CODE:VALUE", Description("/reports/gl-detail", "dimension"), StringComparison.Ordinal);
        Assert.Contains("comma", Description("/reports/aged/{kind}", "buckets"), StringComparison.OrdinalIgnoreCase);

        var checkedIn = JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", ContractFiles.McpTools)))!;
        var run = Arr(checkedIn["tools"], "tools").Single(t => t?["name"]?.GetValue<string>() == "run_report");
        Assert.Contains("CODE:VALUE", run?["inputSchema"]?["properties"]?["dimension"]?["description"]?.GetValue<string>() ?? "", StringComparison.Ordinal);
    }
}
