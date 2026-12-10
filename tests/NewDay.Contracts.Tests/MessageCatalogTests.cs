using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/explain-palette-et.md</c> E16, E17, E21, E27 and decisions 6 and 11 (#242, #244): the UI
/// metadata the web app reads (<c>contracts/ui-metadata.json</c>, which <see cref="ContractDriftTests"/> keeps equal
/// to what the server serves) carries an English and an Estonian text for every error code and every explain fact
/// code the shipped code declares, so no refusal or fact is shown in English to an Estonian user because a text was
/// forgotten. The codes are found by reflection, not listed here, so a new code without texts fails this test.
/// </summary>
public sealed partial class MessageCatalogTests
{
    private static readonly string[] Languages = ["en", "et"];
    private static readonly HashSet<string> PlaceholderKinds = new(StringComparer.Ordinal) { "date", "number", "amount", "command", "scope" };
    private static readonly HashSet<string> FactKinds = new(StringComparer.Ordinal) { "text", "date", "number", "amount", "enum" };

    private static readonly Lazy<JsonObject> Metadata = new(() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!.AsObject());

    [GeneratedRegex("^[a-z][a-z0-9-]*(\\.[a-z0-9][a-z0-9-]*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    [GeneratedRegex("\\{([A-Za-z][A-Za-z0-9]*)(?::([a-z]+))?\\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    /// <summary>Every assembly that ships: the kernel, the contracts, the host and every distributed module.</summary>
    private static IEnumerable<Assembly> ShippedAssemblies() =>
        new[] { typeof(TypedError).Assembly, typeof(ModuleCatalog).Assembly, typeof(ContractErrorCodes).Assembly, typeof(ScopeCatalog).Assembly }
            .Concat(global::NewDay.Server.Distribution.Modules().Select(m => m.GetType().Assembly))
            .Distinct();

    /// <summary>The constant codes of public static classes whose name ends with one of <paramref name="suffixes"/>.</summary>
    private static SortedSet<string> Codes(params string[] suffixes) =>
        new(
            ShippedAssemblies()
                .SelectMany(a => a.GetExportedTypes())
                .Where(t => t is { IsAbstract: true, IsSealed: true } && suffixes.Any(s => t.Name.EndsWith(s, StringComparison.Ordinal)))
                .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
                .Where(f => f.IsLiteral && f.FieldType == typeof(string))
                .Select(f => (string)f.GetRawConstantValue()!)
                .Where(c => CodePattern().IsMatch(c)),
            StringComparer.Ordinal);

    private static JsonObject Messages() =>
        Assert.IsType<JsonObject>(Metadata.Value["messages"], exactMatch: false);

    private static JsonObject Section(string name) => Assert.IsType<JsonObject>(Messages()[name], exactMatch: false);

    private static string Text(JsonNode? localized, string language, string what)
    {
        var text = (string?)localized?[language];
        Assert.False(string.IsNullOrWhiteSpace(text), $"{what} has no '{language}' text.");
        return text!;
    }

    private static string[] Placeholders(string text) =>
        [.. Placeholder().Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal)];

    private static void AssertSamePlaceholders(JsonNode? localized, string what)
    {
        var en = Text(localized, "en", what);
        var et = Text(localized, "et", what);
        Assert.True(Placeholders(en).SequenceEqual(Placeholders(et)), $"{what}: en uses {string.Join(", ", Placeholders(en))}, et uses {string.Join(", ", Placeholders(et))}.");
        foreach (Match match in Placeholder().Matches(en))
        {
            Assert.True(!match.Groups[2].Success || PlaceholderKinds.Contains(match.Groups[2].Value), $"{what}: unknown placeholder kind in {match.Value}.");
        }
    }

    [Fact]
    public void Reflection_finds_the_codes_this_test_relies_on()
    {
        // Guards the guard: if the naming convention changed, the completeness tests below would pass on nothing.
        var errors = Codes("Errors", "ErrorCodes");
        var facts = Codes("Facts");
        Assert.Contains(PeriodErrorCodes.NotOpen, errors);
        Assert.Contains(AccessErrorCodes.MissingScope, errors);
        Assert.Contains(ContractErrorCodes.InvalidPayload, errors);
        Assert.Contains("customer.name-required", errors);
        Assert.Contains("invoice.quantity-invalid", errors);
        Assert.Contains(PartySnapshotFacts.Name, facts);
        Assert.Contains(PostingLineFacts.SourceLine, facts);
        Assert.Contains("tax.rate", facts);
        Assert.Contains("payment.no", facts);
        Assert.True(errors.Count > 100, $"Only {errors.Count} error codes found.");
    }

    [Fact]
    public void E17_every_error_code_has_an_English_and_an_Estonian_message_with_the_same_placeholders()
    {
        var catalogue = Section("errors");
        var missing = Codes("Errors", "ErrorCodes").Where(code => catalogue[code]?["message"]?["en"] is null || catalogue[code]?["message"]?["et"] is null).ToArray();
        Assert.True(missing.Length == 0, $"Error codes without an en and et message ({missing.Length}): {string.Join(", ", missing)}");
        foreach (var (code, entry) in catalogue)
        {
            AssertSamePlaceholders(entry?["message"], $"errors['{code}'].message");
            if (entry?["nextStep"] is { } next)
            {
                AssertSamePlaceholders(next, $"errors['{code}'].nextStep");
            }
        }
    }

    [Fact]
    public void E17_every_fact_code_has_an_English_and_an_Estonian_label_and_a_known_kind()
    {
        var catalogue = Section("facts");
        var missing = Codes("Facts").Where(code => catalogue[code]?["label"]?["en"] is null || catalogue[code]?["label"]?["et"] is null).ToArray();
        Assert.True(missing.Length == 0, $"Fact codes without an en and et label ({missing.Length}): {string.Join(", ", missing)}");
        foreach (var (code, entry) in catalogue)
        {
            var kind = (string?)entry?["kind"];
            Assert.True(kind is not null && FactKinds.Contains(kind), $"facts['{code}'] has kind '{kind}'.");
            if (kind == "enum")
            {
                Assert.True(Section("values")[code] is JsonObject, $"facts['{code}'] is an enum without values.");
            }
        }

        Assert.Equal("date", (string?)catalogue["tax.date"]?["kind"]);
        Assert.Equal("date", (string?)catalogue[PostingLineFacts.DueDate]?["kind"]);
        Assert.Equal("amount", (string?)catalogue[PostingLineFacts.SourceLine]?["kind"]);
        Assert.Equal("enum", (string?)catalogue["tax.treatment"]?["kind"]);
    }

    [Fact]
    public void E17_enum_fact_values_are_labelled_in_both_languages()
    {
        var values = Section("values");
        var treatments = Enum.GetNames<TaxTreatment>().Select(Kebab).ToArray();
        foreach (var (code, expected) in new[] { ("tax.treatment", treatments), ("payment.direction", new[] { "received", "made" }) })
        {
            var labels = Assert.IsType<JsonObject>(values[code], exactMatch: false);
            Assert.Equal(expected.Order(StringComparer.Ordinal), labels.Select(p => p.Key).Order(StringComparer.Ordinal));
            foreach (var (value, label) in labels)
            {
                Assert.All(Languages, l => Text(label, l, $"values['{code}']['{value}']"));
            }
        }

        Assert.NotEqual((string?)values["tax.treatment"]?["normal"]?["en"], (string?)values["tax.treatment"]?["normal"]?["et"]);
    }

    [Fact]
    public void E17_every_scope_a_command_needs_has_a_label_in_both_languages()
    {
        var scopes = Section("scopes");
        var needed = Assert.IsType<JsonArray>(Metadata.Value["commands"])
            .SelectMany(c => c?["scopes"]?.AsArray().Select(s => (string)s!) ?? [])
            .Concat(ScopeCatalog.Default.Scopes.Select(s => s.Name))
            .Distinct(StringComparer.Ordinal);
        foreach (var scope in needed)
        {
            Assert.All(Languages, l => Text(scopes[scope], l, $"scopes['{scope}']"));
        }
    }

    [Fact]
    public void E21_every_event_has_an_Estonian_label()
    {
        var missing = Assert.IsType<JsonArray>(Metadata.Value["events"])
            .Where(e => string.IsNullOrWhiteSpace((string?)e?["labels"]?["et"]))
            .Select(e => (string?)e?["name"])
            .ToArray();
        Assert.True(missing.Length == 0, $"Events without an Estonian label: {string.Join(", ", missing)}");
    }

    [Fact]
    public void E27_the_missing_scope_refusal_speaks_of_permission_and_who_grants_it_not_of_tokens_or_scopes()
    {
        var message = Section("errors")[AccessErrorCodes.MissingScope]?["message"];
        var en = Text(message, "en", "auth.missing-scope");
        var et = Text(message, "et", "auth.missing-scope");

        foreach (var text in new[] { en, et })
        {
            var words = Placeholder().Replace(text, " ");
            Assert.DoesNotContain("token", words, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("scope", words, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("skoop", words, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("{command:command}", text, StringComparison.Ordinal);
            Assert.Contains("{scope:scope}", text, StringComparison.Ordinal);
        }

        Assert.Contains("permission", en, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("administrator", en, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("õigus", et, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("administraator", et, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void E16_period_not_open_names_the_date_and_has_a_next_step_in_both_languages()
    {
        var entry = Section("errors")[PeriodErrorCodes.NotOpen];
        Assert.All(Languages, l => Assert.Contains("{date:date}", Text(entry?["message"], l, "period.not-open"), StringComparison.Ordinal));
        Assert.All(Languages, l => Assert.Contains("{date:date}", Text(entry?["nextStep"], l, "period.not-open next step"), StringComparison.Ordinal));
    }

    private static string Kebab(string name) =>
        string.Concat(name.Select((ch, i) => char.IsUpper(ch) ? (i > 0 ? "-" : "") + char.ToLowerInvariant(ch) : ch.ToString()));
}
