namespace NewDay.Kernel.Tests;

/// <summary>
/// docs/specs/slice-4/personal-data.md "Added for #752", PD95 (decision 13), no Docker: only the key helpers that write
/// digits write the reserved mark, so the texts the other helpers are given lose every C0 control character. A name
/// holding the mark and digits could otherwise make the personal-data check mask a person's letterless text.
/// </summary>
public sealed class ListKeysFixedMarkTests
{
    private const string Controls = "a\u0002b\u0003 0150\u001fc";

    private static void AssertNoControl(string key, string what) =>
        Assert.False(key.Any(c => c < ' ' && c != ListKeys.Separator), $"{what} keeps a C0 control character: {string.Join(",", key.Select(c => ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)))}");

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
    public void PD95_search_keys_hold_no_control_character_of_their_input()
    {
        // [SCENARIO] PD95: the word keys of a lookup option.
        foreach (var key in ListKeys.SearchKeys(new LookupOption("id", Controls, Controls)))
        {
            AssertNoControl(key, "SearchKeys");
        }
    }
}
