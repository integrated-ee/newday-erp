using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.TaxReturns;

namespace NewDay.Localization.EE;

// EMTA rule KMD2 (spec docs/specs/vat-returns-history.md, "EE pack v20", decisions E3 and E4; #498): a return of the
// previous calendar year can be corrected electronically until 20 July. The rule is pure; the period's preview (which
// knows today) asks it through the core slot tax-returns.period-warnings. No command, simulation or close asks it.

public static partial class KmdReturn
{
    /// <summary>The last day a KMD of the period starting <paramref name="periodStart"/> can be corrected electronically: 20 July of the next year.</summary>
    /// <param name="periodStart">The period's first day.</param>
    public static DateOnly CorrectionDeadline(DateOnly periodStart) => new(periodStart.Year + 1, 7, 20);

    /// <summary>True when <paramref name="today"/> is after <see cref="CorrectionDeadline"/> of the period.</summary>
    /// <param name="periodStart">The period's first day.</param>
    /// <param name="today">The company's date.</param>
    public static bool CorrectionDeadlinePassed(DateOnly periodStart, DateOnly today) => today > CorrectionDeadline(periodStart);
}

public static partial class EstonianVatReturnErrors
{
    /// <summary>
    /// A preview warning (never a refusal) on a KMD amendment past EMTA's electronic correction deadline (rule KMD2):
    /// field <c>channel</c>, rule <c>kmd-correction-deadline</c>, args <c>returnCode</c>, <c>periodStart</c>, <c>year</c>,
    /// <c>deadline</c>; suggestion <c>vat.amend-return</c>.
    /// </summary>
    [Text("en", "KMD returns of {year} could be corrected electronically until {deadline:date}; EMTA no longer accepts this correction through e-MTA or the emta channel.")]
    [Text("et", "{year}. aasta käibedeklaratsioone sai elektrooniliselt parandada kuni {deadline:date}; MTA ei võta seda parandust enam e-MTA ega emta kanali kaudu vastu.")]
    [NextStep("en", "File the amendment by hand (channel manual) and submit the correction to the Tax and Customs Board the way it accepts corrections after the deadline.")]
    [NextStep("et", "Esita parandus käsitsi (esitamise viis manual) ja edasta see Maksu- ja Tolliametile viisil, mida amet tähtaja järel tehtud parandustele ette näeb.")]
    public const string KmdCorrectionDeadlinePassed = "localization.ee.kmd-correction-deadline-passed";
}

/// <summary>
/// The EE provider of the period-warnings slot (decisions E3, E4): one warning on a KMD period of an Estonian company
/// whose preview asks for an amendment after the electronic correction deadline. Never on <c>File</c> or <c>None</c>,
/// never on VD (open question E-Q4), never a refusal: it has no <c>confirmKey</c>, so it holds nothing back.
/// </summary>
internal sealed class KmdCorrectionDeadlineWarnings : IChainedProvider<TaxPeriodWarningRequest, IReadOnlyList<TypedError>>
{
    public IReadOnlyList<TypedError> Provide(TaxPeriodWarningRequest request, IReadOnlyList<TypedError> previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(previous);
        if (!string.Equals(request.Country, EstonianLocalizationModule.PackCode, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(request.Definition.Code, KmdReturn.Code, StringComparison.Ordinal)
            || request.Next != TaxReturnNextStep.Amend
            || !KmdReturn.CorrectionDeadlinePassed(request.PeriodStart, request.Today))
        {
            return previous;
        }

        var deadline = KmdReturn.CorrectionDeadline(request.PeriodStart);
        var year = request.PeriodStart.Year.ToString(CultureInfo.InvariantCulture);
        return
        [
            .. previous,
            new TypedError(
                EstonianVatReturnErrors.KmdCorrectionDeadlinePassed,
                $"KMD returns of {year} could be corrected electronically until {ErrorArgs.Date(deadline)}; EMTA no longer accepts this correction through e-MTA or the emta channel.",
                "channel",
                "kmd-correction-deadline",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(AmendTaxReturn))!, "File the amendment by hand, with channel manual."),
                ErrorArgs.Of(
                    ("returnCode", KmdReturn.Code),
                    ("periodStart", ErrorArgs.Date(request.PeriodStart)),
                    ("year", year),
                    ("deadline", ErrorArgs.Date(deadline)))),
        ];
    }
}
