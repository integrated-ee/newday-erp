using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using Overlay.Fields;

namespace Overlay.Contracts;

/// <summary>
/// The static half of the contract: JSON Schemas generated from the C# command records with the
/// .NET 10 <see cref="JsonSchemaExporter"/> (no third-party library). Generated once per process.
/// </summary>
public static class StaticSchemas
{
    /// <summary>Marks a custom-field slot in a schema; the merger replaces the node it sits on.</summary>
    public const string CustomSlotKeyword = "x-custom-fields";

    /// <summary>
    /// The one serializer configuration for commands. The schema is exported from these same
    /// options, so what the deserializer accepts and what the schema says cannot drift.
    /// </summary>
    public static JsonSerializerOptions Json { get; } = CreateOptions();

    public static IReadOnlyList<Type> CommandTypes { get; } =
    [
        typeof(CreateCustomer), typeof(CreateItem), typeof(PostSalesInvoice),
        typeof(AddField), typeof(ChangeField), typeof(RemoveField), typeof(RestoreField),
    ];

    private static readonly FrozenDictionary<Type, JsonObject> Schemas =
        CommandTypes.ToFrozenDictionary(t => t, Generate);

    /// <summary>The static schema of a command. Shared instance: never mutate it, clone first.</summary>
    public static JsonObject For(Type commandType) => Schemas[commandType];

    public static CommandAttribute Command(Type commandType) =>
        commandType.GetCustomAttribute<CommandAttribute>()
        ?? throw new ArgumentException($"{commandType.Name} is not a command", nameof(commandType));

    /// <summary>
    /// Reads a command from JSON, the way REST and MCP would. AllowDuplicateProperties covers the
    /// record's own members, but a duplicate key inside a <see cref="JsonObject"/> slot surfaces as
    /// an <see cref="ArgumentException"/> from JsonObject; it is turned into the same JsonException.
    /// </summary>
    public static T Deserialize<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Json) ?? throw new JsonException("null command");
        }
        catch (ArgumentException e)
        {
            throw new JsonException("duplicate property in a custom object", e);
        }
    }

    /// <summary>Exports a schema for any type with the command options (used for error records too).</summary>
    public static JsonObject Generate(Type type)
    {
        var node = Json.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = Transform,
        });
        return node as JsonObject ?? throw new InvalidOperationException($"Schema for {type.Name} is not an object");
    }

    private static JsonNode Transform(JsonSchemaExporterContext ctx, JsonNode schema)
    {
        var slot = ctx.PropertyInfo?.AttributeProvider?
            .GetCustomAttributes(typeof(CustomFieldsAttribute), inherit: false)
            .OfType<CustomFieldsAttribute>()
            .FirstOrDefault();
        if (slot is not null)
        {
            // No tenant fields: only an empty object is valid. Absent or null means "no values".
            return new JsonObject
            {
                ["type"] = new JsonArray("object", "null"),
                ["properties"] = new JsonObject(),
                ["additionalProperties"] = false,
                [CustomSlotKeyword] = slot.Entity,
            };
        }

        if (ctx.PropertyInfo is null && ctx.Path.IsEmpty && schema is JsonObject root
            && ctx.TypeInfo.Type.GetCustomAttribute<CommandAttribute>() is { } command)
        {
            root["title"] = command.Name;
            root["description"] = command.Description;
        }
        return schema;
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = null,
            NumberHandling = JsonNumberHandling.Strict,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties = false,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower, allowIntegerValues: false) },
        };
        options.TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver();
        options.MakeReadOnly();
        return options;
    }
}
