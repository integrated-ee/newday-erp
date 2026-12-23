using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.TaxReturns;

/// <summary>One tax period whose return is filed.</summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day.</param>
public sealed record TaxFiledPeriod(string ReturnCode, DateOnly PeriodStart);

/// <summary>
/// A company's periods with a filing that counts, by first day then return (row of
/// <see cref="TaxReturnStreams.FiledCategory"/>, a synchronous projection of the filings and their answers): what
/// <c>company.set-country</c> asks (spec parties section 9). Empty once every filing was refused.
/// </summary>
/// <param name="Periods">The periods.</param>
[Label("en", "Tax return periods filed"), Label("et", "Esitatud maksudeklaratsioonide perioodid")]
public sealed record TaxFiledPeriods(IReadOnlyList<TaxFiledPeriod> Periods);

public static partial class TaxReturnStreams
{
    /// <summary>The category of the rows of filed periods, one per company (<see cref="TaxFiledPeriods"/>).</summary>
    public const string FiledCategory = "tax-returns.filed";

    /// <summary>The row of a company's filed periods.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Filed(CompanyId company) => StreamId.For(FiledCategory, company.Value.ToString("D", CultureInfo.InvariantCulture));
}

public static partial class TaxReturnErrors
{
    /// <summary>
    /// The company's country cannot be corrected: a tax return is filed (spec parties P77). Field <c>country</c>, rule
    /// <c>no-return-filed</c>, args <c>returnCode</c>, <c>periodStart</c> of the last period filed.
    /// </summary>
    [Text("en", "The country cannot be changed: the {returnCode} return for the period from {periodStart:date} is filed.")]
    [Text("et", "Riiki ei saa muuta: deklaratsioon {returnCode} perioodi kohta alates {periodStart:date} on esitatud.")]
    [NextStep("en", "Create a new company in the right country and archive this one.")]
    [NextStep("et", "Loo õige riigiga uus ettevõte ja arhiveeri see.")]
    public const string CountryReturnFiled = "vat.country-return-filed";
}

/// <summary>The fold of <see cref="TaxFiledPeriods"/>.</summary>
internal static class TaxFiledPeriodsRow
{
    /// <summary>The events that change whether a filing counts.</summary>
    public static readonly IReadOnlyCollection<Type> Events = [typeof(TaxReturnFiled), typeof(TaxReturnAmended), typeof(TaxFilingResultRecorded)];

    /// <summary>The row key: the company of the period stream.</summary>
    public static string? Key(StreamId stream, Event _) => TaxReturnStreams.CompanyOfKey(stream.Key)?.Value.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>The period is in the row while it has a filing that counts.</summary>
    public static TaxFiledPeriods? Apply(TaxFiledPeriods? row, SyncFoldInput input)
    {
        if (input.After is not TaxPeriodState state)
        {
            return row;
        }

        var period = new TaxFiledPeriod(state.ReturnCode, state.Start);
        var others = (row?.Periods ?? []).Where(p => p != period);
        return new TaxFiledPeriods(
        [
            .. (TaxReturnFolds.Counting(state) is null ? others : others.Append(period))
                .OrderBy(p => p.PeriodStart)
                .ThenBy(p => p.ReturnCode, StringComparer.Ordinal),
        ]);
    }
}

/// <summary>
/// The tax returns' part of <c>company.set-country</c> (spec parties section 9): refused while a return is filed, and the
/// first period of each return of the new country, as <see cref="FirstPeriodOnCompanyCreate"/> records it. Pure.
/// </summary>
internal sealed class CompanyCountryRules : ICommandValidator<SetCompanyCountry>, IContributor<SetCompanyCountry>
{
    public IEnumerable<TypedError> Validate(SetCompanyCountry command, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(reads);
        var company = reads.Context.Company;
        if (reads.Use<CompanyState, string?>(FinanceStreams.Company(company), s => s?.Country) is not { } country
            || string.Equals(country, command.Country, StringComparison.Ordinal)
            || reads.Get<TaxFiledPeriods>(TaxReturnStreams.Filed(company))?.Periods is not [.., var last])
        {
            return [];
        }

        return
        [
            new TypedError(
                TaxReturnErrors.CountryReturnFiled,
                $"The country stays {country}: the {last.ReturnCode} return for the period from {ErrorArgs.Date(last.PeriodStart)} is filed.",
                "country",
                "no-return-filed",
                args: ErrorArgs.Of(("returnCode", last.ReturnCode), ("periodStart", ErrorArgs.Date(last.PeriodStart)))),
        ];
    }

    public Contribution Contribute(SetCompanyCountry command, Decision decision, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(reads);
        var company = reads.Context.Company;
        if (!decision.Events.Any(e => e.Event is CompanyCountryChanged)
            || reads.Use<CompanyState, DateOnly?>(FinanceStreams.Company(company), s => s?.FiscalYearStart) is not { } fiscalYearStart)
        {
            return Contribution.None;
        }

        EmittedEvent[] events =
        [
            .. TaxReturnVersions.Returns(reads.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(company, command.Country)))
                .Where(set => reads.Get<TaxReturnStartState>(TaxReturnStreams.Start(company, set.Code)) is null)
                .Select(set => FirstPeriodOnCompanyCreate.First(company, set, fiscalYearStart, TaxFirstPeriodSources.CompanyCountryChanged)),
        ];
        return events.Length == 0 ? Contribution.None : new Contribution(events, [], []);
    }
}
