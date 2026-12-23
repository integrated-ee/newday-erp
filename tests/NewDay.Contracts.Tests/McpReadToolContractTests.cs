using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Documents;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>The generic read tools of docs/specs/mcp-parity.md decision 3, then <c>describe_read</c>, in decision 10's order.</summary>
public static class McpReadTools
{
    /// <summary>The generic read tools in decision 3's table order and the fixed tool <c>describe_read</c> after them.</summary>
    public static readonly string[] Generic =
        ["list_companies", "get_queue", "query", "get_record", "lookup", "get_principal", "get_history", "search", "get_approval", "describe_read"];

    /// <summary>The company-scoped ones: everything but <c>list_companies</c>, listed only when the read check passes.</summary>
    public static readonly string[] CompanyScoped = [.. Generic.Skip(1)];

    /// <summary>The camelCase wire names of a record's members, in declaration order.</summary>
    public static string[] Members(Type record) =>
        [.. record.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name != "EqualityContract").Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))];
}

/// <summary>
/// docs/specs/mcp-parity.md decision 3, MP103 and MP107 (#578 increment 2): the generic read routes (seven, and
/// <c>search</c> as the eighth by docs/specs/global-search.md, #122) are declared once in <see cref="ReadRoutes.All"/>, each with its input record, and the records and routes agree. No Docker.
/// </summary>
public sealed class McpReadRouteDeclarationTests
{
    /// <summary>Decision 3's table: route, tool, input record.</summary>
    public static TheoryData<int, string, string, string, Type?> Table() => new()
    {
        { 0, "GET", "/companies", "list_companies", typeof(CompaniesReadInput) },
        { 1, "GET", "/queue", "get_queue", typeof(QueueReadInput) },
        { 2, "GET", "/queries/{name}", "query", typeof(QueryReadInput) },
        { 3, "GET", "/records/{entity}/{id}", "get_record", typeof(RecordReadInput) },
        { 4, "GET", "/lookup/{entity}", "lookup", typeof(LookupReadInput) },
        { 5, "GET", "/principals/{id}", "get_principal", typeof(PrincipalReadInput) },
        { 6, "GET", "/history/{category}/{key}", "get_history", typeof(HistoryReadInput) },
        { 7, "GET", "/search", "search", typeof(SearchReadInput) }, // docs/specs/global-search.md (#122)
        { 8, "GET", "/approvals/{approvalId}", "get_approval", typeof(ApprovalReadInput) }, // docs/specs/approval-review-card.md (#116)
    };

    [Fact]
    public void Decision_3_ReadRoutes_All_is_the_routes_in_the_table_order_and_the_later_specs_after_them()
    {
        Assert.Equal(
            ["list_companies", "get_queue", "query", "get_record", "lookup", "get_principal", "get_history", "search", "get_approval"],
            ReadRoutes.All.Select(r => r.ToolName).ToArray());
    }

    [Theory]
    [MemberData(nameof(Table))]
    public void Decision_3_each_route_is_declared_with_todays_path_its_tool_name_and_its_input_record(int index, string method, string path, string tool, Type? input)
    {
        var route = ReadRoutes.All[index];

        Assert.Equal((method, path, tool, input), (route.Method, route.Path, route.ToolName, route.Input));
        Assert.False(string.IsNullOrWhiteSpace(route.Title), $"{tool} needs a title.");
        Assert.False(string.IsNullOrWhiteSpace(route.Description), $"{tool} needs a description.");
        Assert.NotNull(route.Response);
    }

    [Fact]
    public void Decision_3_the_paths_are_the_read_surfaces_paths_so_REST_clients_see_no_change()
    {
        Assert.Equal(
            [ReadPaths.Companies, ReadPaths.Queue, ReadPaths.Query, ReadPaths.Record, ReadPaths.Lookup, ReadPaths.Principal, ContractEndpoints.HistoryPath, "/search", "/approvals/{approvalId}"],
            ReadRoutes.All.Select(r => r.Path).ToArray());
    }

    [Fact]
    public void Decision_3_the_record_and_principal_routes_answer_their_response_records()
    {
        Assert.Equal(typeof(RecordResponse), ReadRoutes.All.Single(r => r.ToolName == "get_record").Response);
        Assert.Equal(typeof(PrincipalResponse), ReadRoutes.All.Single(r => r.ToolName == "get_principal").Response);
    }

    [Theory]
    [InlineData("query", "Query a list")]
    [InlineData("get_record", "Read a record")]
    [InlineData("lookup", "Look up values")]
    [InlineData("get_history", "Record history")]
    public void Labels_the_tool_titles_are_the_specs(string tool, string title) =>
        Assert.Equal(title, ReadRoutes.All.Single(r => r.ToolName == tool).Title);

    [Fact]
    public void Labels_the_query_description_tells_the_agent_to_describe_the_list_first_and_what_redacted_means()
    {
        var description = ReadRoutes.All.Single(r => r.ToolName == "query").Description;

        Assert.Equal(
            "Reads one page of a list (name from `describe_read` or the enum), with its filters in `params`, `q` to search, `sort`, `limit` (at most 500) and `after` for the next page. Call `describe_read` first to learn a list's filters. Members listed in `redacted` hold text from outside the company and are hidden from agents.",
            description);
    }

    // ---- The input records (decision 3's table, camelCase on the wire) ---------------------------------------------------

    [Theory]
    [InlineData(typeof(QueueReadInput), new[] { "limit", "after" })]
    [InlineData(typeof(QueryReadInput), new[] { "name", "params", "q", "sort", "limit", "after" })]
    [InlineData(typeof(RecordReadInput), new[] { "entity", "id" })]
    [InlineData(typeof(LookupReadInput), new[] { "entity", "q", "limit", "params" })]
    [InlineData(typeof(PrincipalReadInput), new[] { "id" })]
    [InlineData(typeof(HistoryReadInput), new[] { "category", "key" })]
    [InlineData(typeof(SearchReadInput), new[] { "q", "types", "limit" })]
    [InlineData(typeof(ApprovalReadInput), new[] { "approvalId" })]
    [InlineData(typeof(DescribeReadInput), new[] { "kind", "name" })]
    public void Decision_3_each_input_record_has_exactly_the_tables_members(Type record, string[] members) =>
        Assert.Equal(members, McpReadTools.Members(record));

    [Fact]
    public void Decision_3_get_history_takes_no_include_free_text_because_the_MCP_caller_is_a_redacted_reader() =>
        Assert.DoesNotContain("includeFreeText", McpReadTools.Members(typeof(HistoryReadInput)));

    // ---- MP107: every path parameter and every fixed parameter the route parses is a member -------------------------------

    private static string[] PathParameters(string template) =>
        [.. template.Split('/').Where(s => s.StartsWith('{')).Select(s => s.Trim('{', '}'))];

    [Fact]
    public void MP107_every_path_parameter_of_a_route_is_a_member_of_its_input_record()
    {
        foreach (var route in ReadRoutes.All)
        {
            var parameters = PathParameters(route.Path);
            if (route.Input is null)
            {
                Assert.Empty(parameters);
                continue;
            }

            Assert.All(parameters, p => Assert.Contains(p, McpReadTools.Members(route.Input)));
        }
    }

    [Theory]
    [InlineData("query", new[] { "limit", "after", "q", "sort" })]
    [InlineData("lookup", new[] { "q", "limit" })]
    [InlineData("get_queue", new[] { "limit", "after" })]
    public void MP107_every_fixed_parameter_the_route_parses_is_a_member_of_its_input_record(string tool, string[] parsed)
    {
        var input = ReadRoutes.All.Single(r => r.ToolName == tool).Input;

        Assert.NotNull(input);
        Assert.All(parsed, p => Assert.Contains(p, McpReadTools.Members(input)));
    }
}

/// <summary>
/// docs/specs/mcp-parity.md decisions 3, 4, 6, 10 and 12, MP2, MP43, MP102 and MP103 (#578 increment 2): the generic read
/// tools and <c>describe_read</c> are generated after the declared endpoint tools; their schemas come from the input
/// records with the catalog's enums; the read paths of the OpenAPI document come from <see cref="ReadRoutes.All"/>; the four
/// file and document routes are declared. No Docker.
/// </summary>
public sealed class McpReadToolGenerationTests
{
    private static ModuleCatalog ShippedCatalog() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());

    private static ContractSet Shipped() =>
        ContractSet.Generate(ShippedCatalog()).WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels);

    private static JsonObject[] Tools(JsonNode mcp) => [.. Arr(mcp["tools"]).Select(Obj)];

    private static string[] Names(JsonNode mcp) => [.. Tools(mcp).Select(t => Str(t["name"]))];

    private static JsonObject Tool(JsonNode mcp, string name) =>
        Tools(mcp).SingleOrDefault(t => Str(t["name"]) == name) ?? throw new Xunit.Sdk.XunitException($"No MCP tool {name}; tools from simulate on: {string.Join(", ", Names(mcp).SkipWhile(n => n != "simulate"))}");

    private static JsonObject Input(JsonObject tool) => Obj(tool["inputSchema"]);

    private static JsonObject Property(JsonObject tool, string name) =>
        Obj(Obj(Input(tool)["properties"])[name] ?? throw new Xunit.Sdk.XunitException($"{Str(tool["name"])} has no argument {name}."));

    private static string[] PropertyNames(JsonObject tool) => Input(tool)["properties"] is JsonObject properties ? [.. properties.Select(p => p.Key)] : [];

    private static string[] Required(JsonObject tool) => Input(tool)["required"] is JsonArray r ? [.. Strings(r).Order(StringComparer.Ordinal)] : [];

    private static bool? Hint(JsonObject tool, string hint) => tool["annotations"]?[hint]?.GetValue<bool>();

    // ---- Decision 10: the order ------------------------------------------------------------------------------------------

    [Fact]
    public void Decision_10_with_no_declared_endpoint_the_generic_reads_and_describe_read_follow_execute_plan()
    {
        var names = Names(ToyHost.ToyContracts().ToMcpTools());

        Assert.Equal(["toy_deposit", "toy_issue_invoice", "toy_open_account", "simulate", "explain", "execute_plan", .. McpReadTools.Generic], names);
    }

    [Fact]
    public void Decision_10_the_generic_reads_come_after_the_declared_endpoint_tools_and_describe_read_last()
    {
        var read = new EndpointContract("GET", "/toy/a", "get_toy_a", "A", "Reads A.", null, typeof(ToyLedgerPage), "A.", [], []) { Operation = "toy.read", AgentReadable = true };
        var write = new EndpointContract("POST", "/toy/b", "post_toy_b", "B", "Changes B.", typeof(ToyTransferRequest), typeof(ToyLedgerPage), "B.", [], []) { Operation = "toy.write", AgentWritable = true };
        var contracts = ContractSet.Generate(ModuleCatalog.Build([new ToyModule(), new DeclaringModule("toy.a", read), new DeclaringModule("toy.b", write)]));

        Assert.Equal(
            ["toy_deposit", "toy_issue_invoice", "toy_open_account", "simulate", "explain", "execute_plan", "get_toy_a", "post_toy_b", .. McpReadTools.Generic],
            Names(contracts.ToMcpTools()));
    }

    [Fact]
    public void Decision_10_on_the_shipped_catalog_the_agent_endpoints_follow_execute_plan_in_catalog_order_then_the_generic_reads()
    {
        var catalog = ShippedCatalog();
        var names = Names(Shipped().ToMcpTools());
        var endpoints = catalog.Endpoints.Where(e => e.Contract.AgentReadable || e.Contract.AgentWritable).Select(e => e.Contract.OperationId).ToArray();

        var executePlan = Array.IndexOf(names, "execute_plan");
        Assert.True(executePlan > 0, "execute_plan must be listed after the command tools.");
        Assert.Equal([.. endpoints, .. McpReadTools.Generic], names.Skip(executePlan + 1).ToArray());
    }

    [Fact]
    public void MP1_the_four_file_and_document_tools_are_among_the_declared_endpoint_tools()
    {
        var names = Names(Shipped().ToMcpTools());
        var firstGeneric = Array.IndexOf(names, "list_companies");

        foreach (var tool in new[] { "download_payment_file", "get_attachment_content", "get_document_status", "preview_document" })
        {
            var at = Array.IndexOf(names, tool);
            Assert.True(at > Array.IndexOf(names, "execute_plan") && at < firstGeneric, $"{tool} must be a declared endpoint tool between execute_plan and the generic reads.");
        }
    }

    [Fact]
    public void Decision_10_no_generic_tool_name_collides_with_a_command_or_endpoint_tool_and_none_has_a_module_prefix()
    {
        var contracts = Shipped();
        var names = Names(contracts.ToMcpTools());

        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.All(McpReadTools.Generic, n => Assert.Null(contracts.FindCommand(n)));
        Assert.All(McpReadTools.Generic, n => Assert.Single(names, x => x == n));
        Assert.DoesNotContain("run_query", names);
    }

    // ---- MP2: query and get_record ---------------------------------------------------------------------------------------

    [Fact]
    public void MP2_query_takes_a_name_from_the_enum_of_the_company_queries_in_contracts_order_and_the_fixed_parameters()
    {
        var contracts = Shipped();
        var query = Tool(contracts.ToMcpTools(), "query");
        var queries = Arr(contracts.ToUiMetadata()["queries"]).Select(q => Str(Obj(q)["name"])).ToArray();

        Assert.Equal(["name", "params", "q", "sort", "limit", "after"], PropertyNames(query));
        Assert.Equal(["name"], Required(query));
        Assert.Equal(queries, Strings(Property(query, "name")["enum"]));
        Assert.Equal(104, queries.Length); // changed cycle members (#983): cost.cycle-changed-members
        var limit = Property(query, "limit");
        Assert.Equal((1m, 500m), (Num(limit["minimum"]), Num(limit["maximum"])));
        Assert.Contains("integer", Types(limit["type"]));
    }

    [Fact]
    public void MP2_get_record_takes_an_entity_from_the_enum_of_the_record_entities_and_an_id_both_required()
    {
        var contracts = Shipped();
        var record = Tool(contracts.ToMcpTools(), "get_record");
        var entities = Arr(contracts.ToUiMetadata()["records"]).Select(r => Str(Obj(r)["entity"])).ToArray();

        Assert.Equal(["entity", "id"], PropertyNames(record));
        Assert.Equal(["entity", "id"], Required(record));
        Assert.Equal(entities, Strings(Property(record, "entity")["enum"]));
        Assert.Equal(66, entities.Length); // sales-invoice-drafts (#350): sales-invoice-draft
    }

    [Theory]
    [InlineData("query")]
    [InlineData("get_record")]
    [InlineData("lookup")]
    [InlineData("get_queue")]
    [InlineData("list_companies")]
    [InlineData("get_principal")]
    [InlineData("get_history")]
    [InlineData("search")]
    [InlineData("get_approval")]
    [InlineData("describe_read")]
    public void MP2_each_generic_read_tool_is_read_only_not_destructive_idempotent_closed_world_and_provider_safe_unchanged(string name)
    {
        var tool = Tool(Shipped().ToMcpTools(), name);
        var input = Input(tool);

        Assert.Equal((true, false, true, false), (Hint(tool, "readOnlyHint"), Hint(tool, "destructiveHint"), Hint(tool, "idempotentHint"), Hint(tool, "openWorldHint")));
        Assert.True(JsonNode.DeepEquals(McpToolSchema.ProviderSafe(Obj(input.DeepClone())), input), $"{name}'s schema must pass ProviderSafe unchanged: {input.ToJsonString()}");
        Assert.Equal(["object"], Types(input["type"]));
        Assert.False(input["additionalProperties"]?.GetValue<bool>() ?? true, $"{name} refuses unknown arguments.");
        Assert.False(Obj(input["properties"]).ContainsKey("provenance"), $"{name} only reads: no provenance.");
    }

    [Fact]
    public void Decision_2_lookup_takes_an_entity_from_the_enum_of_the_lookups_and_limit_1_to_100()
    {
        var contracts = Shipped();
        var lookup = Tool(contracts.ToMcpTools(), "lookup");
        var entities = Arr(contracts.ToUiMetadata()["lookups"]).Select(l => Str(Obj(l)["entity"])).ToArray();

        Assert.Equal(["entity", "q", "limit", "params"], PropertyNames(lookup));
        Assert.Equal(["entity"], Required(lookup));
        Assert.Equal(entities, Strings(Property(lookup, "entity")["enum"]));
        var limit = Property(lookup, "limit");
        Assert.Equal((1m, 100m), (Num(limit["minimum"]), Num(limit["maximum"])));
    }

    [Theory]
    [InlineData("get_queue", new[] { "limit", "after" }, new string[0])]
    [InlineData("list_companies", new[] { "includeArchived" }, new string[0])]
    [InlineData("get_principal", new[] { "id" }, new[] { "id" })]
    [InlineData("get_history", new[] { "category", "key" }, new[] { "category", "key" })]
    [InlineData("search", new[] { "q", "types", "limit" }, new[] { "q" })]
    [InlineData("get_approval", new[] { "approvalId" }, new[] { "approvalId" })]
    [InlineData("describe_read", new[] { "kind", "name" }, new[] { "kind", "name" })]
    public void Decision_3_the_other_tools_take_their_records_members(string name, string[] properties, string[] required)
    {
        var tool = Tool(Shipped().ToMcpTools(), name);

        Assert.Equal(properties, PropertyNames(tool));
        Assert.Equal(required, Required(tool));
    }

    [Fact]
    public void Decision_12_params_is_a_map_of_string_lists()
    {
        foreach (var name in new[] { "query", "lookup" })
        {
            var parameters = Property(Tool(Shipped().ToMcpTools(), name), "params");

            Assert.Contains("object", Types(parameters["type"]));
            var values = Obj(parameters["additionalProperties"]);
            Assert.Contains("array", Types(values["type"]));
            Assert.Equal(["string"], Types(Obj(values["items"])["type"]).Where(t => t != "null").ToArray());
        }
    }

    [Fact]
    public void Decision_3_describe_read_takes_a_kind_of_query_record_or_lookup_and_has_the_specs_title()
    {
        var tool = Tool(Shipped().ToMcpTools(), "describe_read");

        Assert.Equal(["query", "record", "lookup"], Strings(Property(tool, "kind")["enum"]));
        Assert.Equal("Describe a list, record or lookup", Str(tool["title"]));
    }

    [Fact]
    public void Decision_3_the_toy_catalogs_query_enum_lists_its_queries()
    {
        // The toy catalog has one query (the kernel's activity.list): the enum is generated from the catalog, not fixed.
        var contracts = ToyHost.ToyContracts();
        var query = Tool(contracts.ToMcpTools(), "query");
        var queries = Arr(contracts.ToUiMetadata()["queries"]).Select(q => Str(Obj(q)["name"])).ToArray();

        Assert.NotEmpty(queries);
        Assert.Equal(queries, Strings(Property(query, "name")["enum"]));
    }

    // ---- MP102 / MP103 ---------------------------------------------------------------------------------------------------

    [Fact]
    public void MP103_each_generic_tool_comes_from_its_read_route_title_and_description()
    {
        var mcp = Shipped().ToMcpTools();

        foreach (var route in ReadRoutes.All)
        {
            var tool = Tool(mcp, route.ToolName);
            Assert.Equal(route.Title, Str(tool["title"]));
            Assert.Contains(route.Description, Str(tool["description"]), StringComparison.Ordinal);
        }
    }

    // ---- Decision 3: the OpenAPI read paths come from ReadRoutes.All -----------------------------------------------------

    [Fact]
    public void Decision_3_every_read_route_is_in_the_OpenAPI_with_its_tool_name_as_operation_id()
    {
        foreach (var openApi in new[] { Shipped().ToOpenApi(), ToyHost.ToyContracts().ToOpenApi() })
        {
            foreach (var route in ReadRoutes.All)
            {
                var operation = Obj(openApi["paths"]?[route.Path]?[route.Method.ToLowerInvariant()]);
                Assert.Equal(route.ToolName, Str(operation["operationId"]));
            }

            Assert.Equal("query", Str(openApi["paths"]?["/queries/{name}"]?["get"]?["operationId"]));
            Assert.DoesNotContain("\"run_query\"", openApi.ToJsonString(), StringComparison.Ordinal);
            Assert.Equal("list_views", Str(openApi["paths"]?["/views"]?["get"]?["operationId"]));
        }
    }

    [Fact]
    public void Decision_3_each_read_paths_parameters_are_its_records_path_and_fixed_members()
    {
        var openApi = Shipped().ToOpenApi();

        foreach (var route in ReadRoutes.All.Where(r => r.Input is not null))
        {
            var parameters = Arr(openApi["paths"]?[route.Path]?["get"]?["parameters"]).Select(Obj).ToArray();
            var members = McpReadTools.Members(route.Input!).Where(m => m != "params").ToArray();
            var path = parameters.Where(p => Str(p["in"]) == "path").Select(p => Str(p["name"])).ToArray();
            var query = parameters.Where(p => Str(p["in"]) == "query").Select(p => Str(p["name"])).ToArray();

            Assert.Equal(route.Path.Split('/').Where(s => s.StartsWith('{')).Select(s => s.Trim('{', '}')).ToArray(), path);
            Assert.All(members.Except(path), m => Assert.Contains(m, query));
        }
    }

    // ---- Decision 6: the four declared file and document routes -----------------------------------------------------------

    private static EndpointContract Declared(string operationId) =>
        ShippedCatalog().Endpoints.Select(e => e.Contract).SingleOrDefault(c => c.OperationId == operationId)
        ?? throw new Xunit.Sdk.XunitException($"No declared endpoint {operationId}.");

    [Fact]
    public void Decision_6_download_payment_file_is_authorized_by_the_command_payment_file_create_and_answers_xml()
    {
        var contract = Declared("download_payment_file");

        Assert.Equal(("GET", "/bank/payment-files/{fileId}"), (contract.Method, contract.Path));
        Assert.Equal(("payment-file.create", (string?)null), (contract.Command, contract.Operation));
        Assert.True(contract.AgentReadable);
        Assert.Equal(["application/xml"], (contract.Binary?.MediaTypes ?? []).ToArray());
        Assert.Null(contract.Response);
    }

    [Fact]
    public void Decision_6_get_attachment_content_is_the_member_operation_documents_read_and_answers_a_file()
    {
        var contract = Declared("get_attachment_content");

        Assert.Equal(("GET", "/attachments/{id}/content"), (contract.Method, contract.Path));
        Assert.Equal(("documents.read", (string?)null), (contract.Operation, contract.Command));
        Assert.True(contract.AgentReadable);
        Assert.Contains("application/pdf", contract.Binary?.MediaTypes ?? []);
        Assert.Null(contract.Response);
    }

    [Fact]
    public void Decision_6_preview_document_is_the_operation_documents_preview_and_answers_pdf_or_html()
    {
        var contract = Declared("preview_document");

        Assert.Equal(("POST", "/documents/{documentType}/{number}/preview"), (contract.Method, contract.Path));
        Assert.Equal(("documents.preview", (string?)null), (contract.Operation, contract.Command));
        Assert.True(contract.AgentReadable);
        Assert.False(contract.AgentWritable, "A preview stores nothing: it is a read.");
        Assert.Equal(["application/pdf", "text/html"], (contract.Binary?.MediaTypes ?? []).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Decision_6_get_document_status_answers_the_DocumentStatusResponse_record_by_documents_read()
    {
        var contract = Declared("get_document_status");

        Assert.Equal(("GET", "/documents/{documentType}/{number}"), (contract.Method, contract.Path));
        Assert.Equal(("documents.read", (string?)null), (contract.Operation, contract.Command));
        Assert.True(contract.AgentReadable);
        Assert.Equal(typeof(DocumentStatusResponse), contract.Response);
        Assert.Null(contract.Binary);
    }

    [Fact]
    public void Decision_6_the_status_record_has_exactly_the_members_the_hand_built_answer_wrote()
    {
        Assert.Equal(
            ["status", "error", "attachmentId", "fileName", "sha256", "template", "renderedAt", "version", "htmlSha256", "reason", "requested", "versions"],
            McpReadTools.Members(typeof(DocumentStatusResponse)));
        var openApi = Shipped().ToOpenApi();
        var schema = Obj(openApi["components"]?["schemas"]?[nameof(DocumentStatusResponse)]);
        Assert.Equal(
            ["attachmentId", "error", "fileName", "htmlSha256", "reason", "renderedAt", "requested", "sha256", "status", "template", "version", "versions"],
            Keys(schema["properties"]));
        Assert.Equal(
            "#/components/schemas/" + nameof(DocumentStatusResponse),
            Str(openApi["paths"]?["/documents/{documentType}/{number}"]?["get"]?["responses"]?["200"]?["content"]?["application/json"]?["schema"]?["$ref"]));
    }

    [Theory]
    [InlineData("/bank/payment-files/{fileId}", "get", new[] { "application/xml" })]
    [InlineData("/documents/{documentType}/{number}/preview", "post", new[] { "application/pdf", "text/html" })]
    public void Decision_6_a_binary_answer_is_a_binary_string_per_media_type_in_the_OpenAPI(string path, string method, string[] mediaTypes)
    {
        var content = Obj(Shipped().ToOpenApi()["paths"]?[path]?[method]?["responses"]?["200"]?["content"]);

        Assert.Equal(mediaTypes, content.Select(c => c.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.All(content, c =>
        {
            var schema = Obj(Obj(c.Value)["schema"]);
            Assert.Equal(["string"], Types(schema["type"]));
            Assert.Equal("binary", Str(schema["format"]));
        });
    }

    [Fact]
    public void Decision_6_the_attachment_content_answer_is_binary_in_the_OpenAPI_for_every_allowed_media_type()
    {
        var content = Obj(Shipped().ToOpenApi()["paths"]?["/attachments/{id}/content"]?["get"]?["responses"]?["200"]?["content"]);

        Assert.Equal(Declared("get_attachment_content").Binary!.MediaTypes.Order(StringComparer.Ordinal).ToArray(), content.Select(c => c.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.All(content, c => Assert.Equal("binary", Str(Obj(Obj(c.Value)["schema"])["format"])));
    }

    [Fact]
    public void Decision_6_the_file_tools_take_the_routes_parameters_and_their_titles_are_the_specs()
    {
        var mcp = Shipped().ToMcpTools();

        var download = Tool(mcp, "download_payment_file");
        Assert.Equal(["fileId"], PropertyNames(download));
        Assert.Equal(["fileId"], Required(download));
        Assert.Equal("Download a payment file", Str(download["title"]));
        Assert.True(Hint(download, "readOnlyHint"));

        var content = Tool(mcp, "get_attachment_content");
        Assert.Equal(["id"], PropertyNames(content));
        Assert.Equal("Attachment content", Str(content["title"]));

        var status = Tool(mcp, "get_document_status");
        Assert.Equal(["documentType", "number"], PropertyNames(status).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("Document status", Str(status["title"]));

        var preview = Tool(mcp, "preview_document");
        Assert.Equal("Preview a document", Str(preview["title"]));
        Assert.True(Hint(preview, "readOnlyHint"), "A preview stores nothing.");
        Assert.Contains("documentType", PropertyNames(preview));
        Assert.Contains("number", PropertyNames(preview));
        Assert.Contains("format", PropertyNames(preview));
        Assert.Contains("templateCode", PropertyNames(preview));
        Assert.Equal(["documentType", "number"], Required(preview).Where(r => r is "documentType" or "number").ToArray());
        Assert.Contains("documents.admin", Str(preview["description"]), StringComparison.Ordinal);
    }

    // ---- MP43: no tool for inbox content -----------------------------------------------------------------------------------

    [Fact]
    public void MP43_inbox_content_is_no_tool_and_stays_on_the_allow_list()
    {
        var catalog = ShippedCatalog();

        Assert.DoesNotContain(catalog.Endpoints, e => e.Contract.Path == "/inbox/{itemId}/content" && (e.Contract.AgentReadable || e.Contract.AgentWritable));
        Assert.DoesNotContain(Names(Shipped().ToMcpTools()), n => n.Contains("inbox", StringComparison.Ordinal) && n.Contains("content", StringComparison.Ordinal));
        Assert.Contains(McpParity.AllowList, e => e.Method == "GET" && e.Path == "/inbox/{itemId}/content" && !e.Reason.StartsWith("#578", StringComparison.Ordinal));
    }

    // ---- Decision 6: the operations in the scope catalog --------------------------------------------------------------------

    [Fact]
    public void Decision_6_documents_read_is_a_member_operation_and_documents_preview_is_in_the_documents_write_scope()
    {
        Assert.Contains("documents.read", MemberOperations.All);
        Assert.Null(ScopeCatalog.Default.ScopeFor("documents.read"));
        Assert.Equal(NewDayScopes.DocumentsWrite, ScopeCatalog.Default.ScopeFor("documents.preview"));
        Assert.DoesNotContain("documents.preview", MemberOperations.All);
    }
}
