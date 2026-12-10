using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>A small enum for the nullable-enum contract: on the wire "first" and "second-one".</summary>
public enum NullableEnumKind
{
    /// <summary>The first member.</summary>
    First,

    /// <summary>The second member; kebab case on the wire.</summary>
    SecondOne,
}

/// <summary>One nullable and one non-nullable enum member, nothing else.</summary>
[ContractName("nenum.set")]
public sealed record SetNullableKind(Guid CommandId, NullableEnumKind Other, NullableEnumKind? Kind = null) : Command(CommandId);

/// <summary>A module that exists only to generate the <c>nenum.set</c> contract.</summary>
public sealed class NullableEnumModule : IModule
{
    public string Name => "nenum";

    public void Register(IModuleBuilder builder) => builder.Handle<SetNullableKind>((_, _) => Decision.None);
}

/// <summary>
/// A nullable string enum must say it accepts null. System.Text.Json's exporter writes such a member
/// as an "enum" list containing null but without a "type"; providers and form builders that read
/// "type" would then treat the member as required text. So the schema carries ["string","null"],
/// in the full command schema and in the MCP tool schema alike, while the UI field lists only the
/// real options and marks the field nullable.
/// </summary>
public sealed class NullableEnumSchemaTests
{
    private static CommandContract Contract() =>
        ContractSet.Generate(ModuleCatalog.Build([new NullableEnumModule()])).FindCommand("nenum.set")
        ?? throw new InvalidOperationException("No contract nenum.set.");

    private static JsonObject Property(JsonNode? schema, string name) => Obj(Obj(Obj(schema)["properties"])[name]);

    private static string[] SortedTypes(JsonNode? type) => [.. Types(type).Order(StringComparer.Ordinal)];

    [Fact]
    public void A_nullable_enum_field_is_marked_nullable_and_offers_only_the_real_members()
    {
        var kind = Assert.Single(Contract().Fields, f => f.Path == "kind");

        Assert.Equal("enum", kind.Kind);
        Assert.True(kind.Nullable);
        Assert.Equal(new[] { "first", "second-one" }, kind.Options);
    }

    [Fact]
    public void A_non_nullable_enum_field_is_not_nullable()
    {
        var other = Assert.Single(Contract().Fields, f => f.Path == "other");

        Assert.Equal("enum", other.Kind);
        Assert.False(other.Nullable);
        Assert.Equal(new[] { "first", "second-one" }, other.Options);
    }

    [Fact]
    public void The_command_schema_types_a_nullable_enum_as_string_or_null()
    {
        var kind = Property(Contract().Schema(), "kind");

        Assert.Equal(new[] { "null", "string" }, SortedTypes(kind["type"]));
    }

    [Fact]
    public void The_mcp_tool_schema_types_a_nullable_enum_as_string_or_null()
    {
        var contract = Contract();
        var tool = Assert.Single(
            Arr(ContractSet.Generate(ModuleCatalog.Build([new NullableEnumModule()])).ToMcpTools()["tools"]).Select(Obj),
            t => Str(t["name"]) == contract.ToolName);

        Assert.Equal(new[] { "null", "string" }, SortedTypes(Property(contract.ToolInputSchema(), "kind")["type"]));
        Assert.Equal(new[] { "null", "string" }, SortedTypes(Property(tool["inputSchema"], "kind")["type"]));
    }

    [Fact]
    public void A_non_nullable_enum_admits_no_null_in_either_schema()
    {
        var contract = Contract();

        foreach (var schema in new JsonNode?[] { contract.Schema(), contract.ToolInputSchema() })
        {
            var other = Property(schema, "other");
            Assert.DoesNotContain("null", Types(other["type"]));
            Assert.DoesNotContain(Arr(other["enum"]), v => v is null);
            Assert.Equal(new[] { "first", "second-one" }, Strings(other["enum"]));
        }
    }
}
