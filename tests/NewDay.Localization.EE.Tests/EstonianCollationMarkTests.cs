using NewDay.Kernel;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// docs/specs/slice-4/personal-data.md "Added for #752", PD95 (decision 13, review M3): the collated overloads of
/// <see cref="ListKeys.Text(string?, TextCollation)"/> and <see cref="ListKeys.PersonalText(string?, TextCollation)"/> clean
/// the text of C0 control characters before the collation keys it, so a name holding the reserved mark U+0003 cannot put a
/// marked run into a key through the Estonian collation either.
/// </summary>
public sealed class EstonianCollationMarkTests
{
    private const string Controls = "Õ\u0003150\u0003\u0002ie\u001f";

    [Fact]
    public void PD95_the_collated_overloads_hold_no_control_character_of_their_input()
    {
        // [SCENARIO] PD95 (review M3).
        var et = EstonianCollation.Instance;
        foreach (var (what, key) in new[] { ("Text", ListKeys.Text(Controls, et)), ("PersonalText", ListKeys.PersonalText(Controls, et)) })
        {
            Assert.False(key.Any(c => c < '\u0020'), $"{what} keeps a C0 control character: {string.Join(",", key.Select(c => ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)))}");
        }
    }
}
