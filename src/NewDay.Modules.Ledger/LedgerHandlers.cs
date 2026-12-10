using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Ledger;

/// <summary>
/// The handlers of the ledger commands (spec docs/specs/slice-4/month-end.md). Pure: the command and what it reads in,
/// a decision out; simulate and execute run them alike.
/// </summary>
internal static class LedgerHandlers
{
    public static Decision PostJournal(PostJournal c, IReadContext reads)
    {
        if (LedgerRules.PersonOnly(reads) is { } personOnly)
        {
            return Decision.Refuse(personOnly);
        }

        var company = reads.Context.Company;
        if (LedgerRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return Decision.Refuse(LedgerRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        var lines = LedgerRules.CheckLines(company, accounting, c.Description, c.Lines, reads, errors);
        if (c.ReverseOn is { } reverseOn)
        {
            if (reverseOn <= c.PostingDate)
            {
                errors.Add(new TypedError(
                    LedgerErrors.ReverseDateInvalid,
                    FormattableString.Invariant($"The reversal date {reverseOn:yyyy-MM-dd} must be after the posting date {c.PostingDate:yyyy-MM-dd}."),
                    "reverseOn",
                    "reversal-after-posting"));
            }
            else if (LedgerRules.CheckPeriod(company, reverseOn, LedgerRules.Name<PostJournal>(), "reverseOn", reads) is { } periodError)
            {
                errors.Add(periodError);
            }
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Post(company, accounting, c.PostingDate, c.Description, c.Lines, lines, c.ReverseOn, null, LedgerRules.Name<PostJournal>(), reads);
    }

    public static Decision ReverseJournal(ReverseJournal c, IReadContext reads)
    {
        if (LedgerRules.PersonOnly(reads) is { } personOnly)
        {
            return Decision.Refuse(personOnly);
        }

        var company = reads.Context.Company;
        if (LedgerRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return Decision.Refuse(LedgerRules.CompanyNotFound());
        }

        var state = string.IsNullOrWhiteSpace(c.JournalNo) ? null : reads.Get<JournalState>(LedgerStreams.Journal(company, c.JournalNo));
        if (state is null)
        {
            return Decision.Refuse(new TypedError(
                LedgerErrors.JournalNotFound,
                $"There is no general journal with the number '{c.JournalNo}'.",
                "journalNo",
                "journal-exists",
                args: ErrorArgs.Of(("no", c.JournalNo))));
        }

        var journal = state.Journal;
        if (state.ReversedOn is { } reversedOn)
        {
            return Decision.Refuse(new TypedError(
                LedgerErrors.AlreadyReversed,
                FormattableString.Invariant($"Journal {journal.No} was already reversed on {reversedOn:yyyy-MM-dd}."),
                "journalNo",
                "reverse-once"));
        }

        if (c.PostingDate < journal.PostingDate)
        {
            return Decision.Refuse(new TypedError(
                LedgerErrors.ReverseBeforePosting,
                FormattableString.Invariant($"The reversal cannot be dated before the journal ({journal.PostingDate:yyyy-MM-dd})."),
                "postingDate",
                "reverse-on-or-after-posting"));
        }

        if (journal.ReverseOn is { } reversesOn && c.PostingDate >= reversesOn)
        {
            return Decision.Refuse(new TypedError(
                LedgerErrors.ReverseAfterAutomaticReversal,
                FormattableString.Invariant($"{journal.No} already reversed itself on {reversesOn:yyyy-MM-dd}; reverse it before that day."),
                "postingDate",
                "reverse-before-automatic-reversal",
                args: ErrorArgs.Of(("no", journal.No), ("reverseOn", ErrorArgs.Date(reversesOn)))));
        }

        // The lines' dimensions as the journal posted them, global slots included (spec G18).
        var kept = reads.Get<JournalDimensions>(LedgerIndexes.JournalDimensionsOf(company, journal.No))?.Lines;
        var dimensions = journal.Lines.Select((_, i) => kept is not null && i < kept.Count ? kept[i] : Dimensions.None).ToArray();
        var original = LedgerRules.Entry(journal.PostingDate, journal.No, journal.Description, journal.Lines, dimensions, accounting, negate: false);
        var decision = Decision
            .Emit(LedgerStreams.Journal(company, journal.No), new JournalReversed(journal.No, c.PostingDate))
            .AndPost(LedgerRules.Negate(original, c.PostingDate));

        // A journal that reverses itself on a later day (spec G17): its automatic reversal is undone too, on its own
        // date, so the journal's net effect on every account is zero (spec decision 5).
        return journal.ReverseOn is { } automatic
            ? decision.AndPost(new JournalEntry(automatic, original.Lines, original.DocumentNo, original.Description))
            : decision;
    }

    public static Decision CreateRecurring(CreateRecurringJournal c, IReadContext reads)
    {
        if (LedgerRules.PersonOnly(reads) is { } personOnly)
        {
            return Decision.Refuse(personOnly);
        }

        var company = reads.Context.Company;
        if (LedgerRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return Decision.Refuse(LedgerRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (!LedgerRules.IsCode(c.Code))
        {
            errors.Add(new TypedError(LedgerErrors.CodeInvalid, "The code may have 1–20 upper-case letters, digits and hyphens.", "code", "recurring-code-format"));
        }
        else if (reads.Get<RecurringJournalState>(LedgerStreams.RecurringJournal(company, c.Code)) is not null)
        {
            errors.Add(new TypedError(
                LedgerErrors.RecurringExists,
                $"A recurring journal with the code {c.Code} already exists.",
                "code",
                "recurring-code-unique"));
        }

        _ = LedgerRules.CheckLines(company, accounting, c.Description, c.Lines, reads, errors);
        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Save(LedgerStreams.RecurringJournal(company, c.Code), new RecurringJournalState(c.Code, c.Description, [.. c.Lines], c.ReverseNextDay));
    }

    public static Decision UpdateRecurring(UpdateRecurringJournal c, IReadContext reads)
    {
        if (LedgerRules.PersonOnly(reads) is { } personOnly)
        {
            return Decision.Refuse(personOnly);
        }

        var company = reads.Context.Company;
        if (LedgerRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return Decision.Refuse(LedgerRules.CompanyNotFound());
        }

        var record = LedgerRules.IsCode(c.Code) ? LedgerStreams.RecurringJournal(company, c.Code) : (StreamId?)null;
        var current = record is { } stream ? reads.Get<RecurringJournalState>(stream) : null;
        if (current is null)
        {
            return Decision.Refuse(RecurringNotFound(c.Code));
        }

        var errors = new List<TypedError>();
        if (c.ExpectedVersion is { } expected && VersionConflict(record!.Value, expected, reads) is { } actual)
        {
            // Edit replaces the whole list of lines: a change made meanwhile would be lost silently (spec RJ52).
            errors.Add(new TypedError(
                LedgerErrors.RecurringVersionConflict,
                FormattableString.Invariant($"Recurring journal {current.Code} is at version {actual}, not {expected}; open it again and repeat the change."),
                "expectedVersion",
                "version-current",
                args: ErrorArgs.Of(("code", current.Code), ("version", actual.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        }

        var next = current with
        {
            Description = c.Description ?? current.Description,
            Lines = c.Lines is { } lines ? [.. lines] : current.Lines,
            ReverseNextDay = c.ReverseNextDay ?? current.ReverseNextDay,
        };
        _ = LedgerRules.CheckLines(company, accounting, next.Description, next.Lines, reads, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return SameTemplate(current, next) ? Decision.None : Decision.Save(LedgerStreams.RecurringJournal(company, c.Code), next);
    }

    public static Decision PostRecurring(PostRecurringJournal c, IReadContext reads)
    {
        if (LedgerRules.PersonOnly(reads) is { } personOnly)
        {
            return Decision.Refuse(personOnly);
        }

        var company = reads.Context.Company;
        if (LedgerRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return Decision.Refuse(LedgerRules.CompanyNotFound());
        }

        var template = LedgerRules.IsCode(c.Code) ? reads.Get<RecurringJournalState>(LedgerStreams.RecurringJournal(company, c.Code)) : null;
        if (template is null)
        {
            return Decision.Refuse(RecurringNotFound(c.Code));
        }

        // At most once per template and date among the journals that hold: a manual run and a scheduled run of one day
        // have different command ids. Reading the row makes two racers of one date conflict (spec G24).
        foreach (var no in reads.Get<LedgerNumbers>(LedgerIndexes.RecurringPosted(company, template.Code, c.PostingDate))?.Nos ?? [])
        {
            if (reads.Get<JournalState>(LedgerStreams.Journal(company, no)) is { ReversedOn: null })
            {
                return Decision.Refuse(new TypedError(
                    LedgerErrors.RecurringAlreadyPosted,
                    FormattableString.Invariant($"Recurring journal {template.Code} was already posted for {c.PostingDate:yyyy-MM-dd} as {no}."),
                    "postingDate",
                    "recurring-once-per-date",
                    new SuggestedCommand(LedgerRules.Name<ReverseJournal>(), $"Reverse {no} first if it should be posted again."),
                    ErrorArgs.Of(("code", template.Code), ("date", ErrorArgs.Date(c.PostingDate)), ("no", no))));
            }
        }

        // The template's accounts are checked again: one may have been blocked since it was saved (spec G26).
        var errors = new List<TypedError>();
        var lines = LedgerRules.CheckLines(company, accounting, template.Description, template.Lines, reads, errors);
        DateOnly? reverseOn = template.ReverseNextDay ? c.PostingDate.AddDays(1) : null;
        if (reverseOn is { } nextDay && LedgerRules.CheckPeriod(company, nextDay, LedgerRules.Name<PostRecurringJournal>(), "postingDate", reads) is { } periodError)
        {
            // The command has only the posting date: say that it is the automatic reversal's day that cannot post (G29).
            errors.Add(new TypedError(
                periodError.Code,
                $"The automatic reversal on {ErrorArgs.Date(nextDay)}, the day after the posting date, cannot post: {periodError.Message}",
                periodError.Field,
                periodError.Rule,
                periodError.Suggestion,
                periodError.Args));
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Post(company, accounting, c.PostingDate, template.Description, template.Lines, lines, reverseOn, template.Code, LedgerRules.Name<PostRecurringJournal>(), reads);
    }

    public static Decision PostRevaluation(PostRevaluation command, IReadContext reads) => Revaluations.Post(command, reads);

    public static Decision ReverseRevaluation(ReverseRevaluation command, IReadContext reads) => Revaluations.Reverse(command, reads);

    public static Decision SetSetup(SetLedgerSetup c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (LedgerRules.AccountingCurrency(company, reads) is null)
        {
            return Decision.Refuse(LedgerRules.CompanyNotFound());
        }

        var stream = LedgerStreams.Setup(company);
        var current = reads.Get<LedgerSetupState>(stream);
        var setup = current ?? new LedgerSetupState(null, null, null);
        var errors = new List<TypedError>();
        var controls = LedgerRules.ControlAccounts(company, reads);
        var gains = Account(c.UnrealizedGainsAccount, setup.UnrealizedGainsAccount, "unrealizedGainsAccount");
        var losses = Account(c.UnrealizedLossesAccount, setup.UnrealizedLossesAccount, "unrealizedLossesAccount");
        var result = Account(c.YearEndResultAccount, setup.YearEndResultAccount, "yearEndResultAccount", equity: true);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var next = new LedgerSetupState(gains, losses, result);
        return current == next ? Decision.None : Decision.Save(stream, next);

        // The rules of every setup account (exists, not a control account, open for direct posting); the year-end result
        // account must also be an equity account (spec year-end-close, Setup). The first rule that fails is the error.
        string? Account(string? given, string? kept, string field, bool equity = false)
        {
            if (given is null)
            {
                return kept;
            }

            if (given.Length == 0)
            {
                return null;
            }

            if (controls.Contains(given))
            {
                errors.Add(new TypedError(
                    LedgerErrors.SetupControlAccount,
                    equity
                        ? $"Account {given} is a receivables, payables or VAT account and cannot receive the year's result."
                        : $"Account {given} is a receivables, payables or VAT account and cannot take unrealised exchange differences.",
                    field,
                    equity ? "result-account-not-control" : "unrealized-account-not-control",
                    args: ErrorArgs.Of(("account", given))));
            }
            else if (PostingSetup.DirectPostingAccount(company, given, field, reads).Error is { } error)
            {
                errors.Add(error);
            }
            else if (equity && reads.Use<AccountState, AccountCategory>(FinanceStreams.Account(company, given), a => a!.Category) is var category && category != AccountCategory.Equity)
            {
                var code = category.ToString().ToLowerInvariant();
                errors.Add(new TypedError(
                    YearEndErrors.ResultAccountNotEquity,
                    $"Account {given} is not an equity account ({code}), so it cannot receive the year's result.",
                    field,
                    "result-account-equity",
                    new SuggestedCommand(LedgerRules.Name<SetLedgerSetup>(), "Choose an equity account as the year-end result account."),
                    ErrorArgs.Of(("account", given), ("category", code))));
            }

            return given;
        }
    }

    /// <summary>
    /// Posts checked journal lines as GJ-n (or the series the company's rule <c>numbering.series</c> chooses for
    /// <paramref name="command"/>): <see cref="JournalPosted"/>, the dimension sets used for the first time, the entry on
    /// the posting date and, with <paramref name="reverseOn"/>, its reversal on that date under the same number.
    /// </summary>
    private static Decision Post(
        CompanyId company,
        Currency accounting,
        DateOnly postingDate,
        string description,
        IReadOnlyList<JournalLineInput> lines,
        CheckedLines checkedLines,
        DateOnly? reverseOn,
        string? recurringCode,
        string command,
        IReadContext reads) =>
        Decision.WithNumber(
            reads.SeriesFor(new NumberSeriesRequest(company, LedgerNumberSeries.JournalKind, LedgerNumberSeries.Journal, command, postingDate, postingDate, null, null, null)),
            no =>
        {
            var decision = Decision.Emit(
                LedgerStreams.Journal(company, no.Value),
                new JournalPosted(no.Value, postingDate, description, [.. lines], reverseOn, recurringCode));
            decision = checkedLines.Registrations.Aggregate(decision, (d, r) => d.AndEmit(r.Stream, r.Event));
            if (checkedLines.Dimensions.Any(d => d != Dimensions.None))
            {
                decision = decision.AndSave(LedgerIndexes.JournalDimensionsOf(company, no.Value), new JournalDimensions([.. checkedLines.Dimensions]));
            }

            var entry = LedgerRules.Entry(postingDate, no.Value, description, lines, checkedLines.Dimensions, accounting, negate: false);
            decision = decision.AndPost(entry);
            return reverseOn is { } date ? decision.AndPost(LedgerRules.Negate(entry, date)) : decision;
        });

    /// <summary>
    /// The template's current version when it is not <paramref name="expected"/>, else null. A template's version is the
    /// kernel's record version, which the handler reads through <see cref="IReadContext.GetVersion{TState}"/>: version
    /// <c>v</c> exists exactly when <c>v</c> is at most the current one. The current version is found in O(log n) reads,
    /// and only on a conflict. Pure: the reads are recorded, so a concurrent change reruns the command.
    /// </summary>
    private static long? VersionConflict(StreamId record, long expected, IReadContext reads)
    {
        bool Exists(long version) => version >= 1 && reads.GetVersion<RecurringJournalState>(record, version) is not null;

        if (Exists(expected) && !Exists(expected + 1))
        {
            return null;
        }

        // The record exists (the caller read it), so version 1 does: double up to a version past the current one, then
        // halve the gap.
        long low = 1;
        long high = 2;
        while (Exists(high))
        {
            low = high;
            high *= 2;
        }

        while (high - low > 1)
        {
            var middle = low + ((high - low) / 2);
            if (Exists(middle))
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static bool SameTemplate(RecurringJournalState a, RecurringJournalState b) =>
        a.Code == b.Code
        && a.Description == b.Description
        && a.ReverseNextDay == b.ReverseNextDay
        && a.Lines.Count == b.Lines.Count
        && a.Lines.Zip(b.Lines).All(p =>
            p.First.Account == p.Second.Account
            && p.First.Amount == p.Second.Amount
            && p.First.Description == p.Second.Description
            && (p.First.Dimensions ?? []).SequenceEqual(p.Second.Dimensions ?? []));

    private static TypedError RecurringNotFound(string? code) => new(
        LedgerErrors.RecurringNotFound,
        $"There is no recurring journal with the code '{code}'.",
        "code",
        "recurring-exists",
        new SuggestedCommand(LedgerRules.Name<CreateRecurringJournal>(), "Create the recurring journal first."),
        ErrorArgs.Of(("code", code)));
}
