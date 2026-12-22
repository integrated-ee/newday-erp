using System.Diagnostics.CodeAnalysis;

namespace NewDay.Kernel;

// stub for tests (#811): the public surface of docs/specs/provenance-shared-key.md, so the tests compile and fail; the
// implementation replaces every body.

/// <summary>One person a text of several people is sealed for: who, with which of their keys, and that key's material.</summary>
/// <param name="Subject">The person.</param>
/// <param name="Kind">Which of their keys seals their share.</param>
/// <param name="Key">The key's 32 bytes.</param>
public sealed record SharedKeyHolder(PersonalDataSubject Subject, PersonalDataKeyKind Kind, ReadOnlyMemory<byte> Key);

/// <summary>
/// A text of two or more people, sealed once under a random key of its own that is split into one share per person
/// (spec docs/specs/provenance-shared-key.md decisions 2, 4 and 5): <c>pd2:{kinds}:{body}:{shares}</c>.
/// </summary>
public static class PersonalDataSharedCipher
{
    /// <summary>The prefix of the form.</summary>
    public const string Prefix = "pd2:";

    /// <summary>Seals a text for two or more people, with fresh random shares.</summary>
    /// <param name="memberPath">The member path bound as associated data.</param>
    /// <param name="plaintext">The text.</param>
    /// <param name="people">The people, in sealing order.</param>
    /// <exception cref="ArgumentException">Fewer than two people, or one person twice.</exception>
    public static string Seal(string memberPath, string plaintext, IReadOnlyList<SharedKeyHolder> people) =>
        throw new NotImplementedException("stub for tests (#811)");

    /// <summary>Seals with the given shares, one per person in order: for the pinned vectors only.</summary>
    /// <param name="memberPath">The member path bound as associated data.</param>
    /// <param name="plaintext">The text.</param>
    /// <param name="people">The people, in sealing order.</param>
    /// <param name="shares">One 32-byte share per person, in the same order.</param>
    internal static string Seal(string memberPath, string plaintext, IReadOnlyList<SharedKeyHolder> people, IReadOnlyList<ReadOnlyMemory<byte>> shares) =>
        throw new NotImplementedException("stub for tests (#811)");

    /// <summary>Each person's key kind of a value in this form, in sealing order; null when the value does not have the form.</summary>
    /// <param name="value">The value.</param>
    public static IReadOnlyList<PersonalDataKeyKind>? SealedWith(string? value) =>
        throw new NotImplementedException("stub for tests (#811)");

    /// <summary>Opens a text with its exact list of people; false, never an exception, when it does not open.</summary>
    /// <param name="memberPath">The member path bound as associated data.</param>
    /// <param name="sealedText">The stored text.</param>
    /// <param name="people">The people, in sealing order.</param>
    /// <param name="plaintext">The text when opened.</param>
    public static bool TryOpen(string memberPath, string sealedText, IReadOnlyList<SharedKeyHolder> people, [NotNullWhen(true)] out string? plaintext) =>
        throw new NotImplementedException("stub for tests (#811)");
}
