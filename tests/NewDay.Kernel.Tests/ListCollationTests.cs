using CsCheck;

namespace NewDay.Kernel.Tests;

/// <summary>
/// docs/specs/list-usability-2.md section 7 (#327) in the country-neutral core: LV91, the invariant collation is
/// exactly today's key and the default of the company collation slot (the core names no language); LV93, search folds
/// the marks Unicode decomposition separates, for every company, keeping the word-start rule.
/// </summary>
public sealed class ListCollationTests
{
    [Fact]
    public void LV91_the_invariant_collation_is_named_invariant_and_its_key_is_todays_key()
    {
        // [SCENARIO] LV91.
        var invariant = TextCollation.Invariant;

        Assert.Equal("invariant", invariant.Name);
        foreach (var text in new[] { "Põhja Puit OÜ", "Šokolaad", "ärikulud", "Acme AS", "", "  Zoja  " })
        {
            Assert.Equal(ListKeys.Text(text), invariant.SortKey(text));
        }

        Assert.Equal(ListKeys.Text(null), invariant.SortKey(null));
        Assert.Equal(ListKeys.Text(new string('ž', 300)), invariant.SortKey(new string('ž', 300)));
    }

    [Fact]
    public void LV91_the_invariant_key_equals_ListKeys_Text_for_any_text()
    {
        // [SCENARIO] LV91 (property): a company without a language collation keeps every key it has today.
        Gen.String[Gen.Char[' ', 'ɏ'], 0, 40].Sample(text =>
            Assert.Equal(ListKeys.Text(text), TextCollation.Invariant.SortKey(text)), iter: 2_000);
    }

    [Fact]
    public void LV91_the_company_collation_slot_starts_from_the_invariant_collation()
    {
        // Design rule 8 and #549: the core declares the slot and its default; it names no language.
        var slot = TextCollations.Company;

        Assert.Equal("company.collation", slot.Name);
        Assert.Equal(SlotMode.Chained, slot.Mode);
        Assert.Same(TextCollation.Invariant, slot.Initial(new CompanyCollationRequest(new CompanyId(Guid.NewGuid()))));
    }

    [Theory]
    [InlineData("Põhja Puit OÜ", "POHJA PUIT OU")]
    [InlineData("Šokolaad", "SOKOLAAD")]
    [InlineData("Ülle", "ULLE")]
    [InlineData("Žanr Ära Ööbik", "ZANR ARA OOBIK")]
    [InlineData("Põhja", "POHJA")]
    [InlineData("Élise François", "ELISE FRANCOIS")]
    [InlineData("SI-1 / 2026.11, #7", "SI-1 / 2026.11, #7")]
    [InlineData("Ørsted Łódź", "ØRSTED ŁODZ")]
    [InlineData("", "")]
    public void LV93_search_fold_removes_decomposable_marks_and_upper_cases(string text, string folded)
    {
        // [SCENARIO] LV93: NFD marks removed, then upper-cased invariant; ø and ł have no decomposition and stay (open
        // question 13); ó in Łódź does decompose. Digits, spaces and punctuation are left as they are.
        Assert.Equal(folded, ListKeys.SearchFold(text));
    }

    [Fact]
    public void LV93_search_fold_of_null_is_empty_and_folding_is_idempotent()
    {
        Assert.Equal("", ListKeys.SearchFold(null));
        Gen.String[Gen.Char[' ', 'ɏ'], 0, 30].Sample(text =>
        {
            var once = ListKeys.SearchFold(text);
            Assert.Equal(once, ListKeys.SearchFold(once));
            Assert.Equal(once, ListKeys.SearchFold(text.Normalize(System.Text.NormalizationForm.FormD)));
        }, iter: 2_000);
    }

    [Theory]
    [InlineData("pohja", "Põhja Puit OÜ")]
    [InlineData("PÕHJA", "Põhja Puit OÜ")]
    [InlineData("PÕHJA", "Pohja Kala AS")]
    [InlineData("põhja", "Põhja Puit OÜ")]
    [InlineData("põhja", "Pohja Kala AS")]
    [InlineData("sokolaad", "Šokolaad OÜ")]
    [InlineData("ulle", "Ülle OÜ")]
    [InlineData("ou", "Acme OÜ")]
    [InlineData("oü", "Acme OÜ")]
    [InlineData("oü", "Acme OU")]
    [InlineData("puit", "Põhja Puit OÜ")]
    public void LV93_a_search_matches_word_starts_accent_insensitively(string q, string field)
    {
        // [SCENARIO] LV93: list search (filtering scan) and lookup matching alike.
        Assert.True(ListKeys.SearchMatches(q, field), $"'{q}' must find '{field}'.");
        Assert.True(ListKeys.Matches(new LookupOption("id-1", field), q), $"lookup '{q}' must find '{field}'.");
    }

    [Theory]
    [InlineData("hja", "Põhja Puit OÜ")]
    [InlineData("ohja", "Põhja Puit OÜ")]
    [InlineData("pohjala", "Põhja Puit OÜ")]
    [InlineData("sokk", "Šokolaad OÜ")]
    public void LV93_folding_keeps_the_word_start_rule(string q, string field)
    {
        // [SCENARIO] LV93: inside a word is still no match; folding does not make a search a substring search.
        Assert.False(ListKeys.SearchMatches(q, field), $"'{q}' must not find '{field}'.");
        Assert.False(ListKeys.Matches(new LookupOption("id-1", field), q), $"lookup '{q}' must not find '{field}'.");
    }
}
