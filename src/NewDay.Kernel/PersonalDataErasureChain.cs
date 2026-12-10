using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NewDay.Kernel;

/// <summary>
/// The hash chain of the erasure log (spec personal-data decision 7), shared by every <see cref="IPersonalDataErasureLog"/>
/// implementation: the header hash, the hash of one entry and the check of a whole chain.
/// </summary>
public static class PersonalDataErasureChain
{
    /// <summary>The header's hash: lowercase hex SHA-256 of <c>newday-erasure-log/v1/{tenant}</c>.</summary>
    /// <param name="tenant">The tenant.</param>
    public static string HeaderHash(TenantId tenant) => Sha256Hex($"newday-erasure-log/v1/{tenant}");

    /// <summary>The text form of a key kind in the log: <c>master</c> or <c>document</c>.</summary>
    /// <param name="key">The key kind.</param>
    public static string KeyText(PersonalDataKeyKind key) => key switch
    {
        PersonalDataKeyKind.Master => "master",
        PersonalDataKeyKind.Document => "document",
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown key kind."),
    };

    /// <summary>Parses <see cref="KeyText"/>.</summary>
    /// <param name="text">The text.</param>
    public static PersonalDataKeyKind? ParseKey(string? text) => text switch
    {
        "master" => PersonalDataKeyKind.Master,
        "document" => PersonalDataKeyKind.Document,
        _ => null,
    };

    /// <summary>The hash of entry <paramref name="sequence"/> following <paramref name="previousHash"/>.</summary>
    /// <param name="previousHash">The previous entry's hash, or the header's.</param>
    /// <param name="sequence">The entry's position, from 1.</param>
    /// <param name="erasure">The erasure.</param>
    public static string EntryHash(string previousHash, long sequence, PersonalDataErasure erasure)
    {
        ArgumentNullException.ThrowIfNull(erasure);
        var at = erasure.ErasedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
        return Sha256Hex(
            previousHash + "\n" +
            string.Create(CultureInfo.InvariantCulture, $"{sequence}|{erasure.Tenant}|{erasure.Subject}|{KeyText(erasure.Key)}|{erasure.CommandId:D}|{at}"));
    }

    /// <summary>The next entry after <paramref name="head"/>.</summary>
    /// <param name="head">The log's head.</param>
    /// <param name="erasure">The erasure to append.</param>
    public static PersonalDataErasureLogEntry Next(PersonalDataErasureLogHead head, PersonalDataErasure erasure)
    {
        ArgumentNullException.ThrowIfNull(head);
        var sequence = head.Count + 1;
        return new PersonalDataErasureLogEntry(sequence, erasure, head.Hash, EntryHash(head.Hash, sequence, erasure));
    }

    /// <summary>Checks a tenant's chain and returns its head.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="entries">The entries, oldest first.</param>
    /// <exception cref="PersonalDataErasureLogException">An entry is out of sequence, names another tenant, or its hash does not follow.</exception>
    public static PersonalDataErasureLogHead Verify(TenantId tenant, IReadOnlyList<PersonalDataErasureLogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var hash = HeaderHash(tenant);
        var seen = new HashSet<(PersonalDataSubject, PersonalDataKeyKind)>();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Sequence != i + 1 || entry.Erasure.Tenant != tenant || entry.PreviousHash != hash ||
                entry.Hash != EntryHash(hash, entry.Sequence, entry.Erasure) || !seen.Add((entry.Erasure.Subject, entry.Erasure.Key)))
            {
                throw new PersonalDataErasureLogException(
                    $"The erasure log of tenant {tenant} is broken at entry {i + 1}: restore it from its own backup.");
            }

            hash = entry.Hash;
        }

        return new PersonalDataErasureLogHead(tenant, entries.Count, hash);
    }

    private static string Sha256Hex(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
