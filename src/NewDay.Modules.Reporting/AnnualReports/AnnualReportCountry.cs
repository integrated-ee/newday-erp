using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Reporting;

/// <summary>
/// The last fiscal year a company filed an annual report for (row of <see cref="AnnualReportStreams.FiledCategory"/>, a
/// synchronous projection of <c>annual-report.filed-by-hand</c>): what <c>company.set-country</c> asks (spec parties section 9).
/// </summary>
/// <param name="Definition">The definition's code.</param>
/// <param name="FiscalYearStart">The fiscal year's first day.</param>
[Label("en", "Last annual report filed"), Label("et", "Viimane esitatud majandusaasta aruanne")]
public sealed record AnnualReportFiledRow(string Definition, DateOnly FiscalYearStart);

/// <summary>The annual report's part of <c>company.set-country</c>: refused once a report is filed. Pure.</summary>
internal sealed class AnnualReportCountry : ICommandValidator<SetCompanyCountry>
{
    /// <summary>The row key: the company of the year's stream.</summary>
    public static string? Key(StreamId stream, Event _)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : null;
    }

    /// <summary>Keeps the latest year.</summary>
    public static AnnualReportFiledRow? Apply(AnnualReportFiledRow? row, SyncFoldInput input) =>
        input.Event is AnnualReportFiledByHand filed && !(row?.FiscalYearStart > filed.FiscalYearStart)
            ? new AnnualReportFiledRow(filed.Definition, filed.FiscalYearStart)
            : row;

    public IEnumerable<TypedError> Validate(SetCompanyCountry command, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(reads);
        var company = reads.Context.Company;
        if (reads.Use<CompanyState, string?>(FinanceStreams.Company(company), s => s?.Country) is not { } country
            || string.Equals(country, command.Country, StringComparison.Ordinal)
            || reads.Get<AnnualReportFiledRow>(AnnualReportStreams.Filed(company)) is not { } filed)
        {
            return [];
        }

        return
        [
            new TypedError(
                AnnualReportErrors.CountryReportFiled,
                $"The country stays {country}: the annual report {filed.Definition} for the year from {ErrorArgs.Date(filed.FiscalYearStart)} is filed.",
                "country",
                "no-annual-report-filed",
                args: ErrorArgs.Of(("definition", filed.Definition), ("fiscalYearStart", ErrorArgs.Date(filed.FiscalYearStart)))),
        ];
    }
}
