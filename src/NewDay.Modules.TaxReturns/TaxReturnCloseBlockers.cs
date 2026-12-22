using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.TaxReturns;

/// <summary>
/// The tax returns module's close warnings (spec docs/specs/slice-4/period-close.md §4, PC40–PC44), reported through
/// <see cref="PeriodSlots.CloseBlockers"/>: every tax period of a return the company files that ends in the accounting
/// period (and is not before the return's first period, nor before the company's effective first period without a
/// counting filing of its own) and has no counting filing (<see cref="TaxReturnErrors.PeriodNotFiled"/>), or is filed
/// and lists late documents (<see cref="TaxReturnErrors.AmendmentPending"/>), each period with its own version (spec
/// vat-returns-history decisions 2 and 13); and every document posted in the period but dated before the company's first
/// period of a return (<see cref="TaxReturnErrors.BeforeFirstPeriod"/>, decision 16). Warnings only: a return is filed from the closed books (open
/// question 2). Pure; reads through the close's context.
/// </summary>
internal sealed class TaxReturnCloseBlockers : IChainedProvider<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>
{
    public IReadOnlyList<CloseBlocker> Provide(CloseBlockersRequest request, IReadOnlyList<CloseBlocker> previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        // Only the country and the currency's precision are used, so other changes to the company do not invalidate the read.
        var company = reads.Use<CompanyState, (string Country, int Decimals)?>(FinanceStreams.Company(request.Company), s => s is null ? null : (s.Country, s.BaseCurrencyDecimals));
        if (company is not { } found)
        {
            return previous;
        }

        var blockers = new List<CloseBlocker>(previous);
        foreach (var set in TaxReturnVersions.Returns(reads.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(request.Company, found.Country))))
        {
            if (!set.Versions.Any(d => d.PeriodMonths > 0))
            {
                continue;
            }

            // A period before the company's first period of the return without a counting filing of its own was filed
            // elsewhere (spec vat-returns-history decision 13): no warning.
            var effective = TaxReturnStarts.Effective(reads, request.Company, set.Code);
            for (var start = TaxReturnVersions.PeriodStartOf(set, request.Start); start <= request.End; start = start.AddMonths(TaxReturnVersions.Step(set, start)))
            {
                var definition = TaxReturnVersions.At(set, start);
                var end = TaxReturnCalculator.PeriodEnd(definition, start);
                if (end < request.Start || end > request.End || start < set.FirstPeriod)
                {
                    continue;
                }

                var state = reads.Get<TaxPeriodState>(TaxReturnStreams.Period(request.Company, set.Code, start));
                if (start < effective && TaxReturnFolds.Counting(state) is null)
                {
                    continue;
                }

                // A return without nil returns (e.g. an EU sales list) is due only when the period declares something
                // (spec vat-returns-web VR29a).
                if (!definition.NilReturnRequired
                    && TaxReturnFolds.Counting(state) is null
                    && !TaxReturnHandlers.Declares(found.Country, found.Decimals, definition, start, reads))
                {
                    continue;
                }

                if (Warning(set.Code, start, state) is { } warning)
                {
                    blockers.Add(warning);
                }
            }

            // Documents posted in the accounting period but dated before the first period (decision 16): one warning
            // each, from the posting months' late-lines index rows only.
            foreach (var (kind, before) in TaxLateLines.Keyed(set, request.Company, found.Country, request.Start, request.End, reads))
            {
                blockers.Add(new CloseBlocker(CloseBlockerSeverity.Warning, set.Code + ":" + kind + ":" + before.Args!["documentNo"], before));
            }
        }

        return blockers;
    }

    private static CloseBlocker? Warning(string returnCode, DateOnly periodStart, TaxPeriodState? state)
    {
        var day = ErrorArgs.Date(periodStart);
        var subject = returnCode + ":" + day;
        if (TaxReturnFolds.Counting(state) is null)
        {
            return new CloseBlocker(CloseBlockerSeverity.Warning, subject, new TypedError(
                TaxReturnErrors.PeriodNotFiled,
                $"The {returnCode} return for the period from {day} is not filed.",
                "start",
                "tax-return-filed",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(FileTaxReturn))!, "File the return once the period is final."),
                ErrorArgs.Of(("periodStart", day), ("returnCode", returnCode))));
        }

        var late = state!.LateDocuments.Count;
        return late == 0 ? null : new CloseBlocker(CloseBlockerSeverity.Warning, subject, AmendmentPending(returnCode, periodStart, late, "start"));
    }

    /// <summary>
    /// The warning that a filed period lists late documents (<see cref="TaxReturnErrors.AmendmentPending"/>), on closing the
    /// accounting period and in the VAT reconciliation over a range.
    /// </summary>
    internal static TypedError AmendmentPending(string returnCode, DateOnly periodStart, int late, string field)
    {
        var day = ErrorArgs.Date(periodStart);
        return new TypedError(
            TaxReturnErrors.AmendmentPending,
            $"{late} document(s) posted after the {returnCode} return for the period from {day} was filed are not in an amendment yet.",
            field,
            "tax-return-amended",
            new SuggestedCommand(ContractNameAttribute.Of(typeof(AmendTaxReturn))!, "Amend the return for this period."),
            ErrorArgs.Of(("count", late.ToString(CultureInfo.InvariantCulture)), ("periodStart", day), ("returnCode", returnCode)));
    }
}
