using System.Globalization;
using System.Text;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// The test's own model of the Estonian order of docs/specs/list-usability-2.md section 7 (LV90, LV92), written from the
/// spec without the implementation: a text is compared character by character after composing (NFC) and upper-casing;
/// a letter of the alphabet by its place in A … S Š Z Ž T U V W Õ Ä Ö Ü X Y; another letter with a mark (é) as its base
/// letter; space, digits and ASCII below <c>A</c> before every letter, by code point; anything else after the letters,
/// by code point; a text that is the start of another first. Shared (linked) by the sales tests' property LV100.
/// </summary>
internal static class EstonianAlphabetModel
{
    /// <summary>The Estonian alphabet in its order (CLDR <c>et</c>).</summary>
    public const string Letters = "ABCDEFGHIJKLMNOPQRSŠZŽTUVWÕÄÖÜXY";

    /// <summary>Characters the random texts are made of: the alphabet in both cases, é/É, space, digits and two marks.</summary>
    public const string TextCharacters = "ABCDEFGHIJKLMNOPQRSŠZŽTUVWÕÄÖÜXYabcdefghijklmnopqrsšzžtuvwõäöüxyéÉ -.0123456789";

    /// <summary>The order of the model: negative, zero or positive.</summary>
    /// <param name="a">One text.</param>
    /// <param name="b">The other.</param>
    public static int Compare(string? a, string? b)
    {
        var x = Units(a ?? "");
        var y = Units(b ?? "");
        for (var i = 0; i < Math.Min(x.Count, y.Count); i++)
        {
            var c = x[i].CompareTo(y[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return x.Count.CompareTo(y.Count);
    }

    /// <summary>A comparer of the model.</summary>
    public static IComparer<string> Comparer { get; } = Comparer<string>.Create(Compare);

    private static List<(int Class, int Value)> Units(string text)
    {
        var units = new List<(int Class, int Value)>();
        foreach (var c in text.Normalize(NormalizationForm.FormC).ToUpperInvariant())
        {
            var place = Letters.IndexOf(c, StringComparison.Ordinal);
            if (place < 0 && char.IsLetter(c))
            {
                // A marked letter outside the alphabet (É) sorts as its base letter.
                var decomposed = c.ToString().Normalize(NormalizationForm.FormD);
                place = Letters.IndexOf(decomposed[0], StringComparison.Ordinal);
            }

            units.Add(place >= 0 ? (1, place) : c < 'A' ? (0, c) : (2, c));
        }

        return units;
    }

    /// <summary>The first three characters of a trimmed name, as a person's name is kept in a key (personal-data decision 3).</summary>
    /// <param name="name">The name.</param>
    public static string Prefix(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length <= 3 ? trimmed : trimmed[..3];
    }

    /// <summary>Upper-cased invariant ordinal: today's order (LV91, the invariant collation).</summary>
    /// <param name="a">One text.</param>
    /// <param name="b">The other.</param>
    public static int CompareInvariant(string a, string b) =>
        string.CompareOrdinal(a.ToUpper(CultureInfo.InvariantCulture), b.ToUpper(CultureInfo.InvariantCulture));
}
