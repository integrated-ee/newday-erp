using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace NewDay.Kernel;

/// <summary>
/// What is checked of a command's values beside their JSON types, for everyone who reads a command from outside: the reader of
/// the API, the plugin host (spec <c>docs/specs/wasm-plugin-host.md</c>, WPH41) and a schedule's step (spec
/// <c>docs/specs/slice-2/currencies.md</c>, X93), so all refuse the same.
/// </summary>
public static partial class CommandInputChecks
{
    /// <summary>The rule of a number with more decimals than its member takes.</summary>
    public const string ScaleRule = "scale";

    /// <summary>
    /// The decimals a JSON number token really has, counted on the text (not on a decimal, which rounds
    /// past 28 digits): <c>1.50</c> → 1, <c>12.345</c> → 3, <c>1.5e1</c> → 0, <c>1e-30</c> → 30.
    /// </summary>
    /// <param name="token">The number as it is written.</param>
    public static long DecimalPlaces(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var e = token.IndexOfAny(['e', 'E']);
        var mantissa = e < 0 ? token : token[..e];
        var exponent = e < 0 ? 0 : long.TryParse(token[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var x) ? x : 0;
        var dot = mantissa.IndexOf('.', StringComparison.Ordinal);
        var fraction = dot < 0 ? 0 : mantissa[(dot + 1)..].TrimEnd('0').Length;
        if (fraction == 0)
        {
            // Trailing zeros of an integer mantissa absorb a negative exponent: 100e-2 is 1.
            var digits = (dot < 0 ? mantissa : mantissa[..dot]).TrimStart('-');
            var zeros = digits.Length - digits.TrimEnd('0').Length;
            return digits.Trim('0').Length == 0 ? 0 : Math.Max(0, -exponent - zeros);
        }

        return Math.Max(0, fraction - exponent);
    }

    /// <summary>The numbers in a command's JSON with more decimals than their member takes (<see cref="ScaleAttribute"/>), written as a number or as text.</summary>
    /// <param name="commandType">The command's type.</param>
    /// <param name="input">The command's JSON.</param>
    /// <param name="options">The options it is read with; <see cref="KernelJson.InputOptions"/> when left out.</param>
    public static IEnumerable<(string Path, int Scale)> TooPrecise(Type commandType, JsonElement input, JsonSerializerOptions? options = null) =>
        from found in TypedJson.Walk(commandType, input, options ?? KernelJson.InputOptions)
        let scale = ScaleOf(found.Member)
        where scale is not null && found.Value.ValueKind is JsonValueKind.Number or JsonValueKind.String && DecimalPlaces(found.Value.ToString()) > scale
        select (found.Path, scale.Value);

    private static int? ScaleOf(JsonPropertyInfo? member) =>
        new[] { member?.AttributeProvider, member?.AssociatedParameter?.AttributeProvider }
            .SelectMany(a => a?.GetCustomAttributes(typeof(ScaleAttribute), inherit: false) ?? [])
            .OfType<ScaleAttribute>().FirstOrDefault()?.Decimals;

    /// <summary>
    /// The member JSON fails on when it is read as a type, e.g. <c>lines[1].amount</c>: one whose value does not fit, one the type does not
    /// have, or a required one that is left out. Null when it is about the whole.
    /// </summary>
    /// <param name="e">What reading it threw.</param>
    public static string? MemberOf(JsonException e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var path = e.Path is { } p && p.StartsWith('$') ? p[1..].TrimStart('.') : null;

        // A left-out member is reported on the object that lacks it ("$.lines[1]"); name the member itself.
        var absent = MissingMember().Match(e.Message) is { Success: true } missing ? missing.Groups["name"].Value : null;
        return absent is not null ? (string.IsNullOrEmpty(path) ? absent : path + "." + absent)
            : !string.IsNullOrEmpty(path) ? path
            : UnknownMember().Match(e.Message) is { Success: true } unknown ? unknown.Groups["name"].Value
            : null;
    }

    /// <summary>True when the JSON failed on a member its type does not have.</summary>
    /// <param name="e">What reading it threw.</param>
    public static bool IsUnknownMember(JsonException e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return UnknownMember().IsMatch(e.Message);
    }

    /// <summary>
    /// What the contract calls the member at <paramref name="path"/>, in whatever casing that is written: <c>amount</c> for
    /// <c>lines[1].AMOUNT</c>. Null when a name on the path is not the contract's: a member its type does not have, or a key of a dictionary.
    /// </summary>
    /// <param name="commandType">The command's type.</param>
    /// <param name="path">Where the member is (<see cref="MemberOf"/>).</param>
    public static string? NameOf(Type commandType, string path)
    {
        string? name = null;
        var info = TypedJson.InfoOf(commandType, KernelJson.InputOptions);
        foreach (var step in PathStep().Matches(path).Select(m => m.Value))
        {
            if (info.Kind == JsonTypeInfoKind.Enumerable)
            {
                info = TypedJson.InfoOf(info.ElementType!, KernelJson.InputOptions);
                continue;
            }

            if (info.Kind != JsonTypeInfoKind.Object || info.Properties.FirstOrDefault(p => string.Equals(p.Name, step, StringComparison.OrdinalIgnoreCase)) is not { } member)
            {
                return null;
            }

            (name, info) = (member.Name, TypedJson.InfoOf(member.PropertyType, KernelJson.InputOptions));
        }

        return name;
    }

    [GeneratedRegex(@"\[\d+\]|[^.\[\]]+", RegexOptions.CultureInvariant)]
    private static partial Regex PathStep();

    [GeneratedRegex("missing required properties including: '(?<name>[^']+)'", RegexOptions.CultureInvariant)]
    private static partial Regex MissingMember();

    [GeneratedRegex("The JSON property '(?<name>[^']+)' could not be mapped", RegexOptions.CultureInvariant)]
    private static partial Regex UnknownMember();

    /// <summary>What a refusal says of a number at <paramref name="path"/> with more than <paramref name="scale"/> decimals.</summary>
    /// <param name="path">Where the number is, e.g. <c>lines[0].unitPrice</c>.</param>
    /// <param name="scale">The decimals its member takes.</param>
    public static string TooManyDecimals(string path, int scale) =>
        string.Create(CultureInfo.InvariantCulture, $"{path} has more than {scale} decimals; round it before sending.");

    /// <summary>
    /// What is wrong with a partner command's value (#552), as its field's kind (<see cref="PartnerFieldDefinition.Kind"/>) says:
    /// the reason and the rule (<c>schema</c> or <see cref="ScaleRule"/>), or null.
    /// </summary>
    /// <param name="value">The value; not null and not left out.</param>
    /// <param name="name">The field's name.</param>
    /// <param name="kind">The field's kind.</param>
    /// <param name="scale">The most decimals of a number, or null.</param>
    /// <param name="options">The values of an enum, or null.</param>
    public static (string Message, string Rule)? PartnerValue(JsonElement value, string name, string kind, int? scale, IReadOnlyList<string>? options) => kind switch
    {
        "text" => value.ValueKind == JsonValueKind.String ? null : ($"Field '{name}' must be a string.", "schema"),
        "uuid" => value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out _) ? null : ($"Field '{name}' must be a UUID.", "schema"),
        "date" => value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? null : ($"Field '{name}' must be a yyyy-MM-dd date.", "schema"),
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : ($"Field '{name}' must be a boolean.", "schema"),
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _) ? null : ($"Field '{name}' must be an integer.", "schema"),
        "number" => value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out _) ? ($"Field '{name}' must be a number.", "schema")
            : scale is { } most && DecimalPlaces(value.GetRawText()) > most ? (TooManyDecimals(name, most), ScaleRule)
            : null,
        "enum" => value.ValueKind == JsonValueKind.String && options is { } opts && opts.Contains(value.GetString()!, StringComparer.Ordinal)
            ? null : ($"Field '{name}' must be one of: {string.Join(", ", options ?? [])}.", "schema"),
        _ => null,
    };
}
