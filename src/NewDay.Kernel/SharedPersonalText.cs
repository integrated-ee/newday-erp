namespace NewDay.Kernel;

// stub for tests (#811): the types of docs/specs/provenance-shared-key.md "Public surface", so the tests compile.

/// <summary>One person a provenance text concerns.</summary>
/// <param name="Subject">The person.</param>
/// <param name="Key">The key kind the text is sealed with for them; null for a mere candidate (an audit record's read), so a list with keys is exact.</param>
public readonly record struct PersonalTextHolder(PersonalDataSubject Subject, PersonalDataKeyKind? Key);

/// <summary>One provenance text with everybody it concerns, in sealing order.</summary>
/// <param name="Path">The member path bound as associated data, e.g. <c>provenance.reason</c>.</param>
/// <param name="Value">The text as given or as stored.</param>
/// <param name="People">Everybody it concerns, in sealing order.</param>
public sealed record SharedPersonalText(string Path, string Value, IReadOnlyList<PersonalTextHolder> People);
