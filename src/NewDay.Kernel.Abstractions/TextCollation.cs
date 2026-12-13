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
    /// <summary>Creates a collation.</summary>
    /// <param name="name">Its stable name: a language tag, or <c>invariant</c>.</param>
    protected TextCollation(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>The collation's stable name.</summary>
    public string Name { get; }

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

/// <summary>The collation of a company's lists (docs/specs/list-usability-2.md section 7).</summary>
public static class TextCollations
{
    /// <summary>
    /// The company's collation: chained, starting from <see cref="TextCollation.Invariant"/>; the localization pack of
    /// the company's country answers for its companies, and any later provider may refine it. The core decides no order.
    /// </summary>
    public static readonly ProviderSlot<CompanyCollationRequest, TextCollation> Company =
        ProviderSlot.Chained<CompanyCollationRequest, TextCollation>("company.collation", _ => TextCollation.Invariant);
}
