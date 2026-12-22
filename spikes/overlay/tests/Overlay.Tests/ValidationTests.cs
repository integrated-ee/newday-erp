using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Overlay.Contracts;
using Overlay.Fields;
using Overlay.Tenancy;

namespace Overlay.Tests;

public class FieldValidationTests
{
    private static readonly TenantOverlay Overlay = Samples.Overlay();

    /// <summary>Validates one customer custom value (plus the required industry code) and returns the error codes.</summary>
    private static string[] CustomerErrors(string field, string json)
    {
        var custom = new JsonObject { ["industry_code"] = "G4711" };
        custom[field] = JsonNode.Parse(json);
        var r = CommandValidator.Validate(new CreateCustomer("C1", "A", null, "EUR", custom), Overlay);
        return r.Errors.Select(e => e.Code).ToArray();
    }

    [Theory]
    // text: max length, pattern
    [InlineData("industry_code", "\"G47\"")]
    [InlineData("notes", "\"Tähelepanu: õ, ä, ö, ü\"")]
    // money: currency precision, bounds
    [InlineData("credit_limit", "0")]
    [InlineData("credit_limit", "1000000")]
    [InlineData("credit_limit", "12.5")]
    [InlineData("credit_limit", "12.50")]
    [InlineData("credit_limit", "12.500")]
    // number with scale 0
    [InlineData("payment_days", "30")]
    [InlineData("payment_days", "30.0")]
    [InlineData("payment_days", "1.5e1")]
    [InlineData("payment_days", "1500e-2")]
    [InlineData("credit_limit", "1.25E2")]
    // date
    [InlineData("contract_end", "\"2028-02-29\"")]
    // yes/no
    [InlineData("key_account", "true")]
    // option
    [InlineData("region", "\"west\"")]
    // link
    [InlineData("parent_customer", "\"C00042\"")]
    public void Accepts(string field, string json) => Assert.Empty(CustomerErrors(field, json));

    [Theory]
    [InlineData("industry_code", "\"g4711\"", "custom.pattern")]
    [InlineData("industry_code", "\"G47111111111\"", "custom.too-long")]
    [InlineData("industry_code", "4711", "custom.wrong-type")]
    [InlineData("notes", "null", "custom.wrong-type")]
    [InlineData("credit_limit", "12.345", "custom.too-many-decimals")]
    [InlineData("credit_limit", "-0.01", "custom.below-minimum")]
    [InlineData("credit_limit", "1000000.01", "custom.above-maximum")]
    [InlineData("credit_limit", "\"12.50\"", "custom.wrong-type")]
    [InlineData("credit_limit", "1e30", "custom.out-of-range")]
    [InlineData("payment_days", "30.5", "custom.too-many-decimals")]
    // Beyond decimal's 28 digits the parsed value rounds; the decimals are counted on the token.
    [InlineData("credit_limit", "1e-30", "custom.too-many-decimals")]
    [InlineData("credit_limit", "100.0000000000000000000000000001", "custom.too-many-decimals")]
    [InlineData("payment_days", "14.00000000000000000000000000001", "custom.too-many-decimals")]
    [InlineData("payment_days", "1.55e1", "custom.too-many-decimals")]
    [InlineData("industry_code", "\"G4711\\n\"", "custom.pattern")]
    [InlineData("payment_days", "366", "custom.above-maximum")]
    [InlineData("contract_end", "\"2027-02-29\"", "custom.invalid-date")]
    [InlineData("contract_end", "\"31.12.2027\"", "custom.invalid-date")]
    [InlineData("contract_end", "\"2027-12-31T00:00:00Z\"", "custom.invalid-date")]
    [InlineData("key_account", "\"yes\"", "custom.wrong-type")]
    [InlineData("key_account", "1", "custom.wrong-type")]
    [InlineData("region", "\"North\"", "custom.unknown-option")]
    [InlineData("region", "[\"north\"]", "custom.wrong-type")]
    [InlineData("parent_customer", "\"\"", "custom.empty")]
    [InlineData("parent_customer", "42", "custom.wrong-type")]
    [InlineData("shoe_size", "42", "custom.unknown-field")]
    public void Rejects(string field, string json, string code) => Assert.Equal([code], CustomerErrors(field, json));

    [Fact]
    public void Errors_carry_the_field_path_the_rule_and_a_next_command()
    {
        var invoice = Samples.Invoice();
        invoice.Lines[1].Custom!["color"] = "purple";
        var r = CommandValidator.Validate(invoice, Overlay);
        var e = Assert.Single(r.Errors);
        Assert.Equal(new CommandError("custom.unknown-option", "lines[1].custom.color", "one of: red, green, blue", "schema.change-field"), e);
    }

    [Fact]
    public void Missing_required_field_is_refused_and_defaults_are_applied()
    {
        var r = CommandValidator.Validate(new CreateCustomer("C1", "A", null, "EUR", new JsonObject { ["region"] = "north" }), Overlay);
        var e = Assert.Single(r.Errors);
        Assert.Equal(("custom.required", "custom.industry_code"), (e.Code, e.Field));

        var ok = CommandValidator.Validate(new CreateCustomer("C1", "A", null, "EUR", new JsonObject { ["industry_code"] = "A01" }), Overlay);
        Assert.True(ok.IsValid);
        var stored = ok.Custom["custom"]!;
        Assert.Equal(14, stored["payment_days"]!.GetValue<int>());
        Assert.False(stored["key_account"]!.GetValue<bool>());
    }

    [Fact]
    public void Values_given_are_never_overwritten_by_defaults_and_the_input_is_not_mutated()
    {
        var input = new JsonObject { ["industry_code"] = "A01", ["payment_days"] = 30 };
        var r = CommandValidator.Validate(new CreateCustomer("C1", "A", null, "EUR", input), Overlay);
        Assert.Equal(30, r.Custom["custom"]!["payment_days"]!.GetValue<int>());
        Assert.False(input.ContainsKey("key_account"));
    }

    [Fact]
    public void The_sample_invoice_is_valid_and_every_line_is_validated()
    {
        var r = CommandValidator.Validate(Samples.Invoice(), Overlay);
        Assert.True(r.IsValid, string.Join("; ", r.Errors));
        Assert.Equal(["custom", "lines[0].custom", "lines[1].custom", "lines[2].custom"], r.Custom.Keys.Order(StringComparer.Ordinal));
        // gift defaults to false on lines that do not set it
        Assert.False(r.Custom["lines[0].custom"]!["gift"]!.GetValue<bool>());
        Assert.True(r.Custom["lines[2].custom"]!["gift"]!.GetValue<bool>());
    }

    [Fact]
    public void Without_custom_fields_only_an_absent_or_empty_custom_object_is_valid()
    {
        var empty = TenantOverlay.Empty("t");
        Assert.True(CommandValidator.Validate(new CreateItem("I1", "x", "pcs", 1m), empty).IsValid);
        Assert.True(CommandValidator.Validate(new CreateItem("I1", "x", "pcs", 1m, new JsonObject()), empty).IsValid);
        Assert.Equal("custom.unknown-field",
            CommandValidator.Validate(new CreateItem("I1", "x", "pcs", 1m, new JsonObject { ["a"] = 1 }), empty).Errors.Single().Code);
    }

    [Fact]
    public void Max_length_counts_code_points_like_json_schema()
    {
        var defs = Samples.Definitions([new AddField(Entities.Item, "symbol", new("Sümbol", "Symbol"), FieldType.Text, new FieldConstraints(MaxLength: 2))]);
        var overlay = new TenantOverlay("t", 1, defs);
        // Two emoji are four UTF-16 units but two code points.
        Assert.True(CommandValidator.Validate(new CreateItem("I1", "x", "pcs", 1m, new JsonObject { ["symbol"] = "🚲🚲" }), overlay).IsValid);
        Assert.False(CommandValidator.Validate(new CreateItem("I1", "x", "pcs", 1m, new JsonObject { ["symbol"] = "🚲🚲🚲" }), overlay).IsValid);
    }

    [Fact]
    public void Duplicate_keys_in_a_command_are_refused_by_the_deserializer()
    {
        Assert.Throws<System.Text.Json.JsonException>(() => StaticSchemas.Deserialize<CreateCustomer>(
            """{"customerNo":"C1","name":"A","vatNo":null,"currency":"EUR","custom":{"region":"north","region":"south"}}"""));
        Assert.Throws<System.Text.Json.JsonException>(() => StaticSchemas.Deserialize<CreateCustomer>(
            """{"customerNo":"C1","customerNo":"C2","name":"A","vatNo":null,"currency":"EUR"}"""));
    }
}

/// <summary>Tenant patterns must mean the same in .NET and in ECMA-262 (browser, partner plugins).</summary>
public class SafePatternTests
{
    /// <summary>
    /// Matches with the translation and options <see cref="CompiledField.CreatePattern"/> gives, but without its 50 ms match
    /// timeout: what a pattern means must not depend on the clock (#568). The first match of a fresh NonBacktracking regex
    /// builds its states lazily and, on a loaded machine, can pass 50 ms. Then .NET either throws RegexMatchTimeoutException
    /// or, when the deadline passes while it builds the transition for the input's last character, returns "no match"
    /// (.NET 10.0.2 <c>SymbolicRegexMatcher.FindEndPositionDeltasDFAOptimized</c> reads the old state's nullability when
    /// <c>TryCreateNewTransition</c> gives up on the timeout); both were seen in CI. The timeout itself is checked below.
    /// </summary>
    private static bool Match(string pattern, string input)
    {
        var timed = CompiledField.CreatePattern(pattern);
        return new Regex(timed.ToString(), timed.Options).IsMatch(input);
    }

    [Fact]
    public void Patterns_run_on_the_linear_engine_with_a_match_timeout()
    {
        var regex = CompiledField.CreatePattern("^[^a]{2}$");
        Assert.Equal(RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, regex.Options);
        Assert.NotEqual(Regex.InfiniteMatchTimeout, regex.MatchTimeout);
        Assert.Equal(Regex.InfiniteMatchTimeout, new Regex(regex.ToString(), regex.Options).MatchTimeout);
    }

    [Theory]
    // What JavaScript says (checked with Node, /u flag): .NET's own reading differs for each.
    [InlineData("^[0-9]{3}$", "123", true)]
    [InlineData("^[0-9]{3}$", "123\n", false)]
    [InlineData("^a.c$", "a\rc", false)]
    [InlineData("^a.c$", "abc", true)]
    [InlineData("^(?:ab)+$", "abab", true)]
    [InlineData("^[A-Z\\-]+$", "A-B", true)]
    [InlineData("^\\$[0-9]+$", "$12", true)]
    [InlineData("^a{2,}$", "aaa", true)]
    // JavaScript with the u flag counts code points: an emoji is one character for . and [^...].
    [InlineData("^.{3}$", "🚲🚲🚲", true)]
    [InlineData("^.{6}$", "🚲🚲🚲", false)]
    [InlineData("^[^a]$", "🚲", true)]
    [InlineData("^[^a]{2}$", "🚲", false)]
    [InlineData("^[^a]{2}$", "bc", true)]
    // A '-' first or last in a class is a literal, also in a negated class.
    [InlineData("^[^a-]+$", "bcé", true)]
    [InlineData("^[^a-]+$", "b-c", false)]
    [InlineData("^[^-a]+$", "bcé", true)]
    [InlineData("^[^-a]+$", "a", false)]
    [InlineData("^[a-]+$", "a-a", true)]
    [InlineData("^[a-]+$", "b", false)]
    [InlineData("^[^a\\\\-]+$", "b", true)]
    [InlineData("^[^a\\\\-]+$", "\\", false)]
    public void Translated_patterns_match_like_ecmascript(string pattern, string input, bool expected) =>
        Assert.Equal(expected, Match(pattern, input));

    [Theory]
    [InlineData("^\\d{3}$")]
    [InlineData("^\\w+$")]
    [InlineData("^(?=a)a$")]
    [InlineData("^(?<x>a)$")]
    [InlineData("(a)\\1")]
    [InlineData("^[a-z$")]
    [InlineData("^🚲$")]
    // Refused by JavaScript with the u flag (checked with Node), though .NET accepts them.
    [InlineData("^AB\\-[0-9]+$")]
    [InlineData("a]")]
    [InlineData("a}")]
    [InlineData("a{")]
    [InlineData("x{a}")]
    [InlineData("{2}")]
    [InlineData("(|{2})")]
    [InlineData("[a-z-[aeiou]]")]
    // An empty class matches nothing in JavaScript and does not parse in .NET.
    [InlineData("[]")]
    public void Patterns_outside_the_safe_subset_are_refused_at_add_field(string pattern)
    {
        var d = SchemaDecider.Decide(new AddField(Entities.Item, "code", new("Kood", "Code"), FieldType.Text, new FieldConstraints(Pattern: pattern)), [], 1);
        Assert.Equal("schema.invalid-pattern", d.Errors.Single().Code);
    }

    [Theory]
    [InlineData("region\n")]
    [InlineData("region ")]
    public void Field_names_with_a_trailing_newline_or_space_are_refused(string name) =>
        Assert.Equal("schema.invalid-name",
            SchemaDecider.Decide(new AddField(Entities.Item, name, new("a", "a"), FieldType.Text), [], 1).Errors.Single().Code);

    [Fact]
    public void Option_keys_with_a_trailing_newline_are_refused() =>
        Assert.Equal("schema.invalid-option-key",
            SchemaDecider.Decide(new AddField(Entities.Item, "colour", new("a", "a"), FieldType.Option,
                Options: [new FieldOption("red\n", new("a", "a"))]), [], 1).Errors.Single().Code);

    [Fact]
    public void A_tenant_may_use_a_bounded_number_of_distinct_patterns()
    {
        var adds = Enumerable.Range(0, SchemaDecider.MaxPatternsPerTenant)
            .Select(i => new AddField(Entities.Item, $"p{i}", new("a", "a"), FieldType.Text, new FieldConstraints(Pattern: $"^[a-z]{{{i + 1}}}$")));
        var defs = Samples.Definitions(adds);
        var same = SchemaDecider.Decide(new AddField(Entities.Item, "again", new("a", "a"), FieldType.Text, new FieldConstraints(Pattern: "^[a-z]{1}$")), defs, 99);
        Assert.True(same.Accepted);
        var one = SchemaDecider.Decide(new AddField(Entities.Item, "more", new("a", "a"), FieldType.Text, new FieldConstraints(Pattern: "^[0-9]+$")), defs, 99);
        Assert.Equal("schema.too-many-patterns", one.Errors.Single().Code);

        // Hide one, add a new pattern in its place, then restoring the hidden one must be refused.
        var hidden = SchemaDecider.Decide(new RemoveField(Entities.Item, "p0"), defs, 100).Definition!;
        var latest = SchemaDecider.Latest([.. defs, hidden]);
        var added = SchemaDecider.Decide(new AddField(Entities.Item, "more", new("a", "a"), FieldType.Text, new FieldConstraints(Pattern: "^[0-9]+$")), latest, 101);
        Assert.True(added.Accepted);
        var restore = SchemaDecider.Decide(new RestoreField(Entities.Item, "p0"), [.. latest, added.Definition!], 102);
        Assert.Equal("schema.too-many-patterns", restore.Errors.Single().Code);
    }
}
