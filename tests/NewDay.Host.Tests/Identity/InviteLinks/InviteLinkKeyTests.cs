using System.Text.RegularExpressions;
using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity.InviteLinks;

/// <summary>
/// docs/specs/platform-hooks-invites.md Q1, Q2 (#264): invite link keys are 256 random bits, URL-safe, and only their
/// hash is kept; <see cref="InviteLinkKeys.Matches"/> is the one comparison. No Docker.
/// </summary>
public sealed partial class InviteLinkKeyTests
{
    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")]
    private static partial Regex Base64Url43();

    private static byte[] Decode(string base64Url)
    {
        var padded = base64Url.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - (padded.Length % 4)) % 4);
        return Convert.FromBase64String(padded);
    }

    [Fact]
    public void Q1_the_sizes_are_256_bits_in_43_characters() =>
        Assert.Equal((32, 43), (InviteLinkKeys.KeyBytes, InviteLinkKeys.KeyLength));

    [Fact]
    public void Q1_a_new_key_is_43_url_safe_characters_of_32_bytes()
    {
        for (var i = 0; i < 200; i++)
        {
            var key = InviteLinkKeys.NewKey();

            Assert.Matches(Base64Url43(), key);
            Assert.Equal(32, Decode(key).Length);
            Assert.True(InviteLinkKeys.IsWellFormedKey(key), key);
        }
    }

    [Fact]
    public void Q1_ten_thousand_keys_are_pairwise_distinct()
    {
        var keys = Enumerable.Range(0, 10_000).Select(_ => InviteLinkKeys.NewKey()).ToArray();

        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Q1_no_bit_of_a_key_is_fixed_or_biased()
    {
        // [SCENARIO] A key built from a GUID (fixed version bits), a counter, a timestamp or a short secret stretched to
        // 32 bytes shows fixed or skewed bit positions; 256 independent random bits sit near 50 % each. With 4,000 keys a
        // fair bit leaves 45–55 % with probability above 1 − 10⁻⁹ per position.
        const int samples = 4000;
        var ones = new int[256];
        for (var i = 0; i < samples; i++)
        {
            var bytes = Decode(InviteLinkKeys.NewKey());
            for (var bit = 0; bit < 256; bit++)
            {
                ones[bit] += (bytes[bit / 8] >> (bit % 8)) & 1;
            }
        }

        var skewed = ones.Select((count, bit) => (bit, share: count / (double)samples))
            .Where(x => x.share < 0.45 || x.share > 0.55)
            .Select(x => $"bit {x.bit}: {x.share:P1}")
            .ToArray();
        Assert.True(skewed.Length == 0, "Bits away from 50 %: " + string.Join(", ", skewed));
    }

    [Fact]
    public void Q2_the_hash_is_base64url_sha256_of_the_utf8_bytes()
    {
        Assert.Equal("ungWv48Bz-pBQUDeXa4iI7ADYaOWF3qctBD_YfIAFa0", InviteLinkKeys.Hash("abc"));
        // The format the identity spec (section 3) and its tests use, so hashes stored before this change still compare.
        var key = InviteLinkKeys.NewKey();
        Assert.Equal(IdentityGivens.LinkKeyHash(key), InviteLinkKeys.Hash(key));
        Assert.Equal(IdentityGivens.LinkKeyHash("Kõik õige ✓"), InviteLinkKeys.Hash("Kõik õige ✓"));
    }

    [Fact]
    public void Q2_matches_only_the_right_key()
    {
        var key = InviteLinkKeys.NewKey();
        var hash = InviteLinkKeys.Hash(key);
        var oneOff = (key[0] == 'A' ? "B" : "A") + key[1..];

        Assert.True(InviteLinkKeys.Matches(hash, key));
        Assert.False(InviteLinkKeys.Matches(hash, InviteLinkKeys.NewKey()));
        Assert.False(InviteLinkKeys.Matches(hash, oneOff));
        Assert.False(InviteLinkKeys.Matches(hash, key + "A"));
        Assert.False(InviteLinkKeys.Matches(hash, key[..^1]));
        Assert.False(InviteLinkKeys.Matches(hash, null));
        Assert.False(InviteLinkKeys.Matches(hash, ""));
        Assert.False(InviteLinkKeys.Matches(null, key));
        Assert.False(InviteLinkKeys.Matches(null, null));
        Assert.False(InviteLinkKeys.Matches(hash, hash), "The stored hash is not a key.");
        Assert.False(InviteLinkKeys.Matches("", ""), "An empty hash matches nothing, not even the empty key.");
    }

    [Fact]
    public void Q2_a_new_key_and_any_hash_are_well_formed()
    {
        Assert.True(InviteLinkKeys.IsWellFormedKey(InviteLinkKeys.NewKey()));
        Assert.True(InviteLinkKeys.IsWellFormedHash(InviteLinkKeys.Hash("anything")));
        Assert.True(InviteLinkKeys.IsWellFormedHash(InviteLinkKeys.Hash(InviteLinkKeys.NewKey())));
        Assert.True(InviteLinkKeys.IsWellFormedKey(new string('A', 42) + "_"));
        Assert.True(InviteLinkKeys.IsWellFormedKey(new string('-', 43)));
    }

    /// <summary>Texts that are not 43 base64url characters.</summary>
    public static TheoryData<string?> Malformed() => new(
    [
        null,
        "",
        "k1",
        "the-right-key",
        new string('A', 42),
        new string('A', 44),
        new string('A', 42) + "+",
        new string('A', 42) + "/",
        new string('A', 42) + "=",
        new string('A', 42) + " ",
        new string('A', 42) + "Ä",
        " " + new string('A', 42),
    ]);

    [Theory]
    [MemberData(nameof(Malformed))]
    public void Q2_short_long_or_non_url_safe_text_is_not_well_formed(string? text)
    {
        Assert.False(InviteLinkKeys.IsWellFormedKey(text));
        Assert.False(InviteLinkKeys.IsWellFormedHash(text));
    }
}
