using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Ledger;

/// <summary>Journal lines checked and resolved: the dimensions of each line and the new dimension sets to register.</summary>
/// <param name="Dimensions">The dimensions of each line, in line order; empty when a line was refused.</param>
/// <param name="Registrations">The registrations of dimension sets used for the first time, once per set.</param>
internal sealed record CheckedLines(IReadOnlyList<Dimensions> Dimensions, IReadOnlyList<EmittedEvent> Registrations);

/// <summary>Checks, lookups and entry building shared by the ledger handlers. Pure; reads through the context.</summary>
internal static partial class LedgerRules
{
    /// <summary>Journal amounts stay below this, like payment amounts.</summary>
    public const decimal MaxAmount = 1_000_000_000_000m;

    /// <summary>The contract name of a command type.</summary>
    public static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    /// <summary>The company's accounting currency, or null when the company has not been created (a value read).</summary>
    public static Currency? AccountingCurrency(CompanyId company, IReadContext reads) =>
        reads.Use<CompanyState, (string Code, int Decimals)?>(FinanceStreams.Company(company), s => s is null ? null : (s.BaseCurrency, s.BaseCurrencyDecimals)) is { } c
            ? new Currency(c.Code, c.Decimals)
            : null;

    /// <summary>The refusal for a command whose company does not exist (finance's code).</summary>
    public static TypedError CompanyNotFound() => new(
        FinanceErrors.CompanyNotFound,
        "The company of this context has not been created.",
        rule: "company-exists",
        suggestion: new SuggestedCommand(Name<CreateCompany>(), "Create the company first."));

    /// <summary>
    /// Recurring journals are a person's to post and to shape (spec decision 16, G52; agent-journals decision 9): an agent,
    /// also one acting for a person, is refused, since a template is posted later with nobody looking. A schedule runs as
    /// its owner, so a person's schedule still posts. An agent's <c>journal.post</c> and <c>journal.reverse</c> are not refused:
    /// their class <see cref="ConsequenceClass.ManualJournal"/> makes them wait for a person.
    /// </summary>
    public static TypedError? PersonOnly(IReadContext reads) =>
        reads.Context.Actor.Kind == ActorKind.Agent
            ? new TypedError(LedgerErrors.PersonOnly, "Only a person can post a recurring journal or change its template.", rule: "journal-by-a-person")
            : null;

    /// <summary>True for a recurring journal code: 1–20 upper-case letters, digits and hyphens.</summary>
    public static bool IsCode(string? code) => code is not null && CodePattern().IsMatch(code);

    /// <summary>
    /// The accounts only documents post to: every receivables account a customer posting group, payables account a
    /// vendor posting group and VAT account a tax category ever named (spec G7, G8; remembered, decision 17 and G19).
    /// </summary>
    public static HashSet<string> ControlAccounts(CompanyId company, IReadContext reads)
    {
        var accounts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (created, updated) in LedgerIndexes.UseCategories)
        {
            foreach (var category in new[] { created, updated })
            {
                accounts.UnionWith((reads.Get<AccountUses>(LedgerIndexes.UsesOf(category, company))?.Uses ?? []).SelectMany(u => u.Accounts));
            }
        }

        return accounts;
    }

    /// <summary>
    /// Checks a journal's or a template's description and lines (spec G5–G8): a description, at least one line, each
    /// amount not zero and at currency precision, each account not a control account and open for direct posting,
    /// each line's dimensions known; the lines sum to zero, checked only when every amount is valid. Adds the errors
    /// to <paramref name="errors"/>.
    /// </summary>
    public static CheckedLines CheckLines(
        CompanyId company,
        Currency accounting,
        string? description,
        IReadOnlyList<JournalLineInput>? lines,
        IReadContext reads,
        List<TypedError> errors)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            errors.Add(new TypedError(LedgerErrors.DescriptionRequired, "Say what the entry is for.", "description", "journal-description-required"));
        }

        if (lines is not { Count: > 0 })
        {
            errors.Add(new TypedError(LedgerErrors.NoLines, "The entry has no lines.", "lines", "journal-has-lines"));
            return new CheckedLines([], []);
        }

        var controls = ControlAccounts(company, reads);
        var dimensions = new List<Dimensions>();
        var registrations = new List<EmittedEvent>();
        var amountsValid = true;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var path = string.Create(CultureInfo.InvariantCulture, $"lines[{i}]");
            if (line is null)
            {
                errors.Add(new TypedError(LedgerErrors.AmountInvalid, "A line is missing.", path + ".amount", "journal-amount-valid"));
                amountsValid = false;
                continue;
            }

            if (line.Amount == 0m || Math.Abs(line.Amount) >= MaxAmount || decimal.Round(line.Amount, accounting.Decimals) != line.Amount)
            {
                errors.Add(new TypedError(
                    LedgerErrors.AmountInvalid,
                    FormattableString.Invariant($"A line amount must not be zero, must be below {MaxAmount} and have at most {accounting.Decimals} decimals ({accounting.Code}); got {line.Amount}."),
                    path + ".amount",
                    "journal-amount-valid"));
                amountsValid = false;
            }

            var account = line.Account ?? "";
            if (controls.Contains(account))
            {
                errors.Add(new TypedError(
                    LedgerErrors.ControlAccount,
                    $"Account {account} is a receivables, payables or VAT account; only documents post to it.",
                    path + ".account",
                    "journal-no-control-account",
                    args: ErrorArgs.Of(("account", account))));
            }
            else if (PostingSetup.DirectPostingAccount(company, account, path + ".account", reads).Error is { } accountError)
            {
                errors.Add(accountError);
            }

            if (line.Dimensions is { Count: > 0 } values)
            {
                var resolved = DimensionSets.Resolve(company, values, path + ".dimensions", reads);
                errors.AddRange(resolved.Errors);
                dimensions.Add(resolved.Dimensions ?? Dimensions.None);
                if (resolved.Registration is { } registration && registrations.All(r => r.Stream != registration.Stream))
                {
                    registrations.Add(registration);
                }
            }
            else
            {
                dimensions.Add(Dimensions.None);
            }
        }

        if (amountsValid && lines.Sum(l => l.Amount) is var difference && difference != 0m)
        {
            errors.Add(new TypedError(
                LedgerErrors.Unbalanced,
                $"The lines do not balance; the difference is {Text(difference, accounting.Decimals)} {accounting.Code}.",
                "lines",
                "journal-balances",
                args: ErrorArgs.Of(("difference", Text(difference, accounting.Decimals)))));
        }

        return new CheckedLines(dimensions, registrations);
    }

    /// <summary>
    /// The period rule for a date a command posts on, reported on <paramref name="field"/>: the same verdict and codes as
    /// the kernel's check of journal entries (a value read of the calendar).
    /// </summary>
    public static TypedError? CheckPeriod(CompanyId company, DateOnly date, string commandName, string field, IReadContext reads)
    {
        var verdict = reads.Use<PeriodCalendar, PeriodVerdict>(Periods.Calendar(company), c => PeriodCalendar.Check(c, date, commandName));
        if (verdict.Allowed)
        {
            return null;
        }

        var error = PeriodRefusals.Of(date, verdict, reads.PeriodOpenerCommand);
        return new TypedError(error.Code, error.Message, field, error.Rule, error.Suggestion, error.Args);
    }

    /// <summary>
    /// The entry of journal lines on <paramref name="date"/>, numbered <paramref name="no"/>: each line in the base
    /// currency with its dimensions, its text or else the journal's description; negated when <paramref name="negate"/>.
    /// </summary>
    public static JournalEntry Entry(
        DateOnly date,
        string no,
        string description,
        IReadOnlyList<JournalLineInput> lines,
        IReadOnlyList<Dimensions> dimensions,
        Currency accounting,
        bool negate)
    {
        var sign = negate ? -1m : 1m;
        return new JournalEntry(
            date,
            lines.Select((l, i) => new JournalLine(
                l.Account,
                new Money(sign * l.Amount, accounting),
                dimensions[i],
                Description: string.IsNullOrWhiteSpace(l.Description) ? description : l.Description)),
            no,
            description);
    }

    /// <summary>An entry with every line negated (amounts and source amounts), on <paramref name="date"/>.</summary>
    public static JournalEntry Negate(JournalEntry entry, DateOnly date) =>
        new(
            date,
            entry.Lines.Select(l => l with
            {
                Amount = new Money(-l.Amount.Amount, l.Amount.Currency),
                SourceAmount = l.SourceAmount is { } source ? new Money(-source.Amount, source.Currency) : null,
            }),
            entry.DocumentNo,
            entry.Description);

    /// <summary>An amount at a precision, e.g. <c>0.01</c>.</summary>
    public static string Text(decimal amount, int decimals) =>
        decimal.Round(amount, decimals, MidpointRounding.AwayFromZero).ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Z0-9-]{1,20}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex CodePattern();
}
