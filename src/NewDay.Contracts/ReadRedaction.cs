using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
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

    /// <summary>
    /// How a stored command is read to see that its type describes it: in any casing, as it may have been stored, and a null is no text, so
    /// one that the type does not allow (a redacted member, say) changes nothing.
    /// </summary>
    private static readonly JsonSerializerOptions StoredInput = Reading(whole: true);

    /// <summary>As <see cref="StoredInput"/>, for the arguments of a schedule's step: they leave out the command id and what the schedule fills in.</summary>
    private static readonly JsonSerializerOptions StoredArguments = Reading(whole: false);

    /// <summary>How a stored command held as text is written back: its letters as they were, since the answer escapes the text once more.</summary>
    private static readonly JsonSerializerOptions AsText = new(KernelJson.Options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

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
    /// As <see cref="Apply(JsonNode, Type)"/>, and also redacts every stored command of the answer by the command type its sibling
    /// names, as <see cref="ApplyStored(JsonNode, string?, Func{string, Type?})"/> does: a member marked
    /// <see cref="PersonalDataCommandAttribute"/> (<c>ProposedStep.Input</c>) or <see cref="StoredArgumentsAttribute"/>
    /// (<c>ScheduledStep.Arguments</c>), also one inside another. Where that says null, the member is nulled whole (decision 6).
    /// A text member with either marker holds that JSON as text (<c>ScheduleStepView.Arguments</c>) and stays text.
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
            Null(answer, path);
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
                var command = TextOf(holder, stored.CommandMember);
                foreach (var member in Named(holder, stored.Member))
                {
                    if (holder[member] is not { } input)
                    {
                        continue;
                    }

                    var hidden = stored.IsText
                        ? ApplyText(holder, member, command, commandType, stored.ReadAs)
                        : ApplyStored(input, command, commandType, stored.ReadAs);
                    if (hidden is null)
                    {
                        holder[member] = null;
                        Add(paths, stored.Path);
                        continue;
                    }

                    foreach (var inner in hidden)
                    {
                        Add(paths, stored.Path + "." + inner);
                    }
                }
            }
        }

        return paths;
    }

    /// <summary>
    /// Redacts one stored command, as an approval stores it, by the untrusted paths of its type; returns the paths it covered, within
    /// the command. Null when nothing says which of its texts came from outside: no installed module registers the command, or the
    /// JSON does not read as its type (stored by another version of it, say). Nothing of it may be shown then (decision 6).
    /// </summary>
    /// <param name="input">The stored command's JSON.</param>
    /// <param name="command">Its contract name, or null when it has none.</param>
    /// <param name="commandType">The command type of a contract name, or null when none is installed.</param>
    public static IReadOnlyList<string>? ApplyStored(JsonNode input, string? command, Func<string, Type?> commandType)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(commandType);
        return ApplyStored(input, command, commandType, StoredInput);
    }

    private static IReadOnlyList<string>? ApplyStored(JsonNode input, string? command, Func<string, Type?> commandType, JsonSerializerOptions readAs)
    {
        if (command is null || commandType(command) is not { } type)
        {
            return null;
        }

        try
        {
            return input.Deserialize(type, readAs) is null ? null : Apply(input, type, commandType);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException or FormatException)
        {
            // A member that the type does not have, or has as something else, or that is given twice.
            return null;
        }
    }

    /// <summary>As <see cref="ApplyStored(JsonNode, string?, Func{string, Type?})"/>, for a command held as text; one with nothing to hide stays as it is, to the letter.</summary>
    private static IReadOnlyList<string>? ApplyText(JsonObject holder, string member, string? command, Func<string, Type?> commandType, JsonSerializerOptions readAs)
    {
        JsonNode? input;
        try
        {
            input = holder[member] is JsonValue value && value.TryGetValue<string>(out var text) ? JsonNode.Parse(text) : null;
        }
        catch (JsonException)
        {
            input = null;
        }

        if (input is null || ApplyStored(input, command, commandType, readAs) is not { } hidden)
        {
            return null;
        }

        if (hidden.Count > 0)
        {
            holder[member] = input.ToJsonString(AsText);
        }

        return hidden;
    }

    private static JsonSerializerOptions Reading(bool whole)
    {
        var options = new JsonSerializerOptions(KernelJson.Options) { RespectNullableAnnotations = false, RespectRequiredConstructorParameters = whole };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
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

            if (StoredAs(attributes) is { } stored)
            {
                if (properties.FirstOrDefault(p => p.AttributeProvider is MemberInfo s && string.Equals(s.Name, stored.CommandMember, StringComparison.Ordinal)) is { } sibling)
                {
                    commands.Add(new StoredCommand([.. prefix], property.Name, sibling.Name, Join([.. prefix, property.Name]), stored.ReadAs, property.PropertyType == typeof(string)));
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

    /// <summary>For a member that holds a stored command: the member that names the command, and how it is read. Null for any other member.</summary>
    private static (string CommandMember, JsonSerializerOptions ReadAs)? StoredAs(IReadOnlyList<Attribute> attributes) =>
        attributes.OfType<PersonalDataCommandAttribute>().FirstOrDefault() is { } input ? (input.CommandMember, StoredInput)
        : attributes.OfType<StoredArgumentsAttribute>().FirstOrDefault() is { } arguments ? (arguments.CommandMember, StoredArguments)
        : null;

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

    /// <summary>
    /// The object's members of that name in whatever casing, as they are written there. A stored command has the names its caller typed. A
    /// schedule's step has the contract's names (spec currencies 8.11), but one saved before that may have any casing, and even the same
    /// member in two.
    /// </summary>
    private static string[] Named(JsonObject obj, string name) =>
        [.. obj.Select(p => p.Key).Where(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase))];

    /// <summary>The text of the object's one member of that name; null when it has none, more than one, or something else there.</summary>
    private static string? TextOf(JsonObject obj, string name) =>
        Named(obj, name) is [var member] && obj[member] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>Sets the member a path ends in to null wherever the path reaches; a member the JSON leaves out stays out.</summary>
    private static void Null(JsonNode answer, string[] path)
    {
        foreach (var holder in Holders(answer, path[..^1], 0))
        {
            foreach (var member in Named(holder, path[^1]))
            {
                holder[member] = null;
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
        var children = Named(obj, list ? segment[..^2] : segment).Select(member => obj[member]);
        return (list ? children.OfType<JsonArray>().SelectMany(array => array) : children).SelectMany(child => Holders(child, parent, at + 1));
    }

    private sealed record Shape(IReadOnlyList<string> Paths, IReadOnlyList<string[]> Segments, IReadOnlyList<StoredCommand> Commands, IReadOnlyList<string> Covered);

    private sealed record StoredCommand(string[] Parent, string Member, string CommandMember, string Path, JsonSerializerOptions ReadAs, bool IsText);
}
