using CsCheck;
using NewDay.Kernel;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// docs/specs/list-usability-2.md section 7 (#327), LV90 and LV92: the Estonian pack's collation turns a name into a key
/// whose code point order (<see cref="ListIndexOrder"/>, what both kernels compare index keys by) is the Estonian
/// alphabet: Š, Z, Ž between S and T; Õ, Ä, Ö, Ü between W and X; case ignored; é as e; deterministic and free of the
/// characters a compound key reserves.
/// </summary>
public sealed class EstonianCollationTests
{
    private static readonly EstonianCollation Et = EstonianCollation.Instance;

    private static int KeyOrder(string a, string b) => Math.Sign(ListIndexOrder.Compare(Et.SortKey(a), Et.SortKey(b)));

    private static string[] SortedByKey(params string[] names) => [.. names.OrderBy(n => Et.SortKey(n), ListIndexOrder.Comparer).ThenBy(n => n, StringComparer.Ordinal)];

    [Fact]
    public void LV90_the_alphabet_puts_S_caron_Z_Z_caron_before_T_and_O_tilde_A_O_U_umlaut_between_W_and_X()
    {
        // [SCENARIO] LV90: the Estonian alphabet (CLDR et), not "after Z" and not code point order (which puts Ä, Õ, Ö, Ü
        // after Z and Š, Ž last).
        string[] shuffled = ["Yoga", "Xenia", "Ülle", "Ööbik", "Ära", "Õun", "Wolf", "Vaher", "Tamm", "Žanna", "Zoja", "Šokk", "Saar", "Ott", "Aaviks"];

        Assert.Equal(
            ["Aaviks", "Ott", "Saar", "Šokk", "Zoja", "Žanna", "Tamm", "Vaher", "Wolf", "Õun", "Ära", "Ööbik", "Ülle", "Xenia", "Yoga"],
            SortedByKey(shuffled));
        Assert.Equal("et", Et.Name);
    }

    [Fact]
    public void LV90_case_is_ignored_and_composed_and_decomposed_letters_have_one_key()
    {
        Assert.Equal(Et.SortKey("õun"), Et.SortKey("Õun"));
        Assert.Equal(Et.SortKey("ÕUN"), Et.SortKey("Õun"));
        Assert.Equal(Et.SortKey("Šokk"), Et.SortKey("šOKK"));
        Assert.Equal(Et.SortKey("Põhja"), Et.SortKey("Põhja"));
        Assert.Equal(Et.SortKey("Ära"), Et.SortKey("Ära"));

        // Not every text has one key: Õ is a letter of its own, not O.
        Assert.NotEqual(Et.SortKey("Pohja"), Et.SortKey("Põhja"));
    }

    [Theory]
    [InlineData("Eha", "Élise")]
    [InlineData("Élise", "Ella")]
    [InlineData("4 Roosi", "Aaviks")]
    [InlineData("Saar", "Saar AS")]
    [InlineData("Saar AS", "Saare")]
    [InlineData("Pohja", "Põhja")]
    [InlineData("Wolf", "Õun")]
    [InlineData("Ülle", "Xenia")]
    [InlineData("Sääsk", "Šokk")]
    [InlineData("Zuzu", "Žanna")]
    [InlineData("Žürii", "Tamm")]
    [InlineData("", "A")]
    public void LV90_pairs_in_order(string first, string second)
    {
        // é sorts as e (Élise between Eha and Ella); digits and space before letters; a text that starts another first.
        Assert.Equal(-1, KeyOrder(first, second));
        Assert.Equal(1, KeyOrder(second, first));
    }

    [Fact]
    public void LV90_marked_letters_outside_the_alphabet_tie_with_their_base_letter()
    {
        // Emile and Émile have one key: the list's tie-breaker (an id or a number) orders them (section 7, "equal keys").
        Assert.Equal(Et.SortKey("Emile"), Et.SortKey("Émile"));
        Assert.Equal(Et.SortKey("Francois"), Et.SortKey("François"));
    }

    [Fact]
    public void LV90_null_and_empty_give_the_empty_key()
    {
        Assert.Equal("", Et.SortKey(null));
        Assert.Equal("", Et.SortKey(""));
    }

    private static readonly Gen<string> Texts = Gen.String[Gen.Char[EstonianAlphabetModel.TextCharacters], 0, 8];

    [Fact]
    public void LV92_keys_order_texts_as_the_alphabet_does_case_ignored()
    {
        // [SCENARIO] LV92 (property): for any two texts the keys' code point order is the model's order.
        Gen.Select(Texts, Texts).Sample((a, b) =>
        {
            var expected = Math.Sign(EstonianAlphabetModel.Compare(a, b));
            var actual = KeyOrder(a, b);
            Assert.True(expected == actual, $"'{a}' vs '{b}': the alphabet says {expected}, the keys {actual} ('{Et.SortKey(a)}' vs '{Et.SortKey(b)}').");
        }, iter: 5_000);
    }

    [Fact]
    public void LV92_keys_are_deterministic_case_free_and_never_hold_NUL_or_the_separator()
    {
        // [SCENARIO] LV92 (property): the same text twice gives the same key; a text and its upper-cased form one key;
        // a key never holds NUL (PostgreSQL text cannot) or ListKeys.Separator (compound keys compare part by part).
        Texts.Sample(text =>
        {
            var key = Et.SortKey(text);
            Assert.Equal(key, Et.SortKey(text));
            Assert.Equal(key, Et.SortKey(text.ToUpperInvariant()));
            Assert.Equal(key, Et.SortKey(text.ToLowerInvariant()));
            Assert.DoesNotContain('\0', key);
            Assert.DoesNotContain(ListKeys.Separator, key);
        }, iter: 2_000);
    }

    [Fact]
    public void LV92_a_compound_key_still_compares_the_name_first()
    {
        // The name's key joined with a number: Šokk's rows (any number) before Tamm's, Saar's before Šokk's.
        string Row(string name, string number) => ListKeys.Join(Et.SortKey(name), ListKeys.Number(number));

        Assert.True(ListIndexOrder.Compare(Row("Šokk", "SI-99"), Row("Tamm", "SI-1")) < 0);
        Assert.True(ListIndexOrder.Compare(Row("Saar", "SI-99"), Row("Šokk", "SI-1")) < 0);
        Assert.True(ListIndexOrder.Compare(Row("Saar", "SI-99"), Row("Saare", "SI-1")) < 0);
        Assert.True(ListIndexOrder.Compare(Row("Õun", "SI-2"), Row("Õun", "SI-10")) < 0);
    }
}
