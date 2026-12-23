using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The synchronous row <c>finance.applied-packs/{company}</c>: the codes of every setup pack a person applied, so
/// <c>company.set-country</c> finds them with one read, also packs that are no longer installed (spec parties section 9).
/// </summary>
/// <param name="Packs">The pack codes, in ordinal order.</param>
[Label("en", "Applied country packs"), Label("et", "Rakendatud riigipaketid")]
public sealed record AppliedSetupPacksRow(IReadOnlyList<string> Packs);

/// <summary>The row of a company's applied packs and its fold.</summary>
internal static class AppliedSetupPacks
{
    /// <summary>The category of the company's row.</summary>
    public const string Category = "finance.applied-packs";

    /// <summary>The company's row.</summary>
    public static StreamId Row(CompanyId company) => StreamId.For(Category, company.Value.ToString("D"));

    /// <summary>The row key of an event: the company part of the pack's stream key.</summary>
    public static string? Key(StreamId stream, Event _)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : null;
    }

    /// <summary>Adds the applied pack once.</summary>
    public static AppliedSetupPacksRow? Apply(AppliedSetupPacksRow? row, SyncFoldInput input) =>
        input.Event is CountryPackApplied a && row?.Packs.Contains(a.PackCode) != true
            ? new AppliedSetupPacksRow([.. (row?.Packs ?? []).Append(a.PackCode).Order(StringComparer.Ordinal)])
            : row;
}
