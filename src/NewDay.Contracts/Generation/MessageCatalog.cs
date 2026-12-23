using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// Builds the <c>messages</c> catalogue of the UI metadata (spec <c>docs/specs/explain-palette-et.md</c> decision 6):
/// the texts of every error code and explain fact code, collected from the <see cref="TextAttribute"/>,
/// <see cref="NextStepAttribute"/>, <see cref="ArgTextAttribute"/>, <see cref="FactKindAttribute"/> and <see cref="FactValueAttribute"/> on the codes'
/// constants, so the texts are written once, in C#, next to the code. A part of a text in square brackets is optional:
/// a screen shows it only when it has every argument the part names (<c>Account[ {account}] does not exist.</c>).
/// A constant with a <see cref="FactKindAttribute"/>
/// is a fact code; any other constant with texts is an error code. Codes declared twice (e.g. <c>tax.rate</c> by sales
/// and purchasing) must carry the same texts.
/// </summary>
internal static partial class MessageCatalog
{
    /// <summary>The catalogue's error, fact and value sections, from the public constants of <paramref name="assemblies"/>.</summary>
    /// <param name="assemblies">The assemblies whose public static classes declare codes.</param>
    /// <param name="problems">Receives texts that disagree or use unknown placeholder kinds.</param>
    public static JsonObject Build(IEnumerable<Assembly> assemblies, List<string> problems)
    {
        var errors = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        var facts = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        var values = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var field in assemblies.Distinct().OrderBy(a => a.FullName, StringComparer.Ordinal)
            .SelectMany(a => a.GetExportedTypes())
            .Where(t => t is { IsAbstract: true, IsSealed: true })
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)))
        {
            var code = (string)field.GetRawConstantValue()!;
            var texts = Texts(field.GetCustomAttributes<TextAttribute>().Select(a => (a.Language, a.Text)));
            if (texts is null)
            {
                continue;
            }

            var where = $"{field.DeclaringType!.Name}.{field.Name}";
            CheckPlaceholders(texts, where, problems);
            if (field.GetCustomAttribute<FactKindAttribute>() is { } kind)
            {
                var entry = new JsonObject { ["label"] = texts, ["kind"] = Kebab(kind.Kind.ToString()) };
                var labels = field.GetCustomAttributes<FactValueAttribute>()
                    .GroupBy(v => v.Value, StringComparer.Ordinal)
                    .OrderBy(g => g.Key, StringComparer.Ordinal)
                    .ToArray();
                if (kind.Kind == FactKind.Enum && labels.Length == 0)
                {
                    problems.Add($"{where} is an enum fact without values ([FactValue]).");
                }

                Add(facts, code, entry, where, problems);
                if (labels.Length > 0)
                {
                    var valueEntry = new JsonObject();
                    foreach (var value in labels)
                    {
                        valueEntry[value.Key] = Texts(value.Select(v => (v.Language, v.Text)));
                    }

                    Add(values, code, valueEntry, where, problems);
                }
            }
            else
            {
                var entry = new JsonObject { ["message"] = texts };
                if (Texts(field.GetCustomAttributes<NextStepAttribute>().Select(a => (a.Language, a.Text))) is { } next)
                {
                    CheckPlaceholders(next, where + " (next step)", problems);
                    entry["nextStep"] = next;
                }

                if (ArgTexts(field.GetCustomAttributes<ArgTextAttribute>(), texts, where, problems) is { } args)
                {
                    entry["args"] = args;
                }

                Add(errors, code, entry, where, problems);
            }
        }

        return new JsonObject
        {
            ["errors"] = Section(errors),
            ["facts"] = Section(facts),
            ["values"] = Section(values),
        };
    }

    /// <summary>
    /// The words of the code's fixed argument values (<see cref="ArgTextAttribute"/>): per argument and value the words by
    /// language; null when there are none. Each is in every language of the message, and the message names the argument
    /// without a kind (a kind formats the value itself).
    /// </summary>
    internal static JsonObject? ArgTexts(IEnumerable<ArgTextAttribute> words, JsonObject message, string where, List<string> problems)
    {
        var args = new JsonObject();
        foreach (var arg in words.GroupBy(a => a.Arg, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            if (!message.All(m => ((string)m.Value!).Contains($"{{{arg.Key}}}", StringComparison.Ordinal)))
            {
                problems.Add($"{where} has words for the argument '{arg.Key}', which its message does not name as {{{arg.Key}}}.");
            }

            var values = new JsonObject();
            foreach (var value in arg.GroupBy(a => a.Value, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var texts = Texts(value.Select(v => (v.Language, v.Text)))!;
                if (!texts.Select(t => t.Key).SequenceEqual(message.Select(m => m.Key)))
                {
                    problems.Add($"{where}: the words of {arg.Key} '{value.Key}' are not in the languages of the message.");
                }

                values[value.Key] = texts;
            }

            args[arg.Key] = values;
        }

        return args.Count == 0 ? null : args;
    }

    /// <summary>A section of labels (<c>scopes</c>, <c>commands</c>, <c>events</c>, <c>records</c>): per name, its label by language.</summary>
    /// <param name="names">The labels by name.</param>
    public static JsonObject Labels(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> names)
    {
        var json = new JsonObject();
        foreach (var (name, labels) in names.OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            if (Texts(labels.Select(l => (l.Key, l.Value))) is { } texts)
            {
                json[name] = texts;
            }
        }

        return json;
    }

    private static void Add(SortedDictionary<string, JsonObject> section, string code, JsonObject entry, string where, List<string> problems)
    {
        if (!section.TryGetValue(code, out var existing))
        {
            section[code] = entry;
        }
        else if (!JsonNode.DeepEquals(existing, entry))
        {
            problems.Add($"Code '{code}' is declared again by {where} with other texts; a code has one set of texts.");
        }
    }

    private static JsonObject Section(SortedDictionary<string, JsonObject> entries)
    {
        var json = new JsonObject();
        foreach (var (code, entry) in entries)
        {
            json[code] = entry;
        }

        return json;
    }

    /// <summary>The texts by language, English first, then by language code; null when there are none.</summary>
    private static JsonObject? Texts(IEnumerable<(string Language, string Text)> texts)
    {
        var list = texts.GroupBy(t => t.Language, StringComparer.Ordinal).Select(g => g.Last()).ToArray();
        if (list.Length == 0)
        {
            return null;
        }

        var json = new JsonObject();
        foreach (var (language, text) in list.OrderBy(t => t.Language == ContractSet.DefaultLanguage ? 0 : 1).ThenBy(t => t.Language, StringComparer.Ordinal))
        {
            json[language] = text;
        }

        return json;
    }

    private static readonly HashSet<string> Kinds = new(StringComparer.Ordinal) { "date", "number", "amount", "command", "scope" };

    /// <summary>
    /// Every language of one entry names the same placeholders, each of a known kind, and has the same optional parts in
    /// the same order, each naming the same placeholders; an optional part names at least one placeholder (it is shown
    /// only when the error has them, so a part without one would never be shown).
    /// </summary>
    /// <param name="texts">The texts by language.</param>
    /// <param name="where">Where they are declared, for the problem.</param>
    /// <param name="problems">Receives the problems.</param>
    internal static void CheckPlaceholders(JsonObject texts, string where, List<string> problems)
    {
        string[]? expected = null;
        string[]? expectedGroups = null;
        foreach (var (language, node) in texts)
        {
            var matches = Placeholder().Matches((string)node!);
            foreach (Match match in matches)
            {
                if (match.Groups[2].Success && !Kinds.Contains(match.Groups[2].Value))
                {
                    problems.Add($"{where} ({language}): unknown placeholder kind in {match.Value}.");
                }
            }

            var text = (string)node!;
            if (!OptionalPartsWellFormed(text))
            {
                problems.Add($"{where} ({language}): an optional part '[…]' is not closed or is nested.");
            }
            else
            {
                // The optional parts in order, each as the set of placeholders it names.
                var groups = OptionalPart().Matches(text)
                    .Select(part => string.Join(" ", Placeholder().Matches(part.Value).Select(m => m.Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)))
                    .ToArray();
                if (groups.Any(g => g.Length == 0))
                {
                    problems.Add($"{where} ({language}): an optional part '[…]' names no placeholder, so it would never be shown.");
                }

                if (expectedGroups is null)
                {
                    expectedGroups = groups;
                }
                else if (!expectedGroups.SequenceEqual(groups))
                {
                    problems.Add($"{where}: the {language} text has the optional parts [{string.Join("][", groups)}], the English one [{string.Join("][", expectedGroups)}].");
                }
            }

            // A placeholder inside an optional part is marked, so every language makes the same parts optional.
            var names = matches.Select(m => (IsOptional(text, m.Index) ? "[" : "") + m.Value).Order(StringComparer.Ordinal).ToArray();
            if (expected is null)
            {
                expected = names;
            }
            else if (!expected.SequenceEqual(names))
            {
                problems.Add($"{where}: the {language} text names {string.Join(", ", names)}, the English one {string.Join(", ", expected)}.");
            }
        }
    }

    /// <summary>True when every '[' is closed by a ']' before the next '[' (optional parts do not nest).</summary>
    private static bool OptionalPartsWellFormed(string text)
    {
        var open = false;
        foreach (var ch in text)
        {
            if (ch == '[')
            {
                if (open)
                {
                    return false;
                }

                open = true;
            }
            else if (ch == ']')
            {
                if (!open)
                {
                    return false;
                }

                open = false;
            }
        }

        return !open;
    }

    /// <summary>True when <paramref name="index"/> is inside an optional part '[…]'.</summary>
    private static bool IsOptional(string text, int index) => text.LastIndexOf('[', index) > text.LastIndexOf(']', index);

    private static string Kebab(string name) =>
        string.Concat(name.Select((ch, i) => char.IsUpper(ch) ? (i > 0 ? "-" : "") + char.ToLowerInvariant(ch) : ch.ToString()));

    [GeneratedRegex("\\{([A-Za-z][A-Za-z0-9]*)(?::([a-z]+))?\\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex("\\[[^\\[\\]]*\\]", RegexOptions.CultureInvariant)]
    private static partial Regex OptionalPart();
}
