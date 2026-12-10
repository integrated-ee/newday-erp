using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md IN-SCM18 (#423) in the generated contracts of the shipped distribution
/// (design rule 5): <c>sales.post-standalone-credit-memo</c> takes the optional, labelled <c>issuedNo</c> of
/// <c>sales.post-credit-memo</c>, and <c>sales.credit-memo-reversed</c> carries an optional nullable <c>issuedNo</c>.
/// </summary>
public sealed class StandaloneIssuedNumberContractTests
{
    private static readonly Lazy<ContractSet> Contracts = new(() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    private static JsonObject UiCommandSchema(string name) =>
        Obj(Obj(Arr(Metadata.Value["commands"]).Select(Obj).Single(c => Str(c["name"]) == name))["schema"]);

    private static JsonObject UiEventSchema(string name) =>
        Obj(Obj(Arr(Metadata.Value["events"]).Select(Obj).Single(e => Str(e["name"]) == name))["schema"]);

    private static string[] TypesOf(JsonNode? property) => Obj(property)["type"] switch
    {
        JsonArray array => [.. Strings(array).Order(StringComparer.Ordinal)],
        var single => [Str(single)],
    };

    [Fact]
    public void IN_SCM18_the_standalone_credit_memo_command_takes_an_optional_labelled_issued_number()
    {
        // [SCENARIO] IN-SCM18: as IN60 for sales.post-credit-memo.
        var schema = UiCommandSchema("sales.post-standalone-credit-memo");
        Assert.True(Obj(schema["properties"]).ContainsKey("issuedNo"), "sales.post-standalone-credit-memo must have issuedNo.");
        var issuedNo = Obj(Obj(schema["properties"])["issuedNo"]);

        Assert.DoesNotContain("issuedNo", Strings(schema["required"]));
        Assert.Equal(["null", "string"], TypesOf(issuedNo));
        Assert.Equal(("Issued no.", "Väljastatud nr"), (Str(Obj(issuedNo["x-labels"])["en"]), Str(Obj(issuedNo["x-labels"])["et"])));

        var tool = Contracts.Value.FindCommand("sales.post-standalone-credit-memo")!.ToolInputSchema();
        Assert.Contains("issuedNo", Keys(tool["properties"]));
        Assert.DoesNotContain("issuedNo", Strings(tool["required"]));
    }

    [Fact]
    public void IN_SCM18_the_reversal_event_has_an_optional_nullable_issued_number()
    {
        // [SCENARIO] IN-SCM18 / IN-SCM19: optional, so an event stored before the change stays valid.
        var schema = UiEventSchema("sales.credit-memo-reversed");
        Assert.True(Obj(schema["properties"]).ContainsKey("issuedNo"), "sales.credit-memo-reversed must have issuedNo (decision S4).");

        Assert.DoesNotContain("issuedNo", Strings(schema["required"]));
        Assert.Equal(["null", "string"], TypesOf(Obj(schema["properties"])["issuedNo"]));
    }

    [Fact]
    public void IN_SCM18_the_reversal_command_takes_no_issued_number()
    {
        // Decision S3: the reversal keeps the credit memo's number; it does not take one.
        var tool = Contracts.Value.FindCommand("sales.reverse-credit-memo")!.ToolInputSchema();

        Assert.DoesNotContain("issuedNo", Keys(tool["properties"]));
    }
}
