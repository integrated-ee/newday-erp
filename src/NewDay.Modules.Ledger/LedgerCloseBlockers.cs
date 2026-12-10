using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Ledger;

/// <summary>
/// The ledger's close steps (spec docs/specs/slice-4/period-close.md §2 and §5), reported through
/// <see cref="PeriodSlots.CloseBlockers"/>: a revaluation on the period end that is missing or no longer what revaluing
/// again gives (hard, <see cref="LedgerErrors.RevaluationNotPosted"/>), a currency without a usable rate (hard,
/// <see cref="LedgerErrors.RateMissing"/>), and recurring templates posted in the previous period
/// but not in this one (warning, <see cref="LedgerErrors.RecurringNotPosted"/>). Pure; reads through the close's context.
/// </summary>
internal sealed class LedgerCloseBlockers : IChainedProvider<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>
{
    public IReadOnlyList<CloseBlocker> Provide(CloseBlockersRequest request, IReadOnlyList<CloseBlocker> previous, IReadContext reads)
    {
        var blockers = new List<CloseBlocker>(previous);
        blockers.AddRange(Revaluation(request, reads));

        blockers.AddRange(Recurring(request, reads));
        return blockers;
    }

    /// <summary>
    /// Hard (spec PC20–PC29, PC60–PC63, decisions 13 and 14): <see cref="LedgerErrors.RateMissing"/> for each currency
    /// with items open on the period end but no usable rate then; and <see cref="LedgerErrors.RevaluationNotPosted"/>
    /// (subject the end date) when what <c>revaluation.post</c> on the end would revalue now differs from the items of the
    /// revaluation that holds on that date (with none, when it would revalue anything).
    /// </summary>
    private static List<CloseBlocker> Revaluation(CloseBlockersRequest request, IReadContext reads)
    {
        var company = request.Company;
        if (LedgerRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return [];
        }

        var end = request.End;
        var day = ErrorArgs.Date(end);
        RevaluationPosted? holding = null;
        foreach (var no in reads.Get<LedgerNumbers>(LedgerIndexes.RevaluationDate(company, end))?.Nos ?? [])
        {
            if (reads.Get<RevaluationState>(LedgerStreams.Revaluation(company, no)) is { Reversed: false } state)
            {
                holding = state.Revaluation;
                break;
            }
        }

        var (items, missing) = Revaluations.Compute(company, accounting, end, "start", reads);
        var blockers = missing
            .Select(m => new CloseBlocker(CloseBlockerSeverity.Hard, m.Currency, new TypedError(
                LedgerErrors.RateMissing,
                $"There is no usable {m.Currency} rate for {day}, so the open {m.Currency} items cannot be revalued.",
                "start",
                "rate-usable",
                new SuggestedCommand(LedgerRules.Name<SetExchangeRate>(), $"Set or import the {m.Currency} rate for {day}, then post the revaluation."),
                ErrorArgs.Of(("currency", m.Currency), ("date", day)))))
            .ToList();
        var current = holding is null ? items.Count == 0 : holding.Items.SequenceEqual(items);
        if (!current)
        {
            blockers.Add(new CloseBlocker(CloseBlockerSeverity.Hard, day, holding is null
                ? new TypedError(
                    LedgerErrors.RevaluationNotPosted,
                    $"The foreign-currency items open on {day} are not revalued.",
                    "start",
                    "revaluation-posted",
                    new SuggestedCommand(LedgerRules.Name<PostRevaluation>(), $"Post the revaluation on {day}."),
                    ErrorArgs.Of(("date", day)))
                : new TypedError(
                    LedgerErrors.RevaluationNotPosted,
                    $"The foreign-currency items open on {day} are not revalued; {holding.No} is no longer what revaluing them gives.",
                    "start",
                    "revaluation-posted",
                    new SuggestedCommand(LedgerRules.Name<ReverseRevaluation>(), $"Reverse {holding.No}, then post the revaluation on {day} again."),
                    ErrorArgs.Of(("date", day), ("no", holding.No)))));
        }

        return blockers;
    }

    /// <summary>
    /// A warning per recurring template with a journal dated in the period just before this one (the calendar period
    /// ending the day before it starts) that held at that period's end, and none dated in this period that holds at its
    /// end (spec PC50–PC52, PC56). Subject the
    /// template's code; arg <c>date</c> its latest posting in the previous period.
    /// </summary>
    private static CloseBlocker[] Recurring(CloseBlockersRequest request, IReadContext reads)
    {
        var company = request.Company;
        var before = request.Start.AddDays(-1);
        if (reads.Use<PeriodCalendar, DateOnly?>(Periods.Calendar(company), cal => cal?.Periods.FirstOrDefault(p => p.End == before)?.Start) is not { } previousStart)
        {
            return [];
        }

        var latest = new Dictionary<string, DateOnly>(StringComparer.Ordinal);
        var current = new HashSet<string>(StringComparer.Ordinal);
        for (var month = new DateOnly(previousStart.Year, previousStart.Month, 1); month <= request.End; month = month.AddMonths(1))
        {
            foreach (var no in reads.Get<LedgerNumbers>(LedgerIndexes.RecurringMonth(company, month))?.Nos ?? [])
            {
                if (reads.Get<JournalState>(LedgerStreams.Journal(company, no)) is not { Journal: { RecurringCode: { } code } journal } state)
                {
                    continue;
                }

                // A posting counts for the period it is dated in when it held at that period's end: not reversed, or
                // reversed with a later date (a later correction, decision 15).
                var date = journal.PostingDate;
                if (request.Start <= date && date <= request.End && !(state.ReversedOn <= request.End))
                {
                    current.Add(code);
                }
                else if (previousStart <= date && date <= before && !(state.ReversedOn <= before) && (!latest.TryGetValue(code, out var known) || known < date))
                {
                    latest[code] = date;
                }
            }
        }

        return latest
            .Where(l => !current.Contains(l.Key))
            .OrderBy(l => l.Key, StringComparer.Ordinal)
            .Select(l => new CloseBlocker(
                CloseBlockerSeverity.Warning,
                l.Key,
                new TypedError(
                    LedgerErrors.RecurringNotPosted,
                    $"Recurring journal {l.Key} was posted on {ErrorArgs.Date(l.Value)} in the previous period but not in this one.",
                    "start",
                    "recurring-posted",
                    new SuggestedCommand(LedgerRules.Name<PostRecurringJournal>(), $"Post {l.Key} for this period if it is still due."),
                    ErrorArgs.Of(("code", l.Key), ("date", ErrorArgs.Date(l.Value))))))
            .ToArray();
    }
}
