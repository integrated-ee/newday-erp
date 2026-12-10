using CsCheck;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD6 and decision 3, ADR 0024: one personal-data text sealed with one of its
/// subject's keys: AES-256-GCM-SIV (RFC 8452), all-zero nonce, associated data <c>{kind}:{id}/{memberPath}</c>, the
/// UTF-8 text padded to a 16-byte multiple (0x80 then zeros), written <c>pd1:{m|d}:</c> + unpadded
/// base64url(ciphertext ‖ tag). The format is pinned: data sealed today must open in every later version. The expected
/// texts were computed with OpenSSL's AES-GCM-SIV through the Python <c>cryptography</c> package, which reproduces the
/// RFC 8452 appendix C.2 vectors.
/// </summary>
public sealed class PersonalDataCipherTests
{
    /// <summary>The test key: bytes 0x00..0x1f.</summary>
    private static readonly byte[] Key = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];

    private static readonly PersonalDataSubject Mari = new("customer", new Guid("00000000-0000-4000-8000-00000000c0c1"));

    private const PersonalDataKeyKind Master = PersonalDataKeyKind.Master;

    [Theory]
    [InlineData("name", "Mari Maasikas", "pd1:m:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI")]
    [InlineData("name", "", "pd1:m:F1qotZ9QO0VaVGBPxrB1ebvIpkAszaqdDl0KeAEUG_k")]
    [InlineData("billing.address", "Õie Õunapuu, Pärnu mnt 1", "pd1:m:lljr-OcjGWDVl5TN5QQKfv3qDVx6kbF0pbkR1OcP18JGHFzxSmdkZijxqBSv_mRC")]
    public void PD6_a_text_seals_to_the_pinned_form(string path, string plaintext, string expected)
    {
        // [SCENARIO] PD6.
        Assert.Equal(expected, PersonalDataCipher.Seal(Key, Master, Mari, path, plaintext));
        Assert.True(PersonalDataCipher.TryOpen(Key, Mari, path, expected, out var opened));
        Assert.Equal(plaintext, opened);
    }

    [Fact]
    public void PD6_the_member_path_is_bound_into_the_seal()
    {
        // The same name sealed as "email" is another text, and a name's seal moved to the e-mail member does not open.
        var asEmail = PersonalDataCipher.Seal(Key, Master, Mari, "email", "Mari Maasikas");

        Assert.Equal("pd1:m:-mMSmvcZ4iT9XakhVxjdJfWac-cz3Ixtti4sPxa7oBM", asEmail);
        Assert.False(PersonalDataCipher.TryOpen(Key, Mari, "name", asEmail, out _));
        Assert.False(PersonalDataCipher.TryOpen(Key, Mari, "email", PersonalDataCipher.Seal(Key, Master, Mari, "name", "Mari Maasikas"), out _));
    }

    [Fact]
    public void PD6_the_subject_is_bound_into_the_seal()
    {
        var asContact = new PersonalDataSubject("contact", Mari.Id);
        Assert.False(PersonalDataCipher.TryOpen(Key, asContact, "name", "pd1:m:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI", out _));
    }

    [Fact]
    public void PD6_the_key_kind_is_written_into_the_sealed_form()
    {
        // The document key seals the same bytes (same key material here) under the prefix pd1:d:.
        var sealedText = PersonalDataCipher.Seal(Key, PersonalDataKeyKind.Document, Mari, "name", "Mari Maasikas");

        Assert.Equal("pd1:d:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI", sealedText);
        Assert.Equal(PersonalDataKeyKind.Document, PersonalDataCipher.SealedWith(sealedText));
        Assert.Equal(PersonalDataKeyKind.Master, PersonalDataCipher.SealedWith("pd1:m:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI"));
    }

    [Theory]
    [InlineData("", 32)]
    [InlineData("0123456789abcde", 32)]
    [InlineData("0123456789abcdef", 48)]
    [InlineData("Mari Maasikas", 32)]
    public void PD6_texts_are_padded_to_16_byte_buckets_so_only_the_bucket_shows(string plaintext, int sealedBytes)
    {
        // Ciphertext = padded text (one 0x80 byte at least, to a multiple of 16) + 16-byte tag.
        var sealedText = PersonalDataCipher.Seal(Key, Master, Mari, "name", plaintext);
        var body = sealedText["pd1:m:".Length..].Replace('-', '+').Replace('_', '/');
        body = body.PadRight(body.Length + ((4 - (body.Length % 4)) % 4), '=');

        Assert.Equal(sealedBytes, Convert.FromBase64String(body).Length);
    }

    [Fact]
    public void PD6_another_key_does_not_open_it()
    {
        var other = Key.Select(b => (byte)(b ^ 0x5a)).ToArray();
        Assert.False(PersonalDataCipher.TryOpen(other, Mari, "email", PersonalDataCipher.Seal(Key, Master, Mari, "email", "mari@example.test"), out var opened));
        Assert.Null(opened);
    }

    [Fact]
    public void PD6_a_changed_seal_does_not_open()
    {
        var sealedText = PersonalDataCipher.Seal(Key, Master, Mari, "address", "Kase 1, Tartu");
        var chars = sealedText.ToCharArray();
        chars[10] = chars[10] == 'A' ? 'B' : 'A';

        Assert.False(PersonalDataCipher.TryOpen(Key, Mari, "address", new string(chars), out _));
        Assert.False(PersonalDataCipher.TryOpen(Key, Mari, "address", sealedText[..^2], out _));
    }

    [Theory]
    [InlineData("pd1:m:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI", true)]
    [InlineData("pd1:d:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI", true)]
    [InlineData("Mari Maasikas", false)]
    [InlineData("pd1:m:", false)]
    [InlineData("pd1:x:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI", false)]
    [InlineData("pd1:m:not base64!", false)]
    [InlineData("pd1:FOdxfIifJki-aE99SCgMikHhzxx8OkoVwUJ-GOA", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void PD6_only_the_sealed_form_is_recognised(string? value, bool isSealed) =>
        Assert.Equal(isSealed, PersonalDataCipher.SealedWith(value) is not null);

    [Fact]
    public void PD6_the_key_must_have_32_bytes() =>
        Assert.Throws<ArgumentException>(() => PersonalDataCipher.Seal(Key.AsSpan(0, 16), Master, Mari, "name", "x"));

    [Fact]
    public void PD6_any_text_round_trips_deterministically_and_never_shows_its_plaintext() =>
        Gen.String.Sample(text =>
        {
            var first = PersonalDataCipher.Seal(Key, Master, Mari, "name", text);
            Assert.Equal(first, PersonalDataCipher.Seal(Key, Master, Mari, "name", text));
            Assert.Equal(PersonalDataKeyKind.Master, PersonalDataCipher.SealedWith(first));
            Assert.True(PersonalDataCipher.TryOpen(Key, Mari, "name", first, out var opened));
            Assert.Equal(text, opened);
            if (text.Length >= 6)
            {
                Assert.DoesNotContain(text, first, StringComparison.Ordinal);
            }
        });

    [Fact]
    public void PD6_different_texts_of_one_member_seal_differently() =>
        Gen.Select(Gen.String, Gen.String, (a, b) => (A: a, B: b)).Where(t => t.A != t.B).Sample(t =>
            Assert.NotEqual(PersonalDataCipher.Seal(Key, Master, Mari, "name", t.A), PersonalDataCipher.Seal(Key, Master, Mari, "name", t.B)));

    [Fact]
    public void A_subject_has_the_party_ref_text_form_and_its_own_stream()
    {
        Assert.Equal("customer:00000000-0000-4000-8000-00000000c0c1", Mari.ToString());
        Assert.Equal(StreamId.For("person-data.subject", "customer:00000000-0000-4000-8000-00000000c0c1"), Mari.Stream);
        Assert.Throws<ArgumentException>(() => new PersonalDataSubject("Customer", Mari.Id));
        Assert.Throws<ArgumentException>(() => new PersonalDataSubject("customer", Guid.Empty));
    }

    [Theory]
    [InlineData("Mari Maasikas", "MAR")]
    [InlineData("  õie Õunapuu", "ÕIE")]
    [InlineData("Al", "AL")]
    [InlineData(null, "")]
    public void PD9_a_personal_sort_key_keeps_only_a_three_character_prefix(string? text, string expected) =>
        Assert.Equal(expected, PersonalDataSortKey.Prefix(text));
}
