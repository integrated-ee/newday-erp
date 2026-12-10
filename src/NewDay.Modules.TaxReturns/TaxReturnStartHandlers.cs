using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.TaxReturns;

/// <summary>
/// The state of a return's first period for a company (stream <see cref="TaxReturnStreams.Start"/>, spec
/// vat-returns-history decision 13): every <c>vat.first-period-set</c>, oldest first. The last one is the recorded value.
/// </summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="Changes">Every change, oldest first.</param>
public sealed record TaxReturnStartState(string ReturnCode, IReadOnlyList<TaxReturnStartChange> Changes);

/// <summary>
/// The handler of <c>vat.set-first-period</c>, its guards (shared with <see cref="TaxReturnReader.FirstPeriodChangeAsync"/>)
/// and the hidden periods of a later first period (spec vat-returns-history decisions 13 and 17). Pure.
/// </summary>
internal static class TaxReturnStartHandlers
{
    /// <summary>The fold of a first-period stream.</summary>
    public static TaxReturnStartState? Apply(TaxReturnStartState? state, Event e) => e switch
    {
        TaxFirstPeriodSet s => new TaxReturnStartState(s.ReturnCode, [.. state?.Changes ?? [], new TaxReturnStartChange(s.FirstPeriod, s.Previous, s.Source)]),
        _ => state,
    };

    /// <summary>
    /// <c>vat.set-first-period</c>: person only (in simulate as in execute, decision 17); the guards; nothing when the
    /// value is already the effective one; otherwise <c>vat.first-period-set</c>, with
    /// <see cref="TaxReturnErrors.FirstPeriodHidesPeriods"/> when a later first period hides periods without a filing.
    /// </summary>
    public static Decision Set(SetTaxFirstPeriod c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(new TypedError(
                TaxReturnErrors.PersonRequired,
                "Only a signed-in person sets the first period New Day files a return for; an agent may read what the change would do (first-period-change).",
                rule: "file-by-person"));
        }

        var (set, errors) = Guards(c.ReturnCode, c.FirstPeriod, reads);
        if (set is null)
        {
            return Decision.Refuse(errors);
        }

        var company = reads.Context.Company;
        var current = TaxReturnStarts.Effective(reads, company, set.Code);
        if (current == c.FirstPeriod)
        {
            return Decision.None;
        }

        var decision = Decision.Emit(TaxReturnStreams.Start(company, set.Code), new TaxFirstPeriodSet(set.Code, c.FirstPeriod, current, TaxFirstPeriodSources.Person));
        var hidden = Hidden(set, company, current, c.FirstPeriod, reads);
        if (hidden.Count == 0)
        {
            return decision;
        }

        var periods = string.Join(", ", hidden.Select(ErrorArgs.Date));
        return decision.AndWarn(new TypedError(
            TaxReturnErrors.FirstPeriodHidesPeriods,
            $"Periods {periods} of {set.Code} have no filing and will no longer be due here.",
            "firstPeriod",
            "hidden-periods-filed-elsewhere",
            args: ErrorArgs.Of(("returnCode", set.Code), ("periods", periods))));
    }

    /// <summary>
    /// The return's versions, or the guards' errors: no company, a return not offered to it
    /// (<see cref="TaxReturnErrors.ReturnUnknown"/>, field <c>returnCode</c>), a date that starts no period of it
    /// (<see cref="TaxReturnErrors.PeriodStartInvalid"/>) or one before its first period
    /// (<see cref="TaxReturnErrors.PeriodBeforeDefinition"/>), both on field <c>firstPeriod</c>.
    /// </summary>
    public static (TaxReturnVersionSet? Set, IReadOnlyList<TypedError> Errors) Guards(string returnCode, DateOnly firstPeriod, IReadContext reads)
    {
        var company = reads.Get<CompanyState>(FinanceStreams.Company(reads.Context.Company));
        if (company is null)
        {
            return (null, [new TypedError(
                FinanceErrors.CompanyNotFound,
                "The company of this context has not been created.",
                rule: "company-exists",
                suggestion: new SuggestedCommand(TaxReturnHandlers.Name<CreateCompany>(), "Create the company first."))]);
        }

        var definitions = reads.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(reads.Context.Company, company.Country));
        var returns = TaxReturnVersions.Returns(definitions);
        var set = returns.FirstOrDefault(r => string.Equals(r.Code, returnCode, StringComparison.Ordinal));
        if (set is null)
        {
            return (null, [new TypedError(
                TaxReturnErrors.ReturnUnknown,
                $"No tax return '{returnCode}' is offered to a company in {company.Country}; returns offered: {string.Join(", ", returns.Select(r => r.Code))}.",
                "returnCode",
                "return-offered")]);
        }

        var version = TaxReturnVersions.At(set, firstPeriod);
        if (!TaxReturnCalculator.IsPeriodStart(version, firstPeriod))
        {
            return (null, [new TypedError(
                TaxReturnErrors.PeriodStartInvalid,
                string.Create(CultureInfo.InvariantCulture, $"{firstPeriod:yyyy-MM-dd} is not the first day of a {set.Code} period ({version.PeriodMonths} month(s) from 1 January)."),
                "firstPeriod",
                "period-start")]);
        }

        // A first period far beyond every version is a typing error, not a plan (review ruling): at most 5 years after
        // the latest version's first period.
        var latest = set.Versions.Max(v => v.ValidFrom);
        if (firstPeriod > latest.AddYears(5))
        {
            return (null, [new TypedError(
                TaxReturnErrors.PeriodStartInvalid,
                string.Create(CultureInfo.InvariantCulture, $"{firstPeriod:yyyy-MM-dd} is more than 5 years after the latest {set.Code} version ({latest:yyyy-MM-dd}); the first period is at most {latest.AddYears(5):yyyy-MM-dd}."),
                "firstPeriod",
                "period-start")]);
        }

        if (firstPeriod < set.FirstPeriod)
        {
            return (null, [new TypedError(
                TaxReturnErrors.PeriodBeforeDefinition,
                string.Create(CultureInfo.InvariantCulture, $"The {set.Code} return applies to periods from {set.FirstPeriod:yyyy-MM-dd}."),
                "firstPeriod",
                "period-in-definition")]);
        }

        return (set, []);
    }

    /// <summary>
    /// The periods a first period of <paramref name="to"/> hides when the effective one is <paramref name="from"/>
    /// (decision 13): the periods from <paramref name="from"/> up to <paramref name="to"/> without a counting filing of
    /// their own that would stop being due or warned on close, oldest first; none when <paramref name="to"/> is not
    /// later. A period with its own filing stays as any filed period. For a version without nil returns only a period
    /// that declares something was due (review ruling); for one with nil returns every period was.
    /// </summary>
    public static IReadOnlyList<DateOnly> Hidden(TaxReturnVersionSet set, CompanyId company, DateOnly from, DateOnly to, IReadContext reads)
    {
        var hidden = new List<DateOnly>();
        var state = reads.Get<CompanyState>(FinanceStreams.Company(company));
        for (var start = TaxReturnVersions.PeriodStartOf(set, from); start < to; start = start.AddMonths(TaxReturnVersions.Step(set, start)))
        {
            if (start < from || TaxReturnFolds.Counting(reads.Get<TaxPeriodState>(TaxReturnStreams.Period(company, set.Code, start))) is not null)
            {
                continue;
            }

            var version = TaxReturnVersions.At(set, start);
            if (version.NilReturnRequired || (state is not null && TaxReturnHandlers.Declares(state.Country, state.BaseCurrencyDecimals, version, start, reads)))
            {
                hidden.Add(start);
            }
        }

        return hidden;
    }
}

/// <summary>
/// Records the first period of each return offered to a new company in its own creation (spec vat-returns-history
/// decision 14): one <c>vat.first-period-set</c> (<c>company-created</c>, no previous value) per return offered to the
/// command's country, in <c>tax-return-start/{CreateCompany.CompanyId}:{code}</c>. Keyed on the command's company, never
/// the context's: <c>company.create</c> is tenant-wide. The value is the later of the return's first period and the
/// start of the period that contains the company's first fiscal year start.
/// </summary>
internal sealed class FirstPeriodOnCompanyCreate : IContributor<CreateCompany>
{
    public Contribution Contribute(CreateCompany command, Decision decision, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(reads);
        if (!decision.Events.Any(e => e.Event is CompanyCreated))
        {
            return Contribution.None;
        }

        var company = new CompanyId(command.CompanyId);
        var events = new List<EmittedEvent>();
        foreach (var set in TaxReturnVersions.Returns(reads.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(company, command.Country))))
        {
            var fiscal = TaxReturnVersions.PeriodStartOf(set, command.FiscalYearStart);
            var first = fiscal > set.FirstPeriod ? fiscal : set.FirstPeriod;
            events.Add(new EmittedEvent(TaxReturnStreams.Start(company, set.Code), new TaxFirstPeriodSet(set.Code, first, null, TaxFirstPeriodSources.CompanyCreated)));
        }

        return events.Count == 0 ? Contribution.None : new Contribution(events, [], []);
    }
}

/// <summary>Answers <see cref="TaxReturnSlots.FirstPeriodChanges"/> from the company's first-period stream.</summary>
internal sealed class FirstPeriodChangesProvider : IChainedProvider<TaxReturnStartRequest, IReadOnlyList<TaxReturnStartChange>>
{
    public IReadOnlyList<TaxReturnStartChange> Provide(TaxReturnStartRequest request, IReadOnlyList<TaxReturnStartChange> previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        return reads.Get<TaxReturnStartState>(TaxReturnStreams.Start(request.Company, request.ReturnCode))?.Changes ?? previous;
    }
}
