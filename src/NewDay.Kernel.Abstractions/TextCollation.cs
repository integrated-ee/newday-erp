namespace NewDay.Kernel;

/// <summary>
/// The alphabetical order of a language as list index keys (docs/specs/list-usability-2.md section 7, #327): a named,
/// pure function from a text to a sort key whose code point order (<see cref="ListIndexOrder"/>, PostgreSQL
/// <c>COLLATE "C"</c>) is the language's order, case ignored. Computed when an index entry is written, never from the
/// machine's culture or ICU, so the same text gives the same key on every runtime. A key never holds NUL or
/// <see cref="ListKeys.Separator"/>. The core knows no language: it ships <see cref="Invariant"/> only; localization
/// packs supply the others through <see cref="TextCollations.Company"/>.
/// </summary>
public abstract class TextCollation
{
    /// <summary>Creates a collation at version 1.</summary>
    /// <param name="name">Its stable name: a language tag, or <c>invariant</c>.</param>
    protected TextCollation(string name)
        : this(name, 1)
    {
    }

    /// <summary>Creates a collation.</summary>
    /// <param name="name">Its stable name: a language tag, or <c>invariant</c>.</param>
    /// <param name="version">
    /// Its version: raise it whenever <see cref="SortKey"/> gives any text another key, so the list indexes keyed by it
    /// are rebuilt (<see cref="ITextCollationSource"/>).
    /// </param>
    protected TextCollation(string name, int version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        Name = name;
        Version = version;
    }

    /// <summary>The collation's stable name.</summary>
    public string Name { get; }

    /// <summary>The collation's version (1 or more): a change of any key raises it.</summary>
    public int Version { get; }

    /// <summary>
    /// Today's order (upper-cased invariant, ordinal): the key is exactly <see cref="ListKeys.Text(string?)"/>, so a company
    /// whose language has no collation sees no change. Named <c>invariant</c>.
    /// </summary>
    public static TextCollation Invariant { get; } = new InvariantCollation();

    /// <summary>The text's sort key: its code point order is the language's order, case ignored. Pure.</summary>
    /// <param name="text">The text; null or empty gives the empty key.</param>
    public abstract string SortKey(string? text);

    /// <inheritdoc />
    public override string ToString() => Name;

    /// <summary>Today's key: <see cref="ListKeys.Text(string?)"/>.</summary>
    private sealed class InvariantCollation() : TextCollation("invariant")
    {
        public override string SortKey(string? text) => ListKeys.Text(text);
    }
}

/// <summary>Asks for the collation of a company's lists (slot <see cref="TextCollations.Company"/>).</summary>
/// <param name="Company">The company.</param>
public sealed record CompanyCollationRequest(CompanyId Company);

/// <summary>
/// A provider of <see cref="TextCollations.Company"/> that names every collation it may answer. The kernel records the
/// names and versions with each list index keyed by the company collation, so when an installed provider, or a collation
/// version, changes, those indexes are rebuilt and written keys never disagree with a replay. A provider that does not
/// implement it is known only by its module and type: changing what it answers without changing its type is not seen.
/// </summary>
public interface ITextCollationSource
{
    /// <summary>The collations the provider may answer.</summary>
    IReadOnlyList<TextCollation> Collations { get; }
}

/// <summary>The collation of a company's lists (docs/specs/list-usability-2.md section 7).</summary>
public static class TextCollations
{
    /// <summary>
    /// The company's collation: chained, starting from <see cref="TextCollation.Invariant"/>; the localization pack of
    /// the company's country answers for its companies, and any later provider may refine it. The core decides no order.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A provider and the collation it answers must be pure and in-process: the kernel computes keys with them when it
    /// writes list index entries, outside any command's handler, so a WebAssembly plugin cannot provide a collation.
    /// </para>
    /// <para>
    /// A provider may read only data that never changes for a company once it exists (its country): the collation's reads
    /// are not part of a command's recorded reads or locks, and the kernel remembers a company's answer for the life of
    /// the process. A key must hold no NUL and no <see cref="ListKeys.Separator"/>; the kernel refuses a state whose
    /// collated key would.
    /// </para>
    /// <para>
    /// Implement <see cref="ITextCollationSource"/> so a new collation version rebuilds the indexes keyed by it.
    /// </para>
    /// </remarks>
    public static readonly ProviderSlot<CompanyCollationRequest, TextCollation> Company =
        ProviderSlot.Chained<CompanyCollationRequest, TextCollation>("company.collation", _ => TextCollation.Invariant);
}
