namespace NewDay.Kernel.Tests;

/// <summary>
/// docs/specs/invoice-line-person-names.md decision 10: <see cref="PersonalDataText.ContainsWords"/> is public in
/// Kernel.Abstractions; whole words, case-insensitive, culture-invariant (ordinal ignore case). It does not test for a
/// letter; callers do. The kernel's personal-data in-warning and in-ledger-text checks use it (their own tests keep
/// covering those callers).
/// </summary>
public sealed class PersonalDataTextTests
{
    [Theory]
    [InlineData("2026-11-02 Mari Maasikas: Requirements workshop", "Mari Maasikas", true)]
    [InlineData("2026-11-02 mari maasikas: Requirements workshop", "Mari Maasikas", true)]
    [InlineData("2026-11-02 MARI MAASIKAS: Requirements workshop", "mari maasikas", true)]
    [InlineData("Mari Maasikas", "Mari Maasikas", true)]
    [InlineData("(Mari Maasikas)", "Mari Maasikas", true)]
    [InlineData("Workshop with Mari", "Mari", true)]
    [InlineData("Mari, Jaan", "Mari", true)]
    [InlineData("Marika Maasikas: workshop", "Mari", false)]
    [InlineData("Tammari: workshop", "Mari", false)]
    [InlineData("Maasikasmaa", "Maasikas", false)]
    [InlineData("2026-11-02 Analüütik: Requirements workshop", "Mari Maasikas", false)]
    [InlineData("", "Mari", false)]
    public void ContainsWords_matches_whole_words_case_insensitively(string text, string value, bool expected) =>
        Assert.Equal(expected, PersonalDataText.ContainsWords(text, value));

    [Fact]
    public void ContainsWords_finds_a_later_whole_word_occurrence_after_an_earlier_partial_one()
    {
        // "Marika" is not "Mari", but the second occurrence is.
        Assert.True(PersonalDataText.ContainsWords("Marika and Mari", "Mari"));
    }

    [Fact]
    public void ContainsWords_is_culture_invariant()
    {
        // Ordinal ignore case: the Turkish dotted/dotless i rules of the current culture never apply.
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
            Assert.True(PersonalDataText.ContainsWords("Visit by IRIS", "iris"));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void ContainsWords_matches_names_with_non_ascii_letters()
    {
        Assert.True(PersonalDataText.ContainsWords("2026-11-03 Jüri Õunapuu: Checkout page", "jüri õunapuu"));
        Assert.False(PersonalDataText.ContainsWords("2026-11-03 Jürimäe: Checkout page", "Jüri"));
    }

    [Fact]
    public void ContainsWords_does_not_test_for_a_letter_callers_do()
    {
        Assert.True(PersonalDataText.ContainsWords("Room 42 booked", "42"));
    }
}
