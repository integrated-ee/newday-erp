using NewDay.Kernel;

namespace NewDay.Modules.TaxReturns;

/// <summary>
/// What the period-warnings slot is asked (spec docs/specs/vat-returns-history.md, decision E2; #498): one
/// period of a return as the preview reads it, on the reader's today.
/// </summary>
/// <param name="Company">The company.</param>
/// <param name="Country">The company's country code.</param>
/// <param name="Definition">The definition version of the period.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="Next">The preview's next step.</param>
/// <param name="Today">The reader's today (the company's date).</param>
public sealed record TaxPeriodWarningRequest(
    CompanyId Company,
    string Country,
    TaxReturnDefinition Definition,
    DateOnly PeriodStart,
    TaxReturnNextStep Next,
    DateOnly Today);

/// <summary>The period-warnings extension point (decision E2).</summary>
public static partial class TaxReturnSlots
{
    /// <summary>
    /// Warnings a localization adds to a period's preview (for example an authority's correction deadline); starts empty.
    /// Read previews only: no command, simulation or close asks it, so it never refuses or changes a filing. The reader
    /// appends the answer after every warning it already has.
    /// </summary>
    public static readonly ProviderSlot<TaxPeriodWarningRequest, IReadOnlyList<TypedError>> PeriodWarnings =
        ProviderSlot.Chained<TaxPeriodWarningRequest, IReadOnlyList<TypedError>>("tax-returns.period-warnings", _ => []);
}
