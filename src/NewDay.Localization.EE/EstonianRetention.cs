using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE;

/// <summary>
/// How long Estonian accounting law keeps a record (Raamatupidamise seadus §12, spec personal-data decision 9): seven years
/// from the end of the financial year that holds it. The financial year is the company's opened one that contains the
/// record date (its fiscal-year history, so a shortened or extended first year counts); for a date outside every opened
/// year, the year the company's fiscal-year start gives.
/// It answers only for a company whose country is EE (spec personal-data PD83-PD84, #451): the company's country decides,
/// not whether the Estonian pack was applied. For any other company it gives no answer, so the caller gets the slot's
/// default, <see cref="KernelErrorCodes.NoProvider"/> (PD22).
/// </summary>
internal sealed class EstonianRetention : IProvider<RetentionRequest, DateOnly>
{
    /// <summary>The years a record is kept after the end of its financial year.</summary>
    public const int Years = 7;

    public DateOnly Provide(RetentionRequest request, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        // A value read of the two fields used, so an unrelated edit of the company does not make the caller rerun.
        // A company that does not exist has no country, so it gets no answer either.
        var company = reads.Use<CompanyState, (string Country, DateOnly FiscalYearStart)?>(
            FinanceStreams.Company(request.Company), s => s is null ? null : (s.Country, s.FiscalYearStart));
        if (company is not { Country: EstonianLocalizationModule.PackCode } estonian)
        {
            throw new MissingProviderException(
                $"No installed module provides slot '{PersonalDataSlots.Retention.Name}' for company {request.Company.Value} (country '{company?.Country}'); the Estonian retention answers only for EE companies.");
        }

        var date = request.RecordDate;
        foreach (var startYear in new[] { date.Year, date.Year - 1, date.Year - 2 })
        {
            if (reads.Get<FiscalYearState>(FinanceStreams.FiscalYear(request.Company, startYear)) is { } year && year.Start <= date && date <= year.End)
            {
                return year.End.AddYears(Years);
            }
        }

        // No opened year holds the date: the year the company's fiscal-year start gives.
        var start = estonian.FiscalYearStart;
        var candidate = new DateOnly(date.Year, start.Month, 1);
        if (candidate > date)
        {
            candidate = candidate.AddYears(-1);
        }

        return candidate.AddYears(1).AddDays(-1).AddYears(Years);
    }
}
