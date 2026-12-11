using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md CA60 and CA61 (#699): <c>company.archive</c> and <c>company.unarchive</c> ship in
/// REST, the MCP tools and the UI metadata with the spec's labels and English and Estonian keywords and hints; the three
/// new error codes have a text and a next step in both languages; the company list describes <c>includeArchived</c> and
/// answers <c>archived</c>; both commands fall under <c>company.*</c> in <c>setup.admin</c> and are company-scoped. The
/// contracts are generated from the shipped distribution, not read from the snapshots (the implementer regenerates those).
/// </summary>
public sealed class CompanyArchiveContractTests
{
    private static readonly string[] ArchiveCommands = ["company.archive", "company.unarchive"];

    private static readonly string[] ErrorCodesOfTheSpec = ["company.archived", "company.unarchive-needs-person", "company.archive-restore-not-supported"];

    private static readonly Lazy<ContractSet> Contracts = new(() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    private static JsonObject UiCommand(string name) =>
        Arr(Metadata.Value["commands"]).Select(Obj).SingleOrDefault(c => Text(c["name"]) == name)
            ?? throw new InvalidOperationException($"The UI metadata has no command {name}.");

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string[] Words(JsonNode? node) => node is JsonArray a ? [.. a.Select(Text).OfType<string>()] : [];

    [Fact]
    public void CA60_the_server_surfaces_both_commands()
    {
        var surfaced = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).SurfacedKernelCommands.Values.ToArray();

        Assert.Contains("company.archive", surfaced);
        Assert.Contains("company.unarchive", surfaced);
    }

    [Theory]
    [InlineData("company.archive", "company_archive")]
    [InlineData("company.unarchive", "company_unarchive")]
    public void CA60_each_command_is_a_REST_route_with_its_simulation_and_an_MCP_tool(string command, string tool)
    {
        var contract = Contracts.Value.FindCommand(command);
        Assert.NotNull(contract);
        Assert.Equal(tool, contract.ToolName);

        var paths = Obj(Contracts.Value.ToOpenApi()["paths"]);
        Assert.True(paths.ContainsKey("/commands/" + command), $"No REST route for {command}.");
        Assert.True(paths.ContainsKey("/commands/" + command + "/simulate"), $"No simulation route for {command}.");

        var tools = Arr(Contracts.Value.ToMcpTools()["tools"]).Select(t => Text(Obj(t)["name"])).ToArray();
        Assert.Contains(tool, tools);

        // The only member is the command id: the company is the context's (decision 6).
        var properties = Keys(contract.ToolInputSchema()["properties"]).Where(k => k != "provenance").ToArray();
        Assert.Equal(["commandId"], properties);
    }

    [Theory]
    [InlineData("company.archive", "Archive company", "Arhiveeri ettevõte")]
    [InlineData("company.unarchive", "Unarchive company", "Taasta ettevõte arhiivist")]
    public void CA60_the_ui_metadata_labels_are_the_specs(string command, string en, string et)
    {
        var labels = Obj(UiCommand(command)["labels"]);

        Assert.Equal((en, et), (Text(labels["en"]), Text(labels["et"])));
    }

    [Theory]
    [InlineData("company.archive")]
    [InlineData("company.unarchive")]
    public void CA60_each_command_has_english_and_estonian_hints_and_keywords_and_asks_for_a_reason(string command)
    {
        var ui = UiCommand(command);
        var hints = ui["hints"] as JsonObject;
        var keywords = ui["keywords"] as JsonObject;

        Assert.False(string.IsNullOrWhiteSpace(Text(hints?["en"])), $"{command} needs an English hint.");
        Assert.False(string.IsNullOrWhiteSpace(Text(hints?["et"])), $"{command} needs an Estonian hint.");
        Assert.NotEmpty(Words(keywords?["en"]));
        Assert.NotEmpty(Words(keywords?["et"]));
        Assert.True(ui["requiresReason"] is JsonValue r && r.GetValue<bool>(), $"{command} must be marked requiresReason.");
    }

    [Fact]
    public void CA60_the_archive_command_is_found_by_hide_and_peida()
    {
        // CA53: the palette finds "Archive company" by "archive", "hide", et "arhiveeri", "peida"; the label carries the
        // first and third, so the keywords must carry the others.
        var keywords = Obj(UiCommand("company.archive")["keywords"]);

        Assert.Contains(Words(keywords["en"]), w => w.Contains("hide", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Words(keywords["et"]), w => w.Contains("peida", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("company.archived")]
    [InlineData("company.unarchive-needs-person")]
    [InlineData("company.archive-restore-not-supported")]
    public void CA60_each_new_error_code_has_a_text_and_a_next_step_in_english_and_estonian(string code)
    {
        var error = Obj(Metadata.Value["messages"])["errors"]?[code];

        Assert.True(error is JsonObject, $"The messages catalogue has no entry for {code}.");
        Assert.False(string.IsNullOrWhiteSpace(Text(error["message"]?["en"])), $"{code} needs an English text.");
        Assert.False(string.IsNullOrWhiteSpace(Text(error["message"]?["et"])), $"{code} needs an Estonian text.");
        Assert.False(string.IsNullOrWhiteSpace(Text(error["nextStep"]?["en"])), $"{code} needs an English next step.");
        Assert.False(string.IsNullOrWhiteSpace(Text(error["nextStep"]?["et"])), $"{code} needs an Estonian next step.");
    }

    [Fact]
    public void CA60_the_error_codes_are_the_specs()
    {
        string[] declared = [CompanyArchiveErrorCodes.Archived, CompanyArchiveErrorCodes.UnarchiveNeedsPerson, CompanyArchiveErrorCodes.RestoreNotSupported];
        Assert.Equal(ErrorCodesOfTheSpec, declared);
    }

    [Fact]
    public void CA60_the_rest_company_list_describes_include_archived_and_its_rows_say_archived()
    {
        var openApi = Contracts.Value.ToOpenApi();
        var get = Obj(Obj(Obj(openApi["paths"])["/companies"])["get"]);

        var parameters = get["parameters"] as JsonArray ?? [];
        var includeArchived = parameters.Select(p => p as JsonObject).SingleOrDefault(p => Text(p?["name"]) == "includeArchived");
        Assert.True(includeArchived is not null, "GET /companies must describe the query parameter includeArchived.");
        Assert.Equal("query", Text(includeArchived["in"]));
        Assert.Equal("boolean", Text(includeArchived["schema"]?["type"]));

        var row = Obj(Obj(Obj(openApi["components"])["schemas"])["CompanyResponse"]);
        var archived = Obj(row["properties"])["archived"];
        Assert.True(archived is JsonObject, "CompanyResponse must have the member archived.");
        Assert.Contains("boolean", Types(archived["type"]));
    }

    [Fact]
    public void CA60_the_mcp_list_companies_tool_takes_include_archived()
    {
        var tool = Arr(Contracts.Value.ToMcpTools()["tools"]).Select(Obj).Single(t => Text(t["name"]) == "list_companies");
        var properties = Obj(Obj(tool["inputSchema"])["properties"]);

        Assert.True(properties["includeArchived"] is JsonObject, "list_companies must take includeArchived.");
        Assert.Contains("boolean", Types(properties["includeArchived"]!["type"]));
        var required = Obj(tool["inputSchema"])["required"] as JsonArray;
        Assert.DoesNotContain("includeArchived", required is null ? [] : Strings(required));
    }

    [Theory]
    [InlineData("company.archive")]
    [InlineData("company.unarchive")]
    public void CA61_both_commands_are_company_scoped_setup_admin_commands(string command)
    {
        Assert.Equal(NewDayScopes.SetupAdmin, ScopeCatalog.Default.ScopeFor(command));
        Assert.False(ScopeCatalog.Default.IsTenantLevel(command), $"{command} acts on one company, not the tenant.");
        Assert.Equal([NewDayScopes.SetupAdmin], Strings(UiCommand(command)["scopes"]));
    }

    [Fact]
    public void CA61_company_create_stays_tenant_level()
    {
        // The archive commands share company.* with company.create, which must stay tenant-level (decision 5).
        Assert.True(ScopeCatalog.Default.IsTenantLevel("company.create"));
        Assert.All(ArchiveCommands, c => Assert.False(ScopeCatalog.Default.IsTenantLevel(c)));
    }
}
