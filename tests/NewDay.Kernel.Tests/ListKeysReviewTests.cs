using System.Text;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Review findings M1, m3 and m7 on PR #271 (docs/specs/paged-read-models.md L5, L22; ADR 0015 items 6 and 7), no
/// Docker: keys are whole characters however long the name; a forged cursor holding a NUL is a 400, not a 500 from
/// PostgreSQL; an id filter finds its rows in any GUID notation.
/// </summary>
public sealed class ListKeysReviewTests
{
    private const string Emoji = "\U0001F600";

    [Theory]
    [InlineData(98)]
    [InlineData(99)]
    [InlineData(100)]
    public void M1_a_name_is_cut_at_100_units_without_splitting_a_character(int position)
    {
        // [SCENARIO] Review M1: an emoji starting at unit 99 would be split by a cut at 100.
        var name = new string('a', position) + Emoji + "tail";

        var key = ListKeys.Text(name);

        Assert.True(key.Length <= ListKeys.MaxText);
        Assert.False(ListKeys.HasLoneSurrogate(key));
        Assert.StartsWith(key, name.ToUpperInvariant(), StringComparison.Ordinal);
        Assert.Equal(position == 99 ? 99 : Math.Min(ListKeys.MaxText, position + 2 + 4), key.Length);
        _ = new UTF8Encoding(false, throwOnInvalidBytes: true).GetBytes(key);
    }

    [Fact]
    public void M1_word_keys_are_cut_on_a_character_boundary_too()
    {
        var option = new LookupOption("id", new string('x', 99) + Emoji + " second");

        Assert.All(ListKeys.SearchKeys(option), k => Assert.False(ListKeys.HasLoneSurrogate(k), "A word key holds half a character."));
        Assert.Contains(new string('X', 99), ListKeys.SearchKeys(option));
    }

    [Fact]
    public void M1_a_lone_surrogate_in_a_name_becomes_the_replacement_character()
    {
        var key = ListKeys.Text("a\uD800b\uDC00c" + Emoji);

        Assert.Equal("A" + (char)0xFFFD + "B" + (char)0xFFFD + "C" + Emoji, key);
        Assert.False(ListKeys.HasLoneSurrogate(key));
        Assert.True(ListKeys.HasLoneSurrogate("x\uD83D"));
        Assert.False(ListKeys.HasLoneSurrogate("x" + Emoji));
    }

    [Theory]
    [InlineData("SORT\0KEY", "stream")]
    [InlineData("sort", "stream\0")]
    [InlineData("\0", "\0")]
    public void m3_a_forged_cursor_holding_a_NUL_is_a_format_exception(string sortKey, string streamKey)
    {
        // [SCENARIO] Review m3 with L5/L28: the cursor is base64 of the keys, so anyone can forge one with a NUL;
        // PostgreSQL text cannot hold NUL, so the read would fail with a 500. It must be 400 query.invalid-paging.
        var payload = Encoding.UTF8.GetBytes(sortKey.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + sortKey + streamKey);
        var forged = "i1." + Convert.ToBase64String(payload).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.Throws<FormatException>(() => ListIndexCursor.Decode(forged));
    }

    [Fact]
    public void m7_an_id_filter_value_matches_in_any_GUID_notation()
    {
        // [SCENARIO] Review m7 with L22: ?customerId= in braces, without hyphens or upper-cased finds the same partition
        // as the id the rows hold.
        var id = new Guid("00000000-0000-4000-8000-0000000a7c01");
        var partition = ListKeys.Filter("c", "customer", id.ToString("D"));

        foreach (var format in new[] { "D", "N", "B", "P" })
        {
            Assert.Equal(partition, ListKeys.Filter("c", "customer", id.ToString(format)));
            Assert.Equal(partition, ListKeys.Filter("c", "customer", id.ToString(format).ToUpperInvariant()));
        }

        Assert.Equal("c|status:open", ListKeys.Filter("c", "status", "OPEN"));
    }

    [Fact]
    public void m8_a_descending_date_key_sorts_later_dates_first_and_leaves_the_rest_of_the_key_ascending()
    {
        var late = ListKeys.Join(ListKeys.DateDescending(new DateOnly(2027, 1, 31)), ListKeys.Text("Zeta"));
        var sameA = ListKeys.Join(ListKeys.DateDescending(new DateOnly(2026, 12, 15)), ListKeys.Text("Alpha"));
        var sameZ = ListKeys.Join(ListKeys.DateDescending(new DateOnly(2026, 12, 15)), ListKeys.Text("Zulu"));
        var early = ListKeys.Join(ListKeys.DateDescending(DateOnly.MinValue), ListKeys.Text("A"));

        Assert.Equal([late, sameA, sameZ, early], new[] { early, sameZ, late, sameA }.Order(ListIndexOrder.Comparer));
        // personal-data #752 decision 13: the reserved mark, then seven digits.
        Assert.Equal(8, ListKeys.DateDescending(DateOnly.MaxValue).Length);
        Assert.Equal(8, ListKeys.DateDescending(DateOnly.MinValue).Length);
    }
}
