using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>
/// JSON settings for the WebAssembly plugin boundary (spec <c>docs/specs/wasm-plugin-host.md</c> decision 6).
/// Every <see cref="decimal"/> is serialized as an invariant string (e.g. <c>"1.005"</c>) so partner plugins never
/// receive money as binary floating-point numbers; deserialization accepts both JSON strings and JSON numbers.
/// </summary>
public static class PluginJson
{
    /// <summary>Shared read-only options for plugin inputs, outputs and host function payloads.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    /// <summary>
    /// Read-only options for a command a plugin sends or fills in (spec erratum #854): <see cref="Options"/> made as strict as those
    /// the API reads a command with. A member the command does not have, one written twice or in another case, a missing
    /// required one, null where the command takes none and an enum's number are refused. A number may still be a string:
    /// plugins get decimals so and send them so.
    /// </summary>
    public static JsonSerializerOptions CommandOptions { get; } = CreateCommandOptions();

    /// <summary>
    /// Read-only options for a provider's answer (docs/specs/slice-4/period-close.md erratum #909, PC106): <see cref="Options"/>, but
    /// a member the answer needs is neither left out nor null. A member the answer does not have is still ignored.
    /// </summary>
    public static JsonSerializerOptions AnswerOptions { get; } = CreateAnswerOptions();

    /// <summary>Serializes <paramref name="value"/> using <see cref="Options"/>.</summary>
    /// <param name="value">The value to serialize.</param>
    public static string Serialize(object? value) =>
        value is null ? "null" : JsonSerializer.Serialize(value, value.GetType(), Options);

    /// <summary>Serializes <paramref name="value"/> into a <see cref="JsonElement"/> using <see cref="Options"/>.</summary>
    /// <param name="value">The value to serialize.</param>
    public static JsonElement SerializeToElement(object? value) =>
        value is null
            ? JsonDocument.Parse("null").RootElement.Clone()
            : JsonSerializer.SerializeToElement(value, value.GetType(), Options);

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false,
            AllowOutOfOrderMetadataProperties = true,
            RespectNullableAnnotations = false,
            RespectRequiredConstructorParameters = false,

            // A plugin tells a member left out from one given as null, and gives back a command that says the same.
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { KernelJson.SkipLeftOutOptionals } },
        };
        options.Converters.Add(new DecimalAsStringConverter());
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower));
        options.Converters.Add(new PluginStreamIdConverter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    private static JsonSerializerOptions CreateAnswerOptions()
    {
        var options = new JsonSerializerOptions(Options) { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    private static JsonSerializerOptions CreateCommandOptions()
    {
        var options = new JsonSerializerOptions(Options)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            PropertyNameCaseInsensitive = false,
            AllowDuplicateProperties = false,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
        };

        // Earlier converters win.
        options.Converters.Insert(0, new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower, allowIntegerValues: false));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>
    /// Writes <see cref="decimal"/> as a canonical invariant string (no binary float conversion) and reads either a
    /// string or a JSON number back into <see cref="decimal"/>.
    /// </summary>
    private sealed class DecimalAsStringConverter : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var text = reader.GetString();
                if (decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed))
                {
                    return parsed;
                }

                throw new JsonException($"Invalid decimal string '{text}'.");
            }

            if (reader.TokenType == JsonTokenType.Number)
            {
                return reader.GetDecimal();
            }

            throw new JsonException($"Expected a decimal string or number, got {reader.TokenType}.");
        }

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Serializes <see cref="StreamId"/> as <c>{"category":"...","key":"..."}</c> and accepts either that object or <c>"category/key"</c>.</summary>
    private sealed class PluginStreamIdConverter : JsonConverter<StreamId>
    {
        public override StreamId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var raw = reader.GetString() ?? throw new JsonException("Stream id string is null.");
                try
                {
                    return StreamId.Parse(raw);
                }
                catch (Exception ex) when (ex is ArgumentException or FormatException)
                {
                    throw new JsonException($"Invalid stream id '{raw}': {ex.Message}", ex);
                }
            }

            if (reader.TokenType != JsonTokenType.StartObject)
            {
                throw new JsonException("Expected a stream id object or 'category/key' string.");
            }

            string? category = null;
            string? key = null;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    throw new JsonException("Expected property name in stream id object.");
                }

                var name = reader.GetString();
                if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                {
                    throw new JsonException($"Stream id property '{name}' must be a string.");
                }

                if (string.Equals(name, "category", StringComparison.OrdinalIgnoreCase))
                {
                    category = reader.GetString();
                }
                else if (string.Equals(name, "key", StringComparison.OrdinalIgnoreCase))
                {
                    key = reader.GetString();
                }
                else
                {
                    throw new JsonException($"Unknown stream id property '{name}'.");
                }
            }

            if (string.IsNullOrEmpty(category) || string.IsNullOrEmpty(key))
            {
                throw new JsonException("Stream id requires non-empty category and key.");
            }

            try
            {
                return new StreamId(category, key);
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException)
            {
                throw new JsonException($"Invalid stream id: {ex.Message}", ex);
            }
        }

        public override void Write(Utf8JsonWriter writer, StreamId value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("category", value.Category);
            writer.WriteString("key", value.Key);
            writer.WriteEndObject();
        }
    }
}
