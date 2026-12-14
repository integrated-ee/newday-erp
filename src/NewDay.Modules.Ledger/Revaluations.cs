using System.Globalization;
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
    /// What <c>revaluation.post</c> on <paramref name="date"/> would revalue now: every invoice and credit memo in a foreign
    /// currency open on the date (spec month-end §4) with a usable rate whose difference is not zero, in line order
    /// (currency, then document number), and the currencies with such items but no usable rate (with the rate lookup's
    /// error), in ordinal order. The close blocker (spec period-close decision 13, month-end decision 28) compares a
    /// holding revaluation with exactly this, so the blocker and its fix cannot disagree.
    /// </summary>
    internal static (IReadOnlyList<RevaluedItem> Items, IReadOnlyList<(string Currency, TypedError Error)> Missing) Compute(
        CompanyId company, Currency accounting, DateOnly date, string field, IReadContext reads)
    {
        var missing = new List<(string, TypedError)>();
        var items = new List<RevaluedItem>();
        foreach (var open in OpenItemsOn(company, accounting.Code, date, reads).GroupBy(i => i.Currency, StringComparer.Ordinal))
        {
            var currency = open.Key;
            var rate = ExchangeRates.Lookup(company, currency, date, field, reads);
            if (rate.Error is { } rateError)
            {
                missing.Add((currency, rateError));
                continue;
            }

            foreach (var item in open)
            {
                var revalued = decimal.Round(item.Remaining * rate.Rate, accounting.Decimals, MidpointRounding.AwayFromZero);
                var difference = revalued - item.RemainingAccounting;
                if (difference != 0m)
                {
                    items.Add(new RevaluedItem(item.DocumentNo, item.Party, item.Account, currency, item.Remaining, item.RemainingAccounting, rate.Rate, revalued, difference));
                }
            }
        }

        items.Sort((a, b) => string.CompareOrdinal(a.Currency, b.Currency) is var byCurrency and not 0 ? byCurrency : string.CompareOrdinal(a.DocumentNo, b.DocumentNo));
        return (items, missing);
    }

    /// <summary>
    /// The invoices and credit memos in a currency other than <paramref name="baseCurrency"/> open on
    /// <paramref name="date"/>, with what was open of them on that date (spec month-end §4's rule: posted on or before it,
    /// not reversed on or before it, minus the settlements dated on or before it that were not unapplied on or before it),
    /// by currency then document number (ordinal). Only the items still open and those with an event from the date's
    /// month on can be open on it (spec §6 decision 24), so it reads the 16 open rows, the activity rows of the
    /// months they select, and those items; each as a value of only what it uses (decision 25).
    /// </summary>
    private static IEnumerable<ItemOnDate> OpenItemsOn(CompanyId company, string baseCurrency, DateOnly date, IReadContext reads)
    {
        var candidates = new SortedSet<(string Currency, string DocumentNo)>(Comparer<(string Currency, string DocumentNo)>.Create(
            (a, b) => string.CompareOrdinal(a.Currency, b.Currency) is var byCurrency and not 0 ? byCurrency : string.CompareOrdinal(a.DocumentNo, b.DocumentNo)));
        for (var bucket = 0; bucket < LedgerItemRows.Buckets; bucket++)
        {
            var open = Selection.Parse(reads.Use<LedgerOpenItems, string>(
                LedgerItemRows.OpenItems(company, bucket),
                row => Selection.OfOpenRow(row, baseCurrency, date)));
            candidates.UnionWith(open.Entries);
            foreach (var month in open.Months.GroupBy(m => m.Month).OrderBy(g => g.Key))
            {
                string[] currencies = [.. month.Select(m => m.Currency).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
                var activity = Selection.Parse(reads.Use<LedgerItemActivity, string>(
                    LedgerItemRows.ItemActivity(company, bucket, month.Key),
                    row => Selection.OfActivityRow(row, currencies, date)));
                candidates.UnionWith(activity.Entries);
            }
        }

        foreach (var (_, no) in candidates)
        {
            var item = reads.Use<OpenItemState, ItemOnDate?>(PaymentStreams.OpenItem(company, no), state => state is null ? null : ItemOnDate.Of(state, date));
            if (item is { Role: not OpenItemRole.Payment, Reversed: false } && item.PostingDate <= date && item.Remaining != 0m
                && !string.Equals(item.Currency, baseCurrency, StringComparison.Ordinal))
            {
                yield return item;
            }
        }
    }

    /// <summary>
    /// What a revaluation on a date uses of an item (spec month-end §6 decision 25): a record without collections, so the
    /// kernel compares it as a value and a change the revaluation does not use (a settlement after the date) does not
    /// rerun it.
    /// </summary>
    /// <param name="DocumentNo">The item's document number.</param>
    /// <param name="Role">Invoice, credit memo or payment.</param>
    /// <param name="Party">The party.</param>
    /// <param name="Account">The control account.</param>
    /// <param name="Currency">The item's currency.</param>
    /// <param name="PostingDate">The item's posting date.</param>
    /// <param name="Reversed">Whether it was reversed on or before the date.</param>
    /// <param name="Remaining">The amount open on the date, in the item's currency.</param>
    /// <param name="RemainingAccounting">The amount open on the date, in the base currency at the item's own rates.</param>
    internal sealed record ItemOnDate(
        string DocumentNo, OpenItemRole Role, PartyRef Party, string Account, string Currency, DateOnly PostingDate, bool Reversed, decimal Remaining, decimal RemainingAccounting)
    {
        public static ItemOnDate Of(OpenItemState state, DateOnly date)
        {
            var held = state.Settlements.Where(s => s.PostingDate <= date && !(s.UnappliedOn <= date)).ToArray();
            return new ItemOnDate(
                state.Item.DocumentNo,
                state.Item.Role,
                state.Item.Party,
                state.Item.Account,
                state.Item.Currency,
                state.Item.PostingDate,
                state.ReversedOn <= date,
                state.Item.Amount - held.Sum(s => s.Amount),
                state.Item.AmountAccounting - held.Sum(s => s.AmountAccounting));
        }
    }

    /// <summary>
    /// The canonical selection a revaluation on a date reads of an open or activity row (spec month-end §6 decision 25): a
    /// string, as <c>IReadContext.Use</c> compares only values without collections. Entries are
    /// <c>Currency|yyyy-MM-dd|DocumentNo</c> joined by <c>;</c> in ordinal document-number order; an open row adds
    /// <c>#</c> and its months as <c>Currency|yyyy-MM</c> joined by <c>;</c> by currency then month. The separators
    /// <c>| ; #</c> and <c>%</c> are percent-escaped inside a code or number, so any number reads back as written.
    /// </summary>
    private static class Selection
    {
        /// <summary>The entries in another currency posted on or before the date, and the months in another currency from the date's month on whose earliest posting is on or before it.</summary>
        public static string OfOpenRow(LedgerOpenItems? row, string baseCurrency, DateOnly date)
        {
            var from = LedgerItemRows.FirstOfMonth(date);
            var entries = (row?.Entries ?? [])
                .Where(e => !string.Equals(e.Currency, baseCurrency, StringComparison.Ordinal) && e.PostingDate <= date);
            var months = (row?.Months ?? [])
                .Where(m => !string.Equals(m.Currency, baseCurrency, StringComparison.Ordinal) && m.Month >= from && m.EarliestPosting <= date)
                .OrderBy(m => m.Currency, StringComparer.Ordinal)
                .ThenBy(m => m.Month)
                .Select(m => Escape(m.Currency) + "|" + m.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture));
            return Entries(entries) + "#" + string.Join(';', months);
        }

        /// <summary>The entries in one of <paramref name="currencies"/> posted on or before the date.</summary>
        public static string OfActivityRow(LedgerItemActivity? row, string[] currencies, DateOnly date) =>
            Entries((row?.Entries ?? []).Where(e => currencies.Contains(e.Currency, StringComparer.Ordinal) && e.PostingDate <= date));

        /// <summary>The entries (currency, document number) and months (currency, first day) a selection lists.</summary>
        public static (IReadOnlyList<(string Currency, string DocumentNo)> Entries, IReadOnlyList<(string Currency, DateOnly Month)> Months) Parse(string selection)
        {
            var hash = selection.IndexOf('#', StringComparison.Ordinal);
            var entries = Split(hash < 0 ? selection : selection[..hash])
                .Select(e => e.Split('|'))
                .Select(p => (Unescape(p[0]), Unescape(p[2])))
                .ToList();
            var months = Split(hash < 0 ? string.Empty : selection[(hash + 1)..])
                .Select(m => m.Split('|'))
                .Select(p => (Unescape(p[0]), DateOnly.ParseExact(p[1] + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture)))
                .ToList();
            return (entries, months);
        }

        private static string Entries(IEnumerable<LedgerItemEntry> entries) =>
            string.Join(';', entries
                .OrderBy(e => e.DocumentNo, StringComparer.Ordinal)
                .Select(e => Escape(e.Currency) + "|" + e.PostingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "|" + Escape(e.DocumentNo)));

        private static string[] Split(string list) => list.Length == 0 ? [] : list.Split(';');

        private static string Escape(string value) =>
            value.Replace("%", "%25", StringComparison.Ordinal)
                .Replace("|", "%7C", StringComparison.Ordinal)
                .Replace(";", "%3B", StringComparison.Ordinal)
                .Replace("#", "%23", StringComparison.Ordinal);

        private static string Unescape(string value) =>
            value.Replace("%23", "#", StringComparison.Ordinal)
                .Replace("%3B", ";", StringComparison.Ordinal)
                .Replace("%7C", "|", StringComparison.Ordinal)
                .Replace("%25", "%", StringComparison.Ordinal);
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
