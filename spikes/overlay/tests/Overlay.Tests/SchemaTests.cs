using System.Text.Json;
using System.Text.Json.Nodes;
using Overlay.Contracts;
using Overlay.Fields;
using Overlay.Tenancy;

namespace Overlay.Tests;

public class StaticSchemaTests
{
    private static JsonObject Props(JsonObject schema) => schema["properties"]!.AsObject();

    private static string[] Required(JsonObject schema) =>
        schema["required"]?.AsArray().Select(n => n!.GetValue<string>()).ToArray() ?? [];

    [Fact]
    public void Constructor_parameters_without_defaults_are_required_and_nullable_ones_allow_null()
    {
        var s = StaticSchemas.For(typeof(CreateCustomer));
        Assert.Equal(["customerNo", "name", "vatNo", "currency"], Required(s));
        Assert.Equal("string", Props(s)["customerNo"]!["type"]!.GetValue<string>());
        Assert.Equal(["string", "null"], Props(s)["vatNo"]!["type"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.False(s["additionalProperties"]!.GetValue<bool>());
        Assert.Equal("customer.create", s["title"]!.GetValue<string>());
    }

    [Fact]
    public void Custom_slot_is_an_empty_closed_object_marked_with_its_entity()
    {
        var s = StaticSchemas.For(typeof(PostSalesInvoice));
        var custom = Props(s)["custom"]!.AsObject();
        Assert.Equal("sales-invoice", custom[StaticSchemas.CustomSlotKeyword]!.GetValue<string>());
        Assert.Empty(custom["properties"]!.AsObject());
        Assert.False(custom["additionalProperties"]!.GetValue<bool>());
        Assert.DoesNotContain("custom", Required(s));

        var line = Props(s)["lines"]!["items"]!.AsObject();
        Assert.Equal("sales-invoice-line", Props(line)["custom"]![StaticSchemas.CustomSlotKeyword]!.GetValue<string>());
    }

    [Fact]
    public void Money_is_a_number_and_dates_are_iso_strings_and_enums_use_kebab_names()
    {
        var s = StaticSchemas.For(typeof(PostSalesInvoice));
        var line = Props(Props(s)["lines"]!["items"]!.AsObject());
        Assert.Equal("number", line["unitPrice"]!["type"]!.GetValue<string>());
        Assert.Equal("date", Props(s)["postingDate"]!["format"]!.GetValue<string>());

        var add = StaticSchemas.For(typeof(AddField));
        var types = Props(add)["type"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>());
        Assert.Equal(["text", "number", "money", "date", "yes-no", "option", "link"], types);
    }

    [Fact]
    public void The_deserializer_enforces_what_the_static_schema_says()
    {
        // Unknown members and missing required members are refused, as in the schema.
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CreateCustomer>(
            """{"customerNo":"C1","name":"A","vatNo":null,"currency":"EUR","colour":"red"}""", StaticSchemas.Json));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CreateCustomer>(
            """{"customerNo":"C1","vatNo":null,"currency":"EUR"}""", StaticSchemas.Json));
        var ok = JsonSerializer.Deserialize<CreateCustomer>(
            """{"customerNo":"C1","name":"A","vatNo":null,"currency":"EUR","custom":{"region":"north"}}""", StaticSchemas.Json)!;
        Assert.Equal("north", ok.Custom!["region"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(typeof(CreateCustomer))]
    [InlineData(typeof(PostSalesInvoice))]
    [InlineData(typeof(AddField))]
    public void Static_schema_snapshot(Type command) =>
        Snapshot.Match($"static.{command.Name}", StaticSchemas.For(command));
}

public class MergedSchemaTests
{
    [Fact]
    public void Merged_schema_snapshot_for_the_sample_tenant()
    {
        var overlay = Samples.Overlay();
        Snapshot.Match("merged.PostSalesInvoice", overlay.CommandSchema(typeof(PostSalesInvoice)));
        Snapshot.Match("merged.CreateCustomer", overlay.CommandSchema(typeof(CreateCustomer)));
    }

    [Fact]
    public void Merge_fills_every_slot_and_leaves_the_static_schema_untouched()
    {
        var before = StaticSchemas.For(typeof(PostSalesInvoice)).ToJsonString();
        var merged = Samples.Overlay().CommandSchema(typeof(PostSalesInvoice));

        Assert.Equal(before, StaticSchemas.For(typeof(PostSalesInvoice)).ToJsonString());
        var header = merged["properties"]!["custom"]!["properties"]!.AsObject();
        var line = merged["properties"]!["lines"]!["items"]!["properties"]!["custom"]!["properties"]!.AsObject();
        Assert.Equal(6, header.Count);
        Assert.Equal(6, line.Count);
        Assert.Equal(20, merged["x-schema-version"]!.GetValue<long>());
        // Placement orders the fields: section, then order.
        Assert.Equal(["warranty_months", "serial_no", "batch_item", "gift", "color", "measured_weight"], line.Select(p => p.Key));
    }

    [Fact]
    public void Required_custom_fields_without_a_default_are_required_in_the_input_and_defaulted_ones_are_not()
    {
        var schema = Samples.Overlay().CommandSchema(typeof(CreateCustomer));
        var custom = schema["properties"]!["custom"]!.AsObject();
        Assert.Equal(["industry_code"], custom["required"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(14, custom["properties"]!["payment_days"]!["default"]!.GetValue<int>());
        // So the custom object itself must be there, and cannot be null.
        Assert.Contains("custom", schema["required"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal("object", custom["type"]!.GetValue<string>());

        // An entity with no required input keeps custom optional and nullable.
        var invoice = Samples.Overlay().CommandSchema(typeof(PostSalesInvoice));
        Assert.DoesNotContain("custom", invoice["required"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(JsonValueKind.Array, invoice["properties"]!["custom"]!["type"]!.GetValueKind());
    }

    [Fact]
    public void Merged_schemas_are_cached_per_overlay()
    {
        var overlay = Samples.Overlay();
        Assert.Same(overlay.CommandSchemaUtf8(typeof(CreateCustomer)), overlay.CommandSchemaUtf8(typeof(CreateCustomer)));
        // Callers get their own copy: changing it cannot corrupt the cached contract.
        var mine = overlay.CommandSchema(typeof(CreateCustomer));
        mine["properties"]!["custom"]!["properties"]!.AsObject().Remove("region");
        Assert.NotNull(overlay.CommandSchema(typeof(CreateCustomer))["properties"]!["custom"]!["properties"]!["region"]);
        Assert.Equal(1, overlay.MergedCount);
    }

    [Fact]
    public void Two_tenants_get_different_schemas_from_the_same_static_contract()
    {
        var a = Samples.Overlay("a");
        var b = new TenantOverlay("b", 1, Samples.Definitions([new AddField(Entities.Customer, "shoe_size", new("Kinganumber", "Shoe size"), FieldType.Number)]));
        var ca = a.CommandSchema(typeof(CreateCustomer))["properties"]!["custom"]!["properties"]!.AsObject();
        var cb = b.CommandSchema(typeof(CreateCustomer))["properties"]!["custom"]!["properties"]!.AsObject();
        Assert.True(ca.ContainsKey("region"));
        Assert.False(ca.ContainsKey("shoe_size"));
        Assert.Equal(["shoe_size"], cb.Select(p => p.Key));
    }
}

public class ContractEmitterTests
{
    [Fact]
    public void Mcp_tool_snapshot() =>
        Snapshot.Match("mcp.sales_post_invoice", McpTools.Tool(typeof(PostSalesInvoice), Samples.Overlay()));

    [Fact]
    public void OpenApi_snapshot() =>
        Snapshot.Match("openapi.fragment", OpenApi.Document(Samples.Overlay(), [typeof(CreateCustomer), typeof(PostSalesInvoice)]));

    [Fact]
    public void Tool_input_schemas_carry_the_custom_fields_and_only_provider_safe_keywords()
    {
        var tools = McpTools.ToolsList(Samples.Overlay(), StaticSchemas.CommandTypes)["tools"]!.AsArray();
        foreach (var tool in tools)
        {
            Assert.Matches("^[a-z0-9_]{1,64}$", tool!["name"]!.GetValue<string>());
            var schema = tool["inputSchema"]!.AsObject();
            Assert.Equal("object", schema["type"]!.GetValue<string>());
            AssertOnlyAllowed(schema);
        }
        var invoice = tools.Single(t => t!["name"]!.GetValue<string>() == "sales_post_invoice")!["inputSchema"]!;
        var color = invoice["properties"]!["lines"]!["items"]!["properties"]!["custom"]!["properties"]!["color"]!;
        Assert.Equal(["red", "green", "blue"], color["enum"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal("Colour (et: Värv)", color["description"]!.GetValue<string>());
    }

    // Written down independently of McpTools.AllowedKeywords: the JSON Schema keywords the
    // Anthropic, OpenAI (non-strict) and Azure OpenAI tool APIs document. multipleOf is left out
    // on purpose (double-based validators refuse valid amounts).
    private static readonly HashSet<string> ProviderKeywords =
    [
        "type", "properties", "required", "additionalProperties", "items", "enum", "title", "description",
        "format", "pattern", "minimum", "maximum", "minLength", "maxLength", "default",
    ];

    private static readonly HashSet<string> JsonTypes = ["object", "array", "string", "number", "integer", "boolean", "null"];

    private static void AssertOnlyAllowed(JsonObject schema)
    {
        foreach (var (key, value) in schema)
        {
            Assert.True(ProviderKeywords.Contains(key), $"keyword {key} is not provider-safe");
            switch (key)
            {
                case "properties":
                    foreach (var (_, p) in value!.AsObject()) AssertOnlyAllowed(p!.AsObject());
                    break;
                case "items" when value is JsonObject o:
                    AssertOnlyAllowed(o);
                    break;
                case "type":
                    var types = value is JsonArray a ? a.Select(t => t!.GetValue<string>()).ToArray() : [value!.GetValue<string>()];
                    Assert.All(types, t => Assert.Contains(t, JsonTypes));
                    break;
                case "additionalProperties":
                    Assert.Equal(JsonValueKind.False, value!.GetValueKind());
                    break;
            }
        }
    }

    [Fact]
    public void Tool_schemas_leave_precision_to_the_kernel()
    {
        var tool = McpTools.Tool(typeof(CreateCustomer), Samples.Overlay());
        var credit = tool["inputSchema"]!["properties"]!["custom"]!["properties"]!["credit_limit"]!.AsObject();
        Assert.False(credit.ContainsKey("multipleOf"));
        // The full contract keeps it, plus x-scale for clients that cannot do exact decimal arithmetic.
        var full = Samples.Overlay().CommandSchema(typeof(CreateCustomer))["properties"]!["custom"]!["properties"]!["credit_limit"]!;
        Assert.Equal(0.01m, full["multipleOf"]!.GetValue<decimal>());
        Assert.Equal(2, full["x-scale"]!.GetValue<int>());
    }

    [Fact]
    public void OpenApi_references_every_command_and_carries_the_tenant_schema_version()
    {
        var doc = OpenApi.Document(Samples.Overlay(), [typeof(CreateCustomer), typeof(PostSalesInvoice)]);
        Assert.Equal("3.1.0", doc["openapi"]!.GetValue<string>());
        Assert.Equal("20", doc["info"]!["version"]!.GetValue<string>());
        Assert.NotNull(doc["paths"]!["/commands/sales.post-invoice"]);
        var schemas = doc["components"]!["schemas"]!.AsObject();
        Assert.True(schemas["CreateCustomer"]!["properties"]!["custom"]!["properties"]!.AsObject().ContainsKey("region"));
        Assert.Equal(["code", "field", "rule"], schemas["CommandError"]!["required"]!.AsArray().Select(n => n!.GetValue<string>()));
    }
}
