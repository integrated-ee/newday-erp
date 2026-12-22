using NewDay.Modules.Reporting;

namespace NewDay.Localization.EE;

// Signatures of the Estonian annual report (docs/specs/annual-report.md section 6, #89, increment B) that its tests
// compile against. Nothing is registered yet: EstonianLocalizationModule offers neither the definition EE-ANNUAL nor the
// format, and the format does not write.

/// <summary>
/// What the e-Business Register's portal expects of an uploaded annual report file (docs/specs/annual-report.md E6). Not
/// confirmed yet: the shipped module passes none, and no setting or command supplies them.
/// </summary>
/// <param name="EntityScheme">The scheme of the entity identifier in every context.</param>
/// <param name="MediaType">The file's media type.</param>
/// <param name="Extension">The file name's extension, without the dot.</param>
public sealed record EstonianAnnualReportPortalValues(string EntityScheme, string MediaType, string Extension);

/// <summary>
/// The format <c>ee-xbrl</c> (docs/specs/annual-report.md section 6): the computed report as an XBRL instance of the et-gaap
/// taxonomy, written with the core writer. Pure.
/// </summary>
/// <param name="portal">What the portal expects of the file; null while it is not confirmed, and then no file is written (EE12).</param>
public sealed class EstonianAnnualReportFormat(EstonianAnnualReportPortalValues? portal) : IAnnualReportFormat
{
    /// <summary>The format's code.</summary>
    public const string FormatCode = "ee-xbrl";

    /// <summary>What the portal expects of the file, or null while it is not confirmed.</summary>
    public EstonianAnnualReportPortalValues? Portal { get; } = portal;

    /// <inheritdoc />
    public string Code => FormatCode;

    /// <inheritdoc />
    public AnnualReportFormatResult Write(AnnualReportFormatInput input) =>
        throw new NotImplementedException("The format ee-xbrl is not written yet (#89, increment B).");
}
