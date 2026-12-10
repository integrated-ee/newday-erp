using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Ledger;

/// <summary>One line of a holding closing entry, as the ledger keeps it to reverse the entry exactly (decision 13).</summary>
/// <param name="Account">The account.</param>
/// <param name="Amount">The amount in the base currency, debit positive.</param>
/// <param name="Global1">Global slot 1's value, verbatim, or null.</param>
/// <param name="Global2">Global slot 2's value, or null.</param>
/// <param name="Global3">Global slot 3's value, or null.</param>
/// <param name="Global4">Global slot 4's value, or null.</param>
internal sealed record YearEndClosingLine(string Account, decimal Amount, string? Global1, string? Global2, string? Global3, string? Global4);

/// <summary>
/// The last close of a fiscal year (internal row <see cref="YearEndHandlers.ClosingOf"/>, saved by every
/// <c>year-end.close</c>): the closing entry's document number and lines, so <c>year-end.reverse-closing</c> posts its
/// exact reversal, and who decided the close, for the fiscal year list's <c>closedBy</c> (decision 22).
/// </summary>
/// <param name="DocumentNo">The closing entry's document number, or null when the close posted none.</param>
/// <param name="Currency">The base currency the lines are in.</param>
/// <param name="Decimals">Its precision.</param>
/// <param name="Lines">The entry's lines in order; empty when it posted none.</param>
/// <param name="Result">The year's result as <see cref="YearClosed.Result"/> has it.</param>
/// <param name="ClosedBy">The actor id of the context that ran the close (the plan's actor, as in its audit record).</param>
internal sealed record YearEndClosing(string? DocumentNo, string Currency, int Decimals, IReadOnlyList<YearEndClosingLine> Lines, decimal Result, string ClosedBy);

/// <summary>
/// The year-end close (docs/specs/year-end-close.md, increment B, #71): <c>year-end.close</c>, <c>year-end.reopen</c>,
/// <c>year-end.reverse-closing</c> and <c>year-end.hard-close</c>, the year-end state's fold, the sync reactors that close
/// and reopen the year's last period, and the validators on <c>period.reopen</c> and <c>company.open-fiscal-year</c>.
/// Pure: everything is read through the context; neighbouring years are found with <see cref="FiscalYears.Containing"/>.
/// </summary>
internal static class YearEndHandlers
{
    /// <summary>Category of the internal rows that keep each year's last closing entry.</summary>
    public const string ClosingCategory = "ledger.year-end-closing";

    private static readonly string Close = LedgerRules.Name<CloseFiscalYear>();

    /// <summary>The row of the last close of the year starting on <paramref name="start"/>.</summary>
    public static StreamId ClosingOf(CompanyId company, DateOnly start) =>
        StreamId.For(ClosingCategory, company.Value.ToString("D") + ":" + Day(start));

    // ---- year-end.close ---------------------------------------------------------------------------------------------

    public static Decision CloseYear(CloseFiscalYear c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (LedgerRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return Decision.Refuse(LedgerRules.CompanyNotFound());
        }

        // Two checks stop at once (decision 11): the year exists, and it is open.
        if (Year(reads, company, c.Start) is not { } year)
        {
            return Decision.Refuse(YearNotFound(c.Start));
        }

        var stream = LedgerStreams.YearEnd(company, year.Start);
        var state = reads.Get<YearEndState>(stream);
        switch (state?.Status)
        {
            case YearEndStatus.Closed:
                return Decision.Refuse(Error(YearEndErrors.AlreadyClosed, $"The fiscal year {Range(year)} is already closed.", "year-open", year, Suggest<ReopenFiscalYear>($"Reopen the fiscal year {Range(year)} first if it must be closed again.")));
            case YearEndStatus.HardClosed:
                return Decision.Refuse(HardClosed(year));
        }

        // Every other precondition is collected, in the spec's order.
        var failures = new List<TypedError>();
        if (FiscalYears.Containing(reads, company, year.Start.AddDays(-1)) is { } previous && StatusOf(reads, company, previous) == YearEndStatus.Open)
        {
            failures.Add(Error(
                YearEndErrors.PreviousYearOpen,
                $"The previous fiscal year {Range(previous)} is not closed.",
                "previous-year-closed",
                year,
                Suggest<CloseFiscalYear>($"Close the fiscal year {Range(previous)} first."),
                ("previous", Day(previous.Start))));
        }

        // A version read: the close depends on every period of the year and their allowed commands.
        var periods = (reads.Get<PeriodCalendar>(Periods.Calendar(company))?.Periods ?? [])
            .Where(p => year.Start <= p.Start && p.End <= year.End)
            .Select(p => (p.Start, p.End, p.Status, AllowsClose: p.AllowedCommands.Contains(Close, StringComparer.Ordinal)))
            .ToArray();
        // The closing entry is posted on the year's last day, so the last period must end on it (#541 relies on this too).
        var last = periods.Length == 0 || periods[^1].End != year.End ? ((DateOnly, DateOnly, PeriodStatus, bool)?)null : periods[^1];
        var open = periods.Take(Math.Max(0, periods.Length - (last is null ? 0 : 1))).Where(p => p.Status != PeriodStatus.Closed).ToArray();
        if (open.Length > 0)
        {
            failures.Add(Error(
                YearEndErrors.PeriodsNotClosed,
                string.Create(CultureInfo.InvariantCulture, $"{open.Length} period(s) of the fiscal year {Range(year)} are not closed, the first starting {Day(open[0].Start)}."),
                "earlier-periods-closed",
                year,
                new SuggestedCommand(ContractNameAttribute.Of(typeof(ClosePeriod))!, $"Close the period starting {Day(open[0].Start)}, and every later one up to the year's last period."),
                ("count", open.Length.ToString(CultureInfo.InvariantCulture)),
                ("first", Day(open[0].Start))));
        }

        if (last is null)
        {
            failures.Add(Error(
                PeriodErrorCodes.NotOpen,
                $"No accounting period ends on the year's last day, {Day(year.End)}, so the closing entry cannot be posted.",
                "last-period-postable",
                year,
                new SuggestedCommand(ContractNameAttribute.Of(typeof(OpenPeriod))!, $"Open the period that ends on {Day(year.End)}."),
                ("date", Day(year.End))));
        }
        else if (last is { } lastPeriod)
        {
            var reopen = ContractNameAttribute.Of(typeof(ReopenPeriod))!;
            if (lastPeriod.Item3 == PeriodStatus.Closed)
            {
                failures.Add(Error(
                    YearEndErrors.LastPeriodClosed,
                    $"The year's last period, starting {Day(lastPeriod.Item1)}, is closed, so the closing entry cannot be posted.",
                    "last-period-postable",
                    year,
                    new SuggestedCommand(reopen, $"Reopen the period starting {Day(lastPeriod.Item1)}; closing the year closes it again."),
                    ("period", Day(lastPeriod.Item1))));
            }
            else if (lastPeriod.Item3 == PeriodStatus.SoftClosed && !lastPeriod.Item4)
            {
                failures.Add(Error(
                    YearEndErrors.LastPeriodSoftClosed,
                    $"The year's last period, starting {Day(lastPeriod.Item1)}, is soft-closed and does not list {Close}.",
                    "last-period-postable",
                    year,
                    new SuggestedCommand(reopen, $"Reopen the period starting {Day(lastPeriod.Item1)}, or soft-close it listing {Close}."),
                    ("period", Day(lastPeriod.Item1))));
            }
        }

        var resultAccount = ResultAccount(company, year, reads, failures);
        if (last is { } blockersOf)
        {
            failures.AddRange(reads.Provide(PeriodSlots.CloseBlockers, new CloseBlockersRequest(company, blockersOf.Item1, blockersOf.Item2))
                .Where(b => b.Severity == CloseBlockerSeverity.Hard)
                .OrderBy(b => b.Error.Code, StringComparer.Ordinal)
                .ThenBy(b => b.Subject, StringComparer.Ordinal)
                .Select(b => b.Error));
        }

        if (failures.Count > 0)
        {
            var first = failures[0];
            return Decision.Refuse([
                new TypedError(
                    YearEndErrors.CloseBlocked,
                    string.Create(CultureInfo.InvariantCulture, $"The fiscal year {Range(year)} cannot be closed yet: {failures.Count} step(s) are not done ({string.Join(", ", failures.Select(f => f.Code))})."),
                    "start",
                    first.Rule,
                    first.Suggestion,
                    Args(year, ("count", failures.Count.ToString(CultureInfo.InvariantCulture)), ("blockers", string.Join(",", failures.Select(f => f.Code))))),
                .. failures,
            ]);
        }

        // The closing lines: every income and expense key of the year with a non-zero net, slots verbatim, set id 0
        // (decisions 2 and 3), in the read's order (account ordinal, then slots with null first, then ordinal).
        var lines = new List<YearEndClosingLine>();
        foreach (var row in reads.LedgerBalances(year.Start, year.End, ClosingEntries.Include).Rows)
        {
            var category = reads.Use<AccountState, AccountCategory?>(FinanceStreams.Account(company, row.Account), a => a?.Category);
            if (category is AccountCategory.Income or AccountCategory.Expense && row.Net != 0m)
            {
                lines.Add(new YearEndClosingLine(row.Account, -row.Net, row.Global1, row.Global2, row.Global3, row.Global4));
            }
        }

        // A profit is positive: income minus expenses is minus the sum of the closed nets, the sum of the closing lines.
        var result = lines.Sum(l => l.Amount);
        var accounts = lines.Select(l => l.Account).Distinct(StringComparer.Ordinal).Count();
        if (result != 0m)
        {
            lines.Add(new YearEndClosingLine(resultAccount!, -result, null, null, null, null));
        }

        var close = (state?.Closes ?? 0) + 1;
        var documentNo = lines.Count == 0 ? null : DocumentNo(year, close);
        var closed = new YearClosed(year.Start, year.End, documentNo, resultAccount!, result, accounts, close);
        var holding = new YearEndClosing(documentNo, accounting.Code, accounting.Decimals, lines, result, reads.Context.Actor.Id);
        var decision = Decision.Emit(stream, closed).AndSave(ClosingOf(company, year.Start), holding);
        return documentNo is null ? decision : decision.AndPost(Entry(year, holding));
    }

    /// <summary>
    /// The result account the close posts to (Model step 3.4): set, existing, not blocked, of category equity. Adds the
    /// failure and returns null when it is not usable.
    /// </summary>
    private static string? ResultAccount(CompanyId company, FiscalYearState year, IReadContext reads, List<TypedError> failures)
    {
        var account = reads.Get<LedgerSetupState>(LedgerStreams.Setup(company))?.YearEndResultAccount;
        if (string.IsNullOrEmpty(account))
        {
            failures.Add(Error(
                YearEndErrors.NoResultAccount,
                "The ledger setup has no year-end result account.",
                "result-account-set",
                year,
                Suggest<SetLedgerSetup>("Set the year-end result account (an equity account) in the ledger setup.")));
            return null;
        }

        var found = FinanceCodes.IsValid(account)
            ? reads.Use<AccountState, (bool Blocked, AccountCategory Category)?>(FinanceStreams.Account(company, account), a => a is null ? null : (a.Blocked, a.Category))
            : null;
        if (found is not { } state)
        {
            failures.Add(Error(
                FinanceErrors.AccountNotFound,
                $"The year-end result account {account} does not exist.",
                "account-exists",
                year,
                Suggest<SetLedgerSetup>("Set an existing equity account as the year-end result account."),
                ("account", account)));
            return null;
        }

        if (state.Blocked)
        {
            failures.Add(Error(
                FinanceErrors.AccountBlocked,
                $"The year-end result account {account} is blocked.",
                "account-not-blocked",
                year,
                new SuggestedCommand(LedgerRules.Name<UpdateAccount>(), $"Unblock account {account}, or set another equity account as the year-end result account."),
                ("account", account)));
            return null;
        }

        if (state.Category != AccountCategory.Equity)
        {
            failures.Add(Error(
                YearEndErrors.ResultAccountNotEquity,
                $"The year-end result account {account} is not an equity account ({CategoryCode(state.Category)}).",
                "result-account-equity",
                year,
                Suggest<SetLedgerSetup>("Set an equity account as the year-end result account."),
                ("account", account),
                ("category", CategoryCode(state.Category))));
            return null;
        }

        return account;
    }

    /// <summary>The closing entry of a close: dated on the year's last day, marked closing, its description English (decision 22).</summary>
    private static JournalEntry Entry(FiscalYearState year, YearEndClosing closing)
    {
        var currency = new Currency(closing.Currency, closing.Decimals);
        return new JournalEntry(
            year.End,
            closing.Lines.Select(l => new JournalLine(l.Account, new Money(l.Amount, currency), new Dimensions(l.Global1, l.Global2, l.Global3, l.Global4))),
            closing.DocumentNo,
            $"Year-end close {Day(year.Start)}–{Day(year.End)}",
            closing: true);
    }

    /// <summary><c>YE{end yyyy-MM}</c> for a year's first close, then <c>/2</c>, <c>/3</c>, … (decision 16).</summary>
    private static string DocumentNo(FiscalYearState year, int close)
    {
        var no = "YE" + year.End.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return close == 1 ? no : no + "/" + close.ToString(CultureInfo.InvariantCulture);
    }

    // ---- year-end.reopen --------------------------------------------------------------------------------------------

    public static Decision ReopenYear(ReopenFiscalYear c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (Year(reads, company, c.Start) is not { } year)
        {
            return Decision.Refuse(YearNotFound(c.Start));
        }

        var stream = LedgerStreams.YearEnd(company, year.Start);
        var state = reads.Get<YearEndState>(stream);
        if (Status(state) is var status && status != YearEndStatus.Closed)
        {
            return Decision.Refuse(status == YearEndStatus.HardClosed ? HardClosed(year) : NotClosed(year));
        }

        if (FiscalYears.Containing(reads, company, year.End.AddDays(1)) is { } next && StatusOf(reads, company, next) != YearEndStatus.Open)
        {
            return Decision.Refuse(LaterYearClosed(year, next));
        }

        if (PersonOnly(reads, year) is { } personOnly)
        {
            return Decision.Refuse(personOnly);
        }

        return Decision.Emit(stream, new YearReopened(year.Start, year.End, state!.DocumentNo, c.Reason?.Trim() ?? ""));
    }

    // ---- year-end.reverse-closing -----------------------------------------------------------------------------------

    public static Decision ReverseClosing(ReverseYearEndClosing c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (Year(reads, company, c.Start) is not { } year)
        {
            return Decision.Refuse(YearNotFound(c.Start));
        }

        var stream = LedgerStreams.YearEnd(company, year.Start);
        if (reads.Get<YearEndState>(stream) is not { PendingReversal: true, DocumentNo: { } documentNo }
            || reads.Get<YearEndClosing>(ClosingOf(company, year.Start)) is not { } holding
            || holding.DocumentNo != documentNo)
        {
            return Decision.Refuse(Error(
                YearEndErrors.NothingToReverse,
                $"The fiscal year {Range(year)} has no closing entry waiting to be reversed; year-end.reopen reverses it.",
                "reversal-pending",
                year,
                null));
        }

        // JournalEntry.Reverse of the holding entry: the same date and document number, and the closing mark.
        return Decision
            .Emit(stream, new YearClosingReversed(year.Start, documentNo))
            .AndPost(Entry(year, holding).Reverse(year.End));
    }

    // ---- year-end.hard-close ----------------------------------------------------------------------------------------

    public static Decision HardCloseYear(HardCloseFiscalYear c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (Year(reads, company, c.Start) is not { } year)
        {
            return Decision.Refuse(YearNotFound(c.Start));
        }

        var stream = LedgerStreams.YearEnd(company, year.Start);
        if (Status(reads.Get<YearEndState>(stream)) is var status && status != YearEndStatus.Closed)
        {
            return Decision.Refuse(status == YearEndStatus.HardClosed ? HardClosed(year) : NotClosed(year));
        }

        if (FiscalYears.Containing(reads, company, year.Start.AddDays(-1)) is { } previous && StatusOf(reads, company, previous) != YearEndStatus.HardClosed)
        {
            return Decision.Refuse(Error(
                YearEndErrors.PreviousYearNotHardClosed,
                $"The previous fiscal year {Range(previous)} is not hard-closed.",
                "previous-year-hard-closed",
                year,
                Suggest<HardCloseFiscalYear>($"Hard-close the fiscal year {Range(previous)} first."),
                ("previous", Day(previous.Start))));
        }

        if (PersonOnly(reads, year) is { } personOnly)
        {
            return Decision.Refuse(personOnly);
        }

        return Decision.Emit(stream, new YearHardClosed(year.Start, year.End, c.Reason?.Trim() ?? ""));
    }

    // ---- the state --------------------------------------------------------------------------------------------------

    /// <summary>The fold of <see cref="LedgerStreams.YearEnd"/>.</summary>
    public static YearEndState? Apply(YearEndState? state, Event e) => e switch
    {
        YearClosed closed => new YearEndState(closed.Start, closed.End, YearEndStatus.Closed, closed.Close, closed.DocumentNo, PendingReversal: false),
        YearReopened reopened when state is not null => state with { Status = YearEndStatus.Open, PendingReversal = reopened.DocumentNo is not null },
        YearClosingReversed when state is not null => state with { PendingReversal = false, DocumentNo = null },
        YearHardClosed when state is not null => state with { Status = YearEndStatus.HardClosed },
        _ => state,
    };

    private static YearEndStatus Status(YearEndState? state) => state?.Status ?? YearEndStatus.Open;

    /// <summary>The status of a fiscal year as of the plan's earlier steps (a version read of its year-end stream).</summary>
    internal static YearEndStatus StatusOf(IReadContext reads, CompanyId company, FiscalYearState year) =>
        Status(reads.Get<YearEndState>(LedgerStreams.YearEnd(company, year.Start)));

    // ---- reactors ---------------------------------------------------------------------------------------------------

    /// <summary>After <c>year-end.closed</c>: <c>period.close</c> of the year's last period, in the same plan (decision 10).</summary>
    internal sealed class CloseReactor : ISyncReactor<YearClosed>
    {
        public IEnumerable<Command> React(YearClosed @event, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(@event);
            ArgumentNullException.ThrowIfNull(reads);
            return LastPeriod(reads, @event.Start, @event.End) is { } last
                ? [new ClosePeriod(StepId(reads, "year-end-close-period", @event.Start, @event.Close), last)]
                : [];
        }
    }

    /// <summary>
    /// After <c>year-end.reopened</c>: <c>period.reopen</c> of the year's last period, then <c>year-end.reverse-closing</c>
    /// when a closing entry holds (decision 13). Both run in the reopen's plan.
    /// </summary>
    internal sealed class ReopenReactor : ISyncReactor<YearReopened>
    {
        public IEnumerable<Command> React(YearReopened @event, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(@event);
            ArgumentNullException.ThrowIfNull(reads);
            var closes = reads.Get<YearEndState>(LedgerStreams.YearEnd(reads.Context.Company, @event.Start))?.Closes ?? 0;
            var steps = new List<Command>();
            if (LastPeriod(reads, @event.Start, @event.End) is { } last)
            {
                steps.Add(new ReopenPeriod(StepId(reads, "year-end-reopen-period", @event.Start, closes), last));
            }

            if (@event.DocumentNo is not null)
            {
                steps.Add(new ReverseYearEndClosing(StepId(reads, "year-end-reverse-closing", @event.Start, closes), @event.Start));
            }

            return steps;
        }
    }

    /// <summary>The start of the year's last period (the one ending on its last day), or null when no period ends on it.</summary>
    private static DateOnly? LastPeriod(IReadContext reads, DateOnly start, DateOnly end) =>
        reads.Use<PeriodCalendar, DateOnly?>(Periods.Calendar(reads.Context.Company), cal => cal?.Periods.LastOrDefault(p => start <= p.Start && p.End == end)?.Start);

    /// <summary>A follow-up's command id: one per year and close, so a later close or reopen of the same year gets new ones.</summary>
    private static Guid StepId(IReadContext reads, string kind, DateOnly start, int close) =>
        DerivedIds.For(reads.Context.Tenant, kind, reads.Context.Company.Value.ToString("D"), Day(start), close.ToString(CultureInfo.InvariantCulture));

    // ---- validators -------------------------------------------------------------------------------------------------

    /// <summary>
    /// On <c>period.reopen</c>: a period of a closed or hard-closed year is not reopened, except by the reopen plan's own
    /// step (its <c>year-end.reopened</c> came first, so the year is open again).
    /// </summary>
    internal sealed class PeriodReopenValidator : ICommandValidator<ReopenPeriod>
    {
        public IEnumerable<TypedError> Validate(ReopenPeriod command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            var company = reads.Context.Company;
            if (FiscalYears.Containing(reads, company, command.Start) is not { } year)
            {
                return [];
            }

            return StatusOf(reads, company, year) switch
            {
                YearEndStatus.Closed =>
                [
                    Error(
                        YearEndErrors.YearClosed,
                        $"The period starting {Day(command.Start)} is in the closed fiscal year {Range(year)}; its periods cannot be reopened.",
                        "year-open",
                        year,
                        Suggest<ReopenFiscalYear>($"Reopen the fiscal year {Range(year)}: it reopens its last period."),
                        ("year", Day(year.Start))),
                ],
                YearEndStatus.HardClosed => [HardClosed(year)],
                _ => [],
            };
        }
    }

    /// <summary>
    /// On <c>company.open-fiscal-year</c>: a year is not opened before a closed or hard-closed one (decision 12), so years
    /// close in order. The year after the new one is the one containing the new year's end + 1.
    /// </summary>
    internal sealed class OpenYearValidator : ICommandValidator<OpenFiscalYear>
    {
        public IEnumerable<TypedError> Validate(OpenFiscalYear command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            var company = reads.Context.Company;
            var year = new FiscalYearState(command.Start, FiscalYears.End(command.Start));
            return FiscalYears.Containing(reads, company, year.End.AddDays(1)) is { } next && StatusOf(reads, company, next) != YearEndStatus.Open
                ? [LaterYearClosed(year, next)]
                : [];
        }
    }

    // ---- errors -----------------------------------------------------------------------------------------------------

    /// <summary>The fiscal year starting exactly on <paramref name="start"/>, or null.</summary>
    private static FiscalYearState? Year(IReadContext reads, CompanyId company, DateOnly start) =>
        FiscalYears.Containing(reads, company, start) is { } year && year.Start == start ? year : null;

    private static TypedError YearNotFound(DateOnly start) => new(
        YearEndErrors.YearNotFound,
        $"No fiscal year starts on {Day(start)}.",
        "start",
        "fiscal-year-exists",
        Suggest<OpenFiscalYear>($"Give the first day of a fiscal year, or open the fiscal year covering {Day(start)} first."),
        ErrorArgs.Of(("start", Day(start))));

    private static TypedError HardClosed(FiscalYearState year) =>
        Error(YearEndErrors.YearHardClosed, $"The fiscal year {Range(year)} is hard-closed and can never be reopened.", "year-not-hard-closed", year, null);

    private static TypedError NotClosed(FiscalYearState year) =>
        Error(YearEndErrors.NotClosed, $"The fiscal year {Range(year)} is not closed.", "year-closed", year, Suggest<CloseFiscalYear>($"Close the fiscal year {Range(year)} first."));

    private static TypedError LaterYearClosed(FiscalYearState year, FiscalYearState next) => Error(
        YearEndErrors.LaterYearClosed,
        $"The next fiscal year {Range(next)} is closed.",
        "later-year-open",
        year,
        Suggest<ReopenFiscalYear>($"Reopen the fiscal year {Range(next)} first."),
        ("next", Day(next.Start)));

    /// <summary>Reopen and hard close are a person's decision (decision 15): an agent, a service or the system is refused.</summary>
    private static TypedError? PersonOnly(IReadContext reads, FiscalYearState year) =>
        reads.Context.Actor.Kind == ActorKind.Person
            ? null
            : Error(YearEndErrors.PersonOnly, $"Only a person can reopen or hard-close the fiscal year {Range(year)}.", "person-only", year, null);

    /// <summary>An error with field <c>start</c> and the year's <c>from</c> and <c>to</c> plus <paramref name="more"/>.</summary>
    private static TypedError Error(string code, string message, string rule, FiscalYearState year, SuggestedCommand? suggestion, params (string Name, string? Value)[] more) =>
        new(code, message, "start", rule, suggestion, Args(year, more));

    private static IReadOnlyDictionary<string, string>? Args(FiscalYearState year, params (string Name, string? Value)[] more) =>
        ErrorArgs.Of([("from", Day(year.Start)), ("to", Day(year.End)), .. more]);

    private static SuggestedCommand Suggest<TCommand>(string reason)
        where TCommand : Command => new(LedgerRules.Name<TCommand>(), reason);

    private static string CategoryCode(AccountCategory category) => category.ToString().ToLowerInvariant();

    private static string Range(FiscalYearState year) => Day(year.Start) + "–" + Day(year.End);

    private static string Day(DateOnly date) => ErrorArgs.Date(date);
}
