using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace NewDay.Kernel;

/// <summary>
/// The JSON settings for commands, events and results. Commands and events are written with their
/// runtime type and a <c>$type</c> member holding the contract name, so a property declared as
/// <see cref="Command"/> or <see cref="Event"/> keeps all its data.
/// </summary>
public static class KernelJson
{
    /// <summary>Shared options: camelCase, strict about unmapped members, polymorphic commands and events. Keeps decimal scale.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions(canonical: false);

    /// <summary>
    /// Options for comparison and idempotency fingerprints only: like <see cref="Options"/>, but decimals
    /// are written without trailing zeros so equal values (1.50m, 1.5m) compare equal. Never use them to
    /// store data: they lose the scale.
    /// </summary>
    public static JsonSerializerOptions CanonicalOptions { get; } = CreateOptions(canonical: true);

    /// <summary>
    /// <see cref="Options"/> made strict for what a caller writes: a number is a JSON number (<c>"100"</c> is refused), a member's name
    /// matches exactly and is written once, and an enum is given by its name. Every surface reads and writes with them
    /// (<c>ContractJson</c>), and a schedule reads its steps with them.
    /// </summary>
    public static JsonSerializerOptions InputOptions { get; } = CreateInputOptions();

    /// <summary>Serializes any value with <see cref="Options"/>.</summary>
    /// <param name="value">The value.</param>
    public static string Serialize(object? value) =>
        value is null ? "null" : JsonSerializer.Serialize(value, value.GetType(), Options);

    /// <summary>Serializes any value with <see cref="CanonicalOptions"/>, for comparisons and fingerprints.</summary>
    /// <param name="value">The value.</param>
    public static string Canonical(object? value) =>
        value is null ? "null" : JsonSerializer.Serialize(value, value.GetType(), CanonicalOptions);

    private static JsonSerializerOptions CreateOptions(bool canonical)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            WriteIndented = false,

            // Clients (MCP, REST) may send a polymorphic discriminator such as "kind" after other members.
            AllowOutOfOrderMetadataProperties = true,

            // An Optional<T> member left out is written left out, so a stored command reads back the same.
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { SkipLeftOutOptionals } },
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower));
        if (canonical)
        {
            options.Converters.Add(new NormalizedDecimalConverter());
            options.Converters.Add(new CanonicalJsonElementConverter());
        }

        options.Converters.Add(new StreamIdConverter());
        options.Converters.Add(new ContractConverter<Command>());
        options.Converters.Add(new ContractConverter<Event>());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    private static JsonSerializerOptions CreateInputOptions()
    {
        var options = new JsonSerializerOptions(Options)
        {
            NumberHandling = JsonNumberHandling.Strict,
            AllowDuplicateProperties = false,

            // The web defaults match member names case-insensitively; a schema names them exactly.
            PropertyNameCaseInsensitive = false,
        };

        // Earlier converters win: enums are kebab-case names only, never their integer values.
        options.Converters.Insert(0, new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower, allowIntegerValues: false));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>
    /// Writes an <see cref="Optional{T}"/> member only when it was given (null included), so left out and given as null stay two
    /// things. A resolver modifier, for every setting a command is written with.
    /// </summary>
    /// <param name="typeInfo">The type to write.</param>
    public static void SkipLeftOutOptionals(JsonTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (typeInfo.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }

        foreach (var property in typeInfo.Properties)
        {
            if (OptionalJsonConverterFactory.IsOptional(property.PropertyType))
            {
                property.ShouldSerialize = static (_, value) => value is not null;
            }
        }
    }

    /// <summary>
    /// A stream id as its object (<c>{"category":…,"key":…}</c>, as before), and as a dictionary key its text form
    /// <c>{category}/{key}</c>, so a map by stream (e.g. a kernel's streams) can be written and compared.
    /// </summary>
    private sealed class StreamIdConverter : JsonConverter<StreamId>
    {
        public override StreamId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                throw new JsonException("A stream id is an object with category and key.");
            }

            string? category = null;
            string? key = null;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    throw new JsonException("A stream id is an object with category and key.");
                }

                var name = reader.GetString();
                if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                {
                    throw new JsonException($"A stream id's '{name}' must be a string.");
                }

                switch (name?.ToLowerInvariant())
                {
                    case "category":
                        category = reader.GetString();
                        break;
                    case "key":
                        key = reader.GetString();
                        break;
                    default:
                        throw new JsonException($"A stream id has no member '{name}'.");
                }
            }

            if (category is null || key is null)
            {
                throw new JsonException("A stream id needs category and key.");
            }

            return Guarded(() => new StreamId(category, key));
        }

        public override void Write(Utf8JsonWriter writer, StreamId value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("category", value.Category);
            writer.WriteString("key", value.Key);
            writer.WriteEndObject();
        }

        public override StreamId ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var text = reader.GetString() ?? throw new JsonException("A stream id key must be text.");
            return Guarded(() => StreamId.Parse(text));
        }

        /// <summary>Turns a stream id's own validation failures into a <see cref="JsonException"/> (a 400, not a 500).</summary>
        private static StreamId Guarded(Func<StreamId> make)
        {
            try
            {
                return make();
            }
            catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException)
            {
                throw new JsonException("Not a valid stream id: " + e.Message, e);
            }
        }

        public override void WriteAsPropertyName(Utf8JsonWriter writer, StreamId value, JsonSerializerOptions options) =>
            writer.WritePropertyName(value.ToString());
    }

    /// <summary>Writes decimals without trailing zeros, so 1.50m and 1.5m (equal values) serialize alike.</summary>
    private sealed class NormalizedDecimalConverter : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDecimal();

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value / 1.0000000000000000000000000000m);
    }

    /// <summary>
    /// Writes arbitrary <see cref="JsonElement"/> trees (e.g. <see cref="PartnerCommand.Payload"/>) canonically for
    /// idempotency fingerprinting: object keys sorted ordinally and numeric tokens normalized via <see cref="decimal"/>
    /// without trailing fractional zeros so reordered keys or <c>80.50</c> vs <c>80.5</c> produce the same fingerprint (#552).
    /// </summary>
    private sealed class CanonicalJsonElementConverter : JsonConverter<JsonElement>
    {
        public override JsonElement Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            JsonElement.ParseValue(ref reader);

        public override void Write(Utf8JsonWriter writer, JsonElement value, JsonSerializerOptions options)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (var prop in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(prop.Name);
                        Write(writer, prop.Value, options);
                    }

                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    foreach (var item in value.EnumerateArray())
                    {
                        Write(writer, item, options);
                    }

                    writer.WriteEndArray();
                    break;
                case JsonValueKind.Number when value.TryGetDecimal(out var dec):
                    writer.WriteNumberValue(dec / 1.0000000000000000000000000000m);
                    break;
                default:
                    value.WriteTo(writer);
                    break;
            }
        }
    }

    /// <summary>Writes a value declared as <typeparamref name="TBase"/> as its runtime type, tagged with its contract name.</summary>
    private sealed class ContractConverter<TBase> : JsonConverter<TBase>
        where TBase : class
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(TBase);

        public override TBase Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException($"Deserialize a concrete {typeof(TBase).Name} type; resolve it from its contract name with ModuleCatalog.");

        public override void Write(Utf8JsonWriter writer, TBase value, JsonSerializerOptions options)
        {
            var type = value.GetType();
            using var document = JsonSerializer.SerializeToDocument(value, type, options);
            var contractName = value switch
            {
                PartnerCommand pc => pc.ContractName,
                PartnerEvent pe => pe.EventType,
                _ => ContractNameAttribute.Of(type) ?? type.FullName,
            };
            writer.WriteStartObject();
            writer.WriteString("$type", contractName);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                property.WriteTo(writer);
            }

            writer.WriteEndObject();
        }
    }
}
