using System.Text.Json.Nodes;

namespace NewDay.Contracts;

/// <summary>
/// The contract of one command: its JSON Schema (with UI metadata), its MCP tool and its form fields,
/// all generated from the command record. Immutable; the schema accessors return fresh copies.
/// </summary>
public sealed class CommandContract
{
    private readonly string _schema;
    private readonly string _toolSchema;

    internal CommandContract(string name, string module, Type commandType, IReadOnlyDictionary<string, string> labels, IReadOnlyDictionary<string, string> hints, JsonObject schema, string? feature = null, bool requiresReason = false)
    {
        Name = name;
        Module = module;
        CommandType = commandType;
        Feature = feature;
        RequiresReason = requiresReason || NewDay.Kernel.ReasonRules.IsMarked(commandType);
        PersonOnly = NewDay.Kernel.RequiresSignedInPersonAttribute.IsOn(commandType);
        ToolName = McpToolSchema.ToolName(name);
        Labels = labels;
        Hints = hints;
        _schema = schema.ToJsonString();
        var toolSchema = McpToolSchema.ProviderSafe(schema);
        _toolSchema = toolSchema.ToJsonString();
        Fields = FieldContract.FromSchema(schema);
    }

    /// <summary>The contract name, e.g. <c>sales.post-invoice</c>.</summary>
    public string Name { get; }

    /// <summary>The module that owns it: the installed module whose name prefixes the contract name.</summary>
    public string Module { get; }

    /// <summary>The command record type.</summary>
    public Type CommandType { get; }

    /// <summary>The MCP tool name, e.g. <c>sales_post_invoice</c>.</summary>
    public string ToolName { get; }

    /// <summary>
    /// True for a command only the platform issues (<see cref="NewDay.Kernel.InternalCommandAttribute"/>): left out of the UI
    /// metadata and the MCP tools, and refused to REST and MCP callers by the access policy.
    /// </summary>
    public bool Internal => NewDay.Kernel.InternalCommandAttribute.IsOn(CommandType);

    /// <summary>
    /// For an internal command that a route runs for its caller: the route operation that a person who approves it needs
    /// (<see cref="NewDay.Kernel.InternalCommandAttribute.ApproverOperation"/>). Null for every other command.
    /// </summary>
    public string? ApproverOperation => NewDay.Kernel.InternalCommandAttribute.ApproverOperationOf(CommandType);

    /// <summary>
    /// The preview feature the command belongs to (<see cref="NewDay.Kernel.FeatureAttribute"/>, on the command or its
    /// module), or null. A tenant's view leaves the command out unless the tenant turned the feature on.
    /// </summary>
    public string? Feature { get; }

    /// <summary>True when callers must give a reason (<see cref="NewDay.Kernel.RequiresReasonAttribute"/> or partner manifest <c>requiresReason</c>).</summary>
    public bool RequiresReason { get; }

    /// <summary>
    /// True when only a person signed in now may run the command (<see cref="NewDay.Kernel.RequiresSignedInPersonAttribute"/>,
    /// #813): the kernel refuses an agent, a plugin, the system, a schedule and a follow-up. Partner commands never are.
    /// </summary>
    public bool PersonOnly { get; }

    /// <summary>Labels by language; always has <see cref="ContractSet.DefaultLanguage"/>.</summary>
    public IReadOnlyDictionary<string, string> Labels { get; }

    /// <summary>Hints (descriptions) by language; may be empty.</summary>
    public IReadOnlyDictionary<string, string> Hints { get; }

    /// <summary>The input fields for forms, flattened from the schema; <c>commandId</c> is left out (the client generates it).</summary>
    public IReadOnlyList<FieldContract> Fields { get; }

    /// <summary>The English label.</summary>
    internal string Title => Labels[ContractSet.DefaultLanguage];

    /// <summary>The English hint, or null.</summary>
    internal string? Description => Hints.TryGetValue(ContractSet.DefaultLanguage, out var hint) ? hint : null;

    /// <summary>The full JSON Schema (2020-12) with <c>x-*</c> UI keywords; a fresh copy.</summary>
    public JsonObject Schema() => JsonNode.Parse(_schema)!.AsObject();

    /// <summary>The provider-safe MCP tool input schema; a fresh copy.</summary>
    public JsonObject ToolInputSchema() => JsonNode.Parse(_toolSchema)!.AsObject();

    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>The contract of one event: its JSON Schema with UI metadata.</summary>
public sealed class EventContract
{
    private readonly string _schema;

    internal EventContract(string name, string module, Type eventType, IReadOnlyDictionary<string, string> labels, IReadOnlyDictionary<string, string> hints, JsonObject schema)
    {
        Name = name;
        Module = module;
        EventType = eventType;
        Labels = labels;
        Hints = hints;
        _schema = schema.ToJsonString();
    }

    /// <summary>The contract name, e.g. <c>sales.invoice-posted</c>.</summary>
    public string Name { get; }

    /// <summary>The module that owns it.</summary>
    public string Module { get; }

    /// <summary>The event record type.</summary>
    public Type EventType { get; }

    /// <summary>Labels by language; always has <see cref="ContractSet.DefaultLanguage"/>.</summary>
    public IReadOnlyDictionary<string, string> Labels { get; }

    /// <summary>Hints by language; may be empty.</summary>
    public IReadOnlyDictionary<string, string> Hints { get; }

    /// <summary>The full JSON Schema; a fresh copy.</summary>
    public JsonObject Schema() => JsonNode.Parse(_schema)!.AsObject();

    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>
/// One input field for UI forms, flattened from a command schema. <see cref="Path"/> is the member's
/// JSON name, <c>address.city</c> for a member of a nested object and <c>lines[].quantity</c> for a member
/// of array items (the array itself is listed too, kind <c>array</c>).
/// </summary>
/// <param name="Path">The field's path.</param>
/// <param name="Kind">text, integer, number, boolean, date, date-time, uuid, enum, object, array, or any.</param>
/// <param name="Required">True when the member must be sent.</param>
/// <param name="Nullable">True when null is allowed.</param>
/// <param name="Labels">Labels by language.</param>
/// <param name="Hints">Hints by language.</param>
/// <param name="Scale">Decimals of a decimal member with a declared precision.</param>
/// <param name="Options">The allowed values of an enum.</param>
/// <param name="Reference">The entity the field refers to (<see cref="Kernel.ReferenceAttribute"/>; a lookup in forms), or null.</param>
/// <param name="NullClears">
/// True for an <see cref="Kernel.Optional{T}"/> member: left out keeps the stored value, null clears it. A form
/// sends such a member only when the person changed it (slice-1-hardening, review B1).
/// </param>
/// <param name="Money">
/// True for an amount of money (<see cref="Kernel.MoneyAttribute"/>); <see cref="Kind"/> stays <c>number</c> (spec
/// <c>docs/specs/slice-4/ui-hints.md</c>).
/// </param>
/// <param name="CurrencyField">For money: the camelCase member holding its currency (on the same record, then on the command); null for the base currency.</param>
/// <param name="Ui">The form hints: group, importance, preferred widget and hidden; null when none is set.</param>
/// <param name="NewId">True for the id of the record the command creates (<see cref="Kernel.NewIdAttribute"/>): the client draws it and never shows it.</param>
/// <param name="Custom">
/// For a company's custom field (<c>custom.&lt;name&gt;</c>, spec slice-4/custom-fields): its type, group and order;
/// null for the command's own members.
/// </param>
/// <param name="OptionLabels">For a custom option field: each option key's labels by language; else null.</param>
/// <param name="MaxLength">For a custom text or link field: the most characters; else null.</param>
/// <param name="OptionTexts">For an enum whose member carries <see cref="Kernel.OptionAttribute"/>s: each value's labels; <see cref="Options"/> are then written as <c>{ value, label }</c> objects.</param>
/// <param name="KeepWhenEmpty">True for a list whose empty value keeps what is there (<see cref="Kernel.KeepWhenEmptyAttribute"/>).</param>
/// <param name="Items">For an array of scalars: the kind of its items and their options; null for an array of objects or any other kind.</param>
/// <param name="RequiredUnless">
/// For a member the contract takes absent that must be filled while none of these members of the same record has a value
/// (<see cref="Kernel.RequiredUnlessAttribute"/>, #468): their JSON names; null otherwise.
/// </param>
public sealed record FieldContract(
    string Path,
    string Kind,
    bool Required,
    bool Nullable,
    IReadOnlyDictionary<string, string> Labels,
    IReadOnlyDictionary<string, string> Hints,
    int? Scale = null,
    IReadOnlyList<string>? Options = null,
    string? Reference = null,
    bool NullClears = false,
    bool Money = false,
    string? CurrencyField = null,
    FieldUi? Ui = null,
    bool NewId = false,
    CustomFieldPlacementContract? Custom = null,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? OptionLabels = null,
    int? MaxLength = null,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? OptionTexts = null,
    bool KeepWhenEmpty = false,
    FieldItemsContract? Items = null,
    IReadOnlyList<string>? RequiredUnless = null)
{
    internal static IReadOnlyList<FieldContract> FromSchema(JsonObject schema)
    {
        var fields = new List<FieldContract>();
        Collect(schema, prefix: null, fields, root: true);
        return fields;
    }

    internal JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["path"] = Path,
            ["kind"] = Kind,
            ["required"] = Required,
            ["nullable"] = Nullable,
            ["labels"] = SchemaGenerator.ToJson(Labels),
            ["hints"] = SchemaGenerator.ToJson(Hints),
            ["scale"] = Scale,
            ["options"] = FieldItemsContract.OptionsJson(Options, OptionTexts),
        };

        if (Items is not null)
        {
            json["items"] = Items.ToJson();
        }

        if (KeepWhenEmpty)
        {
            json["keepWhenEmpty"] = true;
        }

        // Only when set, so other fields keep their shape.
        if (RequiredUnless is not null)
        {
            json["requiredUnless"] = new JsonArray([.. RequiredUnless.Select(m => (JsonNode)m)]);
        }

        // Only when set, so fields without a reference keep their shape.
        if (Reference is not null)
        {
            json["reference"] = Reference;
        }

        if (NullClears)
        {
            json["nullClears"] = true;
        }

        if (Money)
        {
            json["money"] = true;
        }

        if (CurrencyField is not null)
        {
            json["currencyField"] = CurrencyField;
        }

        if (Ui is not null)
        {
            json["ui"] = Ui.ToJson();
        }

        if (NewId)
        {
            json["newId"] = true;
        }

        if (Custom is not null)
        {
            json["custom"] = new JsonObject { ["type"] = Custom.Type, ["group"] = Custom.Group, ["order"] = Custom.Order };
            if (OptionLabels is not null)
            {
                var options = new JsonObject();
                foreach (var (key, labels) in OptionLabels)
                {
                    options[key] = SchemaGenerator.ToJson(labels);
                }

                json["optionLabels"] = options;
            }

            if (MaxLength is { } maxLength)
            {
                json["maxLength"] = maxLength;
            }
        }

        return json;
    }

    private static void Collect(JsonObject schema, string? prefix, List<FieldContract> fields, bool root)
    {
        if (schema["properties"] is not JsonObject properties)
        {
            return;
        }

        var required = (schema["required"] as JsonArray)?.Select(r => r?.GetValue<string>()).ToHashSet(StringComparer.Ordinal) ?? [];
        foreach (var (name, node) in properties)
        {
            if (node is not JsonObject member || (root && name == "commandId"))
            {
                continue;
            }

            var path = prefix is null ? name : prefix + "." + name;
            var types = Types(member);
            var optionTexts = OptionTextsOf(member);
            var kind = KindOf(member, types);
            FieldItemsContract? items = null;
            if (kind == "array" && member["items"] is JsonObject scalar && scalar["properties"] is null)
            {
                var itemKind = KindOf(scalar, Types(scalar));
                items = new FieldItemsContract(
                    itemKind,
                    scalar["enum"] is JsonArray itemValues ? [.. itemValues.Where(v => v is not null).Select(v => v!.GetValue<string>())] : null,
                    optionTexts);
            }

            fields.Add(new FieldContract(
                path,
                kind,
                required.Contains(name),

                // An enum whose values leave null out takes no null, whatever its type says ([RequiredInContract]).
                types.Contains("null") && !(member["enum"] is JsonArray choices && choices.All(c => c is not null)),
                Texts(member[SchemaGenerator.Labels]),
                Texts(member[SchemaGenerator.Hints]),
                member[SchemaGenerator.Scale]?.GetValue<int>(),
                member["enum"] is JsonArray values
                    ? values.Where(v => v is not null).Select(v => v!.GetValue<string>()).ToArray()
                    : null,
                member[SchemaGenerator.Reference]?.GetValue<string>(),
                member[SchemaGenerator.NullClears]?.GetValue<bool>() ?? false,
                member[CommandUiHints.Money]?.GetValue<bool>() ?? false,
                member[CommandUiHints.CurrencyField]?.GetValue<string>(),
                member[CommandUiHints.Ui] is JsonObject ui ? FieldUi.FromJson(ui) : null,
                member[CommandUiHints.NewId]?.GetValue<bool>() ?? false,
                member[SchemaGenerator.CustomField] is JsonObject custom
                    ? new CustomFieldPlacementContract(custom["type"]!.GetValue<string>(), custom["group"]!.GetValue<string>(), custom["order"]!.GetValue<int>())
                    : null,
                member[SchemaGenerator.CustomField]?["options"] is JsonObject optionLabels
                    ? optionLabels.ToDictionary(o => o.Key, o => (IReadOnlyDictionary<string, string>)Texts(o.Value), StringComparer.Ordinal)
                    : null,
                member[SchemaGenerator.CustomField] is not null ? member["maxLength"]?.GetValue<int>() : null,
                kind == "enum" ? optionTexts : null,
                member[SchemaGenerator.KeepWhenEmpty]?.GetValue<bool>() ?? false,
                items,
                member[CommandUiHints.RequiredUnless] is JsonArray unless ? [.. unless.Select(m => m!.GetValue<string>())] : null));

            if (member["properties"] is JsonObject)
            {
                Collect(member, path, fields, root: false);
            }
            else if (member["items"] is JsonObject itemSchema)
            {
                Collect(itemSchema, path + "[]", fields, root: false);
            }
        }
    }

    private static Dictionary<string, IReadOnlyDictionary<string, string>>? OptionTextsOf(JsonObject member) =>
        member[SchemaGenerator.Options] is JsonObject byValue
            ? byValue.ToDictionary(o => o.Key, o => (IReadOnlyDictionary<string, string>)Texts(o.Value), StringComparer.Ordinal)
            : null;

    private static HashSet<string> Types(JsonObject member) => member["type"] switch
    {
        JsonArray array => array.Select(t => t?.GetValue<string>() ?? "null").ToHashSet(StringComparer.Ordinal),
        JsonValue value => [value.GetValue<string>()],
        _ => [],
    };

    private static string KindOf(JsonObject member, HashSet<string> types)
    {
        if (member["enum"] is JsonArray)
        {
            return "enum";
        }

        var type = types.FirstOrDefault(t => t != "null");
        return type switch
        {
            "string" => member["format"]?.GetValue<string>() switch
            {
                "date" => "date",
                "date-time" => "date-time",
                "uuid" => "uuid",
                _ => "text",
            },
            "integer" or "number" or "boolean" or "object" or "array" => type,
            _ => "any",
        };
    }

    private static Dictionary<string, string> Texts(JsonNode? node) =>
        node is JsonObject texts
            ? texts.Where(t => t.Value is not null).ToDictionary(t => t.Key, t => t.Value!.GetValue<string>(), StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>
/// The items of an array field of scalars (docs/specs/production-web.md "the item contract of array fields"): their kind
/// (<c>text</c>, <c>integer</c>, <c>number</c>, <c>date</c>, <c>uuid</c>, <c>enum</c>) and, for an enum, its values.
/// </summary>
/// <param name="Kind">The kind of each item.</param>
/// <param name="Options">An enum's values, else null.</param>
/// <param name="OptionTexts">The values' labels by language when the member carries <see cref="Kernel.OptionAttribute"/>s.</param>
public sealed record FieldItemsContract(string Kind, IReadOnlyList<string>? Options, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? OptionTexts = null)
{
    internal JsonObject ToJson() => new() { ["kind"] = Kind, ["options"] = OptionsJson(Options, OptionTexts) };

    /// <summary>Options as plain values, or as <c>{ value, label }</c> objects when labels are declared.</summary>
    internal static JsonArray? OptionsJson(IReadOnlyList<string>? options, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? texts) =>
        options is null ? null
        : texts is null ? new JsonArray([.. options.Select(o => (JsonNode?)o)])
        : new JsonArray([.. options.Select(o => (JsonNode?)new JsonObject
        {
            ["value"] = o,
            ["label"] = SchemaGenerator.ToJson(texts.TryGetValue(o, out var label) ? label : new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = o }),
        })]);
}

/// <summary>
/// The form hints of one command field (the schema's <c>x-ui</c>, spec <c>docs/specs/slice-4/ui-hints.md</c>): from
/// <see cref="Kernel.FieldGroupAttribute"/>, <see cref="Kernel.ImportanceAttribute"/>, <see cref="Kernel.WidgetAttribute"/>
/// and <see cref="Kernel.HiddenAttribute"/>.
/// </summary>
/// <param name="Group">The group id, or null.</param>
/// <param name="Importance"><c>primary</c>, <c>secondary</c> or <c>tertiary</c>, or null.</param>
/// <param name="Widget">The preferred widget (<c>text</c>, <c>number</c>, <c>money</c>, <c>date</c>, <c>lookup</c>, <c>grid</c>), or null.</param>
/// <param name="Hidden">True when generated forms never show the field.</param>
public sealed record FieldUi(string? Group = null, string? Importance = null, string? Widget = null, bool Hidden = false)
{
    internal static FieldUi FromJson(JsonObject ui) => new(
        ui["group"]?.GetValue<string>(),
        ui["importance"]?.GetValue<string>(),
        ui["widget"]?.GetValue<string>(),
        ui["hidden"]?.GetValue<bool>() ?? false);

    /// <summary>The hints as JSON; only set keys are written.</summary>
    internal JsonObject ToJson()
    {
        var json = new JsonObject();
        if (Group is not null)
        {
            json["group"] = Group;
        }

        if (Importance is not null)
        {
            json["importance"] = Importance;
        }

        if (Widget is not null)
        {
            json["widget"] = Widget;
        }

        if (Hidden)
        {
            json["hidden"] = true;
        }

        return json;
    }
}

/// <summary>Where a company's custom field shows in forms (spec slice-4/custom-fields, "Contract").</summary>
/// <param name="Type">The field type: text, number, money, date, yes-no, option or link.</param>
/// <param name="Group">main or more.</param>
/// <param name="Order">The order in the group.</param>
public sealed record CustomFieldPlacementContract(string Type, string Group, int Order);
