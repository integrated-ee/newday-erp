using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Client;
using Microsoft.Extensions.Logging.Abstractions;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/slice-4/feature-flags.md, section 4: the global contracts keep a flagged command and mark it; a
/// tenant's view (UI metadata, MCP tools, REST) leaves it out unless the tenant enabled its feature. No Docker.
/// </summary>
public sealed class FeatureFlagContractTests
{
    private static readonly string[] Flagged = ["preview.note", "beta.ping"];

    internal static ModuleCatalog Catalog() => ModuleCatalog.Build([new ToyModule(), new PreviewToyModule(), new BetaToyModule()]);

    private static ContractSet Global() => ContractSet.Generate(Catalog());

    private static string[] CommandNames(ContractSet contracts) => [.. contracts.Commands.Select(c => c.Name)];

    internal static string[] MetadataCommands(JsonObject metadata) => [.. Arr(metadata["commands"]).Select(c => Str(Obj(c)["name"]))];

    internal static string[] ToolNames(JsonObject tools) => [.. Arr(tools["tools"]).Select(t => Str(Obj(t)["name"]))];

    private static JsonObject MetadataEntry(JsonObject metadata, string command) =>
        Obj(Arr(metadata["commands"]).Single(c => Str(Obj(c)["name"]) == command));

    [Fact]
    public void FF25_the_global_contracts_keep_flagged_commands_and_mark_their_schemas_with_the_feature()
    {
        var contracts = Global();

        Assert.Contains("preview.note", CommandNames(contracts));
        Assert.Contains("beta.ping", CommandNames(contracts));
        Assert.Equal(FeatureToys.Preview, Str(contracts.FindCommand("preview.note")!.Schema()["x-feature"]));
        Assert.Equal(FeatureToys.Beta, Str(contracts.FindCommand("beta.ping")!.Schema()["x-feature"]));
        Assert.False(contracts.FindCommand("preview.plain-note")!.Schema().ContainsKey("x-feature"), "An unflagged command carries no x-feature.");
        Assert.False(contracts.FindCommand("toy.deposit")!.Schema().ContainsKey("x-feature"));
    }

    [Fact]
    public void FF25_the_global_ui_metadata_and_tools_keep_flagged_commands_and_name_their_feature()
    {
        var contracts = Global();
        var metadata = contracts.ToUiMetadata();

        Assert.Equal(FeatureToys.Preview, Str(MetadataEntry(metadata, "preview.note")["feature"]));
        Assert.Equal(FeatureToys.Beta, Str(MetadataEntry(metadata, "beta.ping")["feature"]));
        Assert.False(MetadataEntry(metadata, "preview.plain-note").ContainsKey("feature"));
        Assert.False(metadata.ContainsKey("features"), "The global metadata belongs to no tenant.");
        Assert.False(metadata.ContainsKey("releaseRing"), "The global metadata belongs to no tenant.");
        Assert.Contains("preview_note", ToolNames(contracts.ToMcpTools()));
        Assert.Contains("beta_ping", ToolNames(contracts.ToMcpTools()));
    }

    [Fact]
    public void FF26_a_tenant_without_features_gets_no_flagged_command_anywhere()
    {
        var global = Global();
        var view = global.ForTenant([], ReleaseRing.General);
        var metadata = view.ToUiMetadata();

        foreach (var name in Flagged)
        {
            Assert.DoesNotContain(name, CommandNames(view));
            Assert.DoesNotContain(name, MetadataCommands(metadata));
            Assert.Null(view.FindCommand(name));
            Assert.Null(view.FindCommand(name.Replace('.', '_').Replace('-', '_')));
        }

        Assert.DoesNotContain("preview_note", ToolNames(view.ToMcpTools()));
        Assert.DoesNotContain("beta_ping", ToolNames(view.ToMcpTools()));

        // Everything else stays: the unflagged command of the same module, the toy commands and every event.
        Assert.Equal(CommandNames(global).Except(Flagged), CommandNames(view));
        Assert.Contains("preview.plain-note", MetadataCommands(metadata));
        Assert.Contains("preview_plain_note", ToolNames(view.ToMcpTools()));
        Assert.Equal(global.Events.Select(e => e.Name), view.Events.Select(e => e.Name));
        Assert.Contains("beta.pinged", Arr(metadata["events"]).Select(e => Str(Obj(e)["name"])));

        Assert.Empty(Arr(metadata["features"]));
        Assert.Equal("general", Str(metadata["releaseRing"]));
    }

    [Fact]
    public void FF27_a_tenant_with_one_feature_gets_its_commands_and_not_the_others()
    {
        var view = Global().ForTenant([FeatureToys.Preview], ReleaseRing.Early);
        var metadata = view.ToUiMetadata();

        Assert.Contains("preview.note", MetadataCommands(metadata));
        Assert.Equal(FeatureToys.Preview, Str(MetadataEntry(metadata, "preview.note")["feature"]));
        Assert.DoesNotContain("beta.ping", MetadataCommands(metadata));
        Assert.NotNull(view.FindCommand("preview_note"));
        Assert.Null(view.FindCommand("beta_ping"));
        Assert.Equal([FeatureToys.Preview], Strings(metadata["features"]));
        Assert.Equal("early", Str(metadata["releaseRing"]));
    }

    [Fact]
    public void FF27_the_features_in_the_metadata_are_sorted_and_may_name_features_no_command_has()
    {
        var metadata = Global().ForTenant(["zz.later", FeatureToys.Preview, FeatureToys.Beta], ReleaseRing.Canary).ToUiMetadata();

        Assert.Equal([FeatureToys.Beta, FeatureToys.Preview, "zz.later"], Strings(metadata["features"]));
        Assert.Equal("canary", Str(metadata["releaseRing"]));
    }

    [Fact]
    public void FF28_a_tenant_with_every_feature_gets_the_global_commands_and_version()
    {
        var global = Global();
        var view = global.ForTenant([FeatureToys.Beta, FeatureToys.Preview], ReleaseRing.General);

        Assert.Equal(CommandNames(global), CommandNames(view));
        Assert.Equal(global.Version, view.Version);
    }

    [Fact]
    public void FF29_a_view_that_hides_commands_has_its_own_deterministic_version()
    {
        var global = Global();
        var none = global.ForTenant([], ReleaseRing.General);
        var noneAgain = Global().ForTenant([], ReleaseRing.Canary);
        var preview = global.ForTenant([FeatureToys.Preview], ReleaseRing.General);

        Assert.NotEqual(global.Version, none.Version);
        Assert.Equal(none.Version, noneAgain.Version);
        Assert.NotEqual(none.Version, preview.Version);
        Assert.NotEqual(global.Version, preview.Version);
        Assert.Equal(none.Version, Str(none.ToUiMetadata()["version"]));
    }

    [Fact]
    public void FF26_a_tenant_view_keeps_the_scopes_of_the_commands_it_keeps()
    {
        var scoped = Global().WithCommandScopes(name => name.StartsWith("toy.", StringComparison.Ordinal) ? "toy.accounting" : "preview.write");
        var metadata = scoped.ForTenant([], ReleaseRing.General).ToUiMetadata();

        Assert.Equal(["toy.accounting"], Strings(MetadataEntry(metadata, "toy.deposit")["scopes"]));
        Assert.Equal(["preview.write"], Strings(MetadataEntry(metadata, "preview.plain-note")["scopes"]));
    }

    [Fact]
    public void FF38_the_server_installs_the_feature_commands_with_the_setup_scope_at_tenant_level()
    {
        var modules = global::NewDay.Server.Distribution.Modules();
        Assert.Contains(modules, m => m is FeatureFlagsModule);

        var surfaced = ModuleCatalog.Build(modules).SurfacedKernelCommands.Values.ToArray();
        string[] commands = ["feature.enable", "feature.disable", "release-ring.set"];
        foreach (var command in commands)
        {
            Assert.Contains(command, surfaced);
            Assert.Equal(NewDayScopes.SetupAdmin, ScopeCatalog.Default.ScopeFor(command));
            Assert.True(ScopeCatalog.Default.IsTenantLevel(command), $"{command} acts on the whole tenant.");
        }
    }

    [Fact]
    public void FF38_the_feature_commands_have_english_and_estonian_labels_in_the_generated_contracts()
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build([new FeatureFlagsModule()]));
        var metadata = contracts.ToUiMetadata();

        foreach (var command in new[] { "feature.enable", "feature.disable", "release-ring.set" })
        {
            var labels = Obj(MetadataEntry(metadata, command)["labels"]);
            Assert.False(string.IsNullOrWhiteSpace(Str(labels["en"])));
            Assert.False(string.IsNullOrWhiteSpace(Str(labels["et"])));
        }

        var ring = Obj(contracts.FindCommand("release-ring.set")!.Schema()["properties"]!["ring"]);
        Assert.Equal(["canary", "early", "general"], Strings(ring["enum"]));
    }
}

/// <summary>Spec feature-flags FF30-FF35, FF37 through the real host (REST and MCP) with the in-memory kernel. No Docker.</summary>
public sealed class FeatureFlagHostTests
{
    private static IModule[] Modules() => [new ToyModule(), new PreviewToyModule(), new BetaToyModule(), new FeatureFlagsModule()];

    /// <summary>A person of the tenant and company the development caller (REST and MCP) runs in: the records are per tenant.</summary>
    private static CommandContext DevTenant { get; } = TestContexts.Default with { Tenant = DevelopmentCallerContext.Tenant, Company = DevelopmentCallerContext.Company };

    private static InMemoryKernel Kernel() => new(Modules());

    internal static async Task<WebApplication> StartAsync(IKernel kernel, Action<IServiceCollection>? services = null)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], Modules());
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(kernel);
        services?.Invoke(builder.Services);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static JsonObject Note(Guid id, string noteId = "n1", string text = "hello") =>
        new() { ["commandId"] = id, ["noteId"] = noteId, ["text"] = text };

    private static async Task<JsonObject> ContractsAsync(HttpClient client)
    {
        using var response = await client.GetAsync(ContractEndpoints.ContractsPath, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await BodyAsync(response);
    }

    private static void Enable(InMemoryKernel kernel, string feature) =>
        Assert.True(kernel.Execute(DevTenant, CommandPlan.Of(new EnableFeature(Guid.NewGuid(), feature))).Succeeded);

    [Fact]
    public async Task FF30_the_tenant_ui_metadata_leaves_out_flagged_commands_and_names_features_and_ring()
    {
        await using var app = await StartAsync(Kernel());
        using var client = app.GetTestClient();

        var metadata = await ContractsAsync(client);

        var commands = FeatureFlagContractTests.MetadataCommands(metadata);
        Assert.DoesNotContain("preview.note", commands);
        Assert.DoesNotContain("beta.ping", commands);
        Assert.Contains("preview.plain-note", commands);
        Assert.Contains("feature.enable", commands);
        Assert.Empty(Arr(metadata["features"]));
        Assert.Equal("general", Str(metadata["releaseRing"]));
    }

    [Theory]
    [InlineData("/commands/preview.note")]
    [InlineData("/commands/preview.note/simulate")]
    [InlineData("/commands/preview_note")]
    public async Task FF31_a_hidden_command_is_refused_feature_not_enabled_and_never_reaches_the_kernel(string path)
    {
        var inner = Kernel();
        var kernel = new SpyKernel(inner);
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, path, Note(Guid.NewGuid()));

        Assert.Equal(403, (int)response.StatusCode);
        var error = await SingleErrorAsync(response);
        Assert.Equal(FeatureErrorCodes.NotEnabled, error.Code);
        Assert.Equal(FeatureToys.Preview, error.Args?["feature"]);
        Assert.Equal("feature.enable", error.Suggestion?.Command);
        Assert.Empty(kernel.Calls);
        Assert.Empty(inner.Log);
    }

    [Fact]
    public async Task FF31_the_refusal_comes_before_the_payload_is_read()
    {
        await using var app = await StartAsync(Kernel());
        using var client = app.GetTestClient();

        using var response = await PostRawAsync(client, "/commands/beta.ping", "{\"commandId\": 42}");

        Assert.Equal(403, (int)response.StatusCode);
        Assert.Equal(FeatureErrorCodes.NotEnabled, (await SingleErrorAsync(response)).Code);
    }

    [Fact]
    public async Task FF32_a_plan_with_a_hidden_step_is_refused_on_that_step()
    {
        var inner = Kernel();
        var kernel = new SpyKernel(inner);
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();
        var plan = Payloads.Plan(
            Payloads.Step("preview.plain-note", Note(Guid.NewGuid(), "n1", "fine")),
            Payloads.Step("preview.note", Note(Guid.NewGuid(), "n2", "hidden")));

        using var response = await PostAsync(client, "/plans", plan);

        Assert.Equal(403, (int)response.StatusCode);
        var error = await SingleErrorAsync(response);
        Assert.Equal(FeatureErrorCodes.NotEnabled, error.Code);
        Assert.Equal("steps[1].command", error.Field);
        Assert.Empty(kernel.Calls);
        Assert.Empty(inner.Log);
    }

    [Fact]
    public async Task FF33_a_person_enables_the_feature_over_rest_and_the_command_appears_and_runs()
    {
        var kernel = Kernel();
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();

        using (var enable = await PostAsync(client, "/commands/feature.enable", Payloads.Because(new JsonObject { ["commandId"] = Guid.NewGuid(), ["feature"] = FeatureToys.Preview })))
        {
            Assert.True(enable.IsSuccessStatusCode, await enable.Content.ReadAsStringAsync(Ct));
        }

        var metadata = await ContractsAsync(client);
        Assert.Contains("preview.note", FeatureFlagContractTests.MetadataCommands(metadata));
        Assert.DoesNotContain("beta.ping", FeatureFlagContractTests.MetadataCommands(metadata));
        Assert.Equal([FeatureToys.Preview], Strings(metadata["features"]));

        using var note = await PostAsync(client, "/commands/preview.note", Note(Guid.NewGuid(), "n1", "now visible"));
        Assert.True(note.IsSuccessStatusCode, await note.Content.ReadAsStringAsync(Ct));
        Assert.Equal(new PreviewNoteState("now visible", 1), kernel.State<PreviewNoteState>(FeatureToys.Note("n1")));
    }

    [Fact]
    public async Task FF33_the_ring_a_person_sets_is_in_the_tenant_metadata()
    {
        var kernel = Kernel();
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();

        using (var set = await PostAsync(client, "/commands/release-ring.set", Payloads.Because(new JsonObject { ["commandId"] = Guid.NewGuid(), ["ring"] = "early" })))
        {
            Assert.True(set.IsSuccessStatusCode, await set.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal("early", Str((await ContractsAsync(client))["releaseRing"]));
    }

    [Fact]
    public async Task FF34_mcp_lists_no_flagged_tool_and_refuses_a_call_of_one()
    {
        var inner = Kernel();
        await using var app = await StartAsync(inner);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var tools = (await mcp.ListToolsAsync()).Select(t => t.Name).ToArray();
        Assert.DoesNotContain("preview_note", tools);
        Assert.DoesNotContain("beta_ping", tools);
        Assert.Contains("preview_plain_note", tools);

        var result = await mcp.CallAsync("preview_note", Note(Guid.NewGuid()));
        Assert.True(result.IsError, "Calling a hidden tool is an error result.");
        Assert.Contains(FeatureErrorCodes.NotEnabled, ErrorCodes(McpTestClient.Structured(result)));
        Assert.Empty(inner.Log);
    }

    [Fact]
    public async Task FF35_mcp_lists_the_tool_of_an_enabled_feature_only()
    {
        var kernel = Kernel();
        Enable(kernel, FeatureToys.Preview);
        await using var app = await StartAsync(kernel);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var tools = (await mcp.ListToolsAsync()).Select(t => t.Name).ToArray();
        Assert.Contains("preview_note", tools);
        Assert.DoesNotContain("beta_ping", tools);
    }

    [Fact]
    public async Task FF35_disabling_the_feature_hides_the_tool_again_on_the_next_request()
    {
        var kernel = Kernel();
        Enable(kernel, FeatureToys.Beta);
        await using var app = await StartAsync(kernel);
        await using var mcp = await McpTestClient.ConnectAsync(app);
        Assert.Contains("beta_ping", (await mcp.ListToolsAsync()).Select(t => t.Name));

        Assert.True(kernel.Execute(DevTenant, CommandPlan.Of(new DisableFeature(Guid.NewGuid(), FeatureToys.Beta))).Succeeded);

        Assert.DoesNotContain("beta_ping", (await mcp.ListToolsAsync()).Select(t => t.Name));
    }

    [Fact]
    public async Task FF37_the_public_openapi_keeps_every_flagged_command_marked_with_its_feature()
    {
        await using var app = await StartAsync(Kernel());
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(ContractEndpoints.OpenApiPath, Ct);
        var openApi = await BodyAsync(response);

        var paths = Obj(openApi["paths"]);
        Assert.True(paths.ContainsKey("/commands/preview.note"));
        Assert.True(paths.ContainsKey("/commands/beta.ping"));
        Assert.Equal(FeatureToys.Preview, Str(SchemaOf(openApi, "preview.note")["x-feature"]));
        Assert.Equal(FeatureToys.Beta, Str(SchemaOf(openApi, "beta.ping")["x-feature"]));
    }

    /// <summary>The JSON object anywhere in <paramref name="node"/> whose <c>x-contract</c> is <paramref name="contract"/>.</summary>
    private static JsonObject SchemaOf(JsonNode node, string contract)
    {
        var found = Find(node, contract);
        Assert.True(found is not null, $"No schema with x-contract '{contract}' in the OpenAPI document.");
        return found!;

        static JsonObject? Find(JsonNode? node, string contract) => node switch
        {
            JsonObject o when o["x-contract"] is JsonValue v && v.TryGetValue<string>(out var name) && name == contract => o,
            JsonObject o => o.Select(p => Find(p.Value, contract)).FirstOrDefault(f => f is not null),
            JsonArray a => a.Select(i => Find(i, contract)).FirstOrDefault(f => f is not null),
            _ => null,
        };
    }
}

/// <summary>
/// Spec feature-flags FF36 and FF39: today one server and one database serve every tenant (NewDayHost: one
/// PostgresKernel), so the contract view, the gate and the MCP tools follow the caller's tenant. Needs Docker.
/// </summary>
public sealed class FeatureFlagTenantHostTests(FeatureFlagPostgres postgres) : IClassFixture<FeatureFlagPostgres>
{
    private const string TenantHeader = "X-Test-Tenant";

    private static readonly TenantId TenantA = new(new Guid("00000000-0000-0000-0000-0000000000a7"));

    private static readonly TenantId TenantB = new(new Guid("00000000-0000-0000-0000-0000000000b7"));

    private static readonly CompanyId Company = new(new Guid("00000000-0000-0000-0000-0000000000c7"));

    private static IModule[] Modules() => [new ToyModule(), new PreviewToyModule(), new BetaToyModule(), new FeatureFlagsModule()];

    /// <summary>One kernel on one database for both tenants; tenant A has <c>toy-preview</c> enabled.</summary>
    private async Task<PostgresKernel> SharedKernelAsync()
    {
        var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), Modules(), null, Ct);
        var enabled = await kernel.ExecuteAsync(
            new CommandContext(TenantA, Company, new Actor("person-a", ActorKind.Person), Provenance: new Provenance(Payloads.Reason)),
            CommandPlan.Of(new EnableFeature(Guid.NewGuid(), FeatureToys.Preview)),
            Ct);
        Assert.True(enabled.Committed, string.Join("; ", enabled.Errors.Select(e => e.Code)));
        return kernel;
    }

    [Fact]
    public async Task FF36_two_tenants_of_one_server_and_one_database_see_their_own_contract_view()
    {
        await using var kernel = await SharedKernelAsync();
        await using var app = await FeatureFlagHostTests.StartAsync(kernel, s => s.AddSingleton<ICallerContext>(new HeaderTenantCaller()));
        using var client = app.GetTestClient();

        var ofA = await MetadataAsync(client, TenantA);
        var ofB = await MetadataAsync(client, TenantB);
        var ofAAgain = await MetadataAsync(client, TenantA);

        Assert.Contains("preview.note", FeatureFlagContractTests.MetadataCommands(ofA));
        Assert.DoesNotContain("preview.note", FeatureFlagContractTests.MetadataCommands(ofB));
        Assert.Contains("preview.note", FeatureFlagContractTests.MetadataCommands(ofAAgain));
        Assert.Equal([FeatureToys.Preview], Strings(ofA["features"]));
        Assert.Empty(Arr(ofB["features"]));
        Assert.NotEqual(Str(ofA["version"]), Str(ofB["version"]));
    }

    [Fact]
    public async Task FF39_the_gate_follows_the_callers_tenant_on_one_server()
    {
        await using var kernel = await SharedKernelAsync();
        await using var app = await FeatureFlagHostTests.StartAsync(kernel, s => s.AddSingleton<ICallerContext>(new HeaderTenantCaller()));
        using var client = app.GetTestClient();

        using var asB = await PostAsAsync(client, TenantB, "/commands/preview.note", new JsonObject { ["commandId"] = Guid.NewGuid(), ["noteId"] = "b1", ["text"] = "B" });
        using var asA = await PostAsAsync(client, TenantA, "/commands/preview.note", new JsonObject { ["commandId"] = Guid.NewGuid(), ["noteId"] = "a1", ["text"] = "A" });

        Assert.Equal(403, (int)asB.StatusCode);
        Assert.Equal(FeatureErrorCodes.NotEnabled, (await SingleErrorAsync(asB)).Code);
        Assert.True(asA.IsSuccessStatusCode, await asA.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task FF39_tenant_A_enabling_over_rest_does_not_show_the_command_to_tenant_B()
    {
        await using var kernel = await SharedKernelAsync();
        await using var app = await FeatureFlagHostTests.StartAsync(kernel, s => s.AddSingleton<ICallerContext>(new HeaderTenantCaller()));
        using var client = app.GetTestClient();

        using (var enable = await PostAsAsync(client, TenantA, "/commands/feature.enable", Payloads.Because(new JsonObject { ["commandId"] = Guid.NewGuid(), ["feature"] = FeatureToys.Beta })))
        {
            Assert.True(enable.IsSuccessStatusCode, await enable.Content.ReadAsStringAsync(Ct));
        }

        Assert.Contains("beta.ping", FeatureFlagContractTests.MetadataCommands(await MetadataAsync(client, TenantA)));
        Assert.DoesNotContain("beta.ping", FeatureFlagContractTests.MetadataCommands(await MetadataAsync(client, TenantB)));
    }

    [Fact]
    public async Task FF39_mcp_tools_follow_the_callers_tenant_on_one_server()
    {
        await using var kernel = await SharedKernelAsync();
        await using var app = await FeatureFlagHostTests.StartAsync(kernel, s => s.AddSingleton<ICallerContext>(new HeaderTenantCaller()));

        var ofA = await ToolNamesAsync(app, TenantA);
        var ofB = await ToolNamesAsync(app, TenantB);

        Assert.Contains("preview_note", ofA);
        Assert.DoesNotContain("preview_note", ofB);
        Assert.Contains("preview_plain_note", ofB);
    }

    private static async Task<string[]> ToolNamesAsync(WebApplication app, TenantId tenant)
    {
        var http = app.GetTestClient();
        http.DefaultRequestHeaders.Add(TenantHeader, tenant.ToString());
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        await using (transport)
        {
            await using var client = await McpClient.CreateAsync(transport, McpTestClient.Options(), null, Ct);
            return [.. (await client.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools.Select(t => t.Name)];
        }
    }

    private static async Task<HttpResponseMessage> PostAsAsync(HttpClient client, TenantId tenant, string path, JsonObject body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(TenantHeader, tenant.ToString());
        return await client.SendAsync(request, Ct);
    }

    private static async Task<JsonObject> MetadataAsync(HttpClient client, TenantId tenant)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ContractEndpoints.ContractsPath);
        request.Headers.Add(TenantHeader, tenant.ToString());
        using var response = await client.SendAsync(request, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await BodyAsync(response);
    }

    /// <summary>A person of the tenant the request names in a header: two tenants on one test server.</summary>
    private sealed class HeaderTenantCaller : ICallerContext
    {
        public ValueTask<Caller?> ResolveAsync(HttpContext http, ApiSurface surface, CancellationToken cancellationToken)
        {
            var tenant = new TenantId(Guid.Parse(http.Request.Headers[TenantHeader].ToString()));
            return ValueTask.FromResult<Caller?>(new Caller(
                new CommandContext(tenant, Company, new Actor("person-" + tenant, ActorKind.Person), Provenance: new Provenance(Payloads.Reason)),
                new HashSet<string>(StringComparer.Ordinal)));
        }
    }
}

/// <summary>A PostgreSQL container for <see cref="FeatureFlagTenantHostTests"/>.</summary>
public sealed class FeatureFlagPostgres : PostgresFixture, IAsyncLifetime;
