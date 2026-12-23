using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>JSON from a plugin, walked along the type it is read as: which value belongs to which member.</summary>
internal static class TypedJson
{
    /// <summary>Every value inside <paramref name="value"/>, from the outside in, each with its type and its place.</summary>
    /// <param name="type">The type <paramref name="value"/> is read as.</param>
    /// <param name="value">The JSON.</param>
    /// <param name="path">Where <paramref name="value"/> is; empty for the whole.</param>
    internal static IEnumerable<TypedJsonValue> Walk(Type type, JsonElement value, string path = "")
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (OptionalJsonConverterFactory.IsOptional(type))
        {
            return Walk(type.GetGenericArguments()[0], value, path);
        }

        var info = PluginJson.Options.GetTypeInfo(type);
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

        static IEnumerable<TypedJsonValue> At(string path, Type type, JsonElement value, JsonPropertyInfo? member = null, bool inList = false) =>
            Walk(type, value, path).Prepend(new(path, type, value, member, inList));

        static string Join(string path, string name) => path.Length == 0 ? name : path + "." + name;
    }
}

/// <summary>A value inside a plugin's JSON.</summary>
/// <param name="Path">Where it is, e.g. <c>lines[0].unitPrice</c>.</param>
/// <param name="Type">The type it is read as.</param>
/// <param name="Value">The JSON.</param>
/// <param name="Member">The member it is the value of; null for an item of a list or a dictionary.</param>
/// <param name="InList">True for an item of a list.</param>
internal readonly record struct TypedJsonValue(string Path, Type Type, JsonElement Value, JsonPropertyInfo? Member, bool InList);
