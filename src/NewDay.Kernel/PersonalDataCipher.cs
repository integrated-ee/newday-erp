using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace NewDay.Kernel;

/// <summary>
/// Seals and opens one personal-data text (spec personal-data decision 3, ADR 0024): AES-256-GCM-SIV (RFC 8452),
/// deterministic, 96-bit all-zero nonce. Associated data: the UTF-8 text <c>{kind}:{id}/{memberPath}</c>, so a value
/// sealed for one subject or one member never opens as another. The plaintext's UTF-8 bytes are padded to a multiple of
/// 16 bytes (one 0x80 byte, then zeros: ISO/IEC 7816-4), so only a 16-byte length bucket shows. Sealed form:
/// <c>pd1:</c>, the key kind (<c>m</c> master, <c>d</c> document), <c>:</c>, then the ciphertext and 16-byte tag in
/// unpadded base64url. The same key, subject, path and text always give the same sealed text.
/// </summary>
public static class PersonalDataCipher
{
    /// <summary>The prefix of every sealed text: <c>pd1:</c> (format version 1).</summary>
    public const string Prefix = "pd1:";

    private const int Block = 16;
    private const int TagBytes = 16;
    private const int NonceBytes = 12;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Seals <paramref name="plaintext"/>.</summary>
    /// <param name="key">The subject's key of <paramref name="kind"/>; <see cref="PersonalDataKey.Size"/> bytes.</param>
    /// <param name="kind">Which of the subject's keys (written into the sealed form).</param>
    /// <param name="subject">The subject, bound as associated data.</param>
    /// <param name="memberPath">The member's camel-case JSON path within its stored type, e.g. <c>billing.address</c>; bound as associated data.</param>
    /// <param name="plaintext">The text; may be empty.</param>
    /// <exception cref="ArgumentException">The key is not 32 bytes.</exception>
    public static string Seal(ReadOnlySpan<byte> key, PersonalDataKeyKind kind, PersonalDataSubject subject, string memberPath, string plaintext)
    {
        if (key.Length != PersonalDataKey.Size)
        {
            throw new ArgumentException($"A personal data key has {PersonalDataKey.Size} bytes.", nameof(key));
        }

        ArgumentNullException.ThrowIfNull(memberPath);
        ArgumentNullException.ThrowIfNull(plaintext);

        var text = Utf8.GetBytes(plaintext);
        var padded = new byte[((text.Length / Block) + 1) * Block];
        text.CopyTo(padded, 0);
        padded[text.Length] = 0x80;

        var cipher = Cipher(key, forEncryption: true, subject, memberPath);
        var output = new byte[cipher.GetOutputSize(padded.Length)];
        var written = cipher.ProcessBytes(padded, 0, padded.Length, output, 0);
        written += cipher.DoFinal(output, written);
        return Prefix + KindLetter(kind) + ":" + Base64Url.EncodeToString(output.AsSpan(0, written));
    }

    /// <summary>Opens a sealed text; false when it is not sealed, or was sealed with another key, subject or path, or changed.</summary>
    /// <param name="key">The key.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="memberPath">The member path.</param>
    /// <param name="sealedText">The sealed text.</param>
    /// <param name="plaintext">The text when opened.</param>
    public static bool TryOpen(ReadOnlySpan<byte> key, PersonalDataSubject subject, string memberPath, string sealedText, [NotNullWhen(true)] out string? plaintext)
    {
        plaintext = null;
        if (key.Length != PersonalDataKey.Size || !TryBody(sealedText, out _, out var body))
        {
            return false;
        }

        try
        {
            var cipher = Cipher(key, forEncryption: false, subject, memberPath);
            var output = new byte[cipher.GetOutputSize(body.Length) + Block];
            var written = cipher.ProcessBytes(body, 0, body.Length, output, 0);
            written += cipher.DoFinal(output, written);
            var end = written - 1;
            while (end >= 0 && output[end] == 0)
            {
                end--;
            }

            if (end < 0 || output[end] != 0x80)
            {
                return false;
            }

            plaintext = Utf8.GetString(output, 0, end);
            return true;
        }
        catch (InvalidCipherTextException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The key kind a sealed text names, or null when <paramref name="value"/> does not have the sealed form.</summary>
    /// <param name="value">Any text.</param>
    public static PersonalDataKeyKind? SealedWith(string? value) =>
        TryBody(value, out var kind, out _) ? kind : null;

    private static bool TryBody([NotNullWhen(true)] string? value, out PersonalDataKeyKind kind, [NotNullWhen(true)] out byte[]? body)
    {
        kind = default;
        body = null;
        if (value is null || value.Length <= Prefix.Length + 2 || !value.StartsWith(Prefix, StringComparison.Ordinal) || value[Prefix.Length + 1] != ':')
        {
            return false;
        }

        switch (value[Prefix.Length])
        {
            case 'm':
                kind = PersonalDataKeyKind.Master;
                break;
            case 'd':
                kind = PersonalDataKeyKind.Document;
                break;
            default:
                return false;
        }

        var encoded = value.AsSpan(Prefix.Length + 2);
        if (!Base64Url.IsValid(encoded, out var length) || length < Block + TagBytes || (length - TagBytes) % Block != 0)
        {
            return false;
        }

        var bytes = new byte[length];
        if (Base64Url.DecodeFromChars(encoded, bytes, out _, out var decoded) != System.Buffers.OperationStatus.Done || decoded != length)
        {
            return false;
        }

        body = bytes;
        return true;
    }

    private static GcmSivBlockCipher Cipher(ReadOnlySpan<byte> key, bool forEncryption, PersonalDataSubject subject, string memberPath)
    {
        var cipher = new GcmSivBlockCipher(new AesEngine());
        var associated = Utf8.GetBytes($"{subject}/{memberPath}");
        cipher.Init(forEncryption, new AeadParameters(new KeyParameter(key.ToArray()), TagBytes * 8, new byte[NonceBytes], associated));
        return cipher;
    }

    private static char KindLetter(PersonalDataKeyKind kind) => kind switch
    {
        PersonalDataKeyKind.Master => 'm',
        PersonalDataKeyKind.Document => 'd',
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown key kind."),
    };
}
