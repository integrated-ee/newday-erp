using System.Globalization;
using CsCheck;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec docs/specs/registration-normalisation.md decisions 2 and 3 (#419): <see cref="RegistrationNumbers.Compact"/> removes
/// white space and format characters, upper-cases, and keeps every other character in order (hyphens, dots and slashes
/// too); nothing left is none. Invariant "one party, one partner, one key" (a): every spacing or casing variant of a
/// number has the same compact form, and the form is idempotent.
/// </summary>
public sealed class RegistrationNumberCompactTests
{
    [Theory]
    [InlineData(" 1234567", "1234567")]
    [InlineData("1234 567", "1234567")]
    [InlineData(" 1234 567 ", "1234567")]
    [InlineData("1234\u00A0567", "1234567")] // no-break space, as copied from a web page
    [InlineData("1234\u202F567", "1234567")] // narrow no-break space
    [InlineData("1234\u2007567", "1234567")] // figure space
    [InlineData("1234\t567\r\n", "1234567")]
    [InlineData("\u200B1234567\uFEFF", "1234567")] // zero-width space and BOM (category Cf)
    [InlineData("1234\u2060567\u00AD", "1234567")] // word joiner and soft hyphen (category Cf)
    [InlineData("1 2 3 4 5 6 7", "1234567")]
    [InlineData("1000 0005", "10000005")]
    [InlineData("10000005", "10000005")]
    [InlineData("1234\U000E0001567", "1234567")] // language tag, a format character above the BMP (decision 2: read by Rune)
    [InlineData("\U0001BCA01234\U0001D173567", "1234567")] // shorthand format letter overlap, musical symbol begin beam (Cf)
    public void RG1_white_space_and_format_characters_anywhere_are_removed(string entered, string expected) =>
        Assert.Equal(expected, RegistrationNumbers.Compact(entered));

    [Theory]
    [InlineData("q-1001", "Q-1001")]
    [InlineData("q - 1001", "Q-1001")]
    [InlineData("ab 12/3", "AB12/3")]
    [InlineData("1234567-8", "1234567-8")] // Finnish business ID: the hyphen stays (decision 3)
    [InlineData("12.345.678", "12.345.678")]
    [InlineData("1000-0005", "1000-0005")]
    [InlineData("HRB 12345 b", "HRB12345B")]
    [InlineData("a\u00FC-1", "A\u00FC-1")] // only ASCII a-z is upper-cased: ü stays
    [InlineData("stra\u00DFe 1", "STRA\u00DFE1")] // ß stays (no culture rules)
    [InlineData("\u0131-1", "\u0131-1")] // dotless ı stays
    [InlineData("１２３４５６７８", "１２３４５６７８")] // full-width digits are not white space: kept as they are
    public void RG3_ascii_letters_are_upper_cased_and_everything_else_kept(string entered, string expected) =>
        Assert.Equal(expected, RegistrationNumbers.Compact(entered));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\u200B")]
    [InlineData(" \u00A0 \t")]
    [InlineData("\uFEFF\u2060")]
    public void RG5_nothing_left_is_none(string? entered) =>
        Assert.Null(RegistrationNumbers.Compact(entered));

    [Fact]
    public void RG3_upper_casing_is_culture_invariant()
    {
        // A Turkish current culture must not turn 'i' into a dotted capital İ.
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            Assert.Equal("ID-17", RegistrationNumbers.Compact("id-17"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    // --- property (a) -----------------------------------------------------------------------------------------------------

    /// <summary>Numbers whose variants are generated: digits, letters, hyphens, dots and slashes, matching or not the 8-digit pattern.</summary>
    private static readonly string[] Pool = ["10000005", "1234567", "Q-1001", "1234567-8", "12.345.678", "AB12/3", "C-4471901"];

    /// <summary>What the compact form removes: white space and format characters, some above the BMP (surrogate pairs).</summary>
    private static readonly string[] Removable = [" ", "\u00A0", "\u2007", "\u202F", "\t", "\n", "\u3000", "\u200B", "\u2060", "\uFEFF", "\u00AD", "\U000E0001", "\U0001BCA0", "\U0001D173"];

    /// <summary>The compact form as the spec states it (decision 2), independently: drop white space and Cf runes, upper-case ASCII a-z.</summary>
    private static string? Expected(string text)
    {
        var kept = new System.Text.StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (System.Text.Rune.IsWhiteSpace(rune) || System.Text.Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format)
            {
                continue;
            }

            kept.Append(rune.Value is >= 'a' and <= 'z' ? ((char)(rune.Value - 32)).ToString() : rune.ToString());
        }

        return kept.Length == 0 ? null : kept.ToString();
    }

    /// <summary>A variant of <paramref name="number"/>: each character in a random case, removable characters inserted at random positions.</summary>
    private static readonly Gen<(string Number, string Variant)> Variants =
        Gen.Select(Gen.Int[0, Pool.Length - 1], Gen.Bool.Array[16], Gen.Int[0, Removable.Length - 1].Array[0, 6], Gen.Int[0, 16].Array[0, 6], (n, cases, inserts, positions) =>
        {
            var number = Pool[n];
            var parts = number.Select((ch, i) => (cases[i] ? char.ToLowerInvariant(ch) : ch).ToString()).ToList();
            for (var i = 0; i < Math.Min(inserts.Length, positions.Length); i++)
            {
                parts.Insert(Math.Min(positions[i], parts.Count), Removable[inserts[i]]);
            }

            return (number, string.Concat(parts));
        });

    [Fact]
    public void Every_spacing_or_casing_variant_has_the_compact_form_of_the_number_and_compacting_twice_changes_nothing()
    {
        Variants.Sample(sample =>
        {
            var compact = RegistrationNumbers.Compact(sample.Variant);

            Assert.Equal(sample.Number, compact); // the pool's numbers are already in compact form
            Assert.Equal(compact, RegistrationNumbers.Compact(compact));
            Assert.DoesNotContain(compact!.EnumerateRunes(), r => System.Text.Rune.IsWhiteSpace(r) || System.Text.Rune.GetUnicodeCategory(r) == UnicodeCategory.Format);
        });
    }

    [Fact]
    public void The_compact_form_keeps_every_other_character_in_order_with_only_ascii_letters_upper_cased()
    {
        // Any text of letters (ASCII and not), digits, separators and removable characters: exactly the other characters stay.
        string[] pieces = ["a", "Z", "q", "7", "-", ".", "/", "\u00FC", "\u00DF", "\u0131", "\u00E9", "\uFF11", .. Removable];
        Gen.Int[0, pieces.Length - 1].Array[0, 16]
            .Select(ix => string.Concat(ix.Select(i => pieces[i])))
            .Sample(text => Assert.Equal(Expected(text), RegistrationNumbers.Compact(text)));
    }
}
