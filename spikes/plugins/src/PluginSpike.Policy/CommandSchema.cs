using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;

namespace PluginSpike.Policy;

public enum FieldKind
{
    Text,
    Number,
    WholeNumber,
    Boolean,
    Array,
}

/// <summary>One leaf of a command schema, addressed by its dotted path, e.g. <c>payload.amount</c>.</summary>
public sealed record SchemaField(string Path, FieldKind Kind, bool Nullable, IReadOnlyList<string>? EnumValues);

/// <summary>
/// The JSON Schema generated from a command envelope record, flattened to its leaf fields.
/// Both condition languages are checked against this, never against the C# type directly.
/// </summary>
public sealed class CommandSchema
{
    private CommandSchema(string commandType, JsonNode schema, IReadOnlyDictionary<string, SchemaField> fields)
    {
        CommandType = commandType;
        Schema = schema;
        Fields = fields;
    }

    public string CommandType { get; }
    public JsonNode Schema { get; }
    public IReadOnlyDictionary<string, SchemaField> Fields { get; }

    public static CommandSchema For(string commandType) => For(commandType, CommandTypes.Envelopes[commandType]);

    /// <summary>The schema of any envelope record, for command types outside <see cref="CommandTypes.Envelopes"/>.</summary>
    public static CommandSchema For(string commandType, Type type)
    {
        var schema = JsonSchemaExporter.GetJsonSchemaAsNode(
            ContractJson.Options, type, new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = true });
        var fields = new Dictionary<string, SchemaField>(StringComparer.Ordinal);
        Walk(schema, schema, "", fields);
        return new CommandSchema(commandType, schema, fields);
    }

    private static void Walk(JsonNode root, JsonNode node, string path, Dictionary<string, SchemaField> fields)
    {
        node = Resolve(root, node);
        var (types, nullable) = TypesOf(node);

        if (types.Contains("object") && node["properties"] is JsonObject props)
        {
            foreach (var (name, child) in props)
            {
                Walk(root, child!, path.Length == 0 ? name : $"{path}.{name}", fields);
            }

            return;
        }

        var enumValues = node["enum"] is JsonArray e
            ? e.Where(v => v is not null).Select(v => v!.GetValue<string>()).ToList()
            : null;
        if (enumValues is not null && node["enum"]!.AsArray().Any(v => v is null))
        {
            nullable = true;
        }

        FieldKind kind = types switch
        {
            _ when enumValues is not null || types.Contains("string") => FieldKind.Text,
            _ when types.Contains("integer") => FieldKind.WholeNumber,
            _ when types.Contains("number") => FieldKind.Number,
            _ when types.Contains("boolean") => FieldKind.Boolean,
            _ when types.Contains("array") => FieldKind.Array,
            _ => throw new NotSupportedException($"Schema at '{path}' has no supported type: {node.ToJsonString()}"),
        };
        fields[path] = new SchemaField(path, kind, nullable, enumValues);
    }

    private static (HashSet<string> Types, bool Nullable) TypesOf(JsonNode node)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        switch (node["type"])
        {
            case JsonValue v:
                set.Add(v.GetValue<string>());
                break;
            case JsonArray a:
                foreach (var t in a)
                {
                    set.Add(t!.GetValue<string>());
                }

                break;
        }

        var nullable = set.Remove("null");
        return (set, nullable);
    }

    /// <summary>The exporter emits <c>$ref</c> pointers for repeated types; resolve them against the root.</summary>
    private static JsonNode Resolve(JsonNode root, JsonNode node)
    {
        if (node["$ref"] is not JsonValue r)
        {
            return node;
        }

        var target = root;
        foreach (var segment in r.GetValue<string>().TrimStart('#').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            target = target[segment] ?? throw new InvalidOperationException($"Unresolvable $ref {r}");
        }

        return target;
    }

    /// <summary>
    /// Flattens a command instance to path → CLR value for CEL. Numbers become <c>double</c>
    /// (CEL has no decimal type), integers <c>long</c>, nulls <c>null</c>.
    /// </summary>
    public Dictionary<string, object?> Flatten(JsonNode envelope)
    {
        var values = new Dictionary<string, object?>(Fields.Count, StringComparer.Ordinal);
        foreach (var field in Fields.Values)
        {
            JsonNode? node = envelope;
            foreach (var segment in field.Path.Split('.'))
            {
                node = node?[segment];
            }

            values[field.Path] = node switch
            {
                null => null,
                JsonValue v when field.Kind == FieldKind.Text => v.GetValue<string>(),
                JsonValue v when field.Kind == FieldKind.Number => v.GetValue<double>(),
                JsonValue v when field.Kind == FieldKind.WholeNumber => v.GetValue<long>(),
                JsonValue v when field.Kind == FieldKind.Boolean => v.GetValue<bool>(),
                JsonArray a => a.Select(x => (object?)x?.ToJsonString()).ToList(),
                _ => throw new InvalidOperationException($"Value at '{field.Path}' does not match the schema"),
            };
        }

        return values;
    }

    public static JsonNode ToJson<T>(CommandEnvelope<T> envelope) =>
        JsonSerializer.SerializeToNode(envelope, ContractJson.Options)!;

    public override string ToString() =>
        string.Join(", ", Fields.Values.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Path}:{f.Kind}{(f.Nullable ? "?" : "")}")));
}
