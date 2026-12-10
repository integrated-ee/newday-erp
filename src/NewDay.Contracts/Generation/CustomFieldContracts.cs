using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// Merges a company's custom fields into the static <c>custom</c> slots (spec <c>docs/specs/slice-4/custom-fields.md</c>,
/// "Contract"): one typed, labelled member per active field, in placement order, with the required ones listed on full
/// slots. Pure: the same field sets give the same schemas and the same version suffix.
/// </summary>
internal static class CustomFieldContracts
{
    /// <summary>The version suffix of these field sets, or null when none has an active field (the static contracts apply).</summary>
    internal static string? VersionOf(IReadOnlyDictionary<string, CustomFieldDefinition[]> active)
    {
        if (active.Count == 0)
        {
            return null;
        }

        var text = new StringBuilder();
        foreach (var (entity, fields) in active.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            text.Append(entity).Append(' ').Append(KernelJson.Canonical(fields)).Append('\n');
        }

        return "cf." + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    /// <summary>The active fields of each entity that has any, in placement order (group <c>main</c> before <c>more</c>, then order, then name).</summary>
    internal static Dictionary<string, CustomFieldDefinition[]> Active(IReadOnlyCollection<CustomFieldSet> sets) =>
        sets
            .Where(s => s is not null)
            .GroupBy(s => s.Entity, StringComparer.Ordinal)
            .Select(g => (Entity: g.Key, Fields: g.Last().Active
                .OrderBy(f => f.Placement.Group)
                .ThenBy(f => f.Placement.Order)
                .ThenBy(f => f.Name, StringComparer.Ordinal)
                .ToArray()))
            .Where(e => e.Fields.Length > 0)
            .ToDictionary(e => e.Entity, e => e.Fields, StringComparer.Ordinal);

    /// <summary>The command's schema with the entity's fields merged into its slot, or null when it has no slot for these entities.</summary>
    internal static JsonObject? Merge(CommandContract command, IReadOnlyDictionary<string, CustomFieldDefinition[]> active)
    {
        if (CustomFieldSlot.Of(command.CommandType) is not { } slot || !active.TryGetValue(slot.Entity, out var fields))
        {
            return null;
        }

        var schema = command.Schema();
        var name = JsonNamingPolicy.CamelCase.ConvertName(slot.Property.Name);
        if (schema["properties"] is not JsonObject members || members[name] is not JsonObject custom)
        {
            return null;
        }

        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var field in fields)
        {
            var mustGive = !slot.Partial && field.Required && field.Default is null;
            properties[field.Name] = Field(field, nullable: !mustGive, partial: slot.Partial);
            if (mustGive)
            {
                required.Add(field.Name);
            }
        }

        custom["properties"] = properties;
        custom["additionalProperties"] = false;
        if (required.Count > 0)
        {
            // The slot itself must then be sent: its required fields have no default to fall back on.
            custom["required"] = required;
            custom["type"] = "object";
            custom.Remove("default");
            if (schema["required"] is not JsonArray rootRequired)
            {
                schema["required"] = rootRequired = [];
            }

            if (!rootRequired.Any(r => r?.GetValue<string>() == name))
            {
                rootRequired.Add(name);
            }
        }

        return schema;
    }

    private static JsonObject Field(CustomFieldDefinition field, bool nullable, bool partial)
    {
        static JsonNode Type(string type, bool nullable) => nullable ? new JsonArray(type, "null") : JsonValue.Create(type);

        var labels = SchemaGenerator.ToJson(field.Labels);
        var schema = new JsonObject { ["title"] = field.Labels.TryGetValue(ContractSet.DefaultLanguage, out var en) ? en : field.Name };
        switch (field.Type)
        {
            case CustomFieldType.Text:
                schema["type"] = Type("string", nullable);
                schema["maxLength"] = field.MaxLength ?? CustomFields.MaxTextLength;
                break;
            case CustomFieldType.Number or CustomFieldType.Money:
                schema["type"] = Type("number", nullable);
                if (field.Min is { } min)
                {
                    schema["minimum"] = min;
                }

                if (field.Max is { } max)
                {
                    schema["maximum"] = max;
                }

                if (field.Decimals is { } decimals)
                {
                    schema["multipleOf"] = Step(decimals);
                    schema[SchemaGenerator.Scale] = decimals;
                }

                break;
            case CustomFieldType.Date:
                schema["type"] = Type("string", nullable);
                schema["format"] = "date";
                break;
            case CustomFieldType.YesNo:
                schema["type"] = Type("boolean", nullable);
                break;
            case CustomFieldType.Option:
                schema["type"] = Type("string", nullable);
                var keys = new JsonArray((field.Options ?? []).Select(o => (JsonNode?)o.Key).ToArray());
                if (nullable)
                {
                    keys.Add(null);
                }

                schema["enum"] = keys;
                break;
            default:
                schema["type"] = Type("string", nullable);
                schema["maxLength"] = CustomFields.MaxLinkLength;
                schema[SchemaGenerator.Reference] = field.LinkTo;
                break;
        }

        if (partial)
        {
            schema[SchemaGenerator.NullClears] = true;
        }

        var placement = new JsonObject
        {
            ["type"] = TypeName(field.Type),
            ["group"] = field.Placement.Group == CustomFieldGroup.More ? "more" : "main",
            ["order"] = field.Placement.Order,
        };
        if (field.Type == CustomFieldType.Option)
        {
            var options = new JsonObject();
            foreach (var option in field.Options ?? [])
            {
                options[option.Key] = SchemaGenerator.ToJson(option.Labels);
            }

            placement["options"] = options;
        }

        schema[SchemaGenerator.CustomField] = placement;
        schema[SchemaGenerator.Labels] = labels;
        return schema;
    }

    /// <summary>The contract name of a field type: <c>text</c>, <c>number</c>, <c>money</c>, <c>date</c>, <c>yes-no</c>, <c>option</c>, <c>link</c>.</summary>
    internal static string TypeName(CustomFieldType type) => JsonNamingPolicy.KebabCaseLower.ConvertName(type.ToString());

    private static decimal Step(int decimals)
    {
        var step = 1m;
        for (var i = 0; i < decimals; i++)
        {
            step /= 10m;
        }

        return step;
    }
}
