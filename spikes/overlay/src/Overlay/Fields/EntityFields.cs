using System.Text.Json.Nodes;
using Overlay.Contracts;

namespace Overlay.Fields;

/// <summary>
/// A tenant's custom fields for one entity at one schema version: the object schema that goes
/// into the command schemas, and the validator for the <c>custom</c> object. Pure and immutable.
/// </summary>
public sealed class EntityFields
{
    private readonly Dictionary<string, CompiledField> _active;
    private readonly HashSet<string> _hidden;
    private readonly CompiledField[] _requiredOrDefaulted;

    public string Entity { get; }
    public IReadOnlyList<CompiledField> Active { get; }
    public IReadOnlyCollection<string> Hidden => _hidden;

    /// <summary>Builds the <c>custom</c> object schema (a new instance each call).</summary>
    public JsonObject CreateSchema() => BuildSchema();

    public EntityFields(string entity, IEnumerable<FieldDefinition> latestVersions)
    {
        Entity = entity;
        var defs = latestVersions.Where(d => d.Entity == entity).ToList();
        Active = defs.Where(d => !d.Hidden)
            .OrderBy(d => d.Placement.Section, StringComparer.Ordinal)
            .ThenBy(d => d.Placement.Order)
            .ThenBy(d => d.Name, StringComparer.Ordinal)
            .Select(d => new CompiledField(d))
            .ToArray();
        _active = Active.ToDictionary(f => f.Name, StringComparer.Ordinal);
        _hidden = defs.Where(d => d.Hidden).Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        _requiredOrDefaulted = Active.Where(f => f.Definition.Default is not null || f.Definition.Constraints.Required).ToArray();
        RequiresInput = Active.Any(RequiredInput);
    }

    // Required in the input only when there is no default: the defaulter fills the rest.
    private static bool RequiredInput(CompiledField f) => f.Definition.Constraints.Required && f.Definition.Default is null;

    /// <summary>True when a command must carry a <c>custom</c> object for this entity (a required field without a default).</summary>
    public bool RequiresInput { get; }

    public bool TryGetField(string name, out CompiledField field) => _active.TryGetValue(name, out field!);

    /// <summary>
    /// Validates a <c>custom</c> object and applies defaults. Returns the object to store: the
    /// same instance when nothing was defaulted, a new one otherwise. Errors go to <paramref name="errors"/>.
    /// </summary>
    public JsonObject? Validate(JsonObject? custom, string path, List<CommandError> errors)
    {
        if (custom is not null)
        {
            foreach (var (name, value) in custom)
            {
                if (_active.TryGetValue(name, out var field))
                {
                    if (field.Check(value) is { } e)
                        errors.Add(new CommandError(e.Code, $"{path}.{name}", e.Rule, SuggestionFor(e.Code)));
                }
                else if (_hidden.Contains(name))
                {
                    errors.Add(new CommandError("custom.field-hidden", $"{path}.{name}",
                        $"field '{name}' on {Entity} has been removed", "schema.restore-field"));
                }
                else
                {
                    errors.Add(new CommandError("custom.unknown-field", $"{path}.{name}",
                        $"{Entity} has no custom field '{name}'", "schema.add-field"));
                }
            }
        }

        JsonObject? result = custom;
        foreach (var f in _requiredOrDefaulted)
        {
            if (custom is not null && custom.ContainsKey(f.Name)) continue;
            if (f.Definition.Default is { } d)
            {
                result = result == custom ? CloneOrNew(custom) : result;
                result![f.Name] = d.DeepClone();
            }
            else
            {
                errors.Add(new CommandError("custom.required", $"{path}.{f.Name}", "required", null));
            }
        }
        return result;
    }

    private static JsonObject CloneOrNew(JsonObject? custom) => custom?.DeepClone().AsObject() ?? new JsonObject();

    private static string? SuggestionFor(string code) => code switch
    {
        "custom.unknown-option" or "custom.too-long" or "custom.pattern" or "custom.below-minimum"
            or "custom.above-maximum" or "custom.too-many-decimals" => "schema.change-field",
        _ => null,
    };

    private JsonObject BuildSchema()
    {
        var props = new JsonObject();
        foreach (var f in Active) props[f.Name] = f.CreateSchema();
        var schema = new JsonObject
        {
            // With a required input field the object itself must be there (the merger also adds
            // the slot to the parent's required list); otherwise absent or null means "no values".
            ["type"] = RequiresInput ? "object" : new JsonArray("object", "null"),
            ["properties"] = props,
            ["additionalProperties"] = false,
        };
        var required = Active.Where(RequiredInput).Select(f => (JsonNode)f.Name).ToArray();
        if (required.Length > 0) schema["required"] = new JsonArray(required);
        schema[StaticSchemas.CustomSlotKeyword] = Entity;
        return schema;
    }
}
