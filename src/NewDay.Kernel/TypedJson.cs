using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace NewDay.Kernel;

/// <summary>JSON from outside, walked along the type it is read as: which value belongs to which member.</summary>
public static class TypedJson
{
    /// <summary>True when a list inside <paramref name="value"/> has a null for an item, which no list takes.</summary>
    /// <param name="type">The type <paramref name="value"/> is read as.</param>
    /// <param name="value">The JSON.</param>
    /// <param name="options">The options it is read with.</param>
    public static bool HasNullItem(Type type, JsonElement value, JsonSerializerOptions options) =>
        Walk(type, value, options).Any(v => v.InList && v.Value.ValueKind == JsonValueKind.Null && !v.Type.IsValueType);

    /// <summary>Every value inside <paramref name="value"/>, from the outside in, each with its type and its place.</summary>
    /// <param name="type">The type <paramref name="value"/> is read as.</param>
    /// <param name="value">The JSON.</param>
    /// <param name="options">The options it is read with.</param>
    /// <param name="path">Where <paramref name="value"/> is; empty for the whole.</param>
    internal static IEnumerable<TypedJsonValue> Walk(Type type, JsonElement value, JsonSerializerOptions options, string path = "")
    {
        var info = InfoOf(type, options);
        return (info.Kind, value.ValueKind) switch
        {
            // Without regard to case, as an answer is read; a command is read with exact names before.
            (JsonTypeInfoKind.Object, JsonValueKind.Object) => value.EnumerateObject()
                .SelectMany(m => info.Properties.FirstOrDefault(p => string.Equals(p.Name, m.Name, StringComparison.OrdinalIgnoreCase)) is { } p
                    ? At(Join(path, p.Name), p.PropertyType, m.Value, p)
                    : []),
            (JsonTypeInfoKind.Dictionary, JsonValueKind.Object) => value.EnumerateObject()
                .SelectMany(entry => At(Join(path, entry.Name), info.ElementType!, entry.Value)),
            (JsonTypeInfoKind.Enumerable, JsonValueKind.Array) => value.EnumerateArray()
                .SelectMany((item, i) => At(FormattableString.Invariant($"{path}[{i}]"), info.ElementType!, item, inList: true)),
            _ => [],
        };

        IEnumerable<TypedJsonValue> At(string path, Type type, JsonElement value, JsonPropertyInfo? member = null, bool inList = false) =>
            Walk(type, value, options, path).Prepend(new(path, type, value, member, inList));

        static string Join(string path, string name) => path.Length == 0 ? name : path + "." + name;
    }

    /// <summary>How a type is read, whether or not its value may be null or left out.</summary>
    /// <param name="type">The type.</param>
    /// <param name="options">The options it is read with.</param>
    internal static JsonTypeInfo InfoOf(Type type, JsonSerializerOptions options)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return OptionalJsonConverterFactory.IsOptional(type) ? InfoOf(type.GetGenericArguments()[0], options) : options.GetTypeInfo(type);
    }
}

/// <summary>A value inside JSON from outside.</summary>
/// <param name="Path">Where it is, e.g. <c>lines[0].unitPrice</c>.</param>
/// <param name="Type">The type it is read as.</param>
/// <param name="Value">The JSON.</param>
/// <param name="Member">The member it is the value of; null for an item of a list or a dictionary.</param>
/// <param name="InList">True for an item of a list.</param>
internal readonly record struct TypedJsonValue(string Path, Type Type, JsonElement Value, JsonPropertyInfo? Member, bool InList);
