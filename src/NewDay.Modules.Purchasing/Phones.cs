namespace NewDay.Modules.Purchasing;

/// <summary>
/// Phone numbers as the four-eyes control compares them (spec docs/specs/slice-3/bank.md B80): spaces, dashes and
/// brackets removed; the result is an optional leading <c>+</c> and 7 to 15 digits (the ITU E.164 length). No country
/// rule: the number is what a person typed from their own records.
/// </summary>
internal static class Phones
{
    private const int MinDigits = 7;

    private const int MaxDigits = 15;

    /// <summary>The number as stored, or null when it is not a phone number.</summary>
    /// <param name="phone">The number as typed, e.g. <c>(+372) 5555-0101</c>.</param>
    public static string? Normalize(string? phone)
    {
        if (phone is null)
        {
            return null;
        }

        var compact = string.Concat(phone.Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '(' or ')')));
        var digits = compact.StartsWith('+') ? compact[1..] : compact;
        return digits.Length is >= MinDigits and <= MaxDigits && digits.All(char.IsAsciiDigit) ? compact : null;
    }
}
