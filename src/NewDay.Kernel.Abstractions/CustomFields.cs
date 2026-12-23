using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NewDay.Kernel;

/// <summary>
/// Marks the member of a command that carries a company's custom field values for an entity (spec
/// <c>docs/specs/slice-4/custom-fields.md</c>, issue #36): <c>[CustomFields("customer")] CustomValues? Custom = null</c>.
/// The kernel validates the member against the company's field definitions of <see cref="Entity"/> on every command
/// that has it, fills defaults on a full (create) slot, and the contract generator turns it into the static, closed
/// <c>custom</c> object that a company's field definitions extend (design doc, "Custom fields without code").
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class CustomFieldsAttribute : Attribute
{
    /// <summary>Declares the slot.</summary>
    /// <param name="entity">The entity whose fields the slot carries, e.g. <c>customer</c>, <c>vendor</c>, <c>sales-invoice</c>.</param>
    /// <exception cref="ArgumentException">The entity name is blank.</exception>
    public CustomFieldsAttribute(string entity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);
        Entity = entity;
    }

    /// <summary>The entity whose fields the slot carries.</summary>
    public string Entity { get; }

    /// <summary>
    /// True on a change command (<c>customer.update</c>): a key left out keeps the stored value, a key given as null
    /// clears it, required fields are not demanded and defaults are not filled. False on a create or posting command:
    /// every required field must end up with a value and defaults fill what is left out.
    /// </summary>
    public bool Partial { get; init; }
}

/// <summary>
/// The custom field values of one record or document: field name to JSON value (a string, number, boolean or null).
/// Immutable; keys are kept in ordinal order; two instances are equal when they have the same keys and equal JSON
/// values (numbers compared by value, so <c>1.5</c> equals <c>1.50</c>). Written and read as a plain JSON object.
/// The kernel stores it inside the record's or event's JSON state, so no table changes when a company adds a field.
/// </summary>
[JsonConverter(typeof(CustomValuesJsonConverter))]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1710:Identifiers should have correct suffix", Justification = "The contract's name for a record's custom field values; 'CustomValuesDictionary' would leak the shape into every command record.")]
public sealed class CustomValues : IReadOnlyDictionary<string, JsonElement>, IEquatable<CustomValues>
{
    private readonly SortedDictionary<string, JsonElement> _values;

    private CustomValues(SortedDictionary<string, JsonElement> values) => _values = values;

    /// <summary>No values.</summary>
    public static CustomValues Empty { get; } = new(new SortedDictionary<string, JsonElement>(StringComparer.Ordinal));

    /// <inheritdoc />
    public int Count => _values.Count;

    /// <inheritdoc />
    public IEnumerable<string> Keys => _values.Keys;

    /// <inheritdoc />
    public IEnumerable<JsonElement> Values => _values.Values;

    /// <inheritdoc />
    public JsonElement this[string key] => _values[key];

    /// <summary>Parses a JSON object, e.g. <c>{"region":"north","credit_limit":1500.50}</c>.</summary>
    /// <param name="json">The object's JSON text.</param>
    /// <exception cref="JsonException">The text is not a JSON object or has a duplicate key.</exception>
    public static CustomValues Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(json));
        reader.Read();
        return Read(ref reader);
    }

    /// <summary>
    /// Values from C# values: <see cref="string"/>, <see cref="decimal"/>, <see cref="int"/>, <see cref="long"/>,
    /// <see cref="bool"/>, <see cref="DateOnly"/> (<c>yyyy-MM-dd</c>), <see cref="Guid"/>, a <see cref="JsonElement"/>,
    /// or null. Binary floating point is refused: money is decimal.
    /// </summary>
    /// <param name="values">Names and values; a name given twice keeps the last value.</param>
    /// <exception cref="ArgumentException">A value has another type.</exception>
    public static CustomValues Of(params (string Name, object? Value)[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var map = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            map[name] = Element(value);
        }

        return new CustomValues(map);
    }

    /// <summary>These values with <paramref name="name"/> set to <paramref name="value"/> (see <see cref="Of"/> for the types).</summary>
    /// <param name="name">The field name.</param>
    /// <param name="value">The value.</param>
    public CustomValues With(string name, object? value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var map = new SortedDictionary<string, JsonElement>(_values, StringComparer.Ordinal) { [name] = Element(value) };
        return new CustomValues(map);
    }

    /// <summary>These values without <paramref name="name"/>.</summary>
    /// <param name="name">The field name.</param>
    public CustomValues Without(string name)
    {
        if (!_values.ContainsKey(name))
        {
            return this;
        }

        var map = new SortedDictionary<string, JsonElement>(_values, StringComparer.Ordinal);
        map.Remove(name);
        return new CustomValues(map);
    }

    /// <inheritdoc />
    public bool ContainsKey(string key) => _values.ContainsKey(key);

    /// <inheritdoc />
    public bool TryGetValue(string key, out JsonElement value) => _values.TryGetValue(key, out value);

    /// <inheritdoc />
    public IEnumerator<KeyValuePair<string, JsonElement>> GetEnumerator() => _values.GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc />
    public bool Equals(CustomValues? other) =>
        other is not null
        && Count == other.Count
        && _values.All(v => other._values.TryGetValue(v.Key, out var o) && JsonElement.DeepEquals(v.Value, o));

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is CustomValues other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = default(HashCode);
        foreach (var (key, value) in _values)
        {
            hash.Add(key, StringComparer.Ordinal);
            hash.Add(value.ValueKind);
        }

        return hash.ToHashCode();
    }

    /// <summary>The values as a JSON object.</summary>
    public override string ToString()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            Write(writer);
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static CustomValues Read(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("Custom field values must be a JSON object.");
        }

        var map = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return new CustomValues(map);
            }

            var name = reader.GetString() ?? throw new JsonException("A custom field name is missing.");
            if (!reader.Read())
            {
                break;
            }

            using var document = JsonDocument.ParseValue(ref reader);
            if (!map.TryAdd(name, document.RootElement.Clone()))
            {
                throw new JsonException($"The custom field '{name}' is given twice.");
            }
        }

        throw new JsonException("The custom field values end before their closing brace.");
    }

    internal void Write(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        foreach (var (name, value) in _values)
        {
            writer.WritePropertyName(name);
            value.WriteTo(writer);
        }

        writer.WriteEndObject();
    }

    private static JsonElement Element(object? value) => value switch
    {
        null => JsonSerializer.SerializeToElement<object?>(null),
        JsonElement element => element.Clone(),
        string or decimal or int or long or bool or Guid => JsonSerializer.SerializeToElement(value, value.GetType()),
        DateOnly date => JsonSerializer.SerializeToElement(date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
        _ => throw new ArgumentException($"A custom field value cannot be a {value.GetType().Name}; use string, decimal, int, long, bool, DateOnly, Guid or JsonElement.", nameof(value)),
    };
}

/// <summary>Reads and writes <see cref="CustomValues"/> as a plain JSON object.</summary>
public sealed class CustomValuesJsonConverter : JsonConverter<CustomValues>
{
    /// <inheritdoc />
    public override CustomValues Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => CustomValues.Read(ref reader);

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, CustomValues value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        value.Write(writer);
    }
}

/// <summary>The type of a custom field (spec custom-fields decision 3).</summary>
public enum CustomFieldType
{
    /// <summary>Text, at most <see cref="CustomFields.MaxTextLength"/> characters (or the field's max length).</summary>
    Text,

    /// <summary>A decimal number with at most the field's decimals (6 unless given).</summary>
    Number,

    /// <summary>An amount: a decimal number with at most the field's decimals (2 unless given).</summary>
    Money,

    /// <summary>A calendar date, <c>yyyy-MM-dd</c>.</summary>
    Date,

    /// <summary>Yes or no: JSON <c>true</c> or <c>false</c>.</summary>
    YesNo,

    /// <summary>One of the field's options, by key.</summary>
    Option,

    /// <summary>The id of a record of another entity (<see cref="CustomFieldDefinition.LinkTo"/>).</summary>
    Link,
}

/// <summary>Where a custom field shows in generated forms.</summary>
public enum CustomFieldGroup
{
    /// <summary>With the command's own fields, after them.</summary>
    Main,

    /// <summary>Behind the form's collapsed "More fields".</summary>
    More,
}

/// <summary>Where a custom field shows: its group and its order in the group (ascending; ties by name).</summary>
/// <param name="Group">The group.</param>
/// <param name="Order">The order in the group, 0 to 9999.</param>
public sealed record CustomFieldPlacement(
    [Label("en", "Group"), Label("et", "Rühm")] CustomFieldGroup Group = CustomFieldGroup.Main,
    [Label("en", "Order"), Label("et", "Järjekord")] int Order = 0);

/// <summary>One option of an option-list field.</summary>
/// <param name="Key">The stable key stored as the value: lowercase letters, digits, '-' and '_', starting with a letter or digit, at most 40.</param>
/// <param name="Labels">The option's text by language; English is required.</param>
public sealed record CustomFieldOption(
    [Label("en", "Key"), Label("et", "Võti")] string Key,
    [Label("en", "Labels"), Label("et", "Nimetused")] IReadOnlyDictionary<string, string> Labels);

/// <summary>
/// One custom field of an entity, as the company's field set holds it. A removed field stays in the set with
/// <see cref="Removed"/> true: it is hidden from the contracts and takes no new values, its name stays reserved, and
/// stored values are kept (spec custom-fields decision 9).
/// </summary>
/// <param name="Name">The stable key the values are stored under.</param>
/// <param name="Labels">The field's label by language; English is required.</param>
/// <param name="Type">The type; never changes.</param>
/// <param name="Required">True when a create must end with a value.</param>
/// <param name="Min">The smallest number or amount allowed, or null.</param>
/// <param name="Max">The largest number or amount allowed, or null.</param>
/// <param name="MaxLength">The most characters (code points) of a text, or null for <see cref="CustomFields.MaxTextLength"/>.</param>
/// <param name="Decimals">The most decimals of a number (6 unless given) or an amount (2 unless given); null for other types.</param>
/// <param name="Options">The options of an option-list field; null for other types.</param>
/// <param name="LinkTo">The entity a link field points to (a record entity, e.g. <c>customer</c>); null for other types.</param>
/// <param name="Default">The value a create gets when it leaves the field out, or null.</param>
/// <param name="Placement">Where the field shows.</param>
/// <param name="Removed">True once removed.</param>
public sealed record CustomFieldDefinition(
    [AgentVisible(TrustReasons.CompanyText)] string Name,
    IReadOnlyDictionary<string, string> Labels,
    CustomFieldType Type,
    bool Required,
    decimal? Min,
    decimal? Max,
    int? MaxLength,
    int? Decimals,
    IReadOnlyList<CustomFieldOption>? Options,
    string? LinkTo,
    [NotPersonalData("a custom field's default value: schema the company sets for every record, not a person's data")] JsonElement? Default,
    CustomFieldPlacement Placement,
    bool Removed = false);

/// <summary>
/// The custom fields of one entity in one company: a versioned record (<see cref="CustomFields.Record"/>), so every
/// schema change is a new version and the history keeps each earlier definition.
/// </summary>
/// <param name="Entity">The entity, e.g. <c>customer</c>.</param>
/// <param name="Fields">Every field ever added, in the order added, removed ones included.</param>
/// <param name="Version">The record version: 1 after the first field, plus one per change.</param>
[Label("en", "Custom fields"), Label("et", "Lisaväljad")]
public sealed record CustomFieldSet(string Entity, IReadOnlyList<CustomFieldDefinition> Fields, long Version)
{
    /// <summary>The fields not removed, in the order added. Derived from <see cref="Fields"/>, so never stored.</summary>
    [JsonIgnore]
    public IEnumerable<CustomFieldDefinition> Active => Fields.Where(f => !f.Removed);

    /// <summary>The field with this name, removed or not; null when none.</summary>
    /// <param name="name">The field name.</param>
    public CustomFieldDefinition? Find(string name) => Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
}

/// <summary>Names and limits of custom fields.</summary>
public static class CustomFields
{
    /// <summary>The record category of the field sets: key <c>{company}:{entity}</c>. Only the kernel's <c>schema.*</c> commands write it.</summary>
    public const string Category = "schema.fields";

    /// <summary>The JSON name of the values member on commands, states and events.</summary>
    public const string Member = "custom";

    /// <summary>The most fields an entity may have in a company, removed ones included (their names stay reserved).</summary>
    public const int MaxFieldsPerEntity = 100;

    /// <summary>The most characters (code points) of a text value.</summary>
    public const int MaxTextLength = 2000;

    /// <summary>The most characters of a link value (the linked record's id).</summary>
    public const int MaxLinkLength = 100;

    /// <summary>The most options of an option-list field (spec custom-fields decision 2).</summary>
    public const int MaxOptions = 200;

    /// <summary>The most languages of a field's or an option's labels.</summary>
    public const int MaxLabelLanguages = 20;

    /// <summary>The most characters of one label.</summary>
    public const int MaxLabelLength = 100;

    /// <summary>The most bytes of a field set's state as the kernel stores it (UTF-8 JSON, <c>KernelJson</c>).</summary>
    public const int MaxFieldSetBytes = 64 * 1024;

    /// <summary>The field set of <paramref name="entity"/> in <paramref name="company"/>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="entity">The entity.</param>
    public static StreamId Record(CompanyId company, string entity) => StreamId.For(Category, $"{company}:{entity}");

    /// <summary>The values as a state or event stores them: null when there are none.</summary>
    /// <param name="values">The values.</param>
    public static CustomValues? OrNull(CustomValues? values) => values is { Count: > 0 } ? values : null;

    /// <summary>
    /// The stored values after a partial slot's changes (spec custom-fields decision 8): a key given sets its value,
    /// a key given as null clears it, a key left out keeps its value (a removed field's included). Null when none is left.
    /// </summary>
    /// <param name="stored">The stored values, or null.</param>
    /// <param name="changes">The changes as the kernel validated them (an empty text already null), or null for none.</param>
    public static CustomValues? Apply(CustomValues? stored, CustomValues? changes)
    {
        var result = stored ?? CustomValues.Empty;
        foreach (var (name, value) in changes ?? CustomValues.Empty)
        {
            result = value.ValueKind == JsonValueKind.Null ? result.Without(name) : result.With(name, value);
        }

        return OrNull(result);
    }
}

/// <summary>
/// Adds a custom field to an entity of the context's company (spec custom-fields CF1-CF12). Only a person may run it
/// (scope <c>setup.admin</c>). The field shows in the company's forms, REST, OpenAPI and MCP tools at once, with no
/// release and no restart, and every command of the entity validates its values from then on.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Entity">The entity: one that has a custom field slot (<c>customer</c>, <c>vendor</c>, <c>sales-invoice</c>).</param>
/// <param name="Name">The stable key: lowercase letters, digits and '_', starting with a letter, at most 40. Never reused, even after removal.</param>
/// <param name="Labels">The label by language; English is required, others optional (e.g. <c>et</c>).</param>
/// <param name="Type">The type; cannot change later.</param>
/// <param name="Required">True when every new record or document must have a value (existing ones are not touched).</param>
/// <param name="Min">Number or money only: the smallest value.</param>
/// <param name="Max">Number or money only: the largest value.</param>
/// <param name="MaxLength">Text only: the most characters, 1 to 2000.</param>
/// <param name="Decimals">Number or money only: the most decimals, 0 to 6; left out 6 for a number and 2 for money.</param>
/// <param name="Options">Option list only: the options, at least one, keys unique.</param>
/// <param name="LinkTo">Link only: the entity linked to, e.g. <c>customer</c>.</param>
/// <param name="Default">The value a create gets when it leaves the field out; must be valid for the field.</param>
/// <param name="Placement">Where the field shows; left out, in the main group at order 0.</param>
[ContractName("schema.add-field")]
[Keywords("en", "custom field", "new field")]
[Keywords("et", "lisaväli", "uus väli")]
[Label("en", "Add custom field")]
[Label("et", "Lisa lisaväli")]
public sealed record AddCustomField(
    Guid CommandId,
    [Label("en", "Entity"), Label("et", "Olem")] string Entity,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Labels"), Label("et", "Nimetused")] IReadOnlyDictionary<string, string> Labels,
    [Label("en", "Type"), Label("et", "Tüüp")] CustomFieldType Type,
    [Label("en", "Required"), Label("et", "Kohustuslik")] bool Required = false,
    [Label("en", "Minimum"), Label("et", "Miinimum")] decimal? Min = null,
    [Label("en", "Maximum"), Label("et", "Maksimum")] decimal? Max = null,
    [Label("en", "Max length"), Label("et", "Maksimaalne pikkus")] int? MaxLength = null,
    [Label("en", "Decimals"), Label("et", "Kümnendkohti")] int? Decimals = null,
    [Label("en", "Options"), Label("et", "Valikud")] IReadOnlyList<CustomFieldOption>? Options = null,
    [Label("en", "Links to"), Label("et", "Viitab")] string? LinkTo = null,
    [NotPersonalData("a custom field's default value: schema the company sets for every record, not a person's data")] [Label("en", "Default"), Label("et", "Vaikeväärtus")] JsonElement? Default = null,
    [Label("en", "Placement"), Label("et", "Paigutus")] CustomFieldPlacement? Placement = null) : Command(CommandId);

/// <summary>
/// Changes a custom field (spec custom-fields CF14-CF20). A member left out keeps its value. The type, the name, the
/// entity and the linked entity never change; options may be added and relabelled but not removed. Tightened rules
/// apply to new commands only: stored values are not checked again. Only a person may run it.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Entity">The entity.</param>
/// <param name="Name">The field; must exist and not be removed.</param>
/// <param name="Labels">The new labels (all of them; English required), or null to keep.</param>
/// <param name="Required">The new required flag, or null to keep.</param>
/// <param name="Min">The new minimum; null clears; left out keeps.</param>
/// <param name="Max">The new maximum; null clears; left out keeps.</param>
/// <param name="MaxLength">The new max length; null clears; left out keeps.</param>
/// <param name="Decimals">The new decimals (0 to 6), or null to keep.</param>
/// <param name="Options">The new options (every existing key must stay), or null to keep.</param>
/// <param name="Default">The new default, or null (left out) to keep it.</param>
/// <param name="Placement">The new placement, or null to keep.</param>
/// <param name="ClearDefault">True to remove the default; with <paramref name="Default"/> given too it is refused <see cref="CustomFieldErrorCodes.InvalidDefault"/> (field <c>clearDefault</c>).</param>
[ContractName("schema.update-field")]
[Label("en", "Change custom field")]
[Label("et", "Muuda lisavälja")]
public sealed record UpdateCustomField(
    Guid CommandId,
    [Label("en", "Entity"), Label("et", "Olem")] string Entity,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Labels"), Label("et", "Nimetused")] IReadOnlyDictionary<string, string>? Labels = null,
    [Label("en", "Required"), Label("et", "Kohustuslik")] bool? Required = null,
    [Label("en", "Minimum"), Label("et", "Miinimum")] Optional<decimal?>? Min = null,
    [Label("en", "Maximum"), Label("et", "Maksimum")] Optional<decimal?>? Max = null,
    [Label("en", "Max length"), Label("et", "Maksimaalne pikkus")] Optional<int?>? MaxLength = null,
    [Label("en", "Decimals"), Label("et", "Kümnendkohti")] int? Decimals = null,
    [Label("en", "Options"), Label("et", "Valikud")] IReadOnlyList<CustomFieldOption>? Options = null,
    [NotPersonalData("a custom field's default value: schema the company sets for every record, not a person's data")] [Label("en", "Default"), Label("et", "Vaikeväärtus")] JsonElement? Default = null,
    [Label("en", "Placement"), Label("et", "Paigutus")] CustomFieldPlacement? Placement = null,
    [Label("en", "Remove default"), Label("et", "Eemalda vaikeväärtus")] bool ClearDefault = false) : Command(CommandId);

/// <summary>
/// Removes a custom field (spec custom-fields CF21-CF22): it is hidden from the company's contracts and takes no new
/// values, while every stored value stays in the records, documents and their history. The name stays reserved.
/// Only a person may run it.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Entity">The entity.</param>
/// <param name="Name">The field; must exist and not be removed.</param>
[ContractName("schema.remove-field")]
[Label("en", "Remove custom field")]
[Label("et", "Eemalda lisaväli")]
public sealed record RemoveCustomField(
    Guid CommandId,
    [Label("en", "Entity"), Label("et", "Olem")] string Entity,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi")] string Name) : Command(CommandId);

/// <summary>Stable error codes of custom fields (spec custom-fields): of the <c>schema.*</c> commands, and of values on entity commands (field <c>custom.&lt;name&gt;</c>).</summary>
public static class CustomFieldErrorCodes
{
    /// <summary>A schema command was run by an agent, a plugin or the system (rule <c>person-required</c>, no field).</summary>
    [Text("en", "Only a person can change custom fields.")]
    [Text("et", "Lisavälju saab muuta ainult inimene.")]
    public const string NeedsPerson = "schema.needs-person";

    /// <summary>The entity has no custom field slot (field <c>entity</c>).</summary>
    [Text("en", "Custom fields cannot be added to {entity}.")]
    [Text("et", "Olemile {entity} ei saa lisavälju lisada.")]
    public const string UnknownEntity = "schema.unknown-entity";

    /// <summary>The field name breaks the name rule (field <c>name</c>).</summary>
    [Text("en", "A field name has lowercase letters, digits and '_', starts with a letter and has at most 40 characters.")]
    [Text("et", "Välja nimes on väiketähed, numbrid ja '_', see algab tähega ja on kuni 40 märki pikk.")]
    public const string InvalidName = "schema.invalid-field-name";

    /// <summary>A field with this name exists (rule <c>name-unique</c>) or was removed (rule <c>name-reserved</c>) (field <c>name</c>).</summary>
    [Text("en", "The entity already has a field {name}.")]
    [Text("et", "Olemil on väli {name} juba olemas.")]
    public const string FieldExists = "schema.field-exists";

    /// <summary>No active field has this name (field <c>name</c>).</summary>
    [Text("en", "There is no field {name}.")]
    [Text("et", "Välja {name} pole.")]
    public const string FieldNotFound = "schema.field-not-found";

    /// <summary>The English label is missing or blank (field <c>labels.en</c>).</summary>
    [Text("en", "The field needs an English label.")]
    [Text("et", "Väljal peab olema ingliskeelne nimetus.")]
    public const string LabelRequired = "schema.label-required";

    /// <summary>A label's language is not an ISO 639 code, or the label is blank or longer than 100 characters (field <c>labels.&lt;language&gt;</c> or <c>options[i].labels.&lt;language&gt;</c>).</summary>
    [Text("en", "A label is not valid.")]
    [Text("et", "Nimetus pole korrektne.")]
    public const string InvalidLabel = "schema.invalid-label";

    /// <summary>A rule was given that the type does not have, e.g. a max length on a number (field: the rule's member).</summary>
    [Text("en", "This rule does not apply to a field of this type.")]
    [Text("et", "See reegel ei kehti seda tüüpi väljale.")]
    public const string RuleNotForType = "schema.rule-not-for-type";

    /// <summary>A rule's value is out of its range: min above max, max length outside 1-2000, decimals outside 0-6, order outside 0-9999 (field: the rule's member).</summary>
    [Text("en", "The rule's value is out of range.")]
    [Text("et", "Reegli väärtus on lubatud vahemikust väljas.")]
    public const string InvalidRange = "schema.invalid-range";

    /// <summary>An option-list field without options (field <c>options</c>).</summary>
    [Text("en", "An option list needs at least one option.")]
    [Text("et", "Valikloendil peab olema vähemalt üks valik.")]
    public const string OptionsRequired = "schema.options-required";

    /// <summary>An option's key is malformed or given twice, or its English label is missing (field <c>options[i].key</c> or <c>options[i].labels.en</c>).</summary>
    [Text("en", "An option is not valid.")]
    [Text("et", "Valik pole korrektne.")]
    public const string InvalidOption = "schema.invalid-option";

    /// <summary>A change leaves out an existing option (field <c>options</c>, rule <c>options-kept</c>).</summary>
    [Text("en", "An option cannot be removed: stored values use it.")]
    [Text("et", "Valikut ei saa eemaldada: salvestatud väärtused kasutavad seda.")]
    public const string OptionRemoved = "schema.option-removed";

    /// <summary>A link field without an entity to link to, or with one that is not a record entity (field <c>linkTo</c>).</summary>
    [Text("en", "A link field needs an entity to link to.")]
    [Text("et", "Viiteväli vajab olemit, millele viidata.")]
    public const string LinkTargetUnknown = "schema.link-target-unknown";

    /// <summary>The default is not a valid value of the field (field <c>default</c>; rule: the value rule it breaks).</summary>
    [Text("en", "The default value is not valid for this field.")]
    [Text("et", "Vaikeväärtus ei sobi sellele väljale.")]
    public const string InvalidDefault = "schema.invalid-default";

    /// <summary>The entity already has <see cref="CustomFields.MaxFieldsPerEntity"/> fields, removed ones included (field <c>name</c>).</summary>
    [Text("en", "The entity has as many custom fields as it may have.")]
    [Text("et", "Olemil on juba lubatud arv lisavälju.")]
    public const string TooManyFields = "schema.too-many-fields";

    /// <summary>An option-list field with more than <see cref="CustomFields.MaxOptions"/> options (field <c>options</c>, rule <c>max-options</c>).</summary>
    [Text("en", "A field can have at most 200 options.")]
    [Text("et", "Väljal võib olla kuni 200 valikut.")]
    public const string TooManyOptions = "schema.too-many-options";

    /// <summary>Labels in more than <see cref="CustomFields.MaxLabelLanguages"/> languages (field <c>labels</c> or <c>options[i].labels</c>, rule <c>max-languages</c>).</summary>
    [Text("en", "Labels can be given in at most 20 languages.")]
    [Text("et", "Nimetusi saab anda kuni 20 keeles.")]
    public const string TooManyLabels = "schema.too-many-labels";

    /// <summary>The change would make the entity's field set larger than <see cref="CustomFields.MaxFieldSetBytes"/> (field <c>name</c>, rule <c>field-set-size</c>).</summary>
    [Text("en", "The entity's custom fields would take too much space; use fewer options or shorter labels.")]
    [Text("et", "Olemi lisaväljad võtaksid liiga palju ruumi; kasuta vähem valikuid või lühemaid nimetusi.")]
    public const string FieldSetTooLarge = "schema.field-set-too-large";

    /// <summary>A value for a field the entity does not have (field <c>custom.&lt;name&gt;</c>, rule <c>field-defined</c>).</summary>
    [Text("en", "There is no custom field {name}.")]
    [Text("et", "Lisavälja {name} pole.")]
    [NextStep("en", "A setup administrator can add the field.")]
    [NextStep("et", "Seadistuse administraator saab välja lisada.")]
    public const string UnknownField = "schema.unknown-field";

    /// <summary>A value for a removed field (field <c>custom.&lt;name&gt;</c>, rule <c>field-active</c>).</summary>
    [Text("en", "The custom field {name} was removed and takes no new values.")]
    [Text("et", "Lisaväli {name} on eemaldatud ega võta uusi väärtusi.")]
    public const string FieldRemoved = "schema.field-removed";

    /// <summary>A required field has no value (field <c>custom.&lt;name&gt;</c>, rule <c>required</c>).</summary>
    [Text("en", "{name} is required.")]
    [Text("et", "{name} on kohustuslik.")]
    public const string ValueRequired = "schema.value-required";

    /// <summary>A value of the wrong JSON type or form for the field (field <c>custom.&lt;name&gt;</c>, rule: the field type, e.g. <c>number</c>).</summary>
    [Text("en", "The value of {name} is not a valid {type}.")]
    [Text("et", "Välja {name} väärtus ei ole sobiv ({type}).")]
    public const string WrongType = "schema.value-wrong-type";

    /// <summary>A number or amount below the minimum (rule <c>min</c>) or above the maximum (rule <c>max</c>) (field <c>custom.&lt;name&gt;</c>).</summary>
    [Text("en", "The value of {name} is out of range.")]
    [Text("et", "Välja {name} väärtus on lubatud vahemikust väljas.")]
    public const string OutOfRange = "schema.value-out-of-range";

    /// <summary>A text longer than the field allows (field <c>custom.&lt;name&gt;</c>, rule <c>max-length</c>).</summary>
    [Text("en", "The value of {name} is too long.")]
    [Text("et", "Välja {name} väärtus on liiga pikk.")]
    public const string TooLong = "schema.value-too-long";

    /// <summary>A number or amount with more decimals than the field allows (field <c>custom.&lt;name&gt;</c>, rule <c>decimals</c>).</summary>
    [Text("en", "The value of {name} has too many decimals.")]
    [Text("et", "Välja {name} väärtusel on liiga palju kümnendkohti.")]
    public const string TooManyDecimals = "schema.value-too-many-decimals";

    /// <summary>An option key the field does not have (field <c>custom.&lt;name&gt;</c>, rule <c>options</c>).</summary>
    [Text("en", "The value of {name} is not one of its options.")]
    [Text("et", "Välja {name} väärtus ei ole üks selle valikutest.")]
    public const string UnknownOption = "schema.value-unknown-option";
}
