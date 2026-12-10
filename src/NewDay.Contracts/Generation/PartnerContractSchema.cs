using System.Globalization;
using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// Generates JSON Schemas (2020-12) and read-surface UI metadata arrays from manifest-declared
/// <see cref="PartnerCommandDefinition"/>, <see cref="PartnerEventDefinition"/> and
/// <see cref="PartnerFieldDefinition"/>s (#552, design rule 5).
/// </summary>
internal static class PartnerContractSchema
{
    /// <summary>Generates the JSON Schema of a partner command (including <c>commandId</c>).</summary>
    internal static JsonObject CommandSchema(PartnerCommandDefinition command)
    {
        var properties = new JsonObject
        {
            ["commandId"] = new JsonObject
            {
                ["type"] = "string",
                ["format"] = "uuid",
                ["title"] = "Command ID",
                ["x-labels"] = new JsonObject { ["en"] = "Command ID", ["et"] = "Käsu ID" },
            },
        };
        var required = new JsonArray { "commandId" };

        foreach (var field in command.Fields)
        {
            properties[field.Name] = PropertySchema(field);
            if (field.Required && !field.Nullable)
            {
                required.Add(field.Name);
            }
        }

        var root = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["type"] = "object",
            ["title"] = command.Labels[ContractSet.DefaultLanguage],
            ["x-labels"] = SchemaGenerator.ToJson(command.Labels),
            [SchemaGenerator.Contract] = command.Name,
            [SchemaGenerator.Module] = command.Module,
            ["properties"] = properties,
            ["required"] = required,
            ["additionalProperties"] = false,
        };
        if (command.Hints.Count > 0)
        {
            if (command.Hints.TryGetValue(ContractSet.DefaultLanguage, out var enHint))
            {
                root["description"] = enHint;
            }

            root["x-hints"] = SchemaGenerator.ToJson(command.Hints);
        }

        return root;
    }

    /// <summary>Generates the JSON Schema of a partner event.</summary>
    internal static JsonObject EventSchema(PartnerEventDefinition ev)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var field in ev.Fields)
        {
            properties[field.Name] = PropertySchema(field);
            if (field.Required && !field.Nullable)
            {
                required.Add(field.Name);
            }
        }

        var root = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["type"] = "object",
            ["title"] = ev.Labels[ContractSet.DefaultLanguage],
            ["x-labels"] = SchemaGenerator.ToJson(ev.Labels),
            [SchemaGenerator.Contract] = ev.Name,
            [SchemaGenerator.Module] = ev.Module,
            ["x-schema-version"] = ev.SchemaVersion,
            ["properties"] = properties,
            ["required"] = required,
            ["additionalProperties"] = false,
        };
        if (ev.Hints.Count > 0)
        {
            if (ev.Hints.TryGetValue(ContractSet.DefaultLanguage, out var enHint))
            {
                root["description"] = enHint;
            }

            root["x-hints"] = SchemaGenerator.ToJson(ev.Hints);
        }

        return root;
    }

    /// <summary>Renders partner field definitions into the exact read-surface <c>fields</c> / <c>columns</c> array shape of <see cref="ReadMetadata"/> (#552).</summary>
    internal static JsonArray ReadFields(IReadOnlyList<PartnerFieldDefinition> fields)
    {
        var array = new JsonArray();
        foreach (var field in fields)
        {
            var labels = field.Labels is { Count: > 0 } l
                ? l
                : new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = field.Name };
            var hasReference = !string.IsNullOrWhiteSpace(field.Reference);
            var readType = hasReference
                ? "reference"
                : field.Kind switch
                {
                    "number" => field.Money ? "money" : "decimal",
                    "integer" => "integer",
                    "boolean" => "boolean",
                    "date" => "date",
                    "enum" => "enum",
                    _ => "text",
                };
            var entry = new JsonObject
            {
                ["name"] = field.Name,
                ["type"] = readType,
                ["required"] = field.Required && !field.Nullable,
                ["label"] = SchemaGenerator.ToJson(labels),
            };

            if (field.Scale is { } scale and >= 0 and <= 28)
            {
                entry["scale"] = scale;
            }

            if (field.Money && !string.IsNullOrWhiteSpace(field.CurrencyField))
            {
                entry["currencyField"] = field.CurrencyField;
            }

            if (hasReference)
            {
                entry["reference"] = new JsonObject { ["entity"] = field.Reference };
            }

            if (readType == "enum" && field.Options is { Count: > 0 } options)
            {
                entry["options"] = new JsonArray(options.Select(o => (JsonNode)new JsonObject
                {
                    ["value"] = o,
                    ["label"] = new JsonObject { ["en"] = o },
                }).ToArray());
            }

            array.Add(entry);
        }

        return array;
    }

    private static JsonObject PropertySchema(PartnerFieldDefinition field)
    {
        var schema = new JsonObject();
        var jsonType = field.Kind switch
        {
            "integer" => "integer",
            "number" => "number",
            "boolean" => "boolean",
            _ => "string",
        };
        schema["type"] = field.Nullable
            ? new JsonArray(jsonType, "null")
            : JsonValue.Create(jsonType);

        if (field.Kind == "date")
        {
            schema["format"] = "date";
        }
        else if (field.Kind == "uuid")
        {
            schema["format"] = "uuid";
        }
        else if (field.Kind == "enum" && field.Options is { Count: > 0 } options)
        {
            var arr = new JsonArray(options.Select(o => (JsonNode)o).ToArray());
            if (field.Nullable)
            {
                arr.Add((JsonNode?)null);
            }

            schema["enum"] = arr;
        }

        if (field.Scale is { } scale and >= 0 and <= 28)
        {
            var step = (decimal)Math.Pow(10, -scale);
            schema["multipleOf"] = JsonValue.Create(step);
            schema[SchemaGenerator.Scale] = scale;
        }

        if (field.Labels is { Count: > 0 } labels)
        {
            if (labels.TryGetValue(ContractSet.DefaultLanguage, out var en))
            {
                schema["title"] = en;
            }

            schema["x-labels"] = SchemaGenerator.ToJson(labels);
        }
        else
        {
            schema["title"] = field.Name;
            schema["x-labels"] = new JsonObject { ["en"] = field.Name };
        }

        if (field.Hints is { Count: > 0 } hints)
        {
            if (hints.TryGetValue(ContractSet.DefaultLanguage, out var enHint))
            {
                schema["description"] = enHint;
            }

            schema["x-hints"] = SchemaGenerator.ToJson(hints);
        }

        if (!string.IsNullOrWhiteSpace(field.Reference))
        {
            schema["x-reference"] = field.Reference;
        }

        if (field.Money)
        {
            schema["x-money"] = true;
            if (!string.IsNullOrWhiteSpace(field.CurrencyField))
            {
                schema["x-currency-field"] = field.CurrencyField;
            }
        }

        return schema;
    }
}
