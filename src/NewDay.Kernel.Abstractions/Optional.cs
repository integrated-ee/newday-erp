using System.Text.Json;
using System.Text.Json.Serialization;

namespace NewDay.Kernel;

/// <summary>
/// A command member that tells "left out" from "given", so a partial change can clear a value. The member
/// is declared <c>Optional&lt;T&gt;?</c>: left out it is null and keeps the stored value; given as JSON
/// <c>null</c> it is an <c>Optional</c> whose <see cref="Value"/> is null, which clears; given with a value
/// it sets it (slice-1-hardening H8–H10). Presence is read at the contract boundary by the JSON converter,
/// so a handler sees it as plain data and stays pure. The schema of such a member is the schema of
/// <typeparamref name="T"/> made nullable, and the member is never required.
/// </summary>
/// <remarks>
/// In C#, leave the argument out (or pass null) to keep; <c>Optional.Of(value)</c> gives a value and
/// <see cref="Optional.Clear{T}"/> clears. Kernel serialization writes a given member (null as <c>null</c>)
/// and leaves a left-out member out, so a stored command reads back the same.
/// </remarks>
/// <typeparam name="T">The member's type; nullable (<c>string?</c>, <c>int?</c>) so null can be given.</typeparam>
/// <param name="Value">The value given; null clears.</param>
[JsonConverter(typeof(OptionalJsonConverterFactory))]
public sealed record Optional<T>(T Value);

/// <summary>Makes <see cref="Optional{T}"/> members.</summary>
public static class Optional
{
    /// <summary>A member given with <paramref name="value"/>.</summary>
    /// <param name="value">The value.</param>
    public static Optional<string?> Of(string? value) => new(value);

    /// <summary>A member given with <paramref name="value"/>.</summary>
    /// <param name="value">The value.</param>
    public static Optional<int?> Of(int? value) => new(value);

    /// <summary>A member given with <paramref name="value"/>.</summary>
    /// <param name="value">The value.</param>
    public static Optional<long?> Of(long? value) => new(value);

    /// <summary>A member given with <paramref name="value"/>.</summary>
    /// <param name="value">The value.</param>
    public static Optional<decimal?> Of(decimal? value) => new(value);

    /// <summary>A member given with <paramref name="value"/>.</summary>
    /// <param name="value">The value.</param>
    public static Optional<bool?> Of(bool? value) => new(value);

    /// <summary>A member given with <paramref name="value"/>.</summary>
    /// <param name="value">The value.</param>
    public static Optional<Guid?> Of(Guid? value) => new(value);

    /// <summary>A member given with <paramref name="value"/>.</summary>
    /// <param name="value">The value.</param>
    public static Optional<DateOnly?> Of(DateOnly? value) => new(value);

    /// <summary>A member given as null: it clears the stored value.</summary>
    /// <typeparam name="T">The member's type (nullable).</typeparam>
    public static Optional<T> Clear<T>() => new(default!);
}

/// <summary>Reads and writes <see cref="Optional{T}"/> as its value: a JSON member present means given, null included.</summary>
public sealed class OptionalJsonConverterFactory : JsonConverterFactory
{
    /// <summary>True for <see cref="Optional{T}"/>.</summary>
    /// <param name="type">A type.</param>
    public static bool IsOptional(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Optional<>);
    }

    /// <inheritdoc/>
    public override bool CanConvert(Type typeToConvert) => IsOptional(typeToConvert);

    /// <inheritdoc/>
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        return (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]))!;
    }

    private sealed class Converter<T> : JsonConverter<Optional<T>>
    {
        // A JSON null reaches Read, so a member given as null is told from one left out (which stays null).
        public override bool HandleNull => true;

        public override Optional<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
            {
                return new Optional<T>(default!);
            }

            // Through the value's own converter, so a wrong value is refused on this member's path (e.g.
            // "paymentTermsDays", not the root of a nested read).
            var converter = (JsonConverter<T>)options.GetConverter(typeof(T));
            return new Optional<T>(converter.Read(ref reader, typeof(T), options)!);
        }

        public override void Write(Utf8JsonWriter writer, Optional<T> value, JsonSerializerOptions options)
        {
            if (value is not null && value.Value is not null)
            {
                JsonSerializer.Serialize(writer, value.Value, options);
            }
            else
            {
                writer.WriteNullValue();
            }
        }
    }
}
