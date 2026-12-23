using System.Globalization;
using System.Text.Json;

namespace NewDay.Kernel;

/// <summary>
/// What is checked of a command's values beside their JSON types, for everyone who reads a command from outside: the reader of
/// the API and the plugin host (spec <c>docs/specs/wasm-plugin-host.md</c>, WPH41), so both refuse the same.
/// </summary>
public static class CommandInputChecks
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
