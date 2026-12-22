using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The UI hints of a command form, read from attributes on the command record (spec
/// <c>docs/specs/slice-4/ui-hints.md</c>, #199) and written into its schema: <c>x-money</c>, <c>x-currency-field</c>,
/// <c>x-ui</c> (group, importance, widget, hidden; hidden also from a list's <see cref="HiddenItemMembersAttribute"/>),
/// <c>x-new-id</c> and <c>x-required-unless</c> (#468) on the members, <c>x-groups</c> at the root.
/// Only set keys are written. Misuse (money on a non-decimal, an undeclared group, a widget that cannot show the
/// member, ...) is a generation problem naming <c>{Type}.{Member}</c> and the attribute.
/// </summary>
internal static class CommandUiHints
{
    internal const string Money = "x-money";
    internal const string CurrencyField = "x-currency-field";
    internal const string Ui = "x-ui";
    internal const string NewId = "x-new-id";
    internal const string RequiredUnless = "x-required-unless";
    internal const string Groups = "x-groups";

    private static readonly HashSet<Type> Numbers =
    [
        typeof(decimal), typeof(int), typeof(long), typeof(short), typeof(byte),
        typeof(uint), typeof(ulong), typeof(ushort), typeof(sbyte),
    ];

    /// <summary>Adds the hints of <paramref name="commandType"/>'s members to its root <paramref name="schema"/>.</summary>
    /// <param name="schema">The command's root schema.</param>
    /// <param name="commandType">The command record.</param>
    /// <param name="nestedMoney">Collects the currency fields of money on nested records across every command.</param>
    /// <param name="problems">Where misuse is reported.</param>
    internal static JsonObject Apply(JsonObject schema, Type commandType, NestedMoney nestedMoney, List<string> problems)
    {
        var declared = commandType.GetCustomAttributes<GroupLabelAttribute>(inherit: false)
            .GroupBy(g => g.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var used = new List<string>();
        Members(schema, commandType, commandType, declared, used, nestedMoney, problems, depth: 0, hiddenItems: null);

        foreach (var (id, labels) in declared)
        {
            if (!used.Contains(id, StringComparer.Ordinal))
            {
                problems.Add($"{commandType.Name} declares [GroupLabel] for the group '{id}', but no member has [FieldGroup] '{id}'.");
            }

            if (!labels.Any(l => l.Language == ContractSet.DefaultLanguage))
            {
                problems.Add($"{commandType.Name}: the group '{id}' has no English [GroupLabel]; every group needs one.");
            }
        }

        var groups = used.Where(declared.ContainsKey).ToList();
        if (groups.Count > 0)
        {
            schema[Groups] = new JsonArray(groups.Select(id => (JsonNode)new JsonObject
            {
                ["id"] = id,
                ["labels"] = SchemaGenerator.ToJson(SchemaGenerator.Texts(declared[id].Select(l => (l.Language, l.Text)), fallbackEnglish: null)),
            }).ToArray());
        }

        return schema;
    }

    private static void Members(
        JsonObject schema,
        Type type,
        Type root,
        Dictionary<string, List<GroupLabelAttribute>> declared,
        List<string> used,
        NestedMoney nestedMoney,
        List<string> problems,
        int depth,
        HashSet<string>? hiddenItems)
    {
        if (depth > 16 || schema["properties"] is not JsonObject properties)
        {
            return;
        }

        var required = (schema["required"] as JsonArray)?.Select(r => r?.GetValue<string>()).ToHashSet(StringComparer.Ordinal) ?? [];
        var info = ContractJson.Options.GetTypeInfo(type);

        // The JSON name of each member by its C# name: what [RequiredUnless] and [HiddenItemMembers] name (nameof).
        var jsonNames = info.Properties.ToDictionary(ClrName, p => p.Name, StringComparer.Ordinal);
        foreach (var property in info.Properties)
        {
            if (properties[property.Name] is not JsonObject member)
            {
                continue;
            }

            var attributes = SchemaGenerator.MemberAttributes(property);
            var name = $"{type.Name}.{ClrName(property)}";
            var clr = ValueType(property.PropertyType);
            var reference = attributes.OfType<ReferenceAttribute>().Any();

            if (attributes.OfType<MoneyAttribute>().FirstOrDefault() is { } money)
            {
                if (clr != typeof(decimal))
                {
                    problems.Add($"{name} has [Money] but is not a decimal.");
                }
                else if (money.CurrencyField is not { } currency)
                {
                    member[Money] = true;
                }
                else if (type == root)
                {
                    if (IsText(root, currency))
                    {
                        member[Money] = true;
                        member[CurrencyField] = currency;
                    }
                    else
                    {
                        problems.Add($"{name} has [Money] with the currency field '{currency}', which is not a text member of {root.Name}.");
                    }
                }
                else
                {
                    // A nested record (a line, an application) is shared by commands: in a command that holds no such
                    // currency field, the amount's currency is not known to the form, so it stays a plain decimal there
                    // (e.g. the settlement applications, spec open question 8). Found on no command at all, it is a typo.
                    var resolved = IsText(type, currency) || IsText(root, currency);
                    nestedMoney.Saw(type, name, currency, resolved);
                    if (resolved)
                    {
                        member[Money] = true;
                        member[CurrencyField] = currency;
                    }
                }
            }

            var ui = new JsonObject();
            if (attributes.OfType<FieldGroupAttribute>().FirstOrDefault() is { } group)
            {
                if (type != root)
                {
                    problems.Add($"{name} has [FieldGroup] '{group.Id}', but groups lay out a command's own members only, not those of a nested record.");
                }
                else if (!declared.ContainsKey(group.Id))
                {
                    problems.Add($"{name} has [FieldGroup] '{group.Id}', but {root.Name} declares no [GroupLabel] for it.");
                }
                else
                {
                    ui["group"] = group.Id;
                    if (!used.Contains(group.Id, StringComparer.Ordinal))
                    {
                        used.Add(group.Id);
                    }
                }
            }

            if (attributes.OfType<ImportanceAttribute>().FirstOrDefault() is { } importance)
            {
                ui["importance"] = JsonNamingPolicy.KebabCaseLower.ConvertName(importance.Importance.ToString());
            }

            if (attributes.OfType<WidgetAttribute>().FirstOrDefault() is { } widget)
            {
                if (WidgetProblem(widget.Widget, clr, reference) is { } why)
                {
                    problems.Add($"{name} has [Widget] {widget.Widget}, {why}.");
                }
                else
                {
                    ui["widget"] = JsonNamingPolicy.KebabCaseLower.ConvertName(widget.Widget.ToString());
                }
            }

            // Hidden on the member itself, or by the list it is an item of in this command (#468).
            var hiddenByList = hiddenItems?.Contains(ClrName(property)) == true;
            if (attributes.OfType<HiddenAttribute>().Any() || hiddenByList)
            {
                if (required.Contains(property.Name))
                {
                    problems.Add(hiddenByList
                        ? $"{name} is hidden by [HiddenItemMembers] in {root.Name} but the contract requires it; a form could never send it."
                        : $"{name} has [Hidden] but the contract requires it; a form could never send it.");
                }
                else
                {
                    ui["hidden"] = true;
                }
            }

            // Required while none of the named members of the same record has a value (#468).
            if (attributes.OfType<RequiredUnlessAttribute>().FirstOrDefault() is { } unless)
            {
                var unknown = unless.Members.Where(m => !jsonNames.ContainsKey(m) || m == ClrName(property)).ToList();
                if (required.Contains(property.Name))
                {
                    problems.Add($"{name} has [RequiredUnless] but the contract requires it; it is required always.");
                }
                else if (unknown.Count > 0)
                {
                    problems.Add($"{name} has [RequiredUnless] naming {string.Join(", ", unknown.Select(m => $"'{m}'"))}, which is not another member of {type.Name}.");
                }
                else
                {
                    member[RequiredUnless] = new JsonArray([.. unless.Members.Select(m => (JsonNode)jsonNames[m])]);
                }
            }

            if (ui.Count > 0)
            {
                member[Ui] = ui;
            }

            if (attributes.OfType<NewIdAttribute>().Any())
            {
                if (clr != typeof(Guid))
                {
                    problems.Add($"{name} has [NewId] but is not a Guid.");
                }
                else if (reference)
                {
                    problems.Add($"{name} has [NewId] and [Reference]: a new record's id names no existing record.");
                }
                else
                {
                    member[NewId] = true;
                }
            }

            // Members of nested records and of list items; a list may hide members of its items in this command (#468).
            var hideItems = attributes.OfType<HiddenItemMembersAttribute>().FirstOrDefault();
            var nested = ContractJson.Options.GetTypeInfo(clr);
            var listOfRecords = false;
            if (nested.Kind == JsonTypeInfoKind.Object && member["properties"] is JsonObject)
            {
                Members(member, clr, root, declared, used, nestedMoney, problems, depth + 1, hiddenItems: null);
            }
            else if (nested.Kind == JsonTypeInfoKind.Enumerable && nested.ElementType is { } element && member["items"] is JsonObject items)
            {
                var item = Nullable.GetUnderlyingType(element) ?? element;
                var itemInfo = ContractJson.Options.GetTypeInfo(item);
                if (itemInfo.Kind == JsonTypeInfoKind.Object)
                {
                    listOfRecords = true;
                    HashSet<string>? hidden = null;
                    if (hideItems is not null)
                    {
                        var itemMembers = itemInfo.Properties.Select(ClrName).ToHashSet(StringComparer.Ordinal);
                        foreach (var unknown in hideItems.Members.Where(m => !itemMembers.Contains(m)))
                        {
                            problems.Add($"{name} has [HiddenItemMembers] naming '{unknown}', which is not a member of {item.Name}.");
                        }

                        hidden = [.. hideItems.Members];
                    }

                    Members(items, item, root, declared, used, nestedMoney, problems, depth + 1, hidden);
                }
            }

            if (hideItems is not null && !listOfRecords)
            {
                problems.Add($"{name} has [HiddenItemMembers] but is not a list of records.");
            }
        }
    }

    /// <summary>The C# name of a member (what <c>nameof</c> gives), else its JSON name.</summary>
    private static string ClrName(JsonPropertyInfo property) => (property.AttributeProvider as MemberInfo)?.Name ?? property.Name;

    /// <summary>Why <paramref name="widget"/> cannot show a member of <paramref name="type"/>, or null when it can.</summary>
    private static string? WidgetProblem(FieldWidget widget, Type type, bool reference)
    {
        var list = IsList(type);
        return widget switch
        {
            FieldWidget.Number when !Numbers.Contains(type) => "but a number box needs an integer or a decimal",
            FieldWidget.Money when type != typeof(decimal) => "but an amount needs a decimal",
            FieldWidget.Date when type != typeof(DateOnly) => "but a date picker needs a DateOnly",
            FieldWidget.Lookup when !reference && !type.IsEnum && type != typeof(bool) => "but a picker needs [Reference], an enum or a bool",
            FieldWidget.Grid when !list => "but a table of lines needs a list",
            FieldWidget.Text when list => "but a text box cannot show a list",
            _ => null,
        };
    }

    private static bool IsList(Type type) =>
        type != typeof(string) && ContractJson.Options.GetTypeInfo(type).Kind == JsonTypeInfoKind.Enumerable;

    /// <summary>True when <paramref name="type"/> has a text member with the JSON name <paramref name="jsonName"/>.</summary>
    internal static bool IsText(Type type, string jsonName) =>
        ContractJson.Options.GetTypeInfo(type).Properties
            .Any(p => string.Equals(p.Name, jsonName, StringComparison.Ordinal) && ValueType(p.PropertyType) == typeof(string));

    /// <summary>The member's value type: <see cref="Optional{T}"/> and <see cref="Nullable{T}"/> unwrapped.</summary>
    private static Type ValueType(Type type)
    {
        if (OptionalJsonConverterFactory.IsOptional(type))
        {
            type = type.GetGenericArguments()[0];
        }

        return Nullable.GetUnderlyingType(type) ?? type;
    }
}

/// <summary>
/// The <c>[Money("x")]</c> members of nested records (spec ui-hints UH3a): a nested record may leave its currency field
/// to the commands that use it, but one that neither the record nor any command using it holds is a typo and a
/// generation problem. The commands looked at are the generated ones and every command record of the nested record's
/// own assembly, so the check does not depend on which modules a catalog installs.
/// </summary>
internal sealed class NestedMoney
{
    private readonly Dictionary<string, (Type Record, string Currency, bool Resolved)> _members = new(StringComparer.Ordinal);

    /// <summary>Records that <paramref name="member"/> of <paramref name="record"/> was seen in one command, with or without its currency field.</summary>
    internal void Saw(Type record, string member, string currency, bool resolved) =>
        _members[member] = (record, currency, resolved || (_members.TryGetValue(member, out var seen) && seen.Resolved));

    /// <summary>Adds a problem for each member whose currency field no command using its record holds.</summary>
    internal void Report(List<string> problems)
    {
        foreach (var (member, (record, currency, resolved)) in _members.OrderBy(m => m.Key, StringComparer.Ordinal))
        {
            if (!resolved && !UsedByACommandWith(record, currency))
            {
                problems.Add($"{member} has [Money] with the currency field '{currency}', which is a text member neither of {record.Name} nor of any command that uses it.");
            }
        }
    }

    private static bool UsedByACommandWith(Type record, string currency) =>
        record.Assembly.GetTypes()
            .Where(t => typeof(Command).IsAssignableFrom(t) && !t.IsAbstract && !t.ContainsGenericParameters)
            .Any(t => Uses(t, record, [t]) && CommandUiHints.IsText(t, currency));

    /// <summary>True when a public property of <paramref name="type"/> (or of a record below it) is of <paramref name="record"/>.</summary>
    private static bool Uses(Type type, Type record, HashSet<Type> seen) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .SelectMany(p => Parts(p.PropertyType))
            .Any(t => t == record || (!t.IsPrimitive && t != typeof(string) && t.Namespace?.StartsWith("System", StringComparison.Ordinal) != true && seen.Add(t) && Uses(t, record, seen)));

    /// <summary>A type and its generic arguments, recursively (a list's item, an optional's value).</summary>
    private static IEnumerable<Type> Parts(Type type) =>
        type.IsGenericType ? [type, .. type.GetGenericArguments().SelectMany(Parts)] : [type];
}
