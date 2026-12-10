using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>A closing command for the wire tests: posts 3000 +100.00 / 2950 −100.00 marked closing on the given date.</summary>
[ContractName("yewire.close")]
[Label("en", "Close (wire test)"), Label("et", "Sulgemine (liidese test)")]
public sealed record YeWireClose(
    Guid CommandId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo) : Command(CommandId);

/// <summary>An ordinary posting of the same lines, unmarked.</summary>
[ContractName("yewire.post")]
[Label("en", "Post (wire test)"), Label("et", "Postita (liidese test)")]
public sealed record YeWirePost(
    Guid CommandId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo) : Command(CommandId);

[ContractName("yewire.posted")]
public sealed record YeWirePosted(string DocumentNo, bool Closing) : Event;

public sealed class YeWireModule : IModule
{
    private static readonly Currency Eur = new("EUR", 2);

    public string Name => "yewire";

    private static JournalEntry EntryOf(DateOnly date, string documentNo, bool closing) =>
        new(date, [new JournalLine("3000", new Money(100.00m, Eur), Dimensions.None), new JournalLine("2950", new Money(-100.00m, Eur), Dimensions.None)], documentNo, closing ? "Year-end close" : "Ordinary", closing: closing);

    public void Register(IModuleBuilder builder) => builder
        .Event<YeWirePosted>()
        .Projection<YeWirePosted>("yewire.entry", (_, e) => e as YeWirePosted)
        .Handle<YeWireClose>((c, _) => Decision.Emit(StreamId.For("yewire.entry", c.DocumentNo), new YeWirePosted(c.DocumentNo, true)).AndPost(EntryOf(c.PostingDate, c.DocumentNo, closing: true)))
        .Handle<YeWirePost>((c, _) => Decision.Emit(StreamId.For("yewire.entry", c.DocumentNo), new YeWirePosted(c.DocumentNo, false)).AndPost(EntryOf(c.PostingDate, c.DocumentNo, closing: false)))
        .ClosingEntries<YeWireClose>();
}

/// <summary>
/// docs/specs/year-end-close.md YE84 with erratum YEE7 (review of PR #543), design rule 5 (one contract): the closing mark
/// reaches the wire. The explain outcomes (<c>ExplainedEntryOutcome</c>, <c>ExplainedLineOutcome</c>) and the command
/// outcome's journal entry (<c>JournalEntryOutcome</c>) carry <c>closing</c>: in the generated OpenAPI schemas, and over
/// REST on the real host (TestServer, in-memory kernel) for a simulated, an executed and an explained closing entry, false
/// for an ordinary one. No Docker.
/// </summary>
public sealed class YearEndAWireTests
{
    private static async Task<(WebApplication App, HttpClient Client)> StartHostAsync()
    {
        var module = new YeWireModule();
        var kernel = new InMemoryKernel(module);
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [module]);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return (app, app.GetTestClient());
    }

    private static async Task<JsonObject> PostOkAsync(HttpClient client, string path, JsonObject body)
    {
        using var response = await PostAsync(client, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"POST {path} must answer 200; got {(int)response.StatusCode}: {text}");
        return Obj(JsonNode.Parse(text));
    }

    private static JsonObject Body(string documentNo) =>
        new() { ["commandId"] = Guid.NewGuid(), ["postingDate"] = "2026-12-31", ["documentNo"] = documentNo };

    private static JsonObject[] JournalEntries(JsonObject result) =>
        [.. Arr(result["steps"]).Select(Obj).SelectMany(s => Arr(s["journalEntries"]).Select(Obj))];

    private static bool Closing(JsonObject node) => Bool(node["closing"]);

    [Fact]
    public async Task YEE7_simulate_execute_and_explain_over_rest_show_the_closing_mark_on_the_entry_and_its_lines()
    {
        // [SCENARIO] YE84 / YEE7 on the wire: simulating yewire.close shows closing true on the proposed entry, executing
        // it shows the same; explaining the posted document shows closing true on the explained entry and on each of its
        // lines (as the entry target does). An ordinary posting shows closing false in all three places.
        var (app, client) = await StartHostAsync();
        await using var _ = app;
        using var __ = client;

        var simulated = await PostOkAsync(client, "/commands/yewire.close/simulate", Body("YE-W"));
        Assert.True(Closing(Assert.Single(JournalEntries(simulated))), "The simulated closing entry must say closing: " + simulated.ToJsonString());
        var executed = await PostOkAsync(client, "/commands/yewire.close", Body("YE-W"));
        Assert.True(Closing(Assert.Single(JournalEntries(executed))), "The executed closing entry must say closing: " + executed.ToJsonString());
        var ordinary = await PostOkAsync(client, "/commands/yewire.post", Body("ORD-W"));
        Assert.False(Closing(Assert.Single(JournalEntries(ordinary))), "An ordinary entry says closing false: " + ordinary.ToJsonString());

        var explained = await PostOkAsync(client, ContractEndpoints.ExplainPath, new JsonObject { ["target"] = new JsonObject { ["kind"] = "document", ["documentNo"] = "YE-W" } });
        var entry = Obj(Assert.Single(Arr(explained["entries"])));
        Assert.True(Closing(entry), "The explained closing entry must say closing: " + explained.ToJsonString());
        var lines = Arr(entry["lines"]).Select(Obj).ToArray();
        Assert.Equal(2, lines.Length);
        Assert.All(lines, l => Assert.True(Closing(l), "Each explained line of the closing entry must say closing."));

        var byEntry = await PostOkAsync(client, ContractEndpoints.ExplainPath, new JsonObject { ["target"] = new JsonObject { ["kind"] = "entry", ["sequence"] = entry["sequence"]!.DeepClone() } });
        Assert.True(Closing(Obj(Assert.Single(Arr(byEntry["entries"])))));

        var plain = Obj(Assert.Single(Arr((await PostOkAsync(client, ContractEndpoints.ExplainPath, new JsonObject { ["target"] = new JsonObject { ["kind"] = "document", ["documentNo"] = "ORD-W" } }))["entries"])));
        Assert.False(Closing(plain));
        Assert.All(Arr(plain["lines"]).Select(Obj), l => Assert.False(Closing(l)));
    }

    [Fact]
    public void YEE7_the_generated_schemas_give_explained_entries_explained_lines_and_command_journal_entries_a_closing_boolean()
    {
        // [SCENARIO] YEE7, design rule 5: the OpenAPI document generated from the C# records describes closing (a boolean)
        // on ExplanationResponse.entries[], its lines[], and CommandResult.steps[].journalEntries[], so REST and MCP clients
        // get it from the one contract.
        var openApi = ContractSet.Generate(ModuleCatalog.Build([new YeWireModule()])).ToOpenApi();
        var schemas = Obj(Obj(openApi["components"])["schemas"]);

        JsonObject Items(JsonObject schema, string property) => Obj(Obj(Obj(schema["properties"])[property])["items"]);

        void AssertBoolean(JsonObject schema, string where)
        {
            var properties = Obj(schema["properties"]);
            Assert.True(properties.ContainsKey("closing"), $"{where} must have closing: " + properties.ToJsonString());
            Assert.Contains("boolean", Types(Obj(properties["closing"])["type"]));
        }

        var entry = Items(Obj(schemas["ExplanationResponse"]), "entries");
        AssertBoolean(entry, "ExplanationResponse.entries[]");
        AssertBoolean(Items(entry, "lines"), "ExplanationResponse.entries[].lines[]");
        var step = Items(Obj(schemas["CommandResult"]), "steps");
        AssertBoolean(Items(step, "journalEntries"), "CommandResult.steps[].journalEntries[]");
    }
}
