using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Reporting;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/home-key-figures.md HK5 and HK70–HK72 (#403): the key figures are one generated contract — the route
/// <c>GET /home/key-figures</c> of module <c>home</c> in the OpenAPI from its C# records, an MCP read tool, nothing in
/// the UI metadata — and the cash marker is a generated field of <c>account.create</c> and <c>account.update</c>.
/// No Docker.
/// </summary>
public sealed class KeyFiguresContractTests
{
    private const string Path = "/home/key-figures";

    private static ContractSet Shipped() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels);

    private static JsonObject Obj(JsonNode? node, string what) =>
        node as JsonObject ?? throw new Xunit.Sdk.XunitException($"{what} must be a JSON object; got {node?.ToJsonString() ?? "nothing"}");

    private static JsonArray Arr(JsonNode? node, string what) =>
        node as JsonArray ?? throw new Xunit.Sdk.XunitException($"{what} must be a JSON array; got {node?.ToJsonString() ?? "nothing"}");

    private static string Str(JsonNode? node) => node?.GetValue<string>() ?? string.Empty;

    private static string[] Types(JsonNode? schema) => schema?["type"] switch
    {
        JsonArray many => [.. many.Select(t => t!.GetValue<string>())],
        JsonValue one => [one.GetValue<string>()],
        _ => [],
    };

    private static string? Ref(JsonNode? content) => content?["application/json"]?["schema"]?["$ref"]?.GetValue<string>();

    private static JsonObject Operation(JsonObject openApi)
    {
        var item = Obj(openApi["paths"]?[Path], "paths." + Path);
        Assert.Equal(["get"], item.Select(p => p.Key).ToArray());
        return Obj(item["get"], $"paths.{Path}.get");
    }

    // ---- HK70: the route ------------------------------------------------------------------------------------------------

    [Fact]
    public void HK70_the_route_is_declared_by_module_home_with_its_operation_and_one_optional_date()
    {
        var shipped = Shipped();
        var operation = Operation(shipped.ToOpenApi());

        Assert.Equal("get_key_figures", Str(operation["operationId"]));
        Assert.Equal(["home"], Arr(operation["tags"], "tags").Select(t => Str(t)).ToArray());
        Assert.Equal(KeyFiguresService.Operation, Str(operation["x-operation"]));
        Assert.Equal("home.read", KeyFiguresService.Operation);
        Assert.False(string.IsNullOrWhiteSpace(Str(operation["summary"])), "The route needs a summary.");

        var parameters = Arr(operation["parameters"], "parameters").Select(p => Obj(p, "parameter")).ToArray();
        var asOf = Assert.Single(parameters);
        Assert.Equal(("asOf", "query", false), (Str(asOf["name"]), Str(asOf["in"]), asOf["required"]?.GetValue<bool>() ?? false));
        Assert.Equal("date", Str(asOf["schema"]?["format"]));
        Assert.Contains("yyyy-MM-dd", Str(asOf["description"]), StringComparison.Ordinal);
        Assert.Null(operation["requestBody"]);

        var declared = Assert.Single(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Endpoints, e => e.Contract.Path == Path);
        Assert.Equal((HomeModule.ModuleName, "GET", true), (declared.Module, declared.Contract.Method, declared.Contract.AgentReadable));
        Assert.Equal(typeof(KeyFiguresQuery), declared.Contract.Query);
        Assert.Equal(typeof(KeyFigures), declared.Contract.Response);
    }

    [Fact]
    public void HK70_the_route_answers_KeyFigures_and_declares_its_typed_refusals()
    {
        var responses = Obj(Operation(Shipped().ToOpenApi())["responses"], "responses");

        Assert.Equal("#/components/schemas/" + nameof(KeyFigures), Ref(responses["200"]?["content"]));
        foreach (var status in new[] { "400", "401", "403", "503" })
        {
            Assert.True(responses.ContainsKey(status), $"get_key_figures must declare {status}; has {string.Join(", ", responses.Select(r => r.Key))}");
            Assert.Equal("#/components/schemas/ErrorResponse", Ref(responses[status]?["content"]));
        }

        Assert.Contains(AccessErrorCodes.NoMembership, Str(responses["403"]?["description"]), StringComparison.Ordinal);
        Assert.Contains(ReportingErrors.PeriodInvalid, Str(responses["400"]?["description"]), StringComparison.Ordinal);
    }

    [Fact]
    public void HK70_the_checked_in_OpenAPI_has_the_route()
    {
        var checkedIn = JsonNode.Parse(File.ReadAllText(System.IO.Path.Combine(ContractSnapshots.RepoRoot, "contracts", ContractFiles.OpenApi)))!;

        Assert.Equal("get_key_figures", checkedIn["paths"]?[Path]?["get"]?["operationId"]?.GetValue<string>());
        Assert.NotNull(checkedIn["components"]?["schemas"]?[nameof(KeyFigures)]);
    }

    // ---- HK71: the records ----------------------------------------------------------------------------------------------

    private static string CamelCase(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    private static string[] WireMembers(Type record) =>
        [.. record.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(p => p.MetadataToken).Select(p => CamelCase(p.Name))];

    /// <summary>The schema of a record: under components/schemas by name, or inlined where the answer uses it.</summary>
    private static JsonObject Schema(JsonObject openApi, JsonNode? node, string what)
    {
        var schema = Obj(node, what);
        if (schema["$ref"] is JsonValue reference)
        {
            var name = reference.GetValue<string>().Split('/')[^1];
            return Obj(openApi["components"]?["schemas"]?[name], "components.schemas." + name);
        }

        // A nullable record may be written as anyOf/oneOf [record, null] or with type [object, null].
        foreach (var key in new[] { "anyOf", "oneOf" })
        {
            if (schema[key] is JsonArray choices)
            {
                return Schema(openApi, choices.First(c => c?["type"]?.ToString() != "null"), what);
            }
        }

        return schema;
    }

    [Fact]
    public void HK71_every_answer_record_is_made_from_its_C_sharp_record()
    {
        var openApi = Shipped().ToOpenApi();
        var root = Obj(openApi["components"]?["schemas"]?[nameof(KeyFigures)], "components.schemas.KeyFigures");
        var p = (JsonObject schema, string name) => Schema(openApi, Obj(schema["properties"], name + ".properties")[name], name);

        var cash = p(root, "cash");
        var receivables = p(root, "receivables");
        var pl = p(root, "profitAndLoss");
        var vat = p(root, "vat");
        var work = Schema(openApi, Obj(root["properties"], "properties")["work"]?["items"], "work.items");
        var bank = Schema(openApi, Obj(cash["properties"], "cash.properties")["bankAccounts"]?["items"], "bankAccounts.items");
        var account = Schema(openApi, Obj(cash["properties"], "cash.properties")["accounts"]?["items"], "accounts.items");
        var month = p(pl, "month");
        var link = Schema(openApi, Obj(cash["properties"], "cash.properties")["link"], "link");

        foreach (var (schema, record) in new (JsonObject, Type)[]
        {
            (root, typeof(KeyFigures)), (cash, typeof(CashFigures)), (bank, typeof(BankAccountFigure)), (account, typeof(CashAccountFigure)),
            (receivables, typeof(OpenItemFigures)), (p(root, "balanceSheet"), typeof(BalanceSheetFigures)), (pl, typeof(ProfitAndLossFigures)),
            (month, typeof(PeriodFigures)), (vat, typeof(VatFigures)), (work, typeof(WorkFigure)), (link, typeof(KeyFigureLink)),
        })
        {
            Assert.Equal(WireMembers(record).Order(StringComparer.Ordinal), Obj(schema["properties"], record.Name).Select(m => m.Key).Order(StringComparer.Ordinal));
        }

        Assert.Equal(["list", "record", "report", "aged-report", "gl-detail", "vat-period", "queue", "page"], Arr(link["properties"]?["kind"]?["enum"], "kind.enum").Where(v => v is not null).Select(v => Str(v)).ToArray());
        Assert.Contains("number", Types(cash["properties"]?["total"]));
        Assert.Equal("date", Str(Obj(root["properties"], "properties")["asOf"]?["format"]));
        Assert.Contains("integer", Types(receivables["properties"]?["overdueCount"]));
    }

    // ---- HK72: the MCP read tool -----------------------------------------------------------------------------------

    private static JsonObject[] ToolsOf(JsonNode mcp) => [.. Arr(mcp["tools"], "tools").Select(t => Obj(t, "tool"))];

    [Fact]
    public void HK72_agents_read_the_key_figures_through_a_read_only_tool_taking_only_asOf()
    {
        var tools = ToolsOf(Shipped().ToMcpTools());
        var names = tools.Select(t => Str(t["name"])).ToList();
        var tool = Assert.Single(tools, t => Str(t["name"]) == "get_key_figures");
        var input = Obj(tool["inputSchema"], "inputSchema");

        Assert.True(names.IndexOf("get_key_figures") > names.IndexOf("explain"), "Endpoint tools follow explain.");
        Assert.Equal(["asOf"], Obj(input["properties"], "properties").Select(p => p.Key).ToArray());
        Assert.Empty((input["required"] as JsonArray) ?? []);
        Assert.False(input["additionalProperties"]?.GetValue<bool>() ?? true, "Unknown arguments are refused.");
        Assert.True(tool["annotations"]?["readOnlyHint"]?.GetValue<bool>(), "It only reads.");
        ProviderSchema.AssertSafe(input, "get_key_figures");

        var checkedIn = JsonNode.Parse(File.ReadAllText(System.IO.Path.Combine(ContractSnapshots.RepoRoot, "contracts", ContractFiles.McpTools)))!;
        Assert.Contains(ToolsOf(checkedIn), t => Str(t["name"]) == "get_key_figures");
    }

    [Fact]
    public void HK72_nothing_of_the_route_is_in_the_UI_metadata()
    {
        var ui = Shipped().ToUiMetadata().ToJsonString();

        foreach (var text in new[] { "get_key_figures", Path, nameof(CashFigures) })
        {
            Assert.DoesNotContain(text, ui, StringComparison.Ordinal);
        }
    }

    // ---- HK5: the cash marker is a generated field ------------------------------------------------------------------

    private static JsonObject Field(JsonObject ui, string command, string path) =>
        Arr(Arr(ui["commands"], "commands").Select(c => Obj(c, "command")).Single(c => Str(c["name"]) == command)["fields"], command + ".fields")
            .Select(f => Obj(f, "field"))
            .SingleOrDefault(f => Str(f["path"]) == path) ?? throw new Xunit.Sdk.XunitException($"{command} has no field {path}.");

    [Theory]
    [InlineData("account.create", false)]
    [InlineData("account.update", true)]
    public void HK5_account_create_and_update_carry_the_cash_marker_with_its_labels_and_hint(string command, bool nullable)
    {
        var field = Field(Shipped().ToUiMetadata(), command, "cash");

        Assert.Equal(("boolean", false, nullable), (Str(field["kind"]), field["required"]?.GetValue<bool>() ?? true, field["nullable"]?.GetValue<bool>() ?? !nullable));
        Assert.Equal(("Cash account", "Rahakonto"), (Str(field["labels"]?["en"]), Str(field["labels"]?["et"])));
        Assert.StartsWith("Counts as money in bank and cash on the home page", Str(field["hints"]?["en"]), StringComparison.Ordinal);
        Assert.StartsWith("Arvestatakse avalehel raha hulka", Str(field["hints"]?["et"]), StringComparison.Ordinal);
    }

    [Fact]
    public void HK5_the_account_record_shows_whether_it_is_a_cash_account()
    {
        var record = Arr(Shipped().ToUiMetadata()["records"], "records").Select(r => Obj(r, "record")).Single(r => Str(r["entity"]) == "account");
        var cash = Arr(record["fields"], "account.fields").Select(f => Obj(f, "field")).SingleOrDefault(f => Str(f["name"]) == "cash")
            ?? throw new Xunit.Sdk.XunitException("The account record has no cash field.");

        Assert.Equal(("Cash account", "Rahakonto"), (Str(cash["label"]?["en"]), Str(cash["label"]?["et"])));
    }

    [Fact]
    public void HK5_the_checked_in_contracts_have_the_cash_marker()
    {
        var checkedIn = JsonNode.Parse(File.ReadAllText(System.IO.Path.Combine(ContractSnapshots.RepoRoot, "contracts", ContractFiles.UiMetadata)))!.AsObject();

        Assert.Equal("boolean", Str(Field(checkedIn, "account.create", "cash")["kind"]));
    }
}
