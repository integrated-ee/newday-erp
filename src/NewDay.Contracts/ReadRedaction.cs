using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The one generic redaction of read answers (spec docs/specs/agent-redaction.md decision 4): the JSON paths of a type's
/// <see cref="UntrustedTextAttribute"/> members, and their nulling in an answer. Pure: the paths are a function of the
/// type, and applying them twice changes nothing more (AR104).
/// </summary>
public static class ReadRedaction
{
    private static readonly ConcurrentDictionary<Type, Shape> Shapes = new();

    /// <summary>The JSON paths of the type's untrusted members (e.g. <c>lines[].remittanceText</c>); cached and pure.</summary>
    /// <param name="type">The answer's CLR type.</param>
    public static IReadOnlyList<string> Paths(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return ShapeOf(type).Paths;
    }

    /// <summary>
    /// The paths a redacted reader may not read as they are: the untrusted paths and the paths of the stored commands
    /// (redacted by their own command type), e.g. <c>steps[].input</c>; cached and pure.
    /// </summary>
    /// <param name="type">The answer's CLR type.</param>
    public static IReadOnlyList<string> CoveredPaths(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return ShapeOf(type).Covered;
    }

    /// <summary>True when a value of the type has anything to redact (an untrusted path or a stored command).</summary>
    /// <param name="type">The answer's CLR type.</param>
    public static bool Redacts(Type type) => CoveredPaths(type).Count > 0;

    /// <summary>Sets every untrusted path of <paramref name="type"/> in <paramref name="answer"/> to JSON null; returns the paths it covered.</summary>
    /// <param name="answer">The serialized answer.</param>
    /// <param name="type">Its CLR type.</param>
    public static IReadOnlyList<string> Apply(JsonNode answer, Type type) => Apply(answer, type, commandType: null);

    /// <summary>
    /// As <see cref="Apply(JsonNode, Type)"/>, and also redacts every stored command of the answer (a member marked
    /// <see cref="PersonalDataCommandAttribute"/>, e.g. <c>ProposedStep.Input</c>) by the untrusted paths of the command type
    /// its sibling names; a stored command whose type <paramref name="commandType"/> does not know is nulled whole (decision 6).
    /// </summary>
    /// <param name="answer">The serialized answer.</param>
    /// <param name="type">Its CLR type.</param>
    /// <param name="commandType">The command type of a contract name, or null when none is installed; null leaves stored commands as they are.</param>
    /// <returns>The static paths of the type, then the paths of the stored commands found in the answer.</returns>
    public static IReadOnlyList<string> Apply(JsonNode answer, Type type, Func<string, Type?>? commandType)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(type);
        var shape = ShapeOf(type);
        foreach (var path in shape.Segments)
        {
            Null(answer, path, 0);
        }

        if (commandType is null || shape.Commands.Count == 0)
        {
            return shape.Paths;
        }

        var paths = new List<string>(shape.Paths);
        foreach (var stored in shape.Commands)
        {
            foreach (var holder in Holders(answer, stored.Parent, 0))
            {
                if (!holder.TryGetPropertyValue(stored.Member, out var input) || input is null)
                {
                    continue;
                }

                var name = holder.TryGetPropertyValue(stored.CommandMember, out var named) && named is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
                if (name is null || commandType(name) is not { } command)
                {
                    holder[stored.Member] = null;
                    Add(paths, stored.Path);
                    continue;
                }

                foreach (var inner in Apply(input, command, commandType))
                {
                    Add(paths, stored.Path + "." + inner);
                }
            }
        }

        return paths;
    }

    private static void Add(List<string> paths, string path)
    {
        if (!paths.Contains(path, StringComparer.Ordinal))
        {
            paths.Add(path);
        }
    }

    private static Shape ShapeOf(Type type) => Shapes.GetOrAdd(type, static t =>
    {
        var paths = new List<string[]>();
        var commands = new List<StoredCommand>();
        Walk(t, [], [], paths, commands);
        IReadOnlyList<string> joined = [.. paths.Select(Join).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        return new Shape(
            joined,
            [.. paths],
            commands,
            [.. joined.Concat(commands.Select(c => c.Path)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
    });

    private static void Walk(Type type, List<string> prefix, HashSet<Type> onPath, List<string[]> paths, List<StoredCommand> commands)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (!IsComposite(type) || !onPath.Add(type))
        {
            return;
        }

        var members = ReadMembers.Of(type);
        var properties = JsonProperties(type);
        foreach (var property in properties)
        {
            if (property.AttributeProvider is not MemberInfo info)
            {
                continue;
            }

            var attributes = members.FirstOrDefault(m => string.Equals(m.Property.Name, info.Name, StringComparison.Ordinal))?.Attributes
                ?? [.. info.GetCustomAttributes(inherit: false).OfType<Attribute>()];
            if (attributes.OfType<UntrustedTextAttribute>().Any())
            {
                paths.Add([.. prefix, property.Name]);
                continue;
            }

            if (attributes.OfType<PersonalDataCommandAttribute>().FirstOrDefault() is { } stored)
            {
                if (properties.FirstOrDefault(p => p.AttributeProvider is MemberInfo s && string.Equals(s.Name, stored.CommandMember, StringComparison.Ordinal)) is { } sibling)
                {
                    commands.Add(new StoredCommand([.. prefix], property.Name, sibling.Name, Join([.. prefix, property.Name])));
                }

                continue;
            }

            var memberType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (ElementOf(memberType) is { } element)
            {
                prefix.Add(property.Name + "[]");
                Walk(element, prefix, onPath, paths, commands);
                prefix.RemoveAt(prefix.Count - 1);
            }
            else if (IsComposite(memberType))
            {
                prefix.Add(property.Name);
                Walk(memberType, prefix, onPath, paths, commands);
                prefix.RemoveAt(prefix.Count - 1);
            }
        }

        onPath.Remove(type);
    }

    private static IList<JsonPropertyInfo> JsonProperties(Type type)
    {
        try
        {
            var info = ContractJson.Options.GetTypeInfo(type);
            return info.Kind == JsonTypeInfoKind.Object ? info.Properties : [];
        }
        catch (NotSupportedException)
        {
            return [];
        }
        catch (InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>A type whose members the walk enters: a class or struct of our own, not text, not a collection.</summary>
    private static bool IsComposite(Type type) =>
        type != typeof(string)
        && !type.IsPrimitive
        && !type.IsEnum
        && !type.IsArray
        && type.Namespace?.StartsWith("NewDay", StringComparison.Ordinal) == true
        && ElementOf(type) is null;

    /// <summary>The element type of a list or array (never of a dictionary or text); null for anything else.</summary>
    private static Type? ElementOf(Type type)
    {
        if (type == typeof(string))
        {
            return null;
        }

        if (type.IsArray)
        {
            return type.GetElementType();
        }

        if (!typeof(IEnumerable).IsAssignableFrom(type) && !(type.IsInterface && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)))
        {
            return null;
        }

        Type[] interfaces = [.. type.GetInterfaces(), .. type.IsInterface ? [type] : Array.Empty<Type>()];
        if (interfaces.Any(i => i.IsGenericType && (i.GetGenericTypeDefinition() == typeof(IDictionary<,>) || i.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>))))
        {
            return null;
        }

        return interfaces.FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
    }

    private static string Join(IEnumerable<string> segments) => string.Join('.', segments);

    /// <summary>Sets the member a path ends in to null wherever the path reaches; a member the JSON leaves out stays out.</summary>
    private static void Null(JsonNode? node, string[] path, int at)
    {
        if (node is not JsonObject obj)
        {
            return;
        }

        var segment = path[at];
        var list = segment.EndsWith("[]", StringComparison.Ordinal);
        var name = list ? segment[..^2] : segment;
        if (!obj.TryGetPropertyValue(name, out var child))
        {
            return;
        }

        if (at == path.Length - 1)
        {
            obj[name] = null;
        }
        else if (!list)
        {
            Null(child, path, at + 1);
        }
        else if (child is JsonArray array)
        {
            foreach (var item in array)
            {
                Null(item, path, at + 1);
            }
        }
    }

    /// <summary>The objects a parent path reaches (the answer itself for an empty one).</summary>
    private static IEnumerable<JsonObject> Holders(JsonNode? node, string[] parent, int at)
    {
        if (node is not JsonObject obj)
        {
            return [];
        }

        if (at == parent.Length)
        {
            return [obj];
        }

        var segment = parent[at];
        var list = segment.EndsWith("[]", StringComparison.Ordinal);
        var name = list ? segment[..^2] : segment;
        if (!obj.TryGetPropertyValue(name, out var child))
        {
            return [];
        }

        return !list
            ? Holders(child, parent, at + 1)
            : child is JsonArray array ? [.. array.SelectMany(item => Holders(item, parent, at + 1))] : [];
    }

    private sealed record Shape(IReadOnlyList<string> Paths, IReadOnlyList<string[]> Segments, IReadOnlyList<StoredCommand> Commands, IReadOnlyList<string> Covered);

    private sealed record StoredCommand(string[] Parent, string Member, string CommandMember, string Path);
}
