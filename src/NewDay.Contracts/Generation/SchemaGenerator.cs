using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// Exports JSON Schemas (2020-12) from records with the .NET 10 <see cref="JsonSchemaExporter"/> and
/// <see cref="ContractJson.Options"/>, then adds the UI metadata read from <see cref="LabelAttribute"/>,
/// <see cref="HintAttribute"/> and <see cref="ScaleAttribute"/>: <c>title</c>, <c>description</c>,
/// <c>x-labels</c>, <c>x-hints</c>, <c>x-scale</c> and <c>multipleOf</c>.
/// </summary>
internal static class SchemaGenerator
{
    internal const string Labels = "x-labels";
    internal const string Hints = "x-hints";
    internal const string Scale = "x-scale";
    internal const string Contract = "x-contract";
    internal const string Module = "x-module";
    internal const string Feature = "x-feature";
    internal const string Reference = "x-reference";

    /// <summary>On an enum member (or a list of enum values) with <see cref="OptionAttribute"/>s: each value's labels by language.</summary>
    internal const string Options = "x-options";

    /// <summary>On a list member with <see cref="KeepWhenEmptyAttribute"/>: an empty list is left out (production-web.md mechanism 3).</summary>
    internal const string KeepWhenEmpty = "x-keep-when-empty";

    /// <summary>On an <see cref="Optional{T}"/> member: left out keeps the stored value, null clears it.</summary>
    internal const string NullClears = "x-null-clears";

    /// <summary>On a command's custom field slot (<see cref="CustomFieldsAttribute"/>): the entity whose fields it carries.</summary>
    internal const string CustomFieldsSlot = "x-custom-fields";

    /// <summary>On one custom field in a company's contracts: its type, group, order and option labels.</summary>
    internal const string CustomField = "x-custom-field";

    private const string NullClearsText = "Left out, the stored value is kept; null clears it.";

    private const string CommandIdHint =
        "Idempotency key: a new UUID for each intent, reused unchanged when the same command is retried.";

    /// <summary>Exports the schema of <paramref name="type"/>; problems (e.g. a scale on a non-decimal) are added to <paramref name="problems"/>.</summary>
    internal static JsonObject Generate(Type type, List<string> problems)
    {
        var exporter = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, schema) => Transform(context, schema, problems),
        };

        var schema = ContractJson.Options.GetJsonSchemaAsNode(type, exporter) as JsonObject
            ?? throw new InvalidOperationException($"The schema of {type.Name} is not an object.");
        var source = schema.DeepClone().AsObject();
        Inline(schema, source, depth: 0, type, problems);
        return schema;
    }

    /// <summary>
    /// Replaces the exporter's <c>$ref</c> pointers (it writes one when a type appears a second time) with
    /// a copy of the schema they point to, so every schema stands alone: an OpenAPI component, an MCP
    /// tool schema (whose keyword filter drops <c>$ref</c>) and the form fields all see the full shape.
    /// The referring node's own keywords (its title and labels) win over the copied ones.
    /// </summary>
    private static void Inline(JsonNode? node, JsonObject source, int depth, Type type, List<string> problems)
    {
        switch (node)
        {
            case JsonObject obj when obj["$ref"] is JsonValue reference && reference.TryGetValue<string>(out var pointer):
                if (depth > 16 || Resolve(source, pointer) is not JsonObject target)
                {
                    problems.Add($"The schema of {type.Name} has a recursive or unresolvable reference '{pointer}'; contracts must be trees.");
                    return;
                }

                var own = obj.Where(p => p.Key != "$ref").Select(p => (p.Key, Value: p.Value?.DeepClone())).ToList();
                var isMember = own.Any(p => p.Key == "title");
                obj.Clear();
                foreach (var (key, value) in target)
                {
                    // A member's own UI text replaces the referenced member's, never mixes with it.
                    if (isMember && key is "title" or "description" or Labels or Hints or Scale or Reference or Options or KeepWhenEmpty or "multipleOf")
                    {
                        continue;
                    }

                    obj[key] = value?.DeepClone();
                }

                foreach (var (key, value) in own)
                {
                    obj[key] = value;
                }

                Inline(obj, source, depth + 1, type, problems);
                break;
            case JsonObject obj:
                foreach (var (_, child) in obj.ToList())
                {
                    Inline(child, source, depth, type, problems);
                }

                break;
            case JsonArray array:
                foreach (var child in array.ToList())
                {
                    Inline(child, source, depth, type, problems);
                }

                break;
        }
    }

    /// <summary>Resolves a JSON pointer such as <c>#/properties/lines/items</c> within <paramref name="root"/>.</summary>
    private static JsonNode? Resolve(JsonObject root, string pointer)
    {
        if (pointer == "#")
        {
            return root;
        }

        if (!pointer.StartsWith("#/", StringComparison.Ordinal))
        {
            return null;
        }

        JsonNode? current = root;
        foreach (var raw in pointer[2..].Split('/'))
        {
            var token = raw.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            current = current switch
            {
                JsonObject o => o[token],
                JsonArray a when int.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var i) && i < a.Count => a[i],
                _ => null,
            };
        }

        return current;
    }

    /// <summary>The labels of a type, by language, with an English label always present.</summary>
    internal static IReadOnlyDictionary<string, string> TypeLabels(Type type) =>
        Texts(type.GetCustomAttributes<LabelAttribute>(inherit: false).Select(a => (a.Language, a.Text)), Humanize(type.Name));

    /// <summary>The hints of a type, by language.</summary>
    internal static IReadOnlyDictionary<string, string> TypeHints(Type type) =>
        Texts(type.GetCustomAttributes<HintAttribute>(inherit: false).Select(a => (a.Language, a.Text)), fallbackEnglish: null);

    /// <summary>A language map as a JSON object, English first.</summary>
    internal static JsonObject ToJson(IReadOnlyDictionary<string, string> texts)
    {
        var json = new JsonObject();
        foreach (var (language, text) in texts)
        {
            json[language] = text;
        }

        return json;
    }

    /// <summary>"AccountNo" → "Account no", "OpenAccount" → "Open account", "VATNumber" → "VAT number".</summary>
    internal static string Humanize(string name)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            var boundary = current.Length > 0 && (
                (char.IsUpper(c) && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]))))
                || (char.IsDigit(c) && !char.IsDigit(name[i - 1])));
            if (boundary)
            {
                words.Add(current.ToString());
                current.Clear();
            }

            if (c is not '_')
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        return string.Join(' ', words.Select((w, i) => i == 0 || IsAcronym(w) ? w : char.ToLowerInvariant(w[0]) + w[1..]));

        static bool IsAcronym(string word) => word.Length > 1 && word.All(char.IsUpper);
    }

    private static JsonNode Transform(JsonSchemaExporterContext context, JsonNode schema, List<string> problems)
    {
        if (context.PropertyInfo is not { } property)
        {
            if (context.TypeInfo.Kind == JsonTypeInfoKind.Object && schema is JsonObject typed && !typed.ContainsKey("additionalProperties") && !typed.ContainsKey("$ref"))
            {
                // The reader refuses unknown members at every level (UnmappedMemberHandling.Disallow).
                typed["additionalProperties"] = false;
            }

            if (context.TypeInfo.Kind == JsonTypeInfoKind.Object && schema is JsonObject owner && owner["properties"] is JsonObject members)
            {
                // The exporter maps a member with a custom converter (Optional<T>) to "any JSON" and drops the
                // member transform's result when it adds the default, so such members are described here.
                foreach (var member in context.TypeInfo.Properties)
                {
                    if (member.PropertyType == typeof(CustomValues) && members[member.Name] is JsonObject customValues)
                    {
                        // Custom field values have their own converter too. A slot is a closed, empty object the company's
                        // fields extend (ContractSet.WithCustomFields); elsewhere (an event) any field name to a JSON scalar.
                        members[member.Name] = Member(member, JsonTypeInfoKind.None, CustomValuesSchema(member, customValues), problems);
                        continue;
                    }

                    if (member.PropertyType == typeof(System.Text.Json.JsonElement?) && typeof(Command).IsAssignableFrom(member.DeclaringType)
                        && members[member.Name] is JsonObject jsonValue && jsonValue["type"] is null)
                    {
                        // A command's optional JSON value (a custom field's default): a scalar or null. The exporter
                        // drops the member transform's result here too, as for Optional<T>.
                        var scalar = new JsonObject { ["type"] = new JsonArray("string", "number", "boolean", "null") };
                        if (jsonValue.ContainsKey("default"))
                        {
                            scalar["default"] = jsonValue["default"]?.DeepClone();
                        }

                        members[member.Name] = Member(member, JsonTypeInfoKind.None, scalar, problems);
                        continue;
                    }

                    if (OptionalValueType(member.PropertyType) is { } valueType && members[member.Name] is JsonObject exported)
                    {
                        var described = Member(member, JsonTypeInfoKind.None, OptionalSchema(valueType, exported, problems), problems);

                        // For agents (JSON Schema, MCP, OpenAPI): what leaving it out and sending null do. Not a
                        // UI hint: a form sends the member only when the person changed it.
                        described["description"] = described["description"] is JsonValue own ? own.GetValue<string>() + " " + NullClearsText : NullClearsText;
                        described[NullClears] = true;
                        members[member.Name] = described;
                    }
                    else if (OptionalValueType(member.PropertyType) is { } answerValueType && members[member.Name] is JsonValue)
                    {
                        // An Optional<T> member without a default is one of an answer (DocumentStatusResponse.Reason):
                        // written when given, null included. Its schema is the value's, made nullable; nothing clears.
                        members[member.Name] = Member(member, JsonTypeInfoKind.None, OptionalSchema(answerValueType, [], problems), problems);
                    }

                    // A member the record marks required in the contract although its C# type allows leaving it out:
                    // required, without the exporter's default (which would say leaving it out is fine), and for an
                    // enum without null among its values, so a validator refuses null. The "type" keeps "null": the C#
                    // member is nullable (a typed caller's null gets the handler's typed error).
                    if (members[member.Name] is JsonObject requiredMember && MemberAttributes(member).OfType<RequiredInContractAttribute>().Any())
                    {
                        requiredMember.Remove("default");
                        if (requiredMember["enum"] is JsonArray values)
                        {
                            for (var i = values.Count - 1; i >= 0; i--)
                            {
                                if (values[i] is null)
                                {
                                    values.RemoveAt(i);
                                }
                            }
                        }

                        if (owner["required"] is not JsonArray required)
                        {
                            owner["required"] = required = [];
                        }

                        if (!required.Any(r => r?.GetValue<string>() == member.Name))
                        {
                            required.Add(member.Name);
                        }
                    }

                    // A nullable member the record marks optional in the contract although its constructor has no default.
                    if (MemberAttributes(member).OfType<OptionalInContractAttribute>().Any() && owner["required"] is JsonArray listed
                        && listed.FirstOrDefault(r => r?.GetValue<string>() == member.Name) is { } entry)
                    {
                        listed.Remove(entry);
                    }
                }
            }

            return schema;
        }

        if (OptionalValueType(context.TypeInfo.Type) is not null)
        {
            return schema; // described with its owner, above
        }

        return Member(property, context.TypeInfo.Kind, schema as JsonObject ?? new JsonObject(), problems); // "true" (any JSON) becomes {} so it can carry a title
    }

    /// <summary>A member's schema with its UI metadata: title, description, labels, hints, scale and reference.</summary>
    private static JsonObject Member(JsonPropertyInfo property, JsonTypeInfoKind kind, JsonObject target, List<string> problems)
    {
        if (kind == JsonTypeInfoKind.Object && !target.ContainsKey("additionalProperties") && !target.ContainsKey("$ref"))
        {
            target["additionalProperties"] = false;
        }

        var attributes = MemberAttributes(property);
        var memberName = (property.AttributeProvider as MemberInfo)?.Name ?? property.Name;
        var labels = Texts(attributes.OfType<LabelAttribute>().Select(a => (a.Language, a.Text)), Humanize(memberName));
        var hints = Texts(attributes.OfType<HintAttribute>().Select(a => (a.Language, a.Text)), fallbackEnglish: null);
        if (hints.Count == 0 && memberName == nameof(Command.CommandId) && typeof(Command).IsAssignableFrom(property.DeclaringType))
        {
            hints = Texts([(ContractSet.DefaultLanguage, CommandIdHint)], fallbackEnglish: null);
        }

        var scale = attributes.OfType<ScaleAttribute>().FirstOrDefault();
        var memberType = OptionalValueType(property.PropertyType) ?? property.PropertyType;
        if (scale is not null && (Nullable.GetUnderlyingType(memberType) ?? memberType) != typeof(decimal))
        {
            problems.Add($"{property.DeclaringType.Name}.{memberName} has [Scale] but is not a decimal.");
            scale = null;
        }

        var result = new JsonObject { ["title"] = labels[ContractSet.DefaultLanguage] };
        if (hints.TryGetValue(ContractSet.DefaultLanguage, out var description))
        {
            result["description"] = description;
        }

        var entries = target.ToList();
        target.Clear();
        foreach (var (key, value) in entries)
        {
            if (key is not "title" and not "description")
            {
                result[key] = value;
            }
        }

        // The exporter writes a nullable string enum as {"enum": [..., null]} without a "type"; say
        // "string or null" explicitly so nullability reads the same as for every other member.
        if (result["type"] is null && result["enum"] is JsonArray options && options.Any(o => o is null)
            && options.All(o => o is null || o.GetValueKind() == System.Text.Json.JsonValueKind.String))
        {
            result["type"] = new JsonArray("string", "null");
        }

        if (scale is not null)
        {
            result["multipleOf"] = JsonValue.Create(1m / Pow10(scale.Decimals));
            result[Scale] = scale.Decimals;
        }

        if (attributes.OfType<ReferenceAttribute>().FirstOrDefault() is { } reference)
        {
            result[Reference] = reference.Entity;
        }

        if (attributes.OfType<MaxTextLengthAttribute>().FirstOrDefault() is { } maxLength)
        {
            result["maxLength"] = maxLength.Length;
        }

        if (attributes.OfType<OptionAttribute>().ToArray() is { Length: > 0 } optionLabels)
        {
            var byValue = new JsonObject();
            foreach (var group in optionLabels.GroupBy(o => o.Value, StringComparer.Ordinal))
            {
                byValue[group.Key] = ToJson(Texts(group.Select(o => (o.Language, o.Text)), fallbackEnglish: null));
            }

            result[Options] = byValue;
        }

        if (attributes.OfType<KeepWhenEmptyAttribute>().Any())
        {
            result[KeepWhenEmpty] = true;
        }

        result[Labels] = ToJson(labels);
        if (hints.Count > 0)
        {
            result[Hints] = ToJson(hints);
        }

        return result;
    }

    /// <summary>The static schema of a <see cref="CustomValues"/> member (spec slice-4/custom-fields, "Contract").</summary>
    private static JsonObject CustomValuesSchema(JsonPropertyInfo member, JsonObject exported)
    {
        var slot = MemberAttributes(member).OfType<CustomFieldsAttribute>().FirstOrDefault();
        var schema = slot is null
            ? new JsonObject
            {
                ["type"] = new JsonArray("object", "null"),
                ["additionalProperties"] = new JsonObject { ["type"] = new JsonArray("string", "number", "boolean", "null") },
            }
            : new JsonObject
            {
                ["type"] = new JsonArray("object", "null"),
                ["properties"] = new JsonObject(),
                ["additionalProperties"] = false,
                [CustomFieldsSlot] = slot.Entity,
            };
        if (exported.ContainsKey("default"))
        {
            schema["default"] = exported["default"]?.DeepClone();
        }

        return schema;
    }

    /// <summary>The <c>T</c> of an <see cref="Optional{T}"/>, or null for any other type.</summary>
    private static Type? OptionalValueType(Type type) =>
        OptionalJsonConverterFactory.IsOptional(type) ? type.GetGenericArguments()[0] : null;

    /// <summary>
    /// The schema of an <see cref="Optional{T}"/> member: the schema of <paramref name="valueType"/> made
    /// nullable (null is a value the caller may give: it clears), keeping the exporter's own keywords
    /// except <c>default</c>: its default is "left out", which no JSON value says. The member is never required.
    /// </summary>
    private static JsonObject OptionalSchema(Type valueType, JsonObject exported, List<string> problems)
    {
        var inner = ContractJson.Options.GetJsonSchemaAsNode(valueType, new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = true }) as JsonObject;
        exported.Remove("type");
        if (inner is null || inner["type"] is null)
        {
            problems.Add($"Optional<{valueType.Name}> is only supported for values with a JSON type (text, number, boolean).");
            return exported;
        }

        switch (inner["type"])
        {
            case JsonValue single when single.TryGetValue<string>(out var name):
                inner["type"] = new JsonArray(name, "null");
                break;
            case JsonArray types when !types.Any(t => t?.GetValue<string>() == "null"):
                types.Add("null");
                break;
        }

        foreach (var (key, value) in exported)
        {
            if (key != "default" && !inner.ContainsKey(key))
            {
                inner[key] = value?.DeepClone();
            }
        }

        return inner;
    }

    /// <summary>
    /// Attributes of a serialized member: those on the property and those on the constructor parameter
    /// of the same name (a positional record parameter carries them unless they target the property).
    /// </summary>
    internal static List<Attribute> MemberAttributes(JsonPropertyInfo property)
    {
        var attributes = new List<Attribute>();
        if (property.AttributeProvider is not MemberInfo member)
        {
            return attributes;
        }

        attributes.AddRange(member.GetCustomAttributes(inherit: false).OfType<Attribute>());
        var parameters = (member.DeclaringType ?? property.DeclaringType)
            .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .SelectMany(c => c.GetParameters())
            .Where(p => string.Equals(p.Name, member.Name, StringComparison.Ordinal));
        foreach (var parameter in parameters)
        {
            attributes.AddRange(parameter.GetCustomAttributes(inherit: false).OfType<Attribute>());
        }

        return attributes;
    }

    /// <summary>A language → text map, English first then by language code; the first text per language wins.</summary>
    internal static Dictionary<string, string> Texts(IEnumerable<(string Language, string Text)> texts, string? fallbackEnglish)
    {
        var byLanguage = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (language, text) in texts)
        {
            byLanguage.TryAdd(language, text);
        }

        if (fallbackEnglish is not null)
        {
            byLanguage.TryAdd(ContractSet.DefaultLanguage, fallbackEnglish);
        }

        return byLanguage
            .OrderBy(t => t.Key == ContractSet.DefaultLanguage ? 0 : 1)
            .ThenBy(t => t.Key, StringComparer.Ordinal)
            .ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal);
    }

    private static decimal Pow10(int exponent)
    {
        var result = 1m;
        for (var i = 0; i < exponent; i++)
        {
            result *= 10m;
        }

        return result;
    }
}
