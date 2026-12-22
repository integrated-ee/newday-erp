using System.Text.RegularExpressions;

namespace NewDay.Architecture.Tests;

/// <summary>
/// The one list of words that name a country, its authorities, registers or formats, and so must
/// never appear in core code (design principle: country-neutral core). Add terms here as new
/// country packs arrive. Short codes match as whole words and case-sensitively, so "EE" matches
/// but "fee" or "Eesti" (listed separately) are judged on their own.
/// </summary>
public static class CountryTerms
{
    /// <summary>Codes matched as whole, case-sensitive words.</summary>
    public static readonly string[] Codes =
    [
        "EE", "EST", "EEK", // ISO 3166 country codes, the former currency
        "EMTA", "MTA", // Tax and Customs Board
        "RIK", // Centre of Registers and Information Systems
        "KMD", "KMD INF", // VAT return and its annexes
        "TSD", // Payroll tax return
        "XBRL GL", // Annual report taxonomy used by the Business Register
        "ECB", "TARGET", // EU-wide: the ECB reference rates and their TARGET calendar live in Localization.EU (currencies spec Q7)
    ];

    /// <summary>Words matched case-insensitively anywhere in a word.</summary>
    public static readonly string[] Words =
    [
        "Estonia", // also Estonian
        "Eesti",
        "e-arve", "earve",
        "Äriregister", "ariregister",
        "X-tee", "xtee", "X-Road",
        "Maksu- ja Tolliamet",
        "e-MTA",
        "European Central Bank", "eurofxref",
        "et-gaap", "xbrl.eesti.ee", // the annual report taxonomy and its site (spec annual-report, EE29)
        "Peppol", // the EU-wide e-invoicing network and its BIS syntax live in Localization.EU (spec e-invoicing, open question 1)
    ];

    private static readonly Regex Pattern = new(
        string.Join('|', Codes.OrderByDescending(c => c.Length).Select(c => $@"(?<![A-Za-z0-9]){Regex.Escape(c)}(?![A-Za-z0-9])")
            .Concat(Words.OrderByDescending(w => w.Length).Select(w => $"(?i:{Regex.Escape(w)})"))),
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Every country term found in <paramref name="text"/>.</summary>
    public static IEnumerable<string> FindIn(string text) => Pattern.Matches(text).Select(m => m.Value);
}
