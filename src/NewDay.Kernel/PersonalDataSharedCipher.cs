using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace NewDay.Kernel;

/// <summary>One person a text of several people is sealed for: who, with which of their keys, and that key's material.</summary>
/// <param name="Subject">The person.</param>
/// <param name="Kind">Which of their keys seals their share.</param>
/// <param name="Key">The key's 32 bytes.</param>
public sealed record SharedKeyHolder(PersonalDataSubject Subject, PersonalDataKeyKind Kind, ReadOnlyMemory<byte> Key);

/// <summary>
/// A text of two or more people, sealed once under a random key of its own that is split into one share per person
/// (spec docs/specs/provenance-shared-key.md decisions 2, 4 and 5): <c>pd2:{kinds}:{body}:{shares}</c>.
/// <list type="bullet">
/// <item><c>{kinds}</c>: one letter per person in sealing order, <c>m</c> (master key) or <c>d</c> (document key).</item>
/// <item><c>{body}</c>: unpadded base64url of the text sealed with the text's key, AES-256-GCM-SIV (RFC 8452) with the
/// all-zero nonce, the UTF-8 text padded to 16-byte buckets as in <see cref="PersonalDataCipher"/>, then the tag.
/// Associated data: <c>pd2/{path}</c>, then for each person a line feed and <c>{person}/{m|d}</c>.</item>
/// <item><c>{shares}</c>: per person, 64 base64url characters: the 32-byte share sealed with that person's key (same
/// cipher and nonce, not padded), then the tag. Associated data of share <c>i</c> of <c>n</c> (from 1):
/// <c>{person}/{path}/pd2-share/{i}/{n}</c>.</item>
/// </list>
/// The text's key is the XOR of the shares, so every share is needed to open it. Only the canonical base64url (no padding,
/// the url alphabet, unused bits zero) has the form. The key, the shares and the padded text are cleared from the buffers
/// this class allocates once it is done with them.
/// </summary>
public static class PersonalDataSharedCipher
{
    /// <summary>The prefix of the form.</summary>
    public const string Prefix = "pd2:";

    private const int KeyBytes = PersonalDataKey.Size;
    private const int Block = 16;
    private const int TagBytes = 16;
    private const int NonceBytes = 12;
    private const int SealedShareBytes = KeyBytes + TagBytes;
    private const int ShareChars = 64;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Seals a text for two or more people, with fresh random shares.</summary>
    /// <param name="memberPath">The member path bound as associated data.</param>
    /// <param name="plaintext">The text.</param>
    /// <param name="people">The people, in sealing order.</param>
    /// <exception cref="ArgumentException">Fewer than two people, or one person twice.</exception>
    public static string Seal(string memberPath, string plaintext, IReadOnlyList<SharedKeyHolder> people)
    {
        Check(memberPath, plaintext, people);
        var drawn = new byte[people.Count][];
        try
        {
            var shares = new ReadOnlyMemory<byte>[people.Count];
            for (var i = 0; i < drawn.Length; i++)
            {
                drawn[i] = RandomNumberGenerator.GetBytes(KeyBytes);
                shares[i] = drawn[i];
            }

            return Compose(memberPath, plaintext, people, shares);
        }
        finally
        {
            foreach (var share in drawn)
            {
                if (share is not null)
                {
                    CryptographicOperations.ZeroMemory(share);
                }
            }
        }
    }

    /// <summary>Seals with the given shares, one per person in order: for the pinned vectors only.</summary>
    /// <param name="memberPath">The member path bound as associated data.</param>
    /// <param name="plaintext">The text.</param>
    /// <param name="people">The people, in sealing order.</param>
    /// <param name="shares">One 32-byte share per person, in the same order.</param>
    /// <exception cref="ArgumentException">Fewer than two people, one person twice, or not one 32-byte share per person.</exception>
    internal static string Seal(string memberPath, string plaintext, IReadOnlyList<SharedKeyHolder> people, IReadOnlyList<ReadOnlyMemory<byte>> shares)
    {
        Check(memberPath, plaintext, people);
        ArgumentNullException.ThrowIfNull(shares);
        if (shares.Count != people.Count || shares.Any(s => s.Length != KeyBytes))
        {
            throw new ArgumentException($"One share of {KeyBytes} bytes per person.", nameof(shares));
        }

        return Compose(memberPath, plaintext, people, shares);
    }

    /// <summary>Each person's key kind of a value in this form, in sealing order; null when the value does not have the form.</summary>
    /// <param name="value">The value.</param>
    public static IReadOnlyList<PersonalDataKeyKind>? SealedWith(string? value) =>
        TryParse(value, out var kinds, out _, out _) ? kinds : null;

    /// <summary>Opens a text with its exact list of people; false, never an exception, when it does not open.</summary>
    /// <param name="memberPath">The member path bound as associated data.</param>
    /// <param name="sealedText">The stored text.</param>
    /// <param name="people">The people, in sealing order.</param>
    /// <param name="plaintext">The text when opened.</param>
    public static bool TryOpen(string memberPath, string sealedText, IReadOnlyList<SharedKeyHolder> people, [NotNullWhen(true)] out string? plaintext)
    {
        plaintext = null;
        if (memberPath is null || people is null || !TryParse(sealedText, out var kinds, out var body, out var shares) || kinds.Length != people.Count)
        {
            return false;
        }

        for (var i = 0; i < people.Count; i++)
        {
            if (people[i] is not { } person || person.Kind != kinds[i] || person.Key.Length != KeyBytes)
            {
                return false;
            }
        }

        var key = new byte[KeyBytes];
        byte[]? padded = null;
        try
        {
            for (var i = 0; i < people.Count; i++)
            {
                var share = Process(people[i].Key.Span, forEncryption: false, ShareAssociated(people[i].Subject, memberPath, i + 1, people.Count), shares[i]);
                try
                {
                    if (share.Length != KeyBytes)
                    {
                        return false;
                    }

                    Xor(key, share);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(share);
                }
            }

            padded = Process(key, forEncryption: false, BodyAssociated(memberPath, people), body);
            var end = padded.Length - 1;
            while (end >= 0 && padded[end] == 0)
            {
                end--;
            }

            if (end < 0 || padded[end] != 0x80 || padded.Length - end > Block)
            {
                return false;
            }

            plaintext = Utf8.GetString(padded, 0, end);
            return true;
        }
        catch (CryptoException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if (padded is not null)
            {
                CryptographicOperations.ZeroMemory(padded);
            }
        }
    }

    /// <summary>
    /// The people a text in this form is sealed for, found among <paramref name="candidates"/> (an audit record's reads, in
    /// sealing order, some of whom it was not sealed for; spec decision 6): share <c>i</c> is tried with each candidate
    /// after the one that opened share <c>i - 1</c>, with that candidate's key of the share's kind, so each candidate is
    /// tried about once. Null when a share opens with none of them (its person erased, lost or not among them), or when
    /// the value does not have the form. The body is not opened: <see cref="TryOpen"/> does that with the list found.
    /// </summary>
    /// <param name="memberPath">The member path bound as associated data.</param>
    /// <param name="sealedText">The stored text.</param>
    /// <param name="candidates">The candidates, in sealing order.</param>
    /// <param name="key">A candidate's key of a kind, or null when there is none.</param>
    internal static IReadOnlyList<SharedKeyHolder>? Find(
        string memberPath,
        string? sealedText,
        IReadOnlyList<PersonalDataSubject> candidates,
        Func<PersonalDataSubject, PersonalDataKeyKind, ReadOnlyMemory<byte>?> key)
    {
        ArgumentNullException.ThrowIfNull(memberPath);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(key);
        if (!TryParse(sealedText, out var kinds, out _, out var shares))
        {
            return null;
        }

        var found = new SharedKeyHolder[kinds.Length];
        var next = 0;
        for (var i = 0; i < kinds.Length; i++)
        {
            while (found[i] is null && next < candidates.Count)
            {
                var candidate = candidates[next++];
                if (key(candidate, kinds[i]) is { Length: KeyBytes } material && ShareOpens(material.Span, candidate, memberPath, i + 1, kinds.Length, shares[i]))
                {
                    found[i] = new SharedKeyHolder(candidate, kinds[i], material);
                }
            }

            if (found[i] is null)
            {
                return null;
            }
        }

        return found;
    }

    /// <summary>True when the sealed share opens with the person's key: it was sealed for that person at that place.</summary>
    private static bool ShareOpens(ReadOnlySpan<byte> key, PersonalDataSubject person, string memberPath, int index, int count, byte[] sealedShare)
    {
        try
        {
            var share = Process(key, forEncryption: false, ShareAssociated(person, memberPath, index, count), sealedShare);
            CryptographicOperations.ZeroMemory(share);
            return share.Length == KeyBytes;
        }
        catch (CryptoException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The shared core of both seals: the text's key is the XOR of <paramref name="shares"/>.</summary>
    private static string Compose(string memberPath, string plaintext, IReadOnlyList<SharedKeyHolder> people, IReadOnlyList<ReadOnlyMemory<byte>> shares)
    {
        var key = new byte[KeyBytes];
        var text = Utf8.GetBytes(plaintext);
        var padded = new byte[((text.Length / Block) + 1) * Block];
        try
        {
            foreach (var share in shares)
            {
                Xor(key, share.Span);
            }

            text.CopyTo(padded, 0);
            padded[text.Length] = 0x80;
            var body = Base64Url.EncodeToString(Process(key, forEncryption: true, BodyAssociated(memberPath, people), padded));
            var form = new StringBuilder(Prefix.Length + people.Count + 2 + body.Length + (ShareChars * people.Count));
            form.Append(Prefix);
            foreach (var person in people)
            {
                form.Append(KindLetter(person.Kind));
            }

            form.Append(':').Append(body).Append(':');
            for (var i = 0; i < people.Count; i++)
            {
                form.Append(Base64Url.EncodeToString(Process(people[i].Key.Span, forEncryption: true, ShareAssociated(people[i].Subject, memberPath, i + 1, people.Count), shares[i].Span)));
            }

            return form.ToString();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(text);
            CryptographicOperations.ZeroMemory(padded);
        }
    }

    private static void Check(string memberPath, string plaintext, IReadOnlyList<SharedKeyHolder> people)
    {
        ArgumentNullException.ThrowIfNull(memberPath);
        ArgumentNullException.ThrowIfNull(plaintext);
        ArgumentNullException.ThrowIfNull(people);
        if (people.Count < 2)
        {
            throw new ArgumentException("A text of one person is sealed in the pd1: form; this form holds two or more.", nameof(people));
        }

        var seen = new HashSet<PersonalDataSubject>();
        foreach (var person in people)
        {
            ArgumentNullException.ThrowIfNull(person, nameof(people));
            if (!seen.Add(person.Subject))
            {
                throw new ArgumentException($"{person.Subject} is named twice; each person holds one share.", nameof(people));
            }

            if (person.Key.Length != KeyBytes)
            {
                throw new ArgumentException($"A personal data key has {KeyBytes} bytes.", nameof(people));
            }

            _ = KindLetter(person.Kind);
        }
    }

    /// <summary>Parses the canonical form: the letters, the body (whole blocks and the tag) and one sealed share per letter.</summary>
    private static bool TryParse(
        [NotNullWhen(true)] string? value,
        [NotNullWhen(true)] out PersonalDataKeyKind[]? kinds,
        [NotNullWhen(true)] out byte[]? body,
        [NotNullWhen(true)] out byte[][]? shares)
    {
        kinds = null;
        body = null;
        shares = null;
        if (value is null || !value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = value.AsSpan(Prefix.Length);
        var first = rest.IndexOf(':');
        if (first < 2)
        {
            return false;
        }

        var letters = rest[..first];
        rest = rest[(first + 1)..];
        var second = rest.IndexOf(':');
        if (second < 0)
        {
            return false;
        }

        var encodedBody = rest[..second];
        var encodedShares = rest[(second + 1)..];
        if (encodedShares.Length != ShareChars * letters.Length)
        {
            return false;
        }

        var parsedKinds = new PersonalDataKeyKind[letters.Length];
        for (var i = 0; i < letters.Length; i++)
        {
            switch (letters[i])
            {
                case 'm':
                    parsedKinds[i] = PersonalDataKeyKind.Master;
                    break;
                case 'd':
                    parsedKinds[i] = PersonalDataKeyKind.Document;
                    break;
                default:
                    return false;
            }
        }

        if (!TryDecode(encodedBody, out var parsedBody) || parsedBody.Length < Block + TagBytes || parsedBody.Length % Block != 0)
        {
            return false;
        }

        var parsedShares = new byte[letters.Length][];
        for (var i = 0; i < parsedShares.Length; i++)
        {
            if (!TryDecode(encodedShares.Slice(i * ShareChars, ShareChars), out var share) || share.Length != SealedShareBytes)
            {
                return false;
            }

            parsedShares[i] = share;
        }

        kinds = parsedKinds;
        body = parsedBody;
        shares = parsedShares;
        return true;
    }

    /// <summary>Decodes canonical unpadded base64url only: the url alphabet, no padding, the unused bits zero.</summary>
    private static bool TryDecode(ReadOnlySpan<char> encoded, [NotNullWhen(true)] out byte[]? bytes)
    {
        bytes = null;
        if (encoded.IsEmpty || encoded.Length % 4 == 1)
        {
            return false;
        }

        foreach (var c in encoded)
        {
            if (c is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_'))
            {
                return false;
            }
        }

        byte[] decoded;
        try
        {
            decoded = Base64Url.DecodeFromChars(encoded);
        }
        catch (FormatException)
        {
            return false;
        }

        if (!encoded.SequenceEqual(Base64Url.EncodeToString(decoded)))
        {
            return false;
        }

        bytes = decoded;
        return true;
    }

    private static byte[] Process(ReadOnlySpan<byte> key, bool forEncryption, byte[] associated, ReadOnlySpan<byte> input)
    {
        var cipher = new GcmSivBlockCipher(new AesEngine());
        cipher.Init(forEncryption, new AeadParameters(new KeyParameter(key), TagBytes * 8, new byte[NonceBytes], associated));
        var output = new byte[cipher.GetOutputSize(input.Length) + Block];
        try
        {
            var written = cipher.ProcessBytes(input, output);
            written += cipher.DoFinal(output.AsSpan(written));
            return output[..written];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(output);
        }
    }

    private static byte[] BodyAssociated(string memberPath, IReadOnlyList<SharedKeyHolder> people)
    {
        var associated = new StringBuilder("pd2/").Append(memberPath);
        foreach (var person in people)
        {
            associated.Append('\n').Append(person.Subject.ToString()).Append('/').Append(KindLetter(person.Kind));
        }

        return Utf8.GetBytes(associated.ToString());
    }

    private static byte[] ShareAssociated(PersonalDataSubject person, string memberPath, int index, int count) =>
        Utf8.GetBytes($"{person}/{memberPath}/pd2-share/{index}/{count}");

    private static void Xor(Span<byte> into, ReadOnlySpan<byte> share)
    {
        for (var i = 0; i < into.Length; i++)
        {
            into[i] ^= share[i];
        }
    }

    private static char KindLetter(PersonalDataKeyKind kind) => kind switch
    {
        PersonalDataKeyKind.Master => 'm',
        PersonalDataKeyKind.Document => 'd',
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown key kind."),
    };
}
