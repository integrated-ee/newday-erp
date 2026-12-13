using System.Text;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE;

/// <summary>
/// The Estonian alphabetical order (docs/specs/list-usability-2.md section 7, LV90, #327; CLDR <c>et</c> at primary
/// strength): A … S Š Z Ž T U V W Õ Ä Ö Ü X Y, case ignored, other marked letters as their base letter. The Estonian
/// pack answers <see cref="TextCollations.Company"/> with it for Estonian companies.
/// </summary>
/// <remarks>
/// The key is built here from the alphabet, never from ICU collation or the machine's culture, so it is the same on every
/// runtime, OS and ICU version (replay gives the same keys). The text is composed (NFC), upper-cased (invariant) and cut
/// at <see cref="ListKeys.MaxText"/>; then each character becomes:
/// <list type="bullet">
/// <item>a letter of the alphabet, or a letter whose decomposition starts with one (É as E): the character
/// <c>'A' + its place</c> (U+0041 to U+0061);</item>
/// <item>a character below <c>A</c> (space, digits, ASCII punctuation): itself, so these sort before every letter and among
/// themselves by code point (NUL and <see cref="ListKeys.Separator"/>, which no key may hold, as a space);</item>
/// <item>any other character: <c>~</c> (U+007E, above every letter's character) followed by the character (a pair above
/// U+FFFF whole), so these sort after the letters and among themselves by code point.</item>
/// </list>
/// No character's encoding is the start of another's, so the code point order of two keys is the alphabet's order of
/// their texts, and a text that is the start of another sorts first.
/// </remarks>
public sealed class EstonianCollation : TextCollation
{
    /// <summary>The Estonian alphabet in its order (CLDR <c>et</c>).</summary>
    public const string Alphabet = "ABCDEFGHIJKLMNOPQRSŠZŽTUVWÕÄÖÜXY";

    /// <summary>Marks a character outside the alphabet: above every letter's key character.</summary>
    private const char Other = '~';

    /// <summary>The version of the keys: raise it with any change to <see cref="SortKey"/>, so collated indexes rebuild.</summary>
    public const int KeyVersion = 1;

    private EstonianCollation()
        : base("et", KeyVersion)
    {
    }

    /// <summary>The one instance.</summary>
    public static EstonianCollation Instance { get; } = new();

    /// <inheritdoc />
    public override string SortKey(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var composed = ListKeys.Cut(Whole(text).Normalize(NormalizationForm.FormC).ToUpperInvariant());
        var key = new StringBuilder(composed.Length + 4);
        for (var i = 0; i < composed.Length; i++)
        {
            var c = composed[i];
            if (Place(c) is var place and >= 0)
            {
                key.Append((char)('A' + place));
            }
            else if (c < 'A')
            {
                key.Append(c is '\0' or ListKeys.Separator ? ' ' : c);
            }
            else
            {
                key.Append(Other).Append(c);
                if (char.IsHighSurrogate(c) && i + 1 < composed.Length && char.IsLowSurrogate(composed[i + 1]))
                {
                    key.Append(composed[++i]);
                }
            }
        }

        return key.ToString();
    }

    /// <summary>The place of a composed, upper-case character in the alphabet: its own, or its base letter's; -1 for none.</summary>
    private static int Place(char c)
    {
        var place = Alphabet.IndexOf(c, StringComparison.Ordinal);
        if (place >= 0 || c < 'A' || !char.IsLetter(c))
        {
            return place;
        }

        // A marked letter that is not a letter of the alphabet (É, Ç, Å) sorts as its base letter.
        var decomposed = c.ToString().Normalize(NormalizationForm.FormD);
        return Alphabet.IndexOf(decomposed[0], StringComparison.Ordinal);
    }

    /// <summary>The text with every lone surrogate (half a character, which cannot be normalized) as U+FFFD.</summary>
    private static string Whole(string text)
    {
        if (!ListKeys.HasLoneSurrogate(text))
        {
            return text;
        }

        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (char.IsHighSurrogate(chars[i]) && i + 1 < chars.Length && char.IsLowSurrogate(chars[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(chars[i]))
            {
                chars[i] = '�';
            }
        }

        return new string(chars);
    }

    /// <summary>
    /// Answers <see cref="TextCollations.Company"/> with the Estonian order for a company whose country is the pack's
    /// (<see cref="EstonianLocalizationModule.PackCode"/>); any other company keeps what the chain had.
    /// </summary>
    internal sealed class Provider : IChainedProvider<CompanyCollationRequest, TextCollation>, ITextCollationSource
    {
        public IReadOnlyList<TextCollation> Collations { get; } = [Instance];

        public TextCollation Provide(CompanyCollationRequest request, TextCollation previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(reads);
            var country = reads.Use<CompanyState, string?>(FinanceStreams.Company(request.Company), c => c?.Country);
            return string.Equals(country, EstonianLocalizationModule.PackCode, StringComparison.OrdinalIgnoreCase) ? Instance : previous;
        }
    }
}
