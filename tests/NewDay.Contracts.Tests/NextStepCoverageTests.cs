using System.Reflection;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/explain-palette-et.md</c> decision 7 (as amended after the review of #272): a refusal that
/// suggests a next step shows that step in the UI language, so every error code that the shipped code raises with a
/// <see cref="SuggestedCommand"/> has a <c>nextStep</c> in every language of the catalogue. Without one an Estonian
/// screen could only show the suggestion's English reason. The raise sites are found in the source (every
/// <c>new TypedError(…)</c> or target-typed <c>new(…)</c> whose first argument is a code constant), not listed here,
/// so a new suggestion without a next step fails this test.
/// </summary>
public sealed class NextStepCoverageTests
{
    private static readonly string[] Languages = ["en", "et"];

    private static readonly Lazy<JsonObject> Metadata = new(() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!.AsObject());

    /// <summary>Every assembly that ships: the kernel, the contracts, the host and every distributed module.</summary>
    private static IEnumerable<Assembly> ShippedAssemblies() =>
        new[] { typeof(TypedError).Assembly, typeof(ModuleCatalog).Assembly, typeof(ContractErrorCodes).Assembly, typeof(ScopeCatalog).Assembly }
            .Concat(global::NewDay.Server.Distribution.Modules().Select(m => m.GetType().Assembly))
            .Distinct();

    /// <summary>The code constants of the shipped code by <c>Class.Field</c>.</summary>
    private static Dictionary<string, string> CodeConstants() =>
        ShippedAssemblies()
            .SelectMany(a => a.GetExportedTypes())
            .Where(t => t is { IsAbstract: true, IsSealed: true } && (t.Name.EndsWith("Errors", StringComparison.Ordinal) || t.Name.EndsWith("ErrorCodes", StringComparison.Ordinal)))
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (Key: $"{t.Name}.{f.Name}", Code: (string)f.GetRawConstantValue()!)))
            .GroupBy(c => c.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Code, StringComparer.Ordinal);

    /// <summary>The codes raised with a suggestion somewhere in <c>src/</c>, with one raise site each.</summary>
    private static SortedDictionary<string, string> CodesRaisedWithASuggestion()
    {
        var constants = CodeConstants();
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var src = Path.Combine(ContractSnapshots.RepoRoot, "src");
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            foreach (var arguments in SourceScanner.Constructions(File.ReadAllText(file)))
            {
                if (arguments.Count == 0 || !constants.TryGetValue(arguments[0].Trim(), out var code) || !SourceScanner.HasSuggestion(arguments))
                {
                    continue;
                }

                found.TryAdd(code, $"{Path.GetRelativePath(src, file)} ({arguments[0].Trim()})");
            }
        }

        return found;
    }

    [Fact]
    public void The_scan_finds_the_suggestions_this_test_relies_on()
    {
        // Guards the guard: if the scanner stopped recognising raise sites, the test below would pass on nothing.
        var raised = CodesRaisedWithASuggestion();
        Assert.Contains(PeriodErrorCodes.NotOpen, raised.Keys);
        Assert.Contains(PeriodErrorCodes.AlreadyClosed, raised.Keys);
        Assert.Contains("account.not-found", raised.Keys);
        Assert.Contains("setup.missing-posting-setup", raised.Keys);
        Assert.Contains("setup.missing-account", raised.Keys);
        Assert.True(raised.Count > 30, $"Only {raised.Count} codes raised with a suggestion found.");
    }

    [Fact]
    public void Every_error_code_raised_with_a_suggestion_has_a_next_step_in_every_language()
    {
        var errors = Assert.IsType<JsonObject>(Metadata.Value["messages"]?["errors"], exactMatch: false);
        var missing = CodesRaisedWithASuggestion()
            .Where(c => Languages.Any(l => string.IsNullOrWhiteSpace((string?)errors[c.Key]?["nextStep"]?[l])))
            .Select(c => $"{c.Key} [{c.Value}]")
            .ToArray();
        Assert.True(missing.Length == 0, $"Error codes raised with a suggestion but without an en and et next step ({missing.Length}): {string.Join("; ", missing)}");
    }

    [Theory]
    [InlineData("""x(new TypedError(A.B, "m", "f", "r", new SuggestedCommand("c", "d")));""", true)]
    [InlineData("""x(new TypedError(A.B, $"m {(s ? "a" : "b")}, {y}", "f", "r", fix));""", true)]
    [InlineData("""x(new(A.B, "m", field, rule: "r", suggestion: fix));""", true)]
    [InlineData("""x(new TypedError(A.B, "m", "f", "r"));""", false)]
    [InlineData("""x(new TypedError(A.B, "m, (with) a comma", "f", "r", null, args));""", false)]
    [InlineData("""x(new TypedError(A.B, @"m "" ,", 'x', "r", args: a));""", false)]
    public void The_scanner_reads_arguments_and_suggestions(string source, bool expected)
    {
        var arguments = Assert.Single(SourceScanner.Constructions(source));
        Assert.Equal("A.B", arguments[0].Trim());
        Assert.Equal(expected, SourceScanner.HasSuggestion(arguments));
    }

    /// <summary>A small C# reader: the top-level arguments of <c>new TypedError(…)</c> and <c>new(…)</c> expressions.</summary>
    private static class SourceScanner
    {
        /// <summary>The argument lists, as source text, of every <c>new TypedError(</c> and target-typed <c>new(</c>.</summary>
        public static IEnumerable<IReadOnlyList<string>> Constructions(string source)
        {
            var index = 0;
            while (index < source.Length)
            {
                var next = NextConstruction(source, index);
                if (next < 0)
                {
                    yield break;
                }

                yield return Arguments(source, next);
                index = next + 1;
            }
        }

        /// <summary>True when the arguments pass a suggestion: a named <c>suggestion:</c> or a non-null fifth positional argument.</summary>
        public static bool HasSuggestion(IReadOnlyList<string> arguments)
        {
            if (arguments.Any(a => a.TrimStart().StartsWith("suggestion:", StringComparison.Ordinal)))
            {
                var named = arguments.First(a => a.TrimStart().StartsWith("suggestion:", StringComparison.Ordinal));
                return named.TrimStart()["suggestion:".Length..].Trim() != "null";
            }

            var positional = arguments.TakeWhile(a => !IsNamed(a)).ToArray();
            return positional.Length >= 5 && positional[4].Trim() != "null";
        }

        private static bool IsNamed(string argument)
        {
            var text = argument.TrimStart();
            var colon = text.IndexOf(':', StringComparison.Ordinal);
            return colon > 0 && text[..colon].All(char.IsLetterOrDigit) && (colon + 1 >= text.Length || text[colon + 1] != ':');
        }

        /// <summary>The index of the '(' of the next construction at or after <paramref name="from"/>, skipping strings and comments; -1 when none.</summary>
        private static int NextConstruction(string s, int from)
        {
            var i = from;
            while (i < s.Length)
            {
                if (IsStringStart(s, i) || IsCommentStart(s, i) || s[i] == '\'')
                {
                    i = Skip(s, i);
                    continue;
                }

                if (string.CompareOrdinal(s, i, "new", 0, 3) == 0 && (i == 0 || !IsIdentifier(s[i - 1])))
                {
                    var j = i + 3;
                    while (j < s.Length && char.IsWhiteSpace(s[j]))
                    {
                        j++;
                    }

                    if (string.CompareOrdinal(s, j, "TypedError", 0, 10) == 0 && (j + 10 >= s.Length || !IsIdentifier(s[j + 10])))
                    {
                        j += 10;
                        while (j < s.Length && char.IsWhiteSpace(s[j]))
                        {
                            j++;
                        }
                    }

                    if (j < s.Length && s[j] == '(')
                    {
                        return j;
                    }
                }

                i++;
            }

            return -1;
        }

        /// <summary>The top-level arguments of the list opened at <paramref name="open"/>.</summary>
        private static List<string> Arguments(string s, int open)
        {
            var arguments = new List<string>();
            var start = open + 1;
            var depth = 0;
            var i = open + 1;
            while (i < s.Length)
            {
                if (IsStringStart(s, i) || IsCommentStart(s, i) || s[i] == '\'')
                {
                    i = Skip(s, i);
                    continue;
                }

                var ch = s[i];
                if (ch is '(' or '[' or '{')
                {
                    depth++;
                }
                else if (ch is ')' or ']' or '}')
                {
                    if (depth == 0)
                    {
                        if (i > start || arguments.Count > 0)
                        {
                            arguments.Add(s[start..i]);
                        }

                        return arguments;
                    }

                    depth--;
                }
                else if (ch == ',' && depth == 0)
                {
                    arguments.Add(s[start..i]);
                    start = i + 1;
                }

                i++;
            }

            return arguments;
        }

        private static bool IsIdentifier(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

        private static bool IsCommentStart(string s, int i) => s[i] == '/' && i + 1 < s.Length && (s[i + 1] == '/' || s[i + 1] == '*');

        private static bool IsStringStart(string s, int i)
        {
            var j = i;
            while (j < s.Length && j < i + 2 && (s[j] == '$' || s[j] == '@'))
            {
                j++;
            }

            return j < s.Length && s[j] == '"';
        }

        /// <summary>The index just after the string, char literal or comment that starts at <paramref name="i"/>.</summary>
        private static int Skip(string s, int i)
        {
            if (s[i] == '/' && s[i + 1] == '/')
            {
                var end = s.IndexOf('\n', i);
                return end < 0 ? s.Length : end + 1;
            }

            if (s[i] == '/' && s[i + 1] == '*')
            {
                var end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                return end < 0 ? s.Length : end + 2;
            }

            if (s[i] == '\'')
            {
                var j = i + 1;
                while (j < s.Length && s[j] != '\'')
                {
                    j += s[j] == '\\' ? 2 : 1;
                }

                return j + 1;
            }

            var interpolated = false;
            var verbatim = false;
            while (s[i] is '$' or '@')
            {
                interpolated |= s[i] == '$';
                verbatim |= s[i] == '@';
                i++;
            }

            if (string.CompareOrdinal(s, i, "\"\"\"", 0, 3) == 0)
            {
                var end = s.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                return end < 0 ? s.Length : end + 3;
            }

            i++; // the opening quote
            while (i < s.Length)
            {
                var ch = s[i];
                if (!verbatim && ch == '\\')
                {
                    i += 2;
                    continue;
                }

                if (ch == '"')
                {
                    if (verbatim && i + 1 < s.Length && s[i + 1] == '"')
                    {
                        i += 2;
                        continue;
                    }

                    return i + 1;
                }

                if (interpolated && ch == '{')
                {
                    if (i + 1 < s.Length && s[i + 1] == '{')
                    {
                        i += 2;
                        continue;
                    }

                    i = SkipHole(s, i + 1);
                    continue;
                }

                i++;
            }

            return s.Length;
        }

        /// <summary>The index after the '}' closing an interpolation hole whose code starts at <paramref name="i"/>.</summary>
        private static int SkipHole(string s, int i)
        {
            var depth = 0;
            while (i < s.Length)
            {
                if (IsStringStart(s, i) || s[i] == '\'')
                {
                    i = Skip(s, i);
                    continue;
                }

                var ch = s[i];
                if (ch is '(' or '[' or '{')
                {
                    depth++;
                }
                else if (ch is ')' or ']' or '}')
                {
                    if (depth == 0 && ch == '}')
                    {
                        return i + 1;
                    }

                    depth--;
                }

                i++;
            }

            return s.Length;
        }
    }
}
