using System.Text.RegularExpressions;

namespace NewDay.Kernel.Tests;

/// <summary>
/// docs/specs/slice-4/personal-data.md "Added for #752" (decision 13), no Docker. PD95: only the key helpers write the
/// reserved mark (U+0003, <c>ListKeys.FixedMark</c>), so every text a helper is given loses its C0 control characters, and
/// <c>Join</c> refuses a part holding one that is not the separator or a closed marked run. PD98: the helpers write closed
/// runs (<c>␃digits␃</c>); lookup id and word keys mark their digit runs as <c>Number</c>'s text part does, and the search
/// text marks the query the same way with its last run open, so a prefix read still finds a number by its first digits.
/// </summary>
public sealed partial class ListKeysFixedMarkTests
{
    private const char Mark = '\u0003';

    private const string Controls = "a\u0002b\u0003 0150\u001fc";

    /// <summary>A closed marked run: what the mask removes.</summary>
    [GeneratedRegex("\u0003[0-9-]*\u0003", RegexOptions.CultureInvariant)]
    private static partial Regex Run();

    private static string Hex(string key) => string.Join(",", key.Select(c => ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>The key holds no C0 control character but the separator (and, when allowed, closed marked runs).</summary>
    private static void AssertNoControl(string key, string what, bool runsAllowed = false)
    {
        var rest = runsAllowed ? Run().Replace(key, "") : key;
        Assert.False(rest.Any(c => c < ' ' && c != ListKeys.Separator), $"{what} keeps a C0 control character: {Hex(key)}");
    }

    // --- PD95: the texts the helpers are given lose their C0 characters ---------------------------------------------

    [Fact]
    public void PD95_text_id_personal_text_and_filter_hold_no_control_character_of_their_input()
    {
        // [SCENARIO] PD95.
        AssertNoControl(ListKeys.Text(Controls), "Text");
        AssertNoControl(ListKeys.Id(Controls), "Id");
        AssertNoControl(ListKeys.PersonalText(Controls), "PersonalText");
        AssertNoControl(ListKeys.Filter("c", "owner", Controls), "Filter");
    }

    [Fact]
    public void PD95_search_keys_lookup_and_personal_lookup_entries_hold_no_control_character_of_their_input()
    {
        // [SCENARIO] PD95 (review m4): the digit run 0150 may be marked; the input's own U+0002, U+0003 and U+001F may not
        // survive.
        var option = new LookupOption(Controls, Controls, Controls);
        foreach (var key in ListKeys.SearchKeys(option))
        {
            AssertNoControl(key, "SearchKeys", runsAllowed: true);
        }

        foreach (var entry in ListKeys.Lookup("c", ListKeys.Text(Controls), option).Concat(ListKeys.PersonalLookup("c", ListKeys.Text(Controls), option)))
        {
            AssertNoControl(entry.Partition, "Lookup partition", runsAllowed: true);
            AssertNoControl(entry.SortKey, "Lookup key", runsAllowed: true);
        }
    }

    [Fact]
    public void PD95_the_text_part_of_a_number_holds_no_control_character_of_its_input()
    {
        // [SCENARIO] PD95 (review m4): Number writes the separator and closed runs, nothing of its input's own controls.
        AssertNoControl(ListKeys.Number("A\u0002B\u0003 7\u001f-150"), "Number", runsAllowed: true);
        Assert.Equal(1, ListKeys.Number("A\u0001B-150").Count(c => c == ListKeys.Separator));
    }

    [Fact]
    public void PD95_join_refuses_a_part_holding_a_control_character_that_is_not_the_separator_or_a_closed_run()
    {
        // [SCENARIO] PD95 (review M5, decision 13): Join keeps the helpers' output as it is and refuses anything else.
        var day = new DateOnly(2026, 11, 5);
        _ = ListKeys.Join(ListKeys.Date(day), ListKeys.Number("SI-150"), ListKeys.Text("Mari"));

        Assert.Throws<ArgumentException>(() => ListKeys.Join("a\u0002b", "c"));
        Assert.Throws<ArgumentException>(() => ListKeys.Join(ListKeys.Date(day), Mark + "55550101"));
        Assert.Throws<ArgumentException>(() => ListKeys.Join(Mark + "12a" + Mark));
    }

    // --- PD98: closed runs, marked lookup keys and search text --------------------------------------------------------

    [Fact]
    public void PD98_the_helpers_write_closed_runs()
    {
        // [SCENARIO] PD98 (review M5): ␃2026-11-05␃; SI-␁␃…150␃; ␃2026␃/␁␃…150␃; seven digits and 19 digits between marks.
        var day = new DateOnly(2026, 11, 5);
        Assert.Equal("\u00032026-11-05\u0003", ListKeys.Date(day));
        Assert.Equal("SI-\u0001\u00030000000000000000150\u0003", ListKeys.Number("SI-150"));
        Assert.Equal("\u00032026\u0003/\u0001\u00030000000000000000150\u0003", ListKeys.Number("2026/150"));
        Assert.Matches("^\u0003[0-9]{7}\u0003$", ListKeys.DateDescending(day));
        Assert.Matches("^\u0003[0-9]{19}\u0003$", ListKeys.Moment(new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void PD98_lookup_keys_mark_their_digit_runs_and_the_search_text_leaves_its_last_run_open()
    {
        // [SCENARIO] PD98 (review B1): the id key of SI-10115 is SI-␃10115␃, so the personal-data check masks its digits; a
        // search for SI-101 or si-10115 is SI-␃101 or SI-␃10115, a prefix of it.
        var option = new LookupOption("SI-10115", "SI-10115", "Acme OÜ · 2026-11-05");
        var keys = ListKeys.SearchKeys(option);
        Assert.Contains("SI-\u000310115\u0003", keys);
        Assert.Equal("SI-\u0003101", ListKeys.SearchText("SI-101"));
        Assert.Equal("SI-\u000310115", ListKeys.SearchText("si-10115"));
        Assert.Equal("SI-\u000310115\u0003 X", ListKeys.SearchText("si-10115 x"));
        Assert.StartsWith(ListKeys.SearchText("SI-101"), "SI-\u000310115\u0003", StringComparison.Ordinal);

        // Matches answers as before.
        Assert.True(ListKeys.Matches(option, "SI-101"));
        Assert.True(ListKeys.Matches(option, "si-10115"));
        Assert.True(ListKeys.Matches(option, "acme"));
        Assert.True(ListKeys.Matches(option, "10115"));
    }

    [Fact]
    public void PD98_personal_lookup_keeps_the_marked_id_whole_and_cuts_word_keys_at_three_characters_besides_the_marks()
    {
        // [SCENARIO] PD98 (review B1): the word key of "10115 …" keeps three digits after its opening mark (an open run, which
        // the mask does not touch and which holds no more than the prefix allowance).
        var option = new LookupOption("SI-10115", "SI-10115", "10115 Tallinn");
        var keys = ListKeys.PersonalLookup("c", "k", option).Select(e => e.SortKey).ToArray();

        Assert.Contains("SI-\u000310115\u0003", keys);
        Assert.Contains("\u0003101", keys);
        Assert.Contains("TAL", keys);
    }
}
