using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/custom-fields.md</c> CF48-CF51 on the shipped distribution's contracts, without a host:
/// the static slots, and a company's view with its field sets merged (<see cref="ContractSet.WithCustomFields"/>) into
/// the JSON Schemas, the provider-safe MCP tool schemas and the UI metadata.
/// </summary>
public sealed class CustomFieldContractTests
{
    private static readonly (string Command, string Entity)[] Slots =
    [
        ("customer.create", "customer"), ("customer.update", "customer"), ("vendor.create", "vendor"), ("vendor.update", "vendor"), ("sales.post-invoice", "sales-invoice"),
        ("sales.save-invoice-draft", "sales-invoice"), // sales-invoice-drafts.md DR59a (#350), a partial slot
    ];

    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
        .WithCommandScopes(ScopeCatalog.Default.ScopeFor);

    private static Dictionary<string, string> Labels(string en, string? et = null) =>
        et is null ? new(StringComparer.Ordinal) { ["en"] = en } : new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static CustomFieldDefinition Def(
        string name,
        CustomFieldType type,
        CustomFieldGroup group,
        int order,
        bool required = false,
        decimal? min = null,
        decimal? max = null,
        int? maxLength = null,
        int? decimals = null,
        IReadOnlyList<CustomFieldOption>? options = null,
        string? linkTo = null,
        string? @default = null,
        bool removed = false,
        string? en = null,
        string? et = null) =>
        new(name, Labels(en ?? name, et), type, required, min, max, maxLength, decimals, options, linkTo,
            @default is null ? null : JsonElement.Parse(@default), new CustomFieldPlacement(group, order), removed);

    /// <summary>The spec's customer fields, plus a removed one and a required text without default.</summary>
    private static CustomFieldSet CustomerSet(long version = 9) => new("customer",
    [
        Def("region", CustomFieldType.Option, CustomFieldGroup.Main, 10, en: "Region", et: "Piirkond",
            options: [new CustomFieldOption("north", Labels("North", "Põhi")), new CustomFieldOption("south", Labels("South", "Lõuna"))]),
        Def("credit_limit", CustomFieldType.Money, CustomFieldGroup.Main, 20, min: 0m, max: 1_000_000m, decimals: 2, en: "Credit limit", et: "Krediidilimiit"),
        Def("contract_end", CustomFieldType.Date, CustomFieldGroup.More, 10, en: "Contract end", et: "Lepingu lõpp"),
        Def("vip", CustomFieldType.YesNo, CustomFieldGroup.Main, 30, required: true, @default: "false", en: "VIP", et: "Püsiklient"),
        Def("account_manager", CustomFieldType.Text, CustomFieldGroup.Main, 5, required: true, maxLength: 20, en: "Account manager", et: "Kliendihaldur"),
        Def("score", CustomFieldType.Number, CustomFieldGroup.More, 20, min: 0m, max: 10m, decimals: 1),
        Def("parent", CustomFieldType.Link, CustomFieldGroup.More, 30, linkTo: "customer"),
        Def("old_code", CustomFieldType.Text, CustomFieldGroup.Main, 1, removed: true),
    ], version);

    private static JsonObject Custom(JsonObject schema) => Obj(Obj(schema["properties"])["custom"]);

    private static JsonObject CustomProperties(JsonObject schema) => Obj(Custom(schema)["properties"]);

    private static string[] Required(JsonNode? node) => node is JsonArray array ? Strings(array) : [];

    private static JsonObject UiCommand(JsonObject metadata, string name) =>
        Arr(metadata["commands"]).Select(Obj).Single(c => Str(c["name"]) == name);

    private static JsonObject UiField(JsonObject command, string path) =>
        Arr(command["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path) ?? throw new Xunit.Sdk.XunitException($"No field {path} in {Str(command["name"])}.");

    // --- CF48: static slots -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("customer.create", "customer")]
    [InlineData("customer.update", "customer")]
    [InlineData("vendor.create", "vendor")]
    [InlineData("vendor.update", "vendor")]
    [InlineData("sales.post-invoice", "sales-invoice")]
    [InlineData("sales.save-invoice-draft", "sales-invoice")] // sales-invoice-drafts.md DR59a (#350)
    public void CF48_each_slot_is_a_closed_empty_object_tagged_with_its_entity_and_never_required(string command, string entity)
    {
        var schema = Shipped().FindCommand(command)!.Schema();
        var custom = Custom(schema);

        Assert.Equal(entity, Str(custom["x-custom-fields"]));
        Assert.Contains("object", Types(custom["type"]));
        Assert.False(Bool(custom["additionalProperties"]));
        Assert.Empty(Obj(custom["properties"]));
        Assert.DoesNotContain("custom", Required(schema["required"]));
        Assert.Equal(("Custom fields", "Lisaväljad"), (Str(Obj(custom["x-labels"])["en"]), Str(Obj(custom["x-labels"])["et"])));
    }

    [Fact]
    public void CF48_no_other_command_has_a_slot_and_the_posted_invoice_carries_its_values()
    {
        var contracts = Shipped();
        var withSlot = contracts.Commands
            .Where(c => c.Schema()["properties"] is JsonObject p && p.Any(m => m.Value is JsonObject o && o["x-custom-fields"] is not null))
            .Select(c => c.Name)
            .Order(StringComparer.Ordinal);

        Assert.Equal(Slots.Select(s => s.Command).Order(StringComparer.Ordinal), withSlot);
        var posted = contracts.Events.Single(e => e.Name == "sales.invoice-posted").Schema();
        Assert.True(Obj(posted["properties"]).ContainsKey("custom"), "sales.invoice-posted must carry the invoice's custom values.");
    }

    [Theory]
    [InlineData("schema.add-field", "schema_add_field")]
    [InlineData("schema.update-field", "schema_update_field")]
    [InlineData("schema.remove-field", "schema_remove_field")]
    public void CF48_the_schema_commands_are_provider_safe_tools_with_estonian_titles_for_setup_admins(string contract, string tool)
    {
        var command = Shipped().FindCommand(contract);

        Assert.NotNull(command);
        Assert.Equal(tool, command.ToolName);
        ProviderSchema.AssertSafe(command.ToolInputSchema(), tool);
        Assert.False(string.IsNullOrWhiteSpace(Str(Obj(UiCommand(Shipped().ToUiMetadata(), contract)["labels"])["et"])));
        Assert.Equal(NewDayScopes.SetupAdmin, ScopeCatalog.Default.ScopeFor(contract));
        Assert.Contains(NewDayScopes.SetupAdmin, Strings(UiCommand(Shipped().ToUiMetadata(), contract)["scopes"]));
    }

    [Fact]
    public void CF48_add_field_requires_entity_name_labels_and_type_only()
    {
        var required = Required(Shipped().FindCommand("schema.add-field")!.ToolInputSchema()["required"]).Order(StringComparer.Ordinal);

        Assert.Equal(["commandId", "entity", "labels", "name", "type"], required);
        Assert.Equal(["text", "number", "money", "date", "yes-no", "option", "link"], Strings(Obj(Obj(Shipped().FindCommand("schema.add-field")!.Schema()["properties"])["type"])["enum"]).Where(v => v is not null));
    }

    // --- CF49: merged schemas -----------------------------------------------------------------------------------------

    [Fact]
    public void CF49_a_full_slot_gets_every_active_field_typed_labelled_and_in_placement_order()
    {
        var schema = Shipped().WithCustomFields([CustomerSet()]).FindCommand("customer.create")!.Schema();
        var properties = CustomProperties(schema);

        Assert.Equal(["account_manager", "region", "credit_limit", "vip", "contract_end", "score", "parent"], properties.Select(p => p.Key));
        Assert.False(Bool(Custom(schema)["additionalProperties"]));

        var region = Obj(properties["region"]);
        Assert.Contains("string", Types(region["type"]));
        Assert.Equal(["north", "south"], Arr(region["enum"]).Where(v => v is not null).Select(Str));
        Assert.Equal("Region", Str(region["title"]));
        Assert.Equal("Piirkond", Str(Obj(region["x-labels"])["et"]));
        var placement = Obj(region["x-custom-field"]);
        Assert.Equal(("option", "main", 10m), (Str(placement["type"]), Str(placement["group"]), Num(placement["order"])));
        Assert.Equal("Põhi", Str(Obj(Obj(placement["options"])["north"])["et"]));

        var credit = Obj(properties["credit_limit"]);
        Assert.Contains("number", Types(credit["type"]));
        Assert.Equal((0m, 1_000_000m, 2m, 0.01m), (Num(credit["minimum"]), Num(credit["maximum"]), Num(credit["x-scale"]), Num(credit["multipleOf"])));
        Assert.Equal("money", Str(Obj(credit["x-custom-field"])["type"]));

        var date = Obj(properties["contract_end"]);
        Assert.Equal(("date", "more"), (Str(date["format"]), Str(Obj(date["x-custom-field"])["group"])));
        Assert.Contains("string", Types(date["type"]));
        Assert.Contains("boolean", Types(Obj(properties["vip"])["type"]));
        Assert.Equal(20m, Num(Obj(properties["account_manager"])["maxLength"]));
        Assert.Equal(1m, Num(Obj(properties["score"])["x-scale"]));
        Assert.Equal(("customer", 100m), (Str(Obj(properties["parent"])["x-reference"]), Num(Obj(properties["parent"])["maxLength"])));
    }

    [Fact]
    public void CF49_a_full_slot_requires_the_required_fields_without_default_and_then_the_slot_itself()
    {
        var schema = Shipped().WithCustomFields([CustomerSet()]).FindCommand("customer.create")!.Schema();

        Assert.Equal(["account_manager"], Required(Custom(schema)["required"]));
        Assert.Contains("custom", Required(schema["required"]));

        // Without a required field lacking a default, nothing in the slot is required and neither is the slot.
        var relaxed = new CustomFieldSet("customer", [.. CustomerSet().Fields.Where(f => f.Name != "account_manager")], 10);
        var optional = Shipped().WithCustomFields([relaxed]).FindCommand("customer.create")!.Schema();
        Assert.Empty(Required(Custom(optional)["required"]));
        Assert.DoesNotContain("custom", Required(optional["required"]));
    }

    [Fact]
    public void CF49_a_partial_slot_has_the_same_fields_and_requires_nothing()
    {
        var schema = Shipped().WithCustomFields([CustomerSet()]).FindCommand("customer.update")!.Schema();

        Assert.Equal(["account_manager", "region", "credit_limit", "vip", "contract_end", "score", "parent"], CustomProperties(schema).Select(p => p.Key));
        Assert.Empty(Required(Custom(schema)["required"]));
        Assert.DoesNotContain("custom", Required(schema["required"]));
    }

    [Fact]
    public void CF49_other_entities_and_commands_keep_the_static_contract()
    {
        var statics = Shipped();
        var merged = statics.WithCustomFields([CustomerSet()]);

        foreach (var name in new[] { "vendor.create", "vendor.update", "sales.post-invoice", "sales.post-credit-memo", "schema.add-field", "customer.restore-version" })
        {
            Assert.Equal(statics.FindCommand(name)!.Schema().ToJsonString(), merged.FindCommand(name)!.Schema().ToJsonString());
        }
    }

    [Fact]
    public void CF49_tool_schemas_carry_the_fields_provider_safe()
    {
        var merged = Shipped().WithCustomFields([CustomerSet(), new CustomFieldSet("sales-invoice", [Def("project_code", CustomFieldType.Text, CustomFieldGroup.Main, 0, required: true)], 1)]);

        foreach (var name in new[] { "customer.create", "customer.update", "sales.post-invoice" })
        {
            var tool = merged.FindCommand(name)!.ToolInputSchema();
            ProviderSchema.AssertSafe(tool, name);
            Assert.DoesNotContain("multipleOf", tool.ToJsonString(), StringComparison.Ordinal);
            Assert.DoesNotContain("x-", tool.ToJsonString(), StringComparison.Ordinal);
            Assert.NotEmpty(CustomProperties(tool));
        }

        var invoiceTool = merged.FindCommand("sales.post-invoice")!.ToolInputSchema();
        Assert.Equal(["project_code"], Required(Custom(invoiceTool)["required"]));
        Assert.Equal("Region", Str(Obj(CustomProperties(merged.FindCommand("customer.create")!.ToolInputSchema())["region"])["title"]));
        var mcp = Arr(merged.ToMcpTools()["tools"]).Select(Obj).Single(t => Str(t["name"]) == "customer_create");
        Assert.True(CustomProperties(Obj(mcp["inputSchema"])).ContainsKey("credit_limit"));
    }

    // --- CF50: UI metadata ----------------------------------------------------------------------------------------------

    [Fact]
    public void CF50_the_ui_metadata_lists_each_field_with_its_kind_labels_options_and_placement()
    {
        var create = UiCommand(Shipped().WithCustomFields([CustomerSet()]).ToUiMetadata(), "customer.create");

        var paths = Arr(create["fields"]).Select(Obj).Select(f => Str(f["path"])).Where(p => p.StartsWith("custom.", StringComparison.Ordinal));
        Assert.Equal(["custom.account_manager", "custom.region", "custom.credit_limit", "custom.vip", "custom.contract_end", "custom.score", "custom.parent"], paths);

        var region = UiField(create, "custom.region");
        Assert.Equal(("enum", false), (Str(region["kind"]), Bool(region["required"])));
        Assert.Equal(["north", "south"], Strings(region["options"]));
        Assert.Equal(("Region", "Piirkond"), (Str(Obj(region["labels"])["en"]), Str(Obj(region["labels"])["et"])));
        Assert.Equal(("option", "main", 10m), (Str(Obj(region["custom"])["type"]), Str(Obj(region["custom"])["group"]), Num(Obj(region["custom"])["order"])));
        Assert.Equal(("North", "Põhi"), (Str(Obj(Obj(region["optionLabels"])["north"])["en"]), Str(Obj(Obj(region["optionLabels"])["north"])["et"])));

        var credit = UiField(create, "custom.credit_limit");
        Assert.Equal(("number", 2m, "money"), (Str(credit["kind"]), Num(credit["scale"]), Str(Obj(credit["custom"])["type"])));
        Assert.Equal(("date", "more"), (Str(UiField(create, "custom.contract_end")["kind"]), Str(Obj(UiField(create, "custom.contract_end")["custom"])["group"])));
        Assert.Equal("boolean", Str(UiField(create, "custom.vip")["kind"]));
        Assert.Equal("customer", Str(UiField(create, "custom.parent")["reference"]));
        var manager = UiField(create, "custom.account_manager");
        Assert.Equal((true, 20m), (Bool(manager["required"]), Num(manager["maxLength"])));
    }

    [Fact]
    public void CF50_on_a_change_command_the_fields_are_optional_and_null_clears()
    {
        var update = UiCommand(Shipped().WithCustomFields([CustomerSet()]).ToUiMetadata(), "customer.update");

        var manager = UiField(update, "custom.account_manager");
        Assert.False(Bool(manager["required"]));
        Assert.True(Bool(manager["nullClears"]));
        Assert.True(Bool(UiField(update, "custom.region")["nullClears"]));
    }

    // --- CF51: versions ---------------------------------------------------------------------------------------------

    [Fact]
    public void CF51_the_version_changes_with_the_field_sets_and_no_active_field_leaves_the_contracts_as_they_are()
    {
        var statics = Shipped();

        var a = statics.WithCustomFields([CustomerSet(9)]);
        var again = statics.WithCustomFields([CustomerSet(9)]);
        var relabelled = statics.WithCustomFields([CustomerSet(10) with { Fields = [.. CustomerSet().Fields.Select(f => f.Name == "region" ? f with { Labels = Labels("Area", "Ala") } : f)] }]);

        Assert.NotEqual(statics.Version, a.Version);
        Assert.StartsWith(statics.Version, a.Version, StringComparison.Ordinal);
        Assert.Equal(a.Version, again.Version);
        Assert.NotEqual(a.Version, relabelled.Version);
        Assert.Equal("Area", Str(Obj(CustomProperties(relabelled.FindCommand("customer.create")!.Schema())["region"])["title"]));

        var onlyRemoved = statics.WithCustomFields([new CustomFieldSet("customer", [Def("old_code", CustomFieldType.Text, CustomFieldGroup.Main, 1, removed: true)], 2)]);
        Assert.Equal(statics.Version, onlyRemoved.Version);
        Assert.Equal(statics.Version, statics.WithCustomFields([]).Version);
        Assert.Empty(CustomProperties(onlyRemoved.FindCommand("customer.create")!.Schema()));
    }
}

/// <summary>
/// Spec <c>docs/specs/slice-4/custom-fields.md</c> CF52-CF54 on the real host under TestServer with the in-memory
/// kernel and the shipped modules: a person adds a field over REST and every surface of the company shows it at once
/// (no restart), shows a change, and forgets it after removal; another company never sees it; refusals carry
/// <c>custom.&lt;name&gt;</c>; an agent over MCP cannot change fields. No Docker.
/// </summary>
public sealed class CustomFieldHostTests
{
    private static readonly Guid CompanyB = new("00000000-0000-0000-0000-0000000000b2");

    private static JsonObject AddRegion() => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["entity"] = "customer",
        ["name"] = "region",
        ["labels"] = new JsonObject { ["en"] = "Region", ["et"] = "Piirkond" },
        ["type"] = "option",
        ["options"] = new JsonArray(new JsonObject { ["key"] = "north", ["labels"] = new JsonObject { ["en"] = "North", ["et"] = "Põhi" } }),
    };

    private static JsonObject CreateCustomer(JsonObject custom) => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["customerId"] = Guid.NewGuid(),
        ["name"] = "Põhja Puit OÜ",
        ["postingGroup"] = EstonianPostingGroups.Domestic,
        ["vatTreatment"] = "domestic",
        ["custom"] = custom,
    };

    private static JsonObject? RegionIn(JsonObject metadata) =>
        Arr(Arr(metadata["commands"]).Select(Obj).Single(c => Str(c["name"]) == "customer.create")["fields"])
            .Select(Obj).SingleOrDefault(f => Str(f["path"]) == "custom.region");

    [Fact]
    public async Task CF52_a_field_shows_on_every_surface_at_once_changes_and_goes_away_without_a_restart()
    {
        await using var host = await Host.StartAsync();
        var before = await host.GetAsync(ContractEndpoints.ContractsPath);
        Assert.Null(RegionIn(before));

        await host.CommandOkAsync("schema.add-field", AddRegion());

        var added = await host.GetAsync(ContractEndpoints.ContractsPath);
        Assert.Equal("Piirkond", Str(Obj(RegionIn(added)!["labels"])["et"]));
        Assert.NotEqual(Str(before["version"]), Str(added["version"]));

        await using (var mcp = await McpTestClient.ConnectAsync(host.App))
        {
            var tool = (await mcp.ListToolsAsync()).Single(t => t.Name == "customer_create");
            var custom = Obj(Obj(Obj(JsonSerializer.SerializeToNode(tool.InputSchema))["properties"])["custom"]);
            Assert.True(Obj(custom["properties"]).ContainsKey("region"), "MCP tools/list must show the new field.");
        }

        var openApi = await host.GetAsync(ContractEndpoints.CompanyOpenApiPath);
        var schema = Obj(Obj(Obj(openApi["components"])["schemas"])["customer.create"]);
        Assert.True(Obj(Obj(Obj(schema["properties"])["custom"])["properties"]).ContainsKey("region"));
        var publicDoc = await host.GetAsync(ContractEndpoints.OpenApiPath);
        Assert.DoesNotContain("Piirkond", publicDoc.ToJsonString(), StringComparison.Ordinal);

        await host.CommandOkAsync("schema.update-field", new JsonObject { ["commandId"] = Guid.NewGuid(), ["entity"] = "customer", ["name"] = "region", ["labels"] = new JsonObject { ["en"] = "Area", ["et"] = "Ala" } });
        var changed = await host.GetAsync(ContractEndpoints.ContractsPath);
        Assert.Equal("Ala", Str(Obj(RegionIn(changed)!["labels"])["et"]));
        Assert.NotEqual(Str(added["version"]), Str(changed["version"]));

        await host.CommandOkAsync("schema.remove-field", new JsonObject { ["commandId"] = Guid.NewGuid(), ["entity"] = "customer", ["name"] = "region" });
        var removed = await host.GetAsync(ContractEndpoints.ContractsPath);
        Assert.Null(RegionIn(removed));
        await using (var mcp = await McpTestClient.ConnectAsync(host.App))
        {
            var tool = (await mcp.ListToolsAsync()).Single(t => t.Name == "customer_create");

            // Amended by docs/specs/invoice-logo-and-address.md increment A (#503): customer.create has a member region of its
            // own, so only the slot is searched, where the field was found above.
            var custom = Obj(Obj(Obj(JsonSerializer.SerializeToNode(tool.InputSchema))["properties"])["custom"]);
            Assert.DoesNotContain("region", custom.ToJsonString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task CF53_another_company_does_not_see_the_field()
    {
        await using var host = await Host.StartAsync();

        await host.CommandOkAsync("schema.add-field", AddRegion());

        Assert.NotNull(RegionIn(await host.GetAsync(ContractEndpoints.ContractsPath)));
        Assert.Null(RegionIn(await host.GetAsync(ContractEndpoints.ContractsPath, CompanyB)));
    }

    [Fact]
    public async Task CF54_refusals_name_the_custom_field_and_an_agent_cannot_change_fields()
    {
        await using var host = await Host.StartAsync();
        await host.CommandOkAsync("schema.add-field", AddRegion());

        var refused = await host.CommandAsync("customer.create", CreateCustomer(new JsonObject { ["region"] = "west", ["colour"] = "red" }));
        var errors = Arr(refused["errors"]).Select(Obj).Select(e => (Str(e["code"]), Str(e["field"]))).ToArray();
        Assert.Contains((CustomFieldErrorCodes.UnknownOption, "custom.region"), errors);
        Assert.Contains((CustomFieldErrorCodes.UnknownField, "custom.colour"), errors);

        await host.CommandOkAsync("customer.create", CreateCustomer(new JsonObject { ["region"] = "north" }));

        await using var mcp = await McpTestClient.ConnectAsync(host.App);
        var result = McpTestClient.Result(await mcp.CallAsync("schema_add_field", Payloads.Because(AddRegion())));
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == CustomFieldErrorCodes.NeedsPerson);
    }

    /// <summary>A caller whose company is the <c>X-Test-Company</c> header (else the development company): a person on REST, an agent for that person on MCP.</summary>
    private sealed class HeaderCompanyCaller : ICallerContext
    {
        public const string Header = "X-Test-Company";

        private static readonly HashSet<string> NoScopes = new(StringComparer.Ordinal);

        public ValueTask<Caller?> ResolveAsync(HttpContext http, ApiSurface surface, CancellationToken cancellationToken)
        {
            var company = Guid.TryParse(http.Request.Headers[Header].ToString(), out var id) ? new CompanyId(id) : DevelopmentCallerContext.Company;
            var person = new Actor(DevelopmentCallerContext.PersonId, ActorKind.Person);
            var caller = surface == ApiSurface.Mcp
                ? new Caller(new CommandContext(DevelopmentCallerContext.Tenant, company, new Actor(DevelopmentCallerContext.AgentId, ActorKind.Agent), OnBehalfOf: person), NoScopes, DevelopmentCallerContext.PersonId)
                : new Caller(new CommandContext(DevelopmentCallerContext.Tenant, company, person), NoScopes);
            return ValueTask.FromResult<Caller?>(caller);
        }
    }

    private sealed class Host : IAsyncDisposable
    {
        private readonly HttpClient _client;

        private Host(WebApplication app)
        {
            App = app;
            _client = app.GetTestClient();
        }

        public WebApplication App { get; }

        public static async Task<Host> StartAsync()
        {
            var modules = global::NewDay.Server.Distribution.Modules().ToArray();
            var kernel = new InMemoryKernel(modules);
            var seed = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));
            var result = kernel.Execute(seed, EstonianDemoCompany.Plan(DevelopmentCallerContext.Company.Value, 2026));
            Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));

            var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IKernel>(kernel);
            builder.Services.AddSingleton<ICallerContext, HeaderCompanyCaller>();
            var app = builder.Build();
            app.MapNewDay();
            await app.StartAsync(Ct);
            return new Host(app);
        }

        public async Task<JsonObject> CommandAsync(string name, JsonObject body)
        {
            using var response = await PostAsync(_client, "/commands/" + name, body);
            return Obj(JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct)));
        }

        public async Task<JsonObject> CommandOkAsync(string name, JsonObject body)
        {
            using var response = await PostAsync(_client, "/commands/" + name, body);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"POST /commands/{name} must answer 200; got {(int)response.StatusCode}: {text}");
            var result = Obj(JsonNode.Parse(text));
            Assert.True(result["succeeded"]?.GetValue<bool>() == true, $"{name} must be accepted; got {text}");
            return result;
        }

        public async Task<JsonObject> GetAsync(string path, Guid? company = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (company is { } id)
            {
                request.Headers.Add(HeaderCompanyCaller.Header, id.ToString("D"));
            }

            using var response = await _client.SendAsync(request, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} must answer 200; got {(int)response.StatusCode}: {text}");
            return Obj(JsonNode.Parse(text));
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await App.DisposeAsync();
        }
    }
}
