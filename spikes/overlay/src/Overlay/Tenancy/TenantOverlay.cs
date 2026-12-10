using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Overlay.Contracts;
using Overlay.Fields;

namespace Overlay.Tenancy;

/// <summary>
/// A tenant's custom fields at one schema version, compiled. Immutable apart from the lazily
/// filled cache of merged command schemas. One instance per tenant and version.
/// </summary>
public sealed class TenantOverlay
{
    private readonly Dictionary<string, EntityFields> _entities;
    private readonly ConcurrentDictionary<Type, byte[]> _merged = new();

    public string Tenant { get; }
    public long Version { get; }
    public IReadOnlyCollection<FieldDefinition> Definitions { get; }

    /// <summary>The id of the schema change this overlay reflects (unique per change, unlike <see cref="Version"/> across a restore).</summary>
    public Guid ChangeId { get; }

    public TenantOverlay(string tenant, long version, IEnumerable<FieldDefinition> latestVersions, Guid changeId = default)
    {
        Tenant = tenant;
        Version = version;
        ChangeId = changeId;
        Definitions = latestVersions.ToList();
        _entities = Entities.All.ToDictionary(e => e, e => new EntityFields(e, Definitions), StringComparer.Ordinal);
    }

    public static TenantOverlay Empty(string tenant) => new(tenant, 0, []);

    public EntityFields Entity(string entity) => _entities[entity];

    /// <summary>
    /// The merged schema of a command for this tenant as UTF-8 JSON: built on first use, then
    /// cached with the overlay (so it is dropped with it). Kept as bytes, not as a JsonNode tree:
    /// several times smaller, and it is what REST and MCP send anyway.
    /// </summary>
    public byte[] CommandSchemaUtf8(Type commandType) =>
        _merged.GetOrAdd(commandType, static (t, self) =>
            JsonSerializer.SerializeToUtf8Bytes(SchemaMerger.Merge(StaticSchemas.For(t), self)), this);

    /// <summary>The merged schema as a new JsonObject the caller owns.</summary>
    public JsonObject CommandSchema(Type commandType) => JsonNode.Parse(CommandSchemaUtf8(commandType))!.AsObject();

    /// <summary>Number of merged command schemas built so far (for tests and measurements).</summary>
    public int MergedCount => _merged.Count;
}

/// <summary>Merges a tenant overlay into a static command schema.</summary>
public static class SchemaMerger
{
    public const string SchemaVersionKeyword = "x-schema-version";

    public static JsonObject Merge(JsonObject staticSchema, TenantOverlay overlay)
    {
        var merged = (JsonObject)Replace(staticSchema, overlay);
        merged[SchemaVersionKeyword] = overlay.Version;
        return merged;
    }

    // Copies the static tree, swapping every custom-field slot for the tenant's object schema.
    private static JsonNode Replace(JsonNode node, TenantOverlay overlay)
    {
        switch (node)
        {
            case JsonObject o when o[StaticSchemas.CustomSlotKeyword] is JsonValue v && v.TryGetValue(out string? entity):
                return overlay.Entity(entity!).CreateSchema();
            case JsonObject o:
                {
                    var copy = new JsonObject();
                    foreach (var (k, child) in o) copy[k] = child is null ? null : Replace(child, overlay);
                    RequireSlotsWithRequiredFields(o, copy, overlay);
                    return copy;
                }
            case JsonArray a:
                return new JsonArray(a.Select(child => child is null ? null : Replace(child, overlay)).ToArray());
            default:
                return node.DeepClone();
        }
    }

    // A slot whose entity has a required field without a default must be present: add it to the
    // parent object's required list, so the schema refuses a missing custom object as the validator does.
    private static void RequireSlotsWithRequiredFields(JsonObject original, JsonObject copy, TenantOverlay overlay)
    {
        if (original["properties"] is not JsonObject props) return;
        foreach (var (name, prop) in props)
        {
            if (prop is not JsonObject p || p[StaticSchemas.CustomSlotKeyword] is not JsonValue v
                || !v.TryGetValue(out string? entity) || !overlay.Entity(entity!).RequiresInput) continue;
            if (copy["required"] is not JsonArray required)
            {
                required = [];
                copy["required"] = required;
            }
            if (!required.Any(r => r?.GetValue<string>() == name)) required.Add(name);
        }
    }
}
