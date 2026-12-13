using NewDay.Kernel;

namespace NewDay.Localization.EE;

/// <summary>
/// The Estonian alphabetical order (docs/specs/list-usability-2.md section 7, LV90, #327; CLDR <c>et</c> at primary
/// strength): A … S Š Z Ž T U V W Õ Ä Ö Ü X Y, case ignored, other marked letters as their base letter. The Estonian
/// pack answers <see cref="TextCollations.Company"/> with it for Estonian companies.
/// </summary>
public sealed class EstonianCollation : TextCollation
{
    private EstonianCollation()
        : base("et")
    {
    }

    /// <summary>The one instance.</summary>
    public static EstonianCollation Instance { get; } = new();

    /// <inheritdoc />
    public override string SortKey(string? text) => throw new NotImplementedException("#327: EstonianCollation.SortKey");
}
