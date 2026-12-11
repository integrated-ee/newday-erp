using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md decision 26 (Villem, 9 Dec 2026, #549) on the shipped catalog, no
/// Docker: RDN96's contract half. <c>number-series.define</c> is offered under <c>setup.admin</c> on REST, MCP and the UI
/// metadata, generated from the record (design rule 5); its form carries the code hint and the <c>lastSequence</c> hint of
/// the Labels table; <c>number-series.index-prefixes</c> stays internal (RDN78); the new refusal
/// <c>number-series.needs-person</c> is in the error catalog with its English and Estonian texts. The <c>/me/commands</c>
/// half is NewDay.Host.Tests' NumberingDefineHostTests.
/// </summary>
public sealed class NumberingDefineContractTests
{
    private const string Define = "number-series.define";

    private const string DefineTool = "number_series_define";

    private const string LastSequenceHintEn = "The last number already used; the first new number follows it. Above 0, only a person can define the series.";

    private const string LastSequenceHintEt = "Viimane juba kasutatud number; esimene uus number tuleb selle järel. Kui see on nullist suurem, saab seeria määrata ainult inimene.";

    private const string CodeHintEn = "A code like SI.2026 is a member of series SI's family; a number rule may choose it.";

    private const string CodeHintEt = "Kood kujul SI.2026 kuulub seeria SI perre; numbrireegel võib selle valida.";

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ContractSet> Contracts = new(() => ContractSet.Generate(Catalog.Value).WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    private static JsonObject UiCommand(string name) =>
        Arr(Metadata.Value["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
        ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no command {name}.");

    private static JsonObject Field(JsonObject command, string path) =>
        Arr(command["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
        ?? throw new Xunit.Sdk.XunitException($"{Str(command["name"])} has no field {path}.");

    private static string[] ToolNames() =>
        [.. Arr(Obj(Contracts.Value.ToMcpTools())["tools"]).Select(t => Str(Obj(t)["name"])!)];

    [Fact]
    public void RDN96_define_is_a_public_command_under_setup_admin()
    {
        // [SCENARIO] RDN96: "number-series.define is in the REST, MCP and UI metadata contracts with scope setup.admin".
        var contract = Contracts.Value.FindCommand(Define);

        Assert.NotNull(contract);
        Assert.False(contract.Internal);
        Assert.Equal(NewDayScopes.SetupAdmin, ScopeCatalog.Default.ScopeFor(Define));
    }

    [Fact]
    public void RDN96_define_is_in_the_ui_metadata_with_scope_setup_admin()
    {
        // [SCENARIO] RDN96 (UI metadata).
        var command = UiCommand(Define);

        Assert.Equal([NewDayScopes.SetupAdmin], Arr(command["scopes"]).Select(Str).ToArray());
        Assert.Equal(DefineTool, Str(command["tool"]));
    }

    [Fact]
    public void RDN96_define_is_an_mcp_tool_and_a_rest_route_with_its_simulation()
    {
        // [SCENARIO] RDN96 (MCP and REST): the command's tool and the generic routes POST /commands/{name} and /simulate.
        var paths = Obj(Contracts.Value.ToOpenApi()["paths"]);

        Assert.Contains(DefineTool, ToolNames());
        Assert.True(paths.ContainsKey("/commands/" + Define), "The OpenAPI document has no POST /commands/number-series.define.");
        Assert.True(paths.ContainsKey("/commands/" + Define + "/simulate"), "The OpenAPI document has no POST /commands/number-series.define/simulate.");
    }

    [Fact]
    public void RDN96_index_prefixes_stays_on_no_surface()
    {
        // [SCENARIO] RDN96: "number-series.index-prefixes is still offered on none of them" (RDN78).
        var paths = Obj(Contracts.Value.ToOpenApi()["paths"]);

        Assert.DoesNotContain("number-series.index-prefixes", Arr(Metadata.Value["commands"]).Select(c => Str(Obj(c)["name"])));
        Assert.DoesNotContain("number_series_index_prefixes", ToolNames());
        Assert.DoesNotContain(paths, p => p.Key.Contains("number-series.index-prefixes", StringComparison.Ordinal));
        Assert.True(Contracts.Value.FindCommand("number-series.index-prefixes")?.Internal);
    }

    [Fact]
    public void RDN96_the_code_field_carries_the_code_hint_and_the_last_sequence_field_its_hint()
    {
        // [SCENARIO] RDN96 and the Labels rows "series code hint" and "last sequence hint", on the field they belong to.
        var command = UiCommand(Define);
        var code = Field(command, "code");
        var lastSequence = Field(command, "lastSequence");

        Assert.Equal((CodeHintEn, CodeHintEt), (Str(Obj(code["hints"])["en"]), Str(Obj(code["hints"])["et"])));
        Assert.Equal((LastSequenceHintEn, LastSequenceHintEt), (Str(Obj(lastSequence["hints"])["en"]), Str(Obj(lastSequence["hints"])["et"])));
    }

    [Fact]
    public void RDN96_the_record_declares_the_last_sequence_hint_in_english_and_estonian()
    {
        // The Labels row "last sequence hint", on the C# record (design rule 5: the contracts come from it).
        var parameter = typeof(DefineNumberSeries).GetConstructors().Single().GetParameters().Single(p => p.Name == nameof(DefineNumberSeries.LastSequence));
        var hints = parameter.GetCustomAttributes(typeof(HintAttribute), false).Cast<HintAttribute>().ToDictionary(h => h.Language, h => h.Text);

        Assert.Equal(LastSequenceHintEn, hints.GetValueOrDefault("en"));
        Assert.Equal(LastSequenceHintEt, hints.GetValueOrDefault("et"));
    }

    [Fact]
    public void RDN96_needs_person_is_in_the_error_catalog_with_its_english_and_estonian_texts()
    {
        // [SCENARIO] RDN96: "The error number-series.needs-person is in the error catalog with its en and et texts" (Labels).
        var errors = Assert.IsType<JsonObject>(Metadata.Value["messages"]!["errors"]);
        var entry = Assert.IsType<JsonObject>(errors[NumberSeriesErrorCodes.NeedsPerson], exactMatch: false);

        Assert.Equal(
            "Only a person can define a family member or a series that continues after a number above 0.",
            (string?)entry["message"]?["en"]);
        Assert.Equal(
            "Pereliiget või seeriat, mis jätkub nullist suurema numbri järel, saab määrata ainult inimene.",
            (string?)entry["message"]?["et"]);
    }
}
