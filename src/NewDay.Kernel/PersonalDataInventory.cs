using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace NewDay.Kernel;

/// <summary>One personal-data text found in a stored value (spec personal-data decision 3).</summary>
/// <param name="Subject">Whose text it is.</param>
/// <param name="Key">Which of the subject's keys seals it.</param>
/// <param name="Path">The camel-case JSON path within the stored type, <c>[]</c> for collection elements, e.g. <c>billing.address</c>.</param>
/// <param name="Value">The text as stored (plaintext, sealed or the placeholder).</param>
public readonly record struct PersonalText(PersonalDataSubject Subject, PersonalDataKeyKind Key, string Path, string Value);

/// <summary>
/// Finds the personal data in the values the kernel stores (spec personal-data decisions 2 and 3): every text inside a
/// member marked <see cref="PersonalDataAttribute"/>, with the subject the member names and the key that seals it. Works
/// on the JSON form the kernel stores (<see cref="KernelJson.Options"/>), guided by the CLR type, so sealing and
/// opening change texts only and every other value keeps its exact JSON. Pure; the type analysis is cached. A member
/// marked <see cref="PersonalDataCommandAttribute"/> (a pending approval's stored command) is read as the command type its
/// sibling names, resolved through the commands every built <see cref="ModuleCatalog"/> registers (decision 12 (v)).
/// </summary>
public static class PersonalDataInventory
{
    /// <summary>
    /// As <see cref="Transform{T}(T, Func{PersonalText, string?})"/>, but a provenance text goes to <paramref name="shared"/>
    /// once, with its whole list, and every other text to <paramref name="replace"/> (spec provenance-shared-key decision
    /// 9): sealing, opening and the fingerprints use this form.
    /// </summary>
    /// <typeparam name="T">The declared type.</typeparam>
    /// <param name="value">The value.</param>
    /// <param name="replace">The replacement of one text that is not a provenance text.</param>
    /// <param name="shared">The replacement of one provenance text.</param>
    public static T Transform<T>(T value, Func<PersonalText, string?> replace, Func<SharedPersonalText, string?> shared)
    {
        ArgumentNullException.ThrowIfNull(replace);
        ArgumentNullException.ThrowIfNull(shared);
        return TransformWith(value, replace, shared);
    }

    /// <summary>
    /// As <see cref="Walk(JsonNode?, Type, Func{PersonalText, string?})"/>, but a provenance text goes to
    /// <paramref name="shared"/> once, with its whole list, and every other text to <paramref name="replace"/>.
    /// </summary>
    /// <param name="node">The JSON.</param>
    /// <param name="type">Its type.</param>
    /// <param name="replace">The replacement of one text that is not a provenance text.</param>
    /// <param name="shared">The replacement of one provenance text.</param>
    public static bool Walk(JsonNode? node, Type type, Func<PersonalText, string?> replace, Func<SharedPersonalText, string?> shared)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(replace);
        ArgumentNullException.ThrowIfNull(shared);
        return WalkWith(node, type, replace, shared);
    }

    private static readonly ConcurrentDictionary<Type, TypePlan> Plans = new();

    /// <summary>
    /// Command types by contract name, from every catalog built in this process; null marks a name two catalogs register
    /// for different types (test modules only): such a command is not walked rather than read as the wrong type, and the
    /// kernel refuses to store it for approval at all (it throws, decision 12 (z), PD80).
    /// </summary>
    private static readonly ConcurrentDictionary<string, Type?> CommandTypes = new(StringComparer.Ordinal);

    /// <summary>
    /// Records the command types of a catalog by contract name, so a stored command in JSON (<see cref="PersonalDataCommandAttribute"/>)
    /// is read as its type. Contract names are unique per installation; a name already known for another type becomes unknown.
    /// </summary>
    /// <param name="commands">The command types and their contract names.</param>
    internal static void RegisterCommands(IEnumerable<KeyValuePair<Type, string>> commands)
    {
        foreach (var (type, name) in commands)
        {
            CommandTypes.AddOrUpdate(name, type, (_, known) => known == type ? known : null);
        }
    }

    /// <summary>The command type registered under <paramref name="contractName"/>, or null when none (or more than one) is.</summary>
    /// <param name="contractName">The contract name.</param>
    internal static Type? CommandType(string contractName) => CommandTypes.TryGetValue(contractName, out var type) ? type : null;

    /// <summary>True when values of <paramref name="type"/> can hold personal data (a marked member anywhere inside).</summary>
    /// <param name="type">A stored type.</param>
    public static bool Holds(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Plan(type).Holds || typeof(IProvenanceCarrier).IsAssignableFrom(type);
    }

    /// <summary>Every personal text of <paramref name="value"/> (its runtime type), in document order.</summary>
    /// <param name="value">A command, event, state or row; null has none.</param>
    public static IReadOnlyList<PersonalText> Texts(object? value)
    {
        if (value is null || !Holds(value.GetType()))
        {
            return [];
        }

        var found = new List<PersonalText>();
        Walk(JsonSerializer.SerializeToNode(value, value.GetType(), KernelJson.Options), value.GetType(), t =>
        {
            found.Add(t);
            return null;
        });
        return found;
    }

    /// <summary>Every personal text of a stored JSON value of <paramref name="type"/>.</summary>
    /// <param name="node">The JSON.</param>
    /// <param name="type">Its type.</param>
    public static IReadOnlyList<PersonalText> Texts(JsonNode? node, Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var found = new List<PersonalText>();
        if (node is not null && Holds(type))
        {
            Walk(node, type, t =>
            {
                found.Add(t);
                return null;
            });
        }

        return found;
    }

    /// <summary>The subjects a value names through its personal data, in first-seen order.</summary>
    /// <param name="value">The value.</param>
    public static IReadOnlyList<PersonalDataSubject> Subjects(object? value) => [.. Texts(value).Select(t => t.Subject).Distinct()];

    /// <summary>
    /// A copy of <paramref name="value"/> with each personal text replaced by what <paramref name="replace"/> returns (null:
    /// kept). The value itself when its type holds no personal data or nothing changed. For hiding, masking and listing: a
    /// provenance text is asked for each person of its list with the text as stored, <c>[erased]</c> from anyone wins,
    /// else the first answer; an answer that has a sealed form is an <see cref="InvalidOperationException"/>, since this
    /// form cannot seal (use the form with a shared replacement).
    /// </summary>
    /// <typeparam name="T">The declared type.</typeparam>
    /// <param name="value">The value.</param>
    /// <param name="replace">The replacement of one text.</param>
    public static T Transform<T>(T value, Func<PersonalText, string?> replace)
    {
        ArgumentNullException.ThrowIfNull(replace);
        return TransformWith(value, replace, null);
    }

    /// <summary>
    /// Replaces each personal text of a JSON value of <paramref name="type"/> in place with what <paramref name="replace"/>
    /// returns (null: kept). True when anything changed. A provenance text is handled as in
    /// <see cref="Transform{T}(T, Func{PersonalText, string?})"/>.
    /// </summary>
    /// <param name="node">The JSON.</param>
    /// <param name="type">Its type.</param>
    /// <param name="replace">The replacement of one text.</param>
    public static bool Walk(JsonNode? node, Type type, Func<PersonalText, string?> replace)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(replace);
        return WalkWith(node, type, replace, null);
    }

    private static T TransformWith<T>(T value, Func<PersonalText, string?> replace, Func<SharedPersonalText, string?>? shared)
    {
        if (value is null || !Holds(value.GetType()))
        {
            return value;
        }

        var type = value.GetType();
        var node = JsonSerializer.SerializeToNode(value, type, KernelJson.Options);
        return WalkWith(node, type, replace, shared) ? (T)node.Deserialize(type, KernelJson.Options)! : value;
    }

    private static bool WalkWith(JsonNode? node, Type type, Func<PersonalText, string?> replace, Func<SharedPersonalText, string?>? shared)
    {
        if (node is null || !Holds(type))
        {
            return false;
        }

        var changed = false;
        if (Plan(type).Holds)
        {
            Visit(node, type, "", null, replace, ref changed, (_, _) => { });
        }

        // A stored provenance's free text is personal data of the subjects the value lists (spec provenance-and-activity-log
        // PV93): with a shared replacement each text goes to it once with the whole list (spec provenance-shared-key
        // decision 9), else each person is asked with the text as stored.
        if (typeof(IProvenanceCarrier).IsAssignableFrom(type) && node is JsonObject carrier)
        {
            changed |= ProvenanceSealing.WalkCarrier(carrier, replace, shared);
        }

        return changed;
    }

    /// <summary>The subject kinds every <see cref="PersonalDataAttribute"/> reachable from <paramref name="types"/> names.</summary>
    /// <param name="types">Stored types.</param>
    public static IReadOnlySet<string> Kinds(IEnumerable<Type> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<Type>();
        foreach (var type in types)
        {
            CollectKinds(type, kinds, seen);
        }

        return kinds;
    }

    private static void CollectKinds(Type type, HashSet<string> kinds, HashSet<Type> seen)
    {
        var plan = Plan(type);
        if (!plan.Holds || !seen.Add(type))
        {
            return;
        }

        if (plan.Element is { } element)
        {
            CollectKinds(element, kinds, seen);
        }

        foreach (var member in plan.Members)
        {
            if (member.Attribute is { } attribute)
            {
                kinds.Add(attribute.SubjectKind);
            }
            else
            {
                CollectKinds(member.Type, kinds, seen);
            }
        }
    }

    /// <summary>One subject's context while inside a marked member.</summary>
    private readonly record struct Marked(PersonalDataSubject Subject, PersonalDataKeyKind Key);

    private static void Visit(JsonNode node, Type type, string path, Marked? marked, Func<PersonalText, string?> replace, ref bool changed, Action<JsonNode, JsonNode> set)
    {
        var plan = Plan(type);
        if (marked is null && !plan.Holds)
        {
            return;
        }

        switch (plan.Kind)
        {
            case PlanKind.Text when marked is { } m && node is JsonValue value && value.TryGetValue<string>(out var text):
                if (replace(new PersonalText(m.Subject, m.Key, path, text)) is { } replacement && !string.Equals(replacement, text, StringComparison.Ordinal))
                {
                    set(node, JsonValue.Create(replacement));
                    changed = true;
                }

                break;

            case PlanKind.Array when node is JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is { } item)
                    {
                        var index = i;
                        Visit(item, plan.Element!, path + "[]", marked, replace, ref changed, (_, next) => array[index] = next);
                    }
                }

                break;

            case PlanKind.Dictionary when node is JsonObject map:
                foreach (var name in map.Select(p => p.Key).ToArray())
                {
                    if (map[name] is { } item)
                    {
                        Visit(item, plan.Element!, path + "[]", marked, replace, ref changed, (_, next) => map[name] = next);
                    }
                }

                break;

            case PlanKind.Object when node is JsonObject obj:
                foreach (var member in plan.Members)
                {
                    if (obj[member.JsonName] is not { } child)
                    {
                        continue;
                    }

                    var here = path.Length == 0 ? member.JsonName : path + "." + member.JsonName;
                    if (marked is null && member.CommandJsonName is { } commandName)
                    {
                        // Decision 12 (v): a stored command in JSON is walked as the command its sibling names, its
                        // members at {here}.{member}, exactly as the command would be stored itself.
                        if (obj[commandName] is JsonValue contract && contract.TryGetValue<string>(out var contractName)
                            && CommandType(contractName) is { } commandType)
                        {
                            var embedded = member.JsonName;
                            Visit(child, commandType, here, null, replace, ref changed, (_, next) => obj[embedded] = next);
                        }

                        continue;
                    }

                    var inner = marked;
                    if (inner is null && member.Attribute is { } attribute)
                    {
                        if (SubjectOf(obj, member, attribute) is not { } subject)
                        {
                            // Spec personal-data PD58: a personal text with no subject to seal it for is never stored in
                            // plaintext. A null member (an optional subject that is not set) holds no text and is fine.
                            if (HoldsText(child))
                            {
                                throw new InvalidOperationException(
                                    $"The personal data at '{here}' of {type.Name} names no subject (its member '{attribute.SubjectMember}' is missing, null or empty); it cannot be sealed, so it is not stored.");
                            }

                            continue;
                        }

                        inner = new Marked(subject, attribute.Document ? PersonalDataKeyKind.Document : PersonalDataKeyKind.Master);
                    }

                    var name = member.JsonName;
                    Visit(child, member.Type, here, inner, replace, ref changed, (_, next) => obj[name] = next);
                }

                break;
        }
    }

    /// <summary>The subject a marked member's object names: its subject member's id and the kind (fixed, or from its kind member).</summary>
    private static PersonalDataSubject? SubjectOf(JsonObject obj, MemberPlan member, PersonalDataAttribute attribute)
    {
        if (member.SubjectJsonName is null
            || obj[member.SubjectJsonName] is not JsonValue id
            || !id.TryGetValue<string>(out var idText)
            || !Guid.TryParse(idText, out var subjectId)
            || subjectId == Guid.Empty)
        {
            return null;
        }

        var kind = attribute.SubjectKind;
        if (attribute.KindMember is not null)
        {
            kind = member.KindJsonName is not null && obj[member.KindJsonName] is JsonValue k && k.TryGetValue<string>(out var kindText) ? kindText : null;
        }

        return PersonalDataAttribute.IsValidKind(kind) ? new PersonalDataSubject(kind!, subjectId) : null;
    }

    /// <summary>True when a JSON value holds a text anywhere (a string, or a string inside an array or object).</summary>
    private static bool HoldsText(JsonNode? node) => node switch
    {
        JsonValue value => value.TryGetValue<string>(out _),
        JsonArray array => array.Any(HoldsText),
        JsonObject obj => obj.Any(p => HoldsText(p.Value)),
        _ => false,
    };

    private static TypePlan Plan(Type type) => Plans.TryGetValue(type, out var plan) ? plan : Build(type, []);

    private static TypePlan Build(Type type, HashSet<Type> building)
    {
        if (Plans.TryGetValue(type, out var known))
        {
            return known;
        }

        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (OptionalJsonConverterFactory.IsOptional(underlying))
        {
            var inner = Build(underlying.GetGenericArguments()[0], building);
            return Plans.GetOrAdd(type, inner);
        }

        if (underlying == typeof(string))
        {
            return Plans.GetOrAdd(type, TypePlan.Text);
        }

        // An interface is abstract too: a collection interface (IReadOnlyList<T>) is walked, any other one is opaque.
        if (underlying.IsPrimitive || underlying.IsEnum || underlying == typeof(decimal) || underlying == typeof(Guid) || underlying == typeof(object)
            || (underlying.IsAbstract && !underlying.IsInterface)
            || (underlying.IsInterface && !typeof(System.Collections.IEnumerable).IsAssignableFrom(underlying)))
        {
            return Plans.GetOrAdd(type, TypePlan.Leaf);
        }

        if (!building.Add(type))
        {
            // A cycle: assume it holds personal data while it is being built; the walk is guided by the JSON anyway.
            return new TypePlan(PlanKind.Leaf, [], null, Holds: false) { Pending = true };
        }

        JsonTypeInfo info;
        try
        {
            info = KernelJson.Options.GetTypeInfo(underlying);
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            building.Remove(type);
            return Plans.GetOrAdd(type, TypePlan.Leaf);
        }

        TypePlan result;
        switch (info.Kind)
        {
            case JsonTypeInfoKind.Enumerable when info.ElementType is { } element:
                {
                    var inner = Build(element, building);
                    result = new TypePlan(PlanKind.Array, [], element, inner.Holds || inner.Pending);
                    break;
                }

            case JsonTypeInfoKind.Dictionary when info.ElementType is { } element:
                {
                    var inner = Build(element, building);
                    result = new TypePlan(PlanKind.Dictionary, [], element, inner.Holds || inner.Pending);
                    break;
                }

            case JsonTypeInfoKind.Object:
                {
                    var members = new List<MemberPlan>();
                    var holds = false;
                    var parameters = underlying.GetConstructors(BindingFlags.Public | BindingFlags.Instance).SelectMany(c => c.GetParameters()).ToArray();
                    foreach (var property in info.Properties)
                    {
                        if (property.AttributeProvider is not MemberInfo clr)
                        {
                            continue;
                        }

                        var attribute = clr.GetCustomAttribute<PersonalDataAttribute>(inherit: false)
                            ?? parameters.Where(p => string.Equals(p.Name, clr.Name, StringComparison.Ordinal) && p.ParameterType == property.PropertyType)
                                .Select(p => p.GetCustomAttribute<PersonalDataAttribute>(inherit: false))
                                .FirstOrDefault(a => a is not null);
                        var command = clr.GetCustomAttribute<PersonalDataCommandAttribute>(inherit: false)
                            ?? parameters.Where(p => string.Equals(p.Name, clr.Name, StringComparison.Ordinal) && p.ParameterType == property.PropertyType)
                                .Select(p => p.GetCustomAttribute<PersonalDataCommandAttribute>(inherit: false))
                                .FirstOrDefault(a => a is not null);
                        if (command is not null && attribute is null && JsonNameOf(info, command.CommandMember) is { } commandJson)
                        {
                            // Holds whatever the named command holds; resolved per value, so assumed to hold.
                            holds = true;
                            members.Add(new MemberPlan(property.Name, property.PropertyType, null, null, null) { CommandJsonName = commandJson });
                            continue;
                        }

                        string? subjectJson = null;
                        string? kindJson = null;
                        if (attribute is not null)
                        {
                            subjectJson = JsonNameOf(info, attribute.SubjectMember);
                            kindJson = attribute.KindMember is { } kindMember ? JsonNameOf(info, kindMember) : null;
                            holds = true;
                        }

                        var inner = Build(property.PropertyType, building);
                        if (attribute is not null || inner.Holds || inner.Pending)
                        {
                            holds |= inner.Holds || inner.Pending;
                            members.Add(new MemberPlan(property.Name, property.PropertyType, attribute, subjectJson, kindJson));
                        }
                        else if (inner.Kind is PlanKind.Text or PlanKind.Object or PlanKind.Array or PlanKind.Dictionary)
                        {
                            // Walked only inside a marked member (every text inside it is personal).
                            members.Add(new MemberPlan(property.Name, property.PropertyType, null, null, null));
                        }
                    }

                    result = new TypePlan(PlanKind.Object, members, null, holds);
                    break;
                }

            default:
                result = TypePlan.Leaf;
                break;
        }

        building.Remove(type);
        return Plans.GetOrAdd(type, result);
    }

    private enum PlanKind
    {
        Leaf,
        Text,
        Object,
        Array,
        Dictionary,
    }

    private static string? JsonNameOf(JsonTypeInfo info, string member) =>
        info.Properties.FirstOrDefault(p => p.AttributeProvider is MemberInfo m && string.Equals(m.Name, member, StringComparison.Ordinal))?.Name;

    private sealed record MemberPlan(string JsonName, Type Type, PersonalDataAttribute? Attribute, string? SubjectJsonName, string? KindJsonName)
    {
        /// <summary>The JSON name of the sibling holding the contract name of the command this member holds as JSON, or null.</summary>
        public string? CommandJsonName { get; init; }
    }

    private sealed record TypePlan(PlanKind Kind, IReadOnlyList<MemberPlan> Members, Type? Element, bool Holds)
    {
        public static readonly TypePlan Leaf = new(PlanKind.Leaf, [], null, false);

        public static readonly TypePlan Text = new(PlanKind.Text, [], null, false);

        public bool Pending { get; init; }
    }
}
