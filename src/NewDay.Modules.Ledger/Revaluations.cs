using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;

namespace NewDay.Modules.Ledger;

/// <summary>
/// Period-end exchange-rate revaluation of open foreign-currency invoices and credit memos (spec month-end §4, #69).
/// Pure: the open items, rates, periods and setup are read through the context.
/// </summary>
internal static class Revaluations
{
    public static Decision Post(PostRevaluation c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (LedgerRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return Decision.Refuse(LedgerRules.CompanyNotFound());
        }

        var date = c.PostingDate;
        var period = reads.Use<PeriodCalendar, (DateOnly Start, DateOnly End)?>(
            Periods.Calendar(company),
            cal => cal?.Find(date) is { } p ? (p.Start, p.End) : null);
        if (period is not { } found || found.End != date)
        {
            return Decision.Refuse(new TypedError(
                LedgerErrors.NotPeriodEnd,
                FormattableString.Invariant($"{date:yyyy-MM-dd} is not the last day of an accounting period."),
                "postingDate",
                "revaluation-at-period-end",
                args: ErrorArgs.Of(("date", ErrorArgs.Date(date)))));
        }

        // One revaluation per date among those that hold; reading the row makes two racers of one date conflict.
        foreach (var no in reads.Get<LedgerNumbers>(LedgerIndexes.RevaluationDate(company, date))?.Nos ?? [])
        {
            if (reads.Get<RevaluationState>(LedgerStreams.Revaluation(company, no)) is { Reversed: false })
            {
                return Decision.Refuse(new TypedError(
                    LedgerErrors.AlreadyPosted,
                    FormattableString.Invariant($"{date:yyyy-MM-dd} was already revalued as {no}."),
                    "postingDate",
                    "revaluation-once-per-date",
                    new SuggestedCommand(LedgerRules.Name<ReverseRevaluation>(), $"Reverse {no} first to revalue again."),
                    ErrorArgs.Of(("no", no))));
            }
        }

        var (items, missing) = Compute(company, accounting, date, "postingDate", reads);
        var errors = missing.Select(m => m.Error).ToList();
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        if (items.Count == 0)
        {
            return Decision.Refuse(new TypedError(
                LedgerErrors.NothingToRevalue,
                FormattableString.Invariant($"No open foreign-currency item has an exchange difference on {date:yyyy-MM-dd}."),
                "postingDate",
                "revaluation-has-differences"));
        }

        var gains = items.Where(i => i.Difference > 0m).Sum(i => i.Difference);
        var losses = -items.Where(i => i.Difference < 0m).Sum(i => i.Difference);
        var setup = reads.Get<LedgerSetupState>(LedgerStreams.Setup(company));
        var gainsAccount = gains == 0m ? null : SetupAccount(company, setup?.UnrealizedGainsAccount, "unrealised gains", reads, errors);
        var lossesAccount = losses == 0m ? null : SetupAccount(company, setup?.UnrealizedLossesAccount, "unrealised losses", reads, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var accounts = new RevaluationAccounts(gainsAccount, lossesAccount);
        var currencies = CurrenciesOf(company, accounting, items.Select(i => i.Currency), reads);
        var reversalDate = date.AddDays(1);
        var series = reads.SeriesFor(new NumberSeriesRequest(
            company, LedgerNumberSeries.RevaluationKind, LedgerNumberSeries.Revaluation, LedgerRules.Name<PostRevaluation>(), date, date, null, null, null));
        return Decision.WithNumber(series, no =>
        {
            var posted = new RevaluationPosted(no.Value, date, reversalDate, items, gains, losses);
            var entry = Entry(posted, accounts, accounting, currencies);
            return Decision
                .Emit(LedgerStreams.Revaluation(company, no.Value), posted)
                .AndSave(LedgerIndexes.RevaluationAccountsOf(company, no.Value), accounts)
                .AndPost(entry)
                .AndPost(LedgerRules.Negate(entry, reversalDate));
        });
    }

    public static Decision Reverse(ReverseRevaluation c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (LedgerRules.AccountingCurrency(company, reads) is not { } accounting)
        {
            return Decision.Refuse(LedgerRules.CompanyNotFound());
        }

        var state = string.IsNullOrWhiteSpace(c.RevaluationNo) ? null : reads.Get<RevaluationState>(LedgerStreams.Revaluation(company, c.RevaluationNo));
        if (state is null)
        {
            return Decision.Refuse(new TypedError(
                LedgerErrors.RevaluationNotFound,
                $"There is no revaluation with the number '{c.RevaluationNo}'.",
                "revaluationNo",
                "revaluation-exists",
                args: ErrorArgs.Of(("no", c.RevaluationNo))));
        }

        if (state.Reversed)
        {
            return Decision.Refuse(new TypedError(
                LedgerErrors.RevaluationAlreadyReversed,
                $"Revaluation {state.Revaluation.No} has already been reversed.",
                "revaluationNo",
                "reverse-once"));
        }

        var posted = state.Revaluation;
        var accounts = reads.Get<RevaluationAccounts>(LedgerIndexes.RevaluationAccountsOf(company, posted.No))
            ?? throw new InvalidOperationException($"Revaluation {posted.No} has no record of its accounts; every revaluation saves one.");
        var entry = Entry(posted, accounts, accounting, CurrenciesOf(company, accounting, posted.Items.Select(i => i.Currency), reads));

        // Both entries are negated on their own dates: the revaluation's, and its automatic reversal's.
        return Decision
            .Emit(LedgerStreams.Revaluation(company, posted.No), new RevaluationReversed(posted.No))
            .AndPost(LedgerRules.Negate(entry, posted.PostingDate))
            .AndPost(new JournalEntry(posted.ReversalDate, entry.Lines, entry.DocumentNo, entry.Description));
    }

    /// <summary>
    /// The revaluation's entry on its date: a line per item on its control account naming its party (text: the item's
    /// document number; source amount 0 in its currency, as its foreign-currency balance does not change), then the
    /// unrealised gains credited and the unrealised losses debited.
    /// </summary>
    private static JournalEntry Entry(RevaluationPosted posted, RevaluationAccounts accounts, Currency accounting, Dictionary<string, Currency> currencies)
    {
        var lines = posted.Items
            .Select(i => new JournalLine(
                i.Account,
                new Money(i.Difference, accounting),
                Dimensions.None,
                SourceAmount: new Money(0m, currencies[i.Currency]),
                Description: i.DocumentNo,
                Party: i.Party))
            .ToList();
        if (posted.Gains != 0m)
        {
            lines.Add(new JournalLine(accounts.GainsAccount!, new Money(-posted.Gains, accounting), Dimensions.None, Description: posted.No));
        }

        if (posted.Losses != 0m)
        {
            lines.Add(new JournalLine(accounts.LossesAccount!, new Money(posted.Losses, accounting), Dimensions.None, Description: posted.No));
        }

        return new JournalEntry(posted.PostingDate, lines, posted.No, "Exchange-rate revaluation");
    }

    /// <summary>
    /// What <c>revaluation.post</c> on <paramref name="date"/> would revalue now: every open invoice and credit memo in a
    /// foreign currency with a usable rate whose difference is not zero, in line order (currency, then document number),
    /// and the currencies with open items but no usable rate (with the rate lookup's error). The close blocker (spec
    /// period-close decision 13) compares a holding revaluation with exactly this, so the blocker and its fix cannot
    /// disagree.
    /// </summary>
    internal static (IReadOnlyList<RevaluedItem> Items, IReadOnlyList<(string Currency, TypedError Error)> Missing) Compute(
        CompanyId company, Currency accounting, DateOnly date, string field, IReadContext reads)
    {
        var missing = new List<(string, TypedError)>();
        var items = new List<RevaluedItem>();
        foreach (var currency in ForeignCurrencies(company, accounting, reads))
        {
            var open = OpenItemsOn(company, currency, date, reads);
            if (open.Count == 0)
            {
                continue;
            }

            var rate = ExchangeRates.Lookup(company, currency, date, field, reads);
            if (rate.Error is { } rateError)
            {
                missing.Add((currency, rateError));
                continue;
            }

            foreach (var (item, remaining, remainingAccounting) in open)
            {
                var revalued = decimal.Round(remaining * rate.Rate, accounting.Decimals, MidpointRounding.AwayFromZero);
                var difference = revalued - remainingAccounting;
                if (difference != 0m)
                {
                    items.Add(new RevaluedItem(item.DocumentNo, item.Party, item.Account, item.Currency, remaining, remainingAccounting, rate.Rate, revalued, difference));
                }
            }
        }

        items.Sort((a, b) => string.CompareOrdinal(a.Currency, b.Currency) is var byCurrency and not 0 ? byCurrency : string.CompareOrdinal(a.DocumentNo, b.DocumentNo));
        return (items, missing);
    }

    /// <summary>The currencies the company created other than its base currency (a row the ledger keeps).</summary>
    private static IEnumerable<string> ForeignCurrencies(CompanyId company, Currency accounting, IReadContext reads) =>
        (reads.Get<LedgerCurrencies>(LedgerIndexes.Currencies(company))?.Codes ?? [])
            .Where(code => !string.Equals(code, accounting.Code, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);

    /// <summary>
    /// The invoices and credit memos in <paramref name="currency"/> open on <paramref name="date"/>, with what was open
    /// of them on that date: posted on or before it, not reversed on or before it, minus the settlements dated on or
    /// before it that were not unapplied on or before it. Read month by month from the first accounting period on.
    /// </summary>
    private static List<(OpenItemOpened Item, decimal Remaining, decimal RemainingAccounting)> OpenItemsOn(CompanyId company, string currency, DateOnly date, IReadContext reads)
    {
        var open = new List<(OpenItemOpened, decimal, decimal)>();
        var first = reads.Use<PeriodCalendar, DateOnly?>(Periods.Calendar(company), cal => cal is { Periods.Count: > 0 } ? cal.Periods[0].Start : null);
        if (first is not { } start)
        {
            return open;
        }

        for (var month = new DateOnly(start.Year, start.Month, 1); month <= date; month = month.AddMonths(1))
        {
            foreach (var no in reads.Get<LedgerNumbers>(LedgerIndexes.CurrencyItems(company, currency, month))?.Nos ?? [])
            {
                if (reads.Get<OpenItemState>(PaymentStreams.OpenItem(company, no)) is not { } state
                    || state.Item.Role == OpenItemRole.Payment
                    || state.Item.PostingDate > date
                    || state.ReversedOn <= date)
                {
                    continue;
                }

                var held = state.Settlements.Where(s => s.PostingDate <= date && !(s.UnappliedOn <= date)).ToArray();
                var remaining = state.Item.Amount - held.Sum(s => s.Amount);
                var remainingAccounting = state.Item.AmountAccounting - held.Sum(s => s.AmountAccounting);
                if (remaining != 0m)
                {
                    open.Add((state.Item, remaining, remainingAccounting));
                }
            }
        }

        return open;
    }

    /// <summary>The currencies of the items with their precision (a value read of each currency).</summary>
    private static Dictionary<string, Currency> CurrenciesOf(CompanyId company, Currency accounting, IEnumerable<string> codes, IReadContext reads)
    {
        var currencies = new Dictionary<string, Currency>(StringComparer.Ordinal);
        foreach (var code in codes.Distinct(StringComparer.Ordinal))
        {
            var decimals = code == accounting.Code
                ? accounting.Decimals
                : reads.Use<CurrencyState, int?>(FinanceStreams.Currency(company, code), s => s?.Decimals)
                    ?? throw new InvalidOperationException($"Currency {code} no longer exists; currencies are never deleted.");
            currencies[code] = new Currency(code, decimals);
        }

        return currencies;
    }

    /// <summary>An account of the ledger setup the revaluation needs: set, existing, open for posting.</summary>
    private static string? SetupAccount(CompanyId company, string? account, string what, IReadContext reads, List<TypedError> errors)
    {
        if (account is null)
        {
            errors.Add(new TypedError(
                FinanceErrors.SetupMissingAccount,
                $"The ledger setup has no {what} account.",
                "postingDate",
                "revaluation-account-set",
                new SuggestedCommand(LedgerRules.Name<SetLedgerSetup>(), $"Set the {what} account of the ledger setup.")));
            return null;
        }

        if (PostingSetup.DirectPostingAccount(company, account, "postingDate", reads).Error is { } error)
        {
            errors.Add(error);
            return null;
        }

        return account;
    }
}
