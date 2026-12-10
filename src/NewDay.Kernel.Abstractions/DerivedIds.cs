using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NewDay.Kernel;

/// <summary>
/// Ids the kernel or a module derives instead of a client choosing them (spec docs/specs/kernel-ids-audit.md §1,
/// currencies decision 15): pack steps, fiscal-year periods, seed plans, schedule occurrences. A derived id is a
/// UUID version 8 (RFC 9562 variant) from the first 16 bytes of the SHA-256 of
/// <c>{kind}\n{tenant:D}\n{part 1}\n…\n{part n}</c>, so it names its tenant and no tenant can claim another's id.
/// The gateway refuses version 8 ids from clients (<see cref="KernelErrorCodes.ReservedId"/>).
/// </summary>
public static class DerivedIds
{
    /// <summary>Separates the kind, the tenant and the parts in the hashed text.</summary>
    private const char Separator = '\n';

    /// <summary>UTF-8 that refuses unpaired surrogates instead of replacing them, so two texts never encode alike.</summary>
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The derived id of <paramref name="kind"/> and <paramref name="parts"/> in <paramref name="tenant"/>.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="kind">What the id is for, e.g. <c>setup-pack-step</c>; not empty.</param>
    /// <param name="parts">The values that identify it, in a fixed order.</param>
    /// <exception cref="ArgumentNullException">The kind, the parts or a part is null.</exception>
    /// <exception cref="ArgumentException">The kind is empty, or the kind or a part contains a line feed or is not valid Unicode (an unpaired surrogate).</exception>
    public static Guid For(TenantId tenant, string kind, params string[] parts)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentException.ThrowIfNullOrEmpty(kind);
        if (kind.Contains(Separator, StringComparison.Ordinal))
        {
            throw new ArgumentException("The kind of a derived id may not contain a line feed.", nameof(kind));
        }

        CheckUnicode(kind, nameof(kind));

        var name = new StringBuilder(kind).Append(Separator).Append(tenant.Value.ToString("D", CultureInfo.InvariantCulture));
        foreach (var part in parts)
        {
            ArgumentNullException.ThrowIfNull(part, nameof(parts));
            if (part.Contains(Separator, StringComparison.Ordinal))
            {
                throw new ArgumentException("A part of a derived id may not contain a line feed.", nameof(parts));
            }

            CheckUnicode(part, nameof(parts));

            name.Append(Separator).Append(part);
        }

        Span<byte> bytes = stackalloc byte[16];
        SHA256.HashData(Strict.GetBytes(name.ToString())).AsSpan(0, 16).CopyTo(bytes);
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    private static void CheckUnicode(string text, string parameter)
    {
        try
        {
            _ = Strict.GetByteCount(text);
        }
        catch (EncoderFallbackException e)
        {
            throw new ArgumentException("The text of a derived id must be valid Unicode (no unpaired surrogate).", parameter, e);
        }
    }

    /// <summary>True for a derived (version 8) id, which clients may not submit.</summary>
    /// <param name="id">The id.</param>
    public static bool IsReserved(Guid id) => id.Version == 8;
}
