using System.Text.RegularExpressions;

namespace NewDay.Kernel.Tests;

/// <summary>
/// docs/specs/slice-4/personal-data.md "Added for #752" (decision 13), no Docker. PD95: only the key helpers write the
/// reserved mark (U+0003, <c>ListKeys.FixedMark</c>), so every text a helper is given loses its C0 control characters, and
/// <c>Join</c> puts a space for one that is not the separator or part of a closed marked run. PD98: the helpers write closed
/// runs (<c>␃digits␃</c>); a lookup id key marks its digit runs as <c>Number</c>'s text part does, a word key only when the
/// id holds every run in it, and <c>LookupPrefix</c> marks the query the same way with its last run open, so a prefix read
/// still finds a number by its first digits; <c>SearchText</c> stays unmarked.
/// </summary>
public sealed partial class ListKeysFixedMarkTests
{
    private const char Mark = '\u0003';

    private const string Controls = "a\u0002b\u0003 0150\u001fc";

    /// <summary>A closed marked run: what the mask removes.</summary>
    [GeneratedRegex("\u0003[0-9-]*\u0003", RegexOptions.CultureInvariant)]
    private static partial Regex Run();

    /// <summary>An open marked run at the end of a key: what PersonalLookup's cut leaves.</summary>
    [GeneratedRegex("\u0003[0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex OpenRunAtEnd();

    /// <summary><c>ListKeys.LookupPrefix(text)</c> (decision 13, round 2 MA2), new with #752.</summary>
    private static string LookupPrefix(string text) => ListKeys.LookupPrefix(text);

    private static string Hex(string key) => string.Join(",", key.Select(c => ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>
    /// The key holds no C0 control character but the separator (and, when allowed, closed marked runs; and, only for
    /// <c>PersonalLookup</c>'s cut word keys, one open run at the end, decision 13 round 2 minor 3).
    /// </summary>
    private static void AssertNoControl(string key, string what, bool runsAllowed = false, bool openRunAllowed = false)
    {
        var rest = runsAllowed ? Run().Replace(key, "") : key;
        rest = openRunAllowed ? OpenRunAtEnd().Replace(rest, "") : rest;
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

        foreach (var entry in ListKeys.Lookup("c", ListKeys.Text(Controls), option))
        {
            AssertNoControl(entry.Partition, "Lookup partition", runsAllowed: true);
            AssertNoControl(entry.SortKey, "Lookup key", runsAllowed: true);
        }

        foreach (var entry in ListKeys.PersonalLookup("c", ListKeys.Text(Controls), option))
        {
            AssertNoControl(entry.Partition, "PersonalLookup partition", runsAllowed: true);
            AssertNoControl(entry.SortKey, "PersonalLookup key", runsAllowed: true, openRunAllowed: true);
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
    public void PD95_join_keeps_the_helpers_output_and_replaces_any_other_control_character_or_stray_mark_with_a_space()
    {
        // [SCENARIO] PD95 (review round 2 MA3, decision 13): Join cleans its parts as the other helpers clean their texts
        // and never throws; the separator and the helpers' closed runs are kept.
        var day = new DateOnly(2026, 11, 5);
        Assert.Equal(
            ListKeys.Date(day) + ListKeys.Separator + ListKeys.Number("SI-150") + ListKeys.Separator + ListKeys.Text("Mari"),
            ListKeys.Join(ListKeys.Date(day), ListKeys.Number("SI-150"), ListKeys.Text("Mari")));
        Assert.Equal("a b" + ListKeys.Separator + "c", ListKeys.Join("a\u0002b", "c"));
        Assert.Equal("L 01" + ListKeys.Separator + "L 02", ListKeys.Join("L\u001d01", "L\t02"));
        Assert.Equal(ListKeys.Date(day) + ListKeys.Separator + " 55550101", ListKeys.Join(ListKeys.Date(day), Mark + "55550101"));
        Assert.Equal(" 12a ", ListKeys.Join(Mark + "12a" + Mark));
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
    public void PD98_lookup_keys_mark_the_ids_digit_runs_and_the_lookup_prefix_leaves_its_last_run_open()
    {
        // [SCENARIO] PD98 (review B1; round 2 MA2): the id key of SI-10115 is SI-␃10115␃, so the personal-data check masks
        // its digits; LookupPrefix (trimmed, then marked) of SI-101 or si-10115 is SI-␃101 or SI-␃10115, a prefix of it.
        // SearchText stays unmarked: list searches compare it with unmarked fields.
        var option = new LookupOption("SI-10115", "SI-10115", "Acme OÜ · 2026-11-05");
        var keys = ListKeys.SearchKeys(option);
        Assert.Contains("SI-\u000310115\u0003", keys);
        Assert.Equal("SI-101", ListKeys.SearchText("SI-101"));
        Assert.Equal("SI-\u0003101", LookupPrefix("SI-101"));
        Assert.Equal("SI-\u000310115", LookupPrefix("  si-10115  "));
        Assert.Equal("SI-\u000310115\u0003 X", LookupPrefix("si-10115 x"));
        Assert.Equal("", LookupPrefix("   "));
        Assert.StartsWith(LookupPrefix("SI-101"), "SI-\u000310115\u0003", StringComparison.Ordinal);

        // Matches answers as before.
        Assert.True(ListKeys.Matches(option, "SI-101"));
        Assert.True(ListKeys.Matches(option, "si-10115"));
        Assert.True(ListKeys.Matches(option, "acme"));
        Assert.True(ListKeys.Matches(option, "10115"));
    }

    [Fact]
    public void PD98_a_list_search_still_finds_a_number_by_its_first_digits()
    {
        // [SCENARIO] PD98 (round 2 MA2): SearchMatches compares the unmarked search text with the row's fields.
        Assert.True(ListKeys.SearchMatches("SI-101", "SI-10115"));
        Assert.True(ListKeys.SearchMatches("1000", "SI-10005"));
        Assert.True(ListKeys.SearchMatches("si-10115", "Acme OÜ", "SI-10115"));
        Assert.False(ListKeys.SearchMatches("SI-102", "SI-10115"));
    }

    [Fact]
    public void PD98_a_guid_id_key_is_left_unmarked()
    {
        // [SCENARIO] PD98 (round 2 MA1): a GUID-shaped id is blanked by the check as a GUID; marked, it would no longer be
        // one, and its hex (…0000ee100001) would be searched for four-character windows such as EE10 of a VAT number.
        var id = new Guid("00000000-0000-4000-8000-0000ee100001").ToString("D");
        var keys = ListKeys.SearchKeys(new LookupOption(id, "Qzx Customer", "C-17 · 12345678"));
        Assert.Contains(ListKeys.SearchFold(id), keys);
        Assert.DoesNotContain(keys, k => k.Contains(Mark, StringComparison.Ordinal));
    }

    [Fact]
    public void PD98_a_label_or_detail_run_is_marked_only_when_the_id_holds_it()
    {
        // [SCENARIO] PD98 (round 2 MA4): the label repeats the number (marked, as in the id); the detail's phone is not the
        // id's (unmarked, so the check still searches it).
        var keys = ListKeys.SearchKeys(new LookupOption("SI-10115", "SI-10115", "Kask 55550101"));
        Assert.Contains("\u000310115\u0003", keys);
        Assert.Contains("55550101", keys);
        Assert.DoesNotContain(keys, k => k.Contains("\u000355550101", StringComparison.Ordinal));
    }

    [Fact]
    public void PD98_a_word_whose_runs_are_not_all_the_ids_stays_unmarked()
    {
        // [SCENARIO] PD98 (implementation review M2): a word key closes its runs only when every run in it is held by the
        // id; a word with the id's run and another stays unmarked, so a search across both still reads it as typed, and
        // the check searches it in full.
        var po = ListKeys.SearchKeys(new LookupOption("PO-11", "PO-11", "open 2026-11-05"));
        Assert.Contains("2026-11-05", po);
        Assert.DoesNotContain(po, k => k.StartsWith("\u00032026", StringComparison.Ordinal) || k.StartsWith("2026-\u0003", StringComparison.Ordinal));

        var sh = ListKeys.SearchKeys(new LookupOption("SH-5", "SH-5", "SO-5 2026-11-05"));
        Assert.Contains("SO-5 2026-11-05", sh);
        Assert.Contains("SH-\u00035\u0003", sh);

        var si = ListKeys.SearchKeys(new LookupOption("SI-10115", "SI-10115", "10115 · 55550101"));
        Assert.Contains("10115 · 55550101", si);
    }

    [Fact]
    public void PD98_a_run_ending_at_the_third_character_of_a_cut_word_key_stays_open()
    {
        // [SCENARIO] PD98 (round 2 minor 3): the cut keeps three characters besides the marks and drops the closing mark of a
        // run it reaches the end of, so the key is ␃123, never ␃123␃.
        var keys = ListKeys.PersonalLookup("c", "k", new LookupOption("X-123", "X-123", "123 Main")).Select(e => e.SortKey).ToArray();
        Assert.Contains("X-\u0003123\u0003", keys);
        Assert.Contains("\u0003123", keys);
        Assert.DoesNotContain("\u0003123\u0003", keys);
        Assert.Contains("MAI", keys);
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
