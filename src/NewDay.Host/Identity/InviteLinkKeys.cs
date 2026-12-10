using System.Security.Cryptography;
using System.Text;

namespace NewDay.Host.Identity;

/// <summary>
/// Invite link keys (#264, spec <c>docs/specs/platform-hooks-invites.md</c> section 2): made by the server from a
/// CSPRNG, shown once, stored only as a hash, compared in constant time. Every link-key comparison in the identity
/// code goes through <see cref="Matches"/>.
/// </summary>
public static class InviteLinkKeys
{
    /// <summary>Random bytes in a key: 256 bits.</summary>
    public const int KeyBytes = 32;

    /// <summary>Characters in a key (and in its hash): base64url without padding of 32 bytes.</summary>
    public const int KeyLength = 43;

    /// <summary>A new key: <see cref="KeyBytes"/> bytes from <c>RandomNumberGenerator</c>, base64url without padding.</summary>
    public static string NewKey() => Base64Url(RandomNumberGenerator.GetBytes(KeyBytes));

    /// <summary>The key's hash: base64url without padding of SHA-256 over the key's UTF-8 bytes.</summary>
    /// <param name="key">The key.</param>
    public static string Hash(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    /// <summary>True when <paramref name="key"/> is exactly <see cref="KeyLength"/> characters of <c>[A-Za-z0-9_-]</c>.</summary>
    /// <param name="key">The key, or null.</param>
    public static bool IsWellFormedKey(string? key) => IsBase64Url43(key);

    /// <summary>True when <paramref name="hash"/> has the shape of <see cref="Hash"/>'s output.</summary>
    /// <param name="hash">The hash, or null.</param>
    public static bool IsWellFormedHash(string? hash) => IsBase64Url43(hash);

    /// <summary>
    /// True only when both are given and <see cref="Hash"/> of <paramref name="key"/> equals <paramref name="hash"/>,
    /// compared with <c>CryptographicOperations.FixedTimeEquals</c>.
    /// </summary>
    /// <param name="hash">The stored hash, or null.</param>
    /// <param name="key">The presented key, or null.</param>
    public static bool Matches(string? hash, string? key)
    {
        if (string.IsNullOrEmpty(hash) || string.IsNullOrEmpty(key))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Hash(key)), Encoding.UTF8.GetBytes(hash));
    }

    private static bool IsBase64Url43(string? text) =>
        text is { Length: KeyLength } && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
