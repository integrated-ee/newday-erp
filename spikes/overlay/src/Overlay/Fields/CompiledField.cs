using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Overlay.Fields;

/// <summary>
/// One field definition turned into (a) its JSON Schema and (b) a check that accepts exactly the
/// values that schema accepts. Both come from the same definition in this one class; the oracle
/// test checks them against an independent JSON Schema validator.
/// </summary>
public sealed class CompiledField
{
    public const int DefaultTextMaxLength = 250;
    public const int MaxTextMaxLength = 2000;
    public const int LinkMaxLength = 64;
    public const int DefaultNumberScale = 6;
    public const int MoneyScale = 2;

    /// <summary>Numbers are bounded so every accepted value fits <see cref="decimal"/> and numeric(28,6).</summary>
    public const decimal NumberLimit = 1_000_000_000_000_000m;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(50);

    private readonly Regex? _pattern;
    private readonly HashSet<string> _options;
    private readonly int _maxLength;
    private readonly int _scale;
    private readonly decimal _min;
    private readonly decimal _max;

    public FieldDefinition Definition { get; }
    public string Name => Definition.Name;

    /// <summary>Builds the field's JSON Schema (a new instance each call; schemas are not kept in memory).</summary>
    public JsonObject CreateSchema() => BuildSchema();

    public CompiledField(FieldDefinition definition)
    {
        Definition = definition;
        var c = definition.Constraints;
        _maxLength = definition.Type switch
        {
            FieldType.Text => c.MaxLength ?? DefaultTextMaxLength,
            FieldType.Link => LinkMaxLength,
            _ => 0,
        };
        _scale = definition.Type switch
        {
            FieldType.Money => MoneyScale,
            FieldType.Number => c.Scale ?? DefaultNumberScale,
            _ => 0,
        };
        _min = c.Min ?? -NumberLimit;
        _max = c.Max ?? NumberLimit;
        _pattern = c.Pattern is null ? null : SharedPattern(c.Pattern);
        _options = definition.Options.Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
    }

    // NonBacktracking: patterns come from tenant admins, and matching runs on the shared kernel
    // CPU, so it must be linear-time. Such a regex costs ~90 KiB, so compiled patterns are shared
    // across tenants and overlay versions (a regex is a pure function of its pattern text).
    // The tenant's pattern is ECMA-262 (what the schema says); .NET runs its SafePattern translation.
    internal static Regex CreatePattern(string pattern)
    {
        if (!SafePattern.TryTranslate(pattern, out var dotnet, out var error)) throw new ArgumentException(error, nameof(pattern));
        return new Regex(dotnet, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, RegexTimeout);
    }

    private const int MaxSharedPatterns = 4096;
    private static readonly ConcurrentDictionary<string, Regex> Patterns = new(StringComparer.Ordinal);

    internal static Regex SharedPattern(string pattern)
    {
        if (Patterns.TryGetValue(pattern, out var regex)) return regex;
        regex = CreatePattern(pattern);
        return Patterns.Count < MaxSharedPatterns ? Patterns.GetOrAdd(pattern, regex) : regex;
    }

    /// <summary>Checks a value. Returns null when valid, else the error code and the rule.</summary>
    public (string Code, string Rule)? Check(JsonNode? value)
    {
        var kind = value?.GetValueKind() ?? JsonValueKind.Null;
        switch (Definition.Type)
        {
            case FieldType.Text:
                {
                    if (kind != JsonValueKind.String) return WrongType("text");
                    var s = value!.GetValue<string>();
                    if (CodePoints(s) > _maxLength) return ("custom.too-long", $"at most {_maxLength} characters");
                    if (_pattern is not null && !Matches(s)) return ("custom.pattern", $"must match {Definition.Constraints.Pattern}");
                    return null;
                }
            case FieldType.Number:
            case FieldType.Money:
                {
                    if (kind != JsonValueKind.Number) return WrongType(Definition.Type == FieldType.Money ? "money amount" : "number");
                    if (!TryGetDecimal(value!, out var d))
                        return ("custom.out-of-range", string.Create(CultureInfo.InvariantCulture, $"between {_min} and {_max}"));
                    if (d < _min) return ("custom.below-minimum", string.Create(CultureInfo.InvariantCulture, $"at least {_min}"));
                    if (d > _max) return ("custom.above-maximum", string.Create(CultureInfo.InvariantCulture, $"at most {_max}"));
                    // Count decimals on the JSON token, not the parsed decimal: decimal rounds
                    // beyond 28 digits, and the token is what gets stored.
                    if (ExactScale(value!) > _scale) return ("custom.too-many-decimals", $"at most {_scale} decimals");
                    return null;
                }
            case FieldType.Date:
                {
                    if (kind != JsonValueKind.String) return WrongType("date");
                    var s = value!.GetValue<string>();
                    return DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                        ? null
                        : ("custom.invalid-date", "a date as yyyy-mm-dd");
                }
            case FieldType.YesNo:
                return kind is JsonValueKind.True or JsonValueKind.False ? null : WrongType("yes/no");
            case FieldType.Option:
                {
                    if (kind != JsonValueKind.String) return WrongType("option");
                    return _options.Contains(value!.GetValue<string>())
                        ? null
                        : ("custom.unknown-option", "one of: " + string.Join(", ", Definition.Options.Select(o => o.Key)));
                }
            case FieldType.Link:
                {
                    if (kind != JsonValueKind.String) return WrongType($"link to {Definition.LinkTo}");
                    var n = CodePoints(value!.GetValue<string>());
                    if (n == 0) return ("custom.empty", "not empty");
                    if (n > _maxLength) return ("custom.too-long", $"at most {_maxLength} characters");
                    // Existence of the linked record is a read: the handler checks it and records the read.
                    return null;
                }
            default:
                throw new InvalidOperationException($"Unknown field type {Definition.Type}");
        }
    }

    private static (string, string) WrongType(string what) => ("custom.wrong-type", $"must be a {what}");

    /// <summary>JSON Schema counts string length in Unicode code points, not UTF-16 units.</summary>
    internal static int CodePoints(string s)
    {
        var n = 0;
        foreach (var _ in s.EnumerateRunes()) n++;
        return n;
    }

    internal static bool TryGetDecimal(JsonNode node, out decimal value)
    {
        value = 0;
        var v = node.AsValue();
        if (v.TryGetValue(out JsonElement e)) return e.TryGetDecimal(out value);
        if (v.TryGetValue(out value)) return true;
        // A value built in code (e.g. an int default): read it the way it would arrive as JSON.
        return JsonSerializer.SerializeToElement(v).TryGetDecimal(out value);
    }

    /// <summary>Decimals after dropping trailing zeros: 1.50 has 1, 1.000 has 0.</summary>
    internal static int EffectiveScale(decimal d) => (d / 1.000000000000000000000000000000000m).Scale;

    private bool Matches(string s)
    {
        try { return _pattern!.IsMatch(s); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    /// <summary>
    /// The number of decimals a JSON number really has, from its token: "1.50" → 1,
    /// "1.5e1" → 0, "1e-30" → 30, "100.0000000000000000000000000001" → 28. Values built in code
    /// (not parsed) are exact decimals already.
    /// </summary>
    internal static int ExactScale(JsonNode node)
    {
        if (!node.AsValue().TryGetValue(out JsonElement e))
            return TryGetDecimal(node, out var d) ? EffectiveScale(d) : int.MaxValue;
        var raw = e.GetRawText();
        var ePos = raw.IndexOfAny(['e', 'E']);
        var exponent = 0L;
        if (ePos >= 0)
        {
            var expText = raw[(ePos + 1)..];
            if (expText.Length > 7 || !long.TryParse(expText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
                return int.MaxValue;
            raw = raw[..ePos];
        }
        var dot = raw.IndexOf('.', StringComparison.Ordinal);
        var fraction = dot < 0 ? "" : raw[(dot + 1)..];
        var integer = (dot < 0 ? raw : raw[..dot]).TrimStart('-');
        // Decimals = fraction digits - exponent, after dropping trailing zeros of the digits.
        var digits = (integer + fraction).AsSpan();
        var scale = fraction.Length - exponent;
        while (scale > 0 && digits.Length > 0 && digits[^1] == '0')
        {
            digits = digits[..^1];
            scale--;
        }
        return scale <= 0 ? 0 : scale > int.MaxValue ? int.MaxValue : (int)scale;
    }

    private JsonObject BuildSchema()
    {
        var d = Definition;
        var s = new JsonObject();
        switch (d.Type)
        {
            case FieldType.Text:
                s["type"] = "string";
                s["maxLength"] = _maxLength;
                if (d.Constraints.Pattern is not null) s["pattern"] = d.Constraints.Pattern;
                break;
            case FieldType.Number:
            case FieldType.Money:
                s["type"] = "number";
                s["minimum"] = _min;
                s["maximum"] = _max;
                // multipleOf is exact for decimal-based validators; JavaScript validators need a
                // tolerance (Ajv multipleOfPrecision), so x-scale states the precision directly.
                s["multipleOf"] = Step(_scale);
                s["x-scale"] = _scale;
                break;
            case FieldType.Date:
                s["type"] = "string";
                s["format"] = "date";
                // format is only an annotation in JSON Schema 2020-12; the pattern holds everywhere.
                s["pattern"] = "^[0-9]{4}-[0-9]{2}-[0-9]{2}$";
                break;
            case FieldType.YesNo:
                s["type"] = "boolean";
                break;
            case FieldType.Option:
                s["type"] = "string";
                s["enum"] = new JsonArray(d.Options.Select(o => (JsonNode)o.Key).ToArray());
                s["x-options"] = new JsonArray(d.Options.Select(o => (JsonNode)new JsonObject
                {
                    ["key"] = o.Key,
                    ["labels"] = new JsonObject { ["et"] = o.Labels.Et, ["en"] = o.Labels.En },
                }).ToArray());
                break;
            case FieldType.Link:
                s["type"] = "string";
                s["minLength"] = 1;
                s["maxLength"] = _maxLength;
                s["x-link"] = d.LinkTo;
                break;
        }

        s["title"] = d.Labels.En;
        s["description"] = $"{d.Labels.En} (et: {d.Labels.Et})";
        if (d.Default is not null) s["default"] = d.Default.DeepClone();
        s["x-labels"] = new JsonObject { ["et"] = d.Labels.Et, ["en"] = d.Labels.En };
        s["x-field-type"] = TypeName(d.Type);
        s["x-placement"] = new JsonObject { ["section"] = d.Placement.Section, ["order"] = d.Placement.Order };
        s["x-field-version"] = d.Version;
        if (d.Filterable) s["x-filterable"] = true;
        return s;
    }

    public static string TypeName(FieldType t) => JsonNamingPolicy.KebabCaseLower.ConvertName(t.ToString());

    private static decimal Step(int scale)
    {
        var step = 1m;
        for (var i = 0; i < scale; i++) step /= 10m;
        return step;
    }
}
