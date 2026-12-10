using System.Net;
using System.Text.Json;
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

/// <summary>
/// Spec <c>docs/specs/command-warnings.md</c> section 6: the generated contracts carry the warnings (CW35: the
/// <c>activity.list</c> columns, filter and view version 2; <c>warnings</c> on history and explain as a reference to
/// <c>TypedError</c>), the MCP instructions tell an agent to pass warnings on (CW54), and a retried plan returns each
/// step's stored warnings (CW55, on an in-process host with the warning fixture).
/// </summary>
public sealed class CommandWarningsContractTests
{
    private const string WarningsSentence =
        "A result may carry warnings: the command was accepted (or would be); tell the person each warning's text with the outcome.";

    private static JsonObject Checked(string file) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", file)))!.AsObject();

    private static JsonObject ActivityQuery() =>
        Obj(Assert.Single(Arr(Checked("ui-metadata.json")["queries"]), q => Str(Obj(q)["name"]) == "activity.list"));

    // --- CW35 UI metadata -----------------------------------------------------------------------------------------------

    [Fact]
    public void CW35_activity_list_appends_warnings_and_hasWarnings_after_sources_exactly_as_specified()
    {
        // [SCENARIO] CW35 (UI metadata)
        var query = ActivityQuery();
        var columns = Arr(query["columns"]);

        Assert.Equal(
            new[] { "id", "committedAt", "committedOn", "actorKind", "actorId", "onBehalfOfId", "command", "record", "documentNo", "reason", "hasReason", "sources", "warnings", "hasWarnings" },
            columns.Select(c => Str(Obj(c)["name"])).ToArray());
        var warnings = JsonNode.Parse("""
            { "name": "warnings", "type": "lines", "required": true, "label": { "en": "Warnings", "et": "Hoiatused" },
              "hints": { "warnings": true } }
            """);
        var hasWarnings = JsonNode.Parse("""
            { "name": "hasWarnings", "type": "enum", "required": true, "label": { "en": "Has warnings", "et": "Hoiatustega" },
              "options": [ { "value": "true", "label": { "en": "Yes", "et": "Jah" } },
                           { "value": "false", "label": { "en": "No", "et": "Ei" } } ] }
            """);
        Assert.True(JsonNode.DeepEquals(warnings, columns[^2]), "warnings column: " + columns[^2]!.ToJsonString());
        Assert.True(JsonNode.DeepEquals(hasWarnings, columns[^1]), "hasWarnings column: " + columns[^1]!.ToJsonString());
        Assert.False(Obj(columns[^2]).ContainsKey("fields"), "[Warnings] emits no fields: the web knows the error shape.");
        Assert.Equal(
            new[] { "actorKind", "actorId", "onBehalfOfId", "command", "record", "hasReason", "hasWarnings" },
            Arr(query["filters"]).Select(f => f!.GetValue<string>()).ToArray());
    }

    [Fact]
    public void CW35_the_activity_view_is_version_2_with_the_warnings_column_and_the_hasWarnings_filter()
    {
        // [SCENARIO] CW35 (view)
        var view = Obj(Assert.Single(
            ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views.Select(v => JsonNode.Parse(v)),
            v => Str(Obj(v)["id"]) == "activity.list"));

        Assert.Equal(2, view["version"]!.GetValue<int>());
        Assert.Equal(
            new[] { "committedAt", "actorId", "onBehalfOfId", "command", "record", "documentNo", "reason", "sources", "warnings" },
            Arr(view["columns"]).Select(c => Str(Obj(c)["field"])).ToArray());
        Assert.Equal(
            new[] { "actorKind", "command", "hasReason", "hasWarnings", "committedOn" },
            Arr(view["filters"]).Select(f => Str(Obj(f)["field"])).ToArray());
    }

    // --- CW35 JSON Schema -----------------------------------------------------------------------------------------------

    private static readonly JsonNode WarningsSchema = JsonNode.Parse("""
        { "title": "Warnings", "type": "array", "items": { "$ref": "#/components/schemas/TypedError" },
          "x-labels": { "en": "Warnings" } }
        """)!;

    [Fact]
    public void CW35_history_changes_and_explain_traces_carry_required_warnings_referencing_TypedError()
    {
        // [SCENARIO] CW35 (JSON Schema)
        var schemas = Obj(Obj(Checked("openapi.json")["components"])["schemas"]);
        var change = Obj(Obj(Obj(Obj(schemas["HistoryResponse"])["properties"])["changes"])["items"]);
        var trace = Obj(Obj(Obj(Obj(Obj(schemas["ExplanationResponse"])["properties"])["entries"])["items"])["properties"]!["command"]);

        foreach (var (name, owner) in new[] { ("RecordChangeOutcome", change), ("CommandTraceOutcome", trace) })
        {
            var property = Obj(owner["properties"])["warnings"];
            Assert.True(JsonNode.DeepEquals(WarningsSchema, property), $"{name}.warnings: {property?.ToJsonString()}");
            Assert.Contains("warnings", Arr(owner["required"]).Select(r => r!.GetValue<string>()));
        }

        // Unchanged: the command result keeps its generated (inline) form.
        var result = Obj(Obj(Obj(schemas["CommandResult"])["properties"])["warnings"]);
        Assert.Equal("array", Str(result["type"]));
        Assert.False(Obj(result["items"]).ContainsKey("$ref"));
    }

    [Fact]
    public void CW35_the_generated_contracts_equal_the_checked_in_files_with_the_new_members()
    {
        // The checked-in files are what the generator emits (also proved by ContractDriftTests); here: they hold the
        // members, so a generator that drops them cannot pass with stale files.
        var contracts = ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(global::NewDay.Host.Identity.ScopeCatalog.Default.ScopeFor, global::NewDay.Host.Identity.ScopeCatalog.Default.Labels);
        var ui = JsonNode.Parse(ContractFiles.Render(contracts)["ui-metadata.json"])!;

        var query = Obj(Assert.Single(Arr(ui["queries"]), q => Str(Obj(q)["name"]) == "activity.list"));
        Assert.Contains("hasWarnings", Arr(query["filters"]).Select(f => f!.GetValue<string>()));
    }

    // --- CW54 MCP instructions ------------------------------------------------------------------------------------------

    [Fact]
    public async Task CW54_the_MCP_server_instructions_end_with_the_warnings_sentence()
    {
        // [SCENARIO] CW54
        await using var app = await StartAsync(ToyKernel());
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var instructions = mcp.Client.ServerInstructions;

        Assert.NotNull(instructions);
        Assert.EndsWith(WarningsSentence, instructions!.TrimEnd(), StringComparison.Ordinal);
    }

    // --- CW55 plans on the fixture host ---------------------------------------------------------------------------------

    private static async Task<WebApplication> StartFixtureAsync(IKernel kernel)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [new WarningFixtureModule()]);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(kernel);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    [Fact]
    public async Task CW55_a_plan_posted_twice_returns_the_same_per_step_warnings_and_the_second_is_a_duplicate()
    {
        // [SCENARIO] CW55: [W1, N] on account A1 of the development caller's company.
        var kernel = new InMemoryKernel(new WarningFixtureModule());
        var seed = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));
        foreach (var given in new Command[] { WarningFixture.DefineSeries(), new WarnOpenAccount(Guid.NewGuid(), "A1", 0m) })
        {
            var r = kernel.Execute(seed, CommandPlan.Of(given));
            Assert.True(r.Committed, KernelJson.Canonical(r.Errors));
        }

        await using var app = await StartFixtureAsync(kernel);
        using var client = app.GetTestClient();
        var plan = Payloads.Plan(
            Payloads.Step("warnfx.deposit", new JsonObject { ["commandId"] = Guid.NewGuid(), ["accountNo"] = "A1", ["amount"] = 1500m }),
            Payloads.Step("warnfx.deposit", new JsonObject { ["commandId"] = Guid.NewGuid(), ["accountNo"] = "A1", ["amount"] = 50m }));
        plan["planId"] = Guid.NewGuid();

        using var first = await PostAsync(client, "/plans", plan);
        using var second = await PostAsync(client, "/plans", plan);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, second.StatusCode));
        var (one, two) = (await ResultAsync(first), await ResultAsync(second));
        Assert.Equal((true, false), (one.Committed, one.Duplicate));
        Assert.Equal((true, true), (two.Committed, two.Duplicate));
        Assert.Equal(2, one.Steps.Count);
        var large = Assert.Single(one.Steps[0].Warnings);
        Assert.Equal((WarningFixtureErrors.LargeDeposit, "1500"), (large.Code, large.Args!["amount"]));
        Assert.Empty(one.Steps[1].Warnings);
        Assert.Equal(Wire(one.Steps.Select(s => s.Warnings).ToArray()), Wire(two.Steps.Select(s => s.Warnings).ToArray()));
        Assert.Equal(Wire(one.Warnings), Wire(two.Warnings));
    }
}
