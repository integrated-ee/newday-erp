using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/year-end-close.md section 9 "Web and MCP" and its Labels table (#71, increment B) in the generated contracts
/// of the shipped distribution and in the checked-in <c>contracts/</c> files (design rule 5): the three person-facing
/// commands <c>year-end.close</c>, <c>year-end.reopen</c> and <c>year-end.hard-close</c> are in the UI metadata, the MCP tool
/// list and the OpenAPI document, each with simulate; <c>year-end.reverse-closing</c> is in none (also in
/// <see cref="InternalCommandContractTests"/>); reopen and hard-close tools say "person only"; the
/// <c>fiscal-year.list</c> grid and the <c>fiscal-year</c> record with its actions; the new ledger setup field with its
/// <c>posting-account</c> picker and hint. Fails until increment B ships and the contracts are regenerated.
/// </summary>
public sealed class YearEndBContractTests
{
    private static readonly Lazy<ContractSet> Generated = new(() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels));

    private static JsonObject CheckedIn(string file) =>
        Obj(JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", file))));

    public static TheoryData<string> Sources => new() { "generated", "shipped" };

    private static JsonObject Metadata(string source) => source == "generated" ? Generated.Value.ToUiMetadata() : CheckedIn("ui-metadata.json");

    private static JsonObject Tools(string source) => source == "generated" ? Generated.Value.ToMcpTools() : CheckedIn("mcp-tools.json");

    private static JsonObject OpenApi(string source) => source == "generated" ? Generated.Value.ToOpenApi() : CheckedIn("openapi.json");

    private static JsonObject UiCommand(JsonObject metadata, string name) =>
        Arr(metadata["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
        ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no command '{name}' (year-end-close section 9).");

    private static JsonObject UiQuery(JsonObject metadata, string name) =>
        Arr(metadata["queries"]).Select(Obj).SingleOrDefault(q => Str(q["name"]) == name)
        ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no query '{name}' (year-end-close section 9).");

    private static JsonObject UiRecord(JsonObject metadata, string entity) =>
        Arr(metadata["records"]).Select(Obj).SingleOrDefault(r => Str(r["entity"]) == entity)
        ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no record '{entity}' (year-end-close section 9).");

    private static JsonObject Tool(JsonObject tools, string name) =>
        Arr(tools["tools"]).Select(Obj).SingleOrDefault(t => Str(t["name"]) == name)
        ?? throw new Xunit.Sdk.XunitException($"The MCP tool list has no tool '{name}' (year-end-close section 9).");

    private static Dictionary<string, JsonObject> ByName(JsonNode? columns) =>
        Arr(columns).Select(Obj).ToDictionary(c => Str(c["name"]), StringComparer.Ordinal);

    private static (string En, string Et) Label(JsonNode? label) => (Str(Obj(label)["en"]), Str(Obj(label)["et"]));

    private static string? Reference(JsonNode? reference) => reference switch
    {
        JsonObject o => o["entity"] is JsonValue v ? v.GetValue<string>() : null,
        JsonValue v => v.GetValue<string>(),
        _ => null,
    };

    // ---- the commands --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("generated", "year-end.close", "Close fiscal year", "Sulge majandusaasta")]
    [InlineData("generated", "year-end.reopen", "Reopen fiscal year", "Ava majandusaasta uuesti")]
    [InlineData("generated", "year-end.hard-close", "Hard-close fiscal year", "Lukusta majandusaasta")]
    [InlineData("shipped", "year-end.close", "Close fiscal year", "Sulge majandusaasta")]
    [InlineData("shipped", "year-end.reopen", "Reopen fiscal year", "Ava majandusaasta uuesti")]
    [InlineData("shipped", "year-end.hard-close", "Hard-close fiscal year", "Lukusta majandusaasta")]
    public void S9_the_three_person_facing_commands_are_in_the_ui_metadata_labelled_and_scoped_setup_admin(string source, string name, string en, string et)
    {
        var command = UiCommand(Metadata(source), name);

        Assert.Equal((en, et), Label(command["labels"]));
        Assert.Equal(("ledger", name.Replace('.', '_').Replace('-', '_')), (Str(command["module"]), Str(command["tool"])));
        Assert.Equal(["setup.admin"], Strings(command["scopes"]));
        var fields = Arr(command["fields"]).Select(Obj).ToDictionary(f => Str(f["path"]), StringComparer.Ordinal);
        Assert.Equal(("date", true), (Str(fields["start"]["kind"]), Bool(fields["start"]["required"])));

        // decision 13 / 14: reopen and hard-close need a reason; close does not.
        var requiresReason = command["requiresReason"] is JsonValue v && v.GetValue<bool>();
        Assert.Equal(name != "year-end.close", requiresReason);
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public void S9_the_three_commands_are_mcp_tools_and_rest_endpoints_each_with_simulate(string source)
    {
        var tools = Tools(source);
        var paths = Obj(OpenApi(source)["paths"]).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);

        foreach (var name in new[] { "year-end.close", "year-end.reopen", "year-end.hard-close" })
        {
            var tool = Tool(tools, name.Replace('.', '_').Replace('-', '_'));
            Assert.Contains("simulate", Str(tool["description"]), StringComparison.Ordinal);
            Assert.False(Bool(Obj(tool["annotations"])["readOnlyHint"]));
            Assert.Contains("/commands/" + name, paths);
            Assert.Contains("/commands/" + name + "/simulate", paths);
        }

        // The generic simulate tool takes any of them; it is there, so "each with simulate" holds for agents too.
        Tool(tools, "simulate");
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public void S9_reverse_closing_is_internal_and_in_no_surface(string source)
    {
        // [SCENARIO] YE30 (contract half): year-end.reverse-closing is [InternalCommand].
        Assert.DoesNotContain("year-end.reverse-closing", Arr(Metadata(source)["commands"]).Select(c => Str(Obj(c)["name"])));
        Assert.DoesNotContain("year-end.reverse-closing", Tools(source).ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("year_end_reverse_closing", Tools(source).ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Obj(OpenApi(source)["paths"]).Select(p => p.Key), p => p.Contains("year-end.reverse-closing", StringComparison.Ordinal));
    }

    [Fact]
    public void S9_reverse_closing_is_internal_with_no_scope()
    {
        var contract = Generated.Value.FindCommand("year-end.reverse-closing");
        Assert.NotNull(contract);
        Assert.True(contract.Internal);
        Assert.Null(ScopeCatalog.Default.ScopeFor("year-end.reverse-closing"));
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public void S9_the_reopen_and_hard_close_tools_say_person_only_and_the_close_tool_does_not(string source)
    {
        // Spec section 9: "For the other two, the generated tools say "person only"". Agents simulate and execute close.
        var tools = Tools(source);
        Assert.Contains("person only", Str(Tool(tools, "year_end_reopen")["description"]), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("person only", Str(Tool(tools, "year_end_hard_close")["description"]), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("person only", Str(Tool(tools, "year_end_close")["description"]), StringComparison.OrdinalIgnoreCase);
    }

    // ---- the fiscal year list -------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Sources))]
    public void S9_the_fiscal_year_list_has_its_labels_columns_and_a_status_filter(string source)
    {
        var query = UiQuery(Metadata(source), "fiscal-year.list");

        Assert.Equal("fiscal-year", Str(query["entity"]));
        Assert.Equal(("Fiscal years", "Majandusaastad"), Label(query["label"]));
        var columns = ByName(query["columns"]);
        foreach (var name in new[] { "start", "end", "status", "documentNo", "result", "closedAt", "closedBy" })
        {
            Assert.True(columns.ContainsKey(name), $"fiscal-year.list needs the column {name}; it has {string.Join(", ", columns.Keys)}.");
        }

        Assert.Equal(("Start", "Algus"), Label(columns["start"]["label"]));
        Assert.Equal(("End", "Lõpp"), Label(columns["end"]["label"]));
        Assert.Equal(("Closing entry", "Sulgemiskanne"), Label(columns["documentNo"]["label"]));
        Assert.Equal(("Result", "Tulem"), Label(columns["result"]["label"]));
        Assert.Equal(("date", "date", "money"), (Str(columns["start"]["type"]), Str(columns["end"]["type"]), Str(columns["result"]["type"])));
        Assert.Contains("status", Strings(query["filters"]));

        // The closing entry links to its explain (section 9), as a document number does elsewhere.
        var explain = Obj(Obj(columns["documentNo"]["hints"])["explain"]);
        Assert.Equal("document", Str(explain["kind"]));
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public void S9_the_status_has_the_three_options_in_both_languages(string source)
    {
        var status = ByName(UiQuery(Metadata(source), "fiscal-year.list")["columns"])["status"];

        Assert.Equal("enum", Str(status["type"]));
        var options = Arr(status["options"]).Select(Obj).ToArray();
        Assert.Equal(["open", "closed", "hard-closed"], options.Select(o => Str(o["value"])).ToArray());
        Assert.Equal(("Open", "Avatud"), Label(options[0]["label"]));
        Assert.Equal(("Closed", "Suletud"), Label(options[1]["label"]));
        Assert.Equal(("Hard-closed", "Lõplikult suletud"), Label(options[2]["label"]));
    }

    [Fact]
    public void S9_the_fiscal_year_list_is_a_grid_in_the_finance_section()
    {
        var views = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views
            .Select(v => JsonElement.Parse(v))
            .Where(v => v.TryGetProperty("query", out var q) && q.GetString() == "fiscal-year.list")
            .ToArray();

        var view = Assert.Single(views);
        Assert.Equal("grid", view.GetProperty("kind").GetString());
        Assert.Equal(("Fiscal years", "Majandusaastad"), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
        Assert.True(view.TryGetProperty("section", out var section), "the fiscal year list names its navigation section.");
        Assert.Equal("finance", section.GetProperty("id").GetString());
    }

    // ---- the fiscal year record -----------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Sources))]
    public void S9_the_fiscal_year_record_has_the_list_fields_history_and_the_actions_by_status(string source)
    {
        var record = UiRecord(Metadata(source), "fiscal-year");

        Assert.Equal("ledger.year-end", Str(record["stream"]));
        Assert.Equal("status", Str(record["statusField"]));
        Assert.True(Bool(record["history"]), "the record shows closes, reopens and the hard close.");
        var fields = ByName(record["fields"]);
        foreach (var name in new[] { "start", "end", "status", "documentNo", "result", "closedAt", "closedBy" })
        {
            Assert.True(fields.ContainsKey(name), $"the fiscal-year record has no field '{name}'.");
        }

        var actions = Arr(record["actions"]).Select(Obj).ToDictionary(a => Str(a["command"]), StringComparer.Ordinal);
        Assert.Equal(["year-end.close", "year-end.hard-close", "year-end.reopen"], actions.Keys.Order(StringComparer.Ordinal).ToArray());

        Assert.Equal(("Close year", "Sulge majandusaasta"), Label(actions["year-end.close"]["label"]));
        Assert.Equal(("Reopen year", "Ava majandusaasta uuesti"), Label(actions["year-end.reopen"]["label"]));
        Assert.Equal(("Hard close", "Lukusta majandusaasta"), Label(actions["year-end.hard-close"]["label"]));

        Assert.Equal(("status", "open"), (Str(Obj(actions["year-end.close"]["when"])["field"]), Str(Obj(actions["year-end.close"]["when"])["equals"])));
        Assert.Equal(("status", "closed"), (Str(Obj(actions["year-end.reopen"]["when"])["field"]), Str(Obj(actions["year-end.reopen"]["when"])["equals"])));
        Assert.Equal(("status", "closed"), (Str(Obj(actions["year-end.hard-close"]["when"])["field"]), Str(Obj(actions["year-end.hard-close"]["when"])["equals"])));

        // start = $self (the record id is the year's start date); a prefill from the start field is the same value.
        foreach (var action in actions.Values)
        {
            Assert.Contains(Str(Obj(action["prefill"])["start"]), new[] { "$self", "start" });
        }

        Assert.DoesNotContain("year-end.reverse-closing", actions.Keys);
    }

    // ---- the ledger setup field -----------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Sources))]
    public void YE1_ledger_setup_has_the_year_end_result_account_with_a_posting_account_picker_and_its_hint(string source)
    {
        var command = UiCommand(Metadata(source), "ledger-setup.set");
        var field = Arr(command["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == "yearEndResultAccount")
            ?? throw new Xunit.Sdk.XunitException("ledger-setup.set has no yearEndResultAccount field.");

        Assert.Equal(("Year-end result account", "Aruandeaasta tulemuse konto"), Label(field["labels"]));
        Assert.Equal("posting-account", Reference(field["reference"]));
        Assert.Equal(
            ("Equity account that receives the year's result", "Omakapitali konto, kuhu kantakse aasta tulem"),
            (Str(Obj(field["hints"])["en"]), Str(Obj(field["hints"])["et"])));
        Assert.False(Bool(field["required"]));
    }

    // ---- error texts ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("year-end.close-blocked")]
    [InlineData("year-end.year-not-found")]
    [InlineData("year-end.already-closed")]
    [InlineData("year-end.year-hard-closed")]
    [InlineData("year-end.not-closed")]
    [InlineData("year-end.previous-year-open")]
    [InlineData("year-end.previous-year-not-hard-closed")]
    [InlineData("year-end.later-year-closed")]
    [InlineData("year-end.periods-not-closed")]
    [InlineData("year-end.last-period-closed")]
    [InlineData("year-end.last-period-soft-closed")]
    [InlineData("year-end.no-result-account")]
    [InlineData("ledger-setup.result-account-not-equity")]
    [InlineData("year-end.year-closed")]
    [InlineData("year-end.person-only")]
    [InlineData("year-end.nothing-to-reverse")]
    public void Errors_the_checked_in_messages_carry_every_year_end_code_in_en_and_et(string code)
    {
        var errors = Obj(Obj(CheckedIn("ui-metadata.json")["messages"])["errors"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["en"]), $"{code} needs an English text.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["et"]), $"{code} needs an Estonian text.");
    }
}
