using System.Text;
using CsCheck;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/provenance-shared-key.md "The form" (PSK1-PSK6) and the invariants PSK-P1 and PSK-P2: a text of two or
/// more people is sealed once under a key of its own, the XOR of one random 32-byte share per person, each share sealed
/// with that person's key (decisions 2, 4 and 5): <c>pd2:{kinds}:{body}:{shares}</c>. The vectors were computed with
/// OpenSSL's AES-GCM-SIV (the spec's script) and, by the test author, again with BouncyCastle's GcmSivBlockCipher from the
/// decisions' text alone; both give the values below.
/// </summary>
public sealed class PersonalDataSharedCipherTests
{
    private const PersonalDataKeyKind M = PersonalDataKeyKind.Master;

    private const PersonalDataKeyKind D = PersonalDataKeyKind.Document;

    private const string ReasonPath = "provenance.reason";

    private const string LabelPath = "provenance.sources[0].label";

    private static readonly byte[] K00 = Run(0x00);

    private static readonly byte[] K20 = Run(0x20);

    private static readonly byte[] K60 = Run(0x60);

    private static readonly byte[] S1 = Run(0x40);

    private static readonly byte[] S2 = [.. Enumerable.Repeat((byte)0xa5, 32)];

    private static readonly byte[] S3 = Run(0xc0);

    private static readonly PersonalDataSubject C = new("customer", new Guid("00000000-0000-4000-8000-00000000c0c1"));

    private static readonly PersonalDataSubject V = new("vendor", new Guid("00000000-0000-4000-8000-00000000c0c2"));

    private static readonly PersonalDataSubject R = new("resource", new Guid("00000000-0000-4000-8000-00000000c0c3"));

    /// <summary>PSK1 (a): "Mari Maasikas asked for a refund" at <c>provenance.reason</c>, C <c>d</c> K00, V <c>m</c> K20, shares S1 S2.</summary>
    public const string VectorA = "pd2:dm:3fm4GjgCCqZvq2EwS6Jle4L5HT1kRTmQHc4laNKDlmSWnU26OLYcokLvJ5-u3n5KxRNCPkfM3SfyvSLSBqe_1A:6KIFg7HveK-CARQE8eDi4QwmUznMb-rPtfrLOH-299VGVv_DyhwDRP5GRrWA_AsWPRZ4mo85bcfpuYctlg_r_j2fr2Nyeaj1OmzgLswXiL4LNDI6eiinjBgBTJmhHctQ";

    /// <summary>PSK1 (b): the empty text, otherwise as (a).</summary>
    public const string VectorB = "pd2:dm:H63fyPF6UZa4WqFSs5HE8slS8s9MG0RdGGP3MQrurgY:6KIFg7HveK-CARQE8eDi4QwmUznMb-rPtfrLOH-299VGVv_DyhwDRP5GRrWA_AsWPRZ4mo85bcfpuYctlg_r_j2fr2Nyeaj1OmzgLswXiL4LNDI6eiinjBgBTJmhHctQ";

    /// <summary>PSK1 (c): "Õie Õunapuu.pdf" at <c>provenance.sources[0].label</c>, C <c>d</c> K00, R <c>d</c> K60, V <c>m</c> K20, shares S1 S2 S3.</summary>
    public const string VectorC = "pd2:ddm:GpGiBXw5jsvga6xyMpn6Q4rTavWban2T14MghHy-wr8k175r0Rn4Cp4tqhddgH7W:ZY7yrIgJnBK7hA-Hnt8vzRcMrBA5j6vhmv042bOya_RUvXaP7pjhtJ8vpIGAFYuYTa9v_3jFV0MgUF9CZYJ_S36PRSdDY5Gz20w_l1wmkf2FjSg7-h5QTNTr21_UxvsJXBzGWjfhFOfgUk-Q_9yMAYwM2d0A48RAa98fgy1SFlLgY-pEcPueMxnKdp9Ov6NH";

    /// <summary>The pinned <c>pd1:</c> values of PD6 (PersonalDataCipherTests).</summary>
    private static readonly string[] Pd6Values =
    [
        "pd1:m:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI",
        "pd1:m:F1qotZ9QO0VaVGBPxrB1ebvIpkAszaqdDl0KeAEUG_k",
        "pd1:m:lljr-OcjGWDVl5TN5QQKfv3qDVx6kbF0pbkR1OcP18JGHFzxSmdkZijxqBSv_mRC",
        "pd1:m:-mMSmvcZ4iT9XakhVxjdJfWac-cz3Ixtti4sPxa7oBM",
        "pd1:d:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI",
    ];

    private static byte[] Run(int start) => [.. Enumerable.Range(start, 32).Select(i => (byte)i)];

    private static SharedKeyHolder[] CV() => [new(C, D, K00), new(V, M, K20)];

    private static SharedKeyHolder[] CRV() => [new(C, D, K00), new(R, D, K60), new(V, M, K20)];

    /// <summary>The parts of a <c>pd2:</c> text: kinds, body, and each share.</summary>
    private static (string Kinds, string Body, string[] Shares) Parts(string value)
    {
        var parts = value.Split(':');
        Assert.Equal(4, parts.Length);
        Assert.Equal("pd2", parts[0]);
        Assert.Equal(0, parts[3].Length % 64);
        return (parts[1], parts[2], [.. Enumerable.Range(0, parts[3].Length / 64).Select(i => parts[3].Substring(i * 64, 64))]);
    }

    private static string Form(string kinds, string body, string shares) => $"pd2:{kinds}:{body}:{shares}";

    /// <summary>The text with the character at <paramref name="index"/> replaced by another base64url character.</summary>
    private static string Changed(string text, int index) =>
        string.Concat(text.AsSpan(0, index), text[index] == 'A' ? "B" : "A", text.AsSpan(index + 1));

    /// <summary>Asserts that the text does not open, without an exception and without a plaintext.</summary>
    private static void AssertNotOpened(string path, string value, IReadOnlyList<SharedKeyHolder> people, string because)
    {
        var opened = false;
        string? plaintext = "not set";
        var exception = Record.Exception(() =>
        {
            opened = PersonalDataSharedCipher.TryOpen(path, value, people, out plaintext);
        });

        Assert.True(exception is null, $"{because}: threw {exception}");
        Assert.False(opened, $"{because}: opened to '{plaintext}'");
        Assert.Null(plaintext);
    }

    /// <summary>The length decision 2 gives for <paramref name="people"/> people and <paramref name="bytes"/> UTF-8 bytes of text.</summary>
    public static int ExpectedLength(int people, int bytes) => 6 + (65 * people) + (((4 * ((16 * ((bytes / 16) + 1)) + 16)) + 2) / 3);

    public static TheoryData<string, string, string> Vectors => new()
    {
        { ReasonPath, "Mari Maasikas asked for a refund", VectorA },
        { ReasonPath, "", VectorB },
        { LabelPath, "Õie Õunapuu.pdf", VectorC },
    };

    [Theory]
    [MemberData(nameof(Vectors))]
    public void PSK1_a_text_sealed_with_given_shares_gives_the_pinned_form_and_opens(string path, string text, string expected)
    {
        // [SCENARIO] PSK1.
        var people = expected == VectorC ? CRV() : CV();
        ReadOnlyMemory<byte>[] shares = expected == VectorC ? [S1, S2, S3] : [S1, S2];

        Assert.Equal(expected, PersonalDataSharedCipher.Seal(path, text, people, shares));
        Assert.True(PersonalDataSharedCipher.TryOpen(path, expected, people, out var opened));
        Assert.Equal(text, opened);
        Assert.Equal(people.Select(p => p.Kind), PersonalDataSharedCipher.SealedWith(expected));
        Assert.Equal(ExpectedLength(people.Length, Encoding.UTF8.GetByteCount(text)), expected.Length);
    }

    [Fact]
    public void PSK2_the_text_opens_only_with_its_path_its_people_in_order_their_key_kinds_and_their_keys()
    {
        // [SCENARIO] PSK2: each case is not opened, and none throws.
        var otherCustomer = new PersonalDataSubject("customer", new Guid("00000000-0000-4000-8000-00000000c0c4"));
        var otherVendor = new PersonalDataSubject("vendor", new Guid("00000000-0000-4000-8000-00000000c0c5"));
        (string Case, string Path, SharedKeyHolder[] People)[] cases =
        [
            ("another member path", LabelPath, CV()),
            ("another first person", ReasonPath, [new(otherCustomer, D, K00), new(V, M, K20)]),
            ("another second person", ReasonPath, [new(C, D, K00), new(otherVendor, M, K20)]),
            ("the people swapped", ReasonPath, [new(V, M, K20), new(C, D, K00)]),
            ("another key kind for the first", ReasonPath, [new(C, M, K00), new(V, M, K20)]),
            ("another key kind for the second", ReasonPath, [new(C, D, K00), new(V, D, K20)]),
            ("a wrong key for the first", ReasonPath, [new(C, D, K60), new(V, M, K20)]),
            ("a wrong key for the second", ReasonPath, [new(C, D, K00), new(V, M, K60)]),
            ("the keys swapped", ReasonPath, [new(C, D, K20), new(V, M, K00)]),
            ("only the first person", ReasonPath, [new(C, D, K00)]),
            ("only the second person", ReasonPath, [new(V, M, K20)]),
            ("a third person added", ReasonPath, [new(C, D, K00), new(R, D, K60), new(V, M, K20)]),
            ("nobody", ReasonPath, []),
        ];

        Assert.True(PersonalDataSharedCipher.TryOpen(ReasonPath, VectorA, CV(), out _), "the control must open");
        foreach (var (name, path, people) in cases)
        {
            AssertNotOpened(path, VectorA, people, name);
        }
    }

    [Fact]
    public void PSK3_a_changed_body_or_share_and_moved_removed_doubled_or_foreign_shares_do_not_open()
    {
        // [SCENARIO] PSK3.
        var (kinds, body, shares) = Parts(VectorA);
        var (_, _, foreign) = Parts(PersonalDataSharedCipher.Seal(ReasonPath, "Mari Maasikas asked for a refund", CV()));
        (string Case, string Value)[] cases =
        [
            ("a body character changed", Form(kinds, Changed(body, 10), shares[0] + shares[1])),
            ("the first body character changed", Form(kinds, Changed(body, 0), shares[0] + shares[1])),
            ("a character of the first share changed", Form(kinds, body, Changed(shares[0], 5) + shares[1])),
            ("a character of the second share changed", Form(kinds, body, shares[0] + Changed(shares[1], 40))),
            ("the last character of the second share changed", Form(kinds, body, shares[0] + Changed(shares[1], 63))),
            ("the shares swapped", Form(kinds, body, shares[1] + shares[0])),
            ("the second share removed", Form(kinds, body, shares[0])),
            ("the first share removed", Form(kinds, body, shares[1])),
            ("the first share doubled in place of the second", Form(kinds, body, shares[0] + shares[0])),
            ("the second share doubled", Form(kinds, body, shares[0] + shares[1] + shares[1])),
            ("the shares of another text of the same people", Form(kinds, body, foreign[0] + foreign[1])),
            ("one share of another text of the same people", Form(kinds, body, shares[0] + foreign[1])),
        ];

        foreach (var (name, value) in cases)
        {
            AssertNotOpened(ReasonPath, value, CV(), name);
        }
    }

    public static TheoryData<string, string?> NotTheForm()
    {
        var (_, body, shares) = Parts(VectorA);
        var both = shares[0] + shares[1];
        var (_, emptyBody, _) = Parts(VectorB);
        var data = new TheoryData<string, string?>
        {
            { "the prefix alone", "pd2:" },
            { "one person", Form("d", body, shares[0]) },
            { "a letter that is no key kind", Form("dx", body, both) },
            { "an upper-case letter", Form("Dm", body, both) },
            { "three letters for two shares", Form("ddm", body, both) },
            { "no shares", $"pd2:dm:{body}:" },
            { "no shares part", $"pd2:dm:{body}" },
            { "no body", $"pd2:dm::{both}" },
            { "no letters", $"pd2::{body}:{both}" },
            { "no letters part", $"pd2:{body}:{both}" },
            { "a fifth part", $"{VectorA}:" },
            { "a body that is not whole blocks", Form("dm", body[..83], both) },
            { "shares one character short", Form("dm", body, both[..^1]) },
            { "shares one character long", Form("dm", body, both + "A") },
            { "a body whose unused last bits are not zero", Form("dm", body[..^1] + "B", both) },
            { "an empty text's body whose unused last bits are not zero", Form("dm", emptyBody[..^1] + "Z", both) },
            { "a padded body", Form("dm", body + "==", both) },
            { "the standard base64 alphabet", Form("dm", body.Replace('-', '+'), both) },
            { "a body that is not base64", Form("dm", "not base64!", both) },
            { "pd1 with two letters", "pd1:dm:" + VectorA["pd2:dm:".Length..] },
            { "plain text", "Mari Maasikas asked for a refund" },
            { "plain text after the prefix", "pd2: see the note" },
            { "empty", "" },
            { "null", null },
        };
        foreach (var value in Pd6Values)
        {
            data.Add("PD6 " + value, value);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(NotTheForm))]
    public void PSK4_a_value_that_is_not_exactly_the_form_does_not_have_it_and_does_not_open(string because, string? value)
    {
        // [SCENARIO] PSK4: only the canonical form is the form (decision 2), told apart by its own parser (decision 3).
        Assert.Null(PersonalDataSharedCipher.SealedWith(value));
        if (value is not null)
        {
            AssertNotOpened(ReasonPath, value, CV(), because);
        }
    }

    [Fact]
    public void PSK4_no_pd2_value_has_the_pd1_form_and_pd1_with_two_letters_has_neither()
    {
        // [SCENARIO] PSK4: PersonalDataCipher.SealedWith is null for every pd2: value; the pd1 parser refuses "pd1:dm:".
        var random = PersonalDataSharedCipher.Seal(ReasonPath, "Mari Maasikas asked for a refund", CV());

        foreach (var value in new[] { VectorA, VectorB, VectorC, random })
        {
            Assert.Null(PersonalDataCipher.SealedWith(value));
            Assert.NotNull(PersonalDataSharedCipher.SealedWith(value));
        }

        Assert.Null(PersonalDataCipher.SealedWith("pd1:dm:" + VectorA["pd2:dm:".Length..]));
        Assert.All(Pd6Values, v => Assert.NotNull(PersonalDataCipher.SealedWith(v)));
    }

    [Fact]
    public void PSK5_the_same_text_sealed_twice_for_the_same_people_differs_in_its_body_and_every_share_and_both_open()
    {
        // [SCENARIO] PSK5 (decision 4: fresh shares for every text).
        const string text = "Mari Maasikas asked for a refund";

        var first = PersonalDataSharedCipher.Seal(ReasonPath, text, CRV());
        var second = PersonalDataSharedCipher.Seal(ReasonPath, text, CRV());

        var (kinds1, body1, shares1) = Parts(first);
        var (kinds2, body2, shares2) = Parts(second);
        Assert.Equal(("ddm", "ddm"), (kinds1, kinds2));
        Assert.NotEqual(body1, body2);
        Assert.Equal(3, shares1.Length);
        Assert.Equal(3, shares2.Length);
        for (var i = 0; i < 3; i++)
        {
            Assert.NotEqual(shares1[i], shares2[i]);
        }

        Assert.Equal(first.Length, second.Length);
        Assert.True(PersonalDataSharedCipher.TryOpen(ReasonPath, first, CRV(), out var opened1));
        Assert.True(PersonalDataSharedCipher.TryOpen(ReasonPath, second, CRV(), out var opened2));
        Assert.Equal((text, text), (opened1, opened2));
    }

    [Fact]
    public void PSK6_one_person_nobody_or_one_person_twice_is_an_argument_exception()
    {
        // [SCENARIO] PSK6: one person is the pd1: form (decision 1), so this form never holds fewer than two.
        Assert.ThrowsAny<ArgumentException>(() => PersonalDataSharedCipher.Seal(ReasonPath, "x", [new SharedKeyHolder(C, D, K00)]));
        Assert.ThrowsAny<ArgumentException>(() => PersonalDataSharedCipher.Seal(ReasonPath, "x", []));
        Assert.ThrowsAny<ArgumentException>(() => PersonalDataSharedCipher.Seal(ReasonPath, "x", [new SharedKeyHolder(C, D, K00), new SharedKeyHolder(C, D, K00)]));
        Assert.ThrowsAny<ArgumentException>(() => PersonalDataSharedCipher.Seal(ReasonPath, "x", [new SharedKeyHolder(C, D, K00), new SharedKeyHolder(C, M, K20)]));
        Assert.ThrowsAny<ArgumentException>(() => PersonalDataSharedCipher.Seal(ReasonPath, "x", [new SharedKeyHolder(C, D, K00), new SharedKeyHolder(V, M, K20), new SharedKeyHolder(C, D, K00)]));
    }

    // --- Invariants ---------------------------------------------------------------------------------------------------

    private static readonly string[] SubjectKinds = ["contact", "customer", "resource", "vendor"];

    /// <summary>A person with a random key of a random kind.</summary>
    private static readonly Gen<SharedKeyHolder> Holder = Gen.Select(
        Gen.Int[0, SubjectKinds.Length - 1],
        Gen.Int[1, int.MaxValue],
        Gen.Bool,
        Gen.Byte.Array[PersonalDataKey.Size],
        (kind, id, master, key) => new SharedKeyHolder(
            new PersonalDataSubject(SubjectKinds[kind], new Guid($"00000000-0000-4000-8000-{id:x12}")),
            master ? M : D,
            key));

    /// <summary>Between <paramref name="min"/> and <paramref name="max"/> distinct people.</summary>
    private static Gen<SharedKeyHolder[]> People(int min, int max) =>
        Holder.Array[min, max].Where(p => p.Select(h => h.Subject).Distinct().Count() == p.Length);

    private static readonly Gen<string> Path = Gen.OneOf(Gen.Const(ReasonPath), Gen.Int[0, 19].Select(i => $"provenance.sources[{i}].label"));

    [Fact]
    public void PSK_P1_any_text_for_2_to_40_people_opens_to_itself_only_with_every_key_and_has_the_length_of_decision_2() =>
        Gen.Select(Gen.String, People(2, 40), Path, Gen.Int[0, 39], Gen.Byte.Array[PersonalDataKey.Size]).Sample((text, people, path, which, other) =>
        {
            // [PROPERTY] PSK-P1.
            var sealedText = PersonalDataSharedCipher.Seal(path, text, people);

            Assert.True(PersonalDataSharedCipher.TryOpen(path, sealedText, people, out var opened));
            Assert.Equal(text, opened);
            Assert.Equal(people.Select(p => p.Kind), PersonalDataSharedCipher.SealedWith(sealedText));
            Assert.Null(PersonalDataCipher.SealedWith(sealedText));
            Assert.Equal(ExpectedLength(people.Length, Encoding.UTF8.GetByteCount(text)), sealedText.Length);
            if (text.Length >= 6)
            {
                Assert.DoesNotContain(text, sealedText, StringComparison.Ordinal);
            }

            var i = which % people.Length;
            AssertNotOpened(path, sealedText, [.. people.Where((_, j) => j != i)], $"without person {i}");
            if (!other.AsSpan().SequenceEqual(people[i].Key.Span))
            {
                var replaced = people.ToArray();
                replaced[i] = replaced[i] with { Key = other };
                AssertNotOpened(path, sealedText, replaced, $"with person {i}'s key replaced");
            }
        });

    /// <summary>Characters a change may bring in: base64url (the subtle ones), the separators and letters, anything.</summary>
    private static readonly Gen<char> AnyChange = Gen.OneOf(
        Gen.Char["ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_"],
        Gen.Char["dm:p12"],
        Gen.Char);

    [Fact]
    public void PSK_P2_any_single_changed_character_of_a_stored_text_does_not_open_and_never_throws() =>
        Gen.Select(Gen.String, People(2, 6), Gen.Int[0, int.MaxValue], AnyChange).Sample((text, people, at, replacement) =>
        {
            // [PROPERTY] PSK-P2: the prefix, the letters, the separators, the body (its last character's unused bits too)
            // and every share.
            var sealedText = PersonalDataSharedCipher.Seal(ReasonPath, text, people);
            var index = at % sealedText.Length;
            if (sealedText[index] == replacement)
            {
                return;
            }

            var changed = string.Concat(sealedText.AsSpan(0, index), replacement.ToString(), sealedText.AsSpan(index + 1));
            AssertNotOpened(ReasonPath, changed, people, $"character {index} changed to U+{(int)replacement:X4}");
        });
}
