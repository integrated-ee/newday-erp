using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.TaxReturns;

namespace NewDay.Modules.Reporting;

// The public surface of the home page's key figures (spec docs/specs/home-key-figures.md, #403): the answer's records, the
// query and the service that reads them. The module that serves the route is HomeModule.

/// <summary>Where a key figure links to; the web builds the address from the kind (spec home-key-figures, Links).</summary>
public enum KeyFigureLinkKind
{
    /// <summary>A list view: <c>/views/{target}?{parameters}</c>.</summary>
    List,

    /// <summary>A record: <c>/records/{target}/{id}</c>.</summary>
    Record,

    /// <summary>A statement: <c>/reports/run/{target}?{parameters}</c>.</summary>
    Report,

    /// <summary>An aged report: <c>/reports/aged/{target}?asOf=…</c>.</summary>
    AgedReport,

    /// <summary>The G/L detail: <c>/reports/gl-detail?{parameters}</c>.</summary>
    GlDetail,

    /// <summary>A tax period: <c>/vat-returns/{target}/{periodStart}</c>.</summary>
    VatPeriod,

    /// <summary>The queue on the home page.</summary>
    Queue,

    /// <summary>An app page by its key (the web's <c>APP_PAGES[target]</c>), e.g. <c>system-modules</c>.</summary>
    Page,
}

/// <summary>One parameter of a <see cref="KeyFigureLink"/>.</summary>
/// <param name="Name">The parameter's name, e.g. <c>asOf</c>.</param>
/// <param name="Value">Its value as the address takes it, e.g. <c>2026-12-03</c>.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record KeyFigureLinkParameter(string Name, string Value);

/// <summary>The list, record or report behind a key figure.</summary>
/// <param name="Kind">What it links to.</param>
/// <param name="Target">The view id, entity, report code, aged kind or return code.</param>
/// <param name="Parameters">The filters or parameters, in order.</param>
public sealed record KeyFigureLink(KeyFigureLinkKind Kind, string Target, IReadOnlyList<KeyFigureLinkParameter> Parameters);

/// <summary>A company bank account in the cash figures.</summary>
/// <param name="Code">The bank account's code.</param>
/// <param name="Name">Its name.</param>
/// <param name="Currency">Its currency.</param>
/// <param name="GlAccount">Its G/L account.</param>
/// <param name="Balance">The G/L account's balance as of the date, in the base currency.</param>
/// <param name="StatementDate">The <c>toDate</c> of its latest statement that is not void, on or before the date; null when none.</param>
/// <param name="StatementBalance">That statement's closing balance, in the account's currency; null when none.</param>
/// <param name="Difference">Statement balance − the G/L balance on the statement date; null without a statement or for a foreign-currency account.</param>
/// <param name="UnclearedEntries">Its entries that are unmatched or proposed now.</param>
/// <param name="Link">The bank account's record.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record BankAccountFigure(
    string Code,
    string Name,
    string Currency,
    string GlAccount,
    decimal Balance,
    DateOnly? StatementDate,
    decimal? StatementBalance,
    decimal? Difference,
    int UnclearedEntries,
    KeyFigureLink Link);

/// <summary>A G/L account marked as cash that no bank account uses.</summary>
/// <param name="Account">The account number.</param>
/// <param name="Name">Its name.</param>
/// <param name="Balance">Its balance as of the date.</param>
/// <param name="Link">The account's record.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CashAccountFigure(string Account, string Name, decimal Balance, KeyFigureLink Link);

/// <summary>Money in bank and cash.</summary>
/// <param name="Total">The balance of every bank account's G/L account and every cash account, each G/L account once.</param>
/// <param name="UnclearedEntries">The bank accounts' uncleared entries together.</param>
/// <param name="BankAccounts">Every company bank account, by code.</param>
/// <param name="Accounts">The cash accounts no bank account uses, by number.</param>
/// <param name="Link">The bank account list.</param>
public sealed record CashFigures(
    decimal Total,
    int UnclearedEntries,
    IReadOnlyList<BankAccountFigure> BankAccounts,
    IReadOnlyList<CashAccountFigure> Accounts,
    KeyFigureLink Link);

/// <summary>Open receivables or payables, owed positive.</summary>
/// <param name="Open">The base remaining of every open item posted on or before the date.</param>
/// <param name="Overdue">The same of the items due before the date.</param>
/// <param name="OverdueCount">The overdue items still owed (amount above zero).</param>
/// <param name="OldestOverdueDueDate">The earliest due date among those; null when none.</param>
/// <param name="OldestOverdueDays">Days from that due date to the date; null when none.</param>
/// <param name="DueSoon">The items owed due from the date to <paramref name="DueSoonTo"/>.</param>
/// <param name="DueSoonCount">How many.</param>
/// <param name="DueSoonTo">The date + 6 days.</param>
/// <param name="Ledger">The posting groups' control accounts' balance as of the date, owed positive.</param>
/// <param name="Difference"><paramref name="Ledger"/> − <paramref name="Open"/>.</param>
/// <param name="Link">The aged report at the date.</param>
public sealed record OpenItemFigures(
    decimal Open,
    decimal Overdue,
    int OverdueCount,
    DateOnly? OldestOverdueDueDate,
    int? OldestOverdueDays,
    decimal DueSoon,
    int DueSoonCount,
    DateOnly DueSoonTo,
    decimal Ledger,
    decimal Difference,
    KeyFigureLink Link);

/// <summary>The balance sheet totals as of the date, as the standard <c>BS</c>.</summary>
/// <param name="Assets">Row <c>ASSETS</c>.</param>
/// <param name="Liabilities">Row <c>LIABILITIES</c>.</param>
/// <param name="Equity">Row <c>EQUITY</c>.</param>
/// <param name="Result">Row <c>RESULT</c>: the result not yet closed to equity.</param>
/// <param name="LiabilitiesAndEquity">Row <c>LIAB_EQUITY</c>.</param>
/// <param name="Link">The balance sheet report.</param>
public sealed record BalanceSheetFigures(decimal Assets, decimal Liabilities, decimal Equity, decimal Result, decimal LiabilitiesAndEquity, KeyFigureLink Link);

/// <summary>Revenue, expenses and profit of a period, as the standard <c>IS</c>.</summary>
/// <param name="From">The first day.</param>
/// <param name="To">The last day.</param>
/// <param name="Revenue">Row <c>INCOME</c>.</param>
/// <param name="Expenses">Row <c>EXPENSES</c>.</param>
/// <param name="Profit">Row <c>RESULT</c>.</param>
/// <param name="Link">The income statement for the period.</param>
public sealed record PeriodFigures(DateOnly From, DateOnly To, decimal Revenue, decimal Expenses, decimal Profit, KeyFigureLink Link);

/// <summary>This month and the year to date, with the same periods a year back.</summary>
/// <param name="Month">From the first of the date's month to the date.</param>
/// <param name="MonthLastYear">The same a year back; null when no fiscal year contains that day.</param>
/// <param name="YearToDate">From the start of the fiscal year to the date; null when no fiscal year contains the date.</param>
/// <param name="YearToDateLastYear">The same a year back; null when no fiscal year contains that day.</param>
public sealed record ProfitAndLossFigures(PeriodFigures Month, PeriodFigures? MonthLastYear, PeriodFigures? YearToDate, PeriodFigures? YearToDateLastYear);

/// <summary>The VAT of the tax period to file next.</summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="ReturnLabels">The return's names by language.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="PeriodEnd">The period's last day.</param>
/// <param name="To">The earlier of the period's end and the date.</param>
/// <param name="DueDate">The due date, or null.</param>
/// <param name="Overdue">No counting filing and the date is after the due date.</param>
/// <param name="Ended">The date is after the period's last day.</param>
/// <param name="Payable">Minus the movement on the tax accounts from the start to <paramref name="To"/>: positive to pay.</param>
/// <param name="Link">The tax period's page.</param>
public sealed record VatFigures(
    string ReturnCode,
    IReadOnlyDictionary<string, string> ReturnLabels,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateOnly To,
    DateOnly? DueDate,
    bool Overdue,
    bool Ended,
    decimal Payable,
    KeyFigureLink Link);

/// <summary>Something waiting for a person.</summary>
/// <param name="Code">Its code, e.g. <c>bank-entries</c>.</param>
/// <param name="Labels">Its label by language.</param>
/// <param name="Count">How many, at most 100.</param>
/// <param name="More">True when there are more than 100.</param>
/// <param name="Link">The list behind it.</param>
public sealed record WorkFigure(string Code, IReadOnlyDictionary<string, string> Labels, int Count, bool More, KeyFigureLink Link);

/// <summary>The home page's key figures (spec home-key-figures). A section the caller may not read is null.</summary>
/// <param name="AsOf">The date of the figures.</param>
/// <param name="Currency">The base currency of every amount.</param>
/// <param name="Cash">Money in bank and cash; null without <c>reporting.read</c>.</param>
/// <param name="Receivables">Open receivables; null without <c>reporting.read</c>.</param>
/// <param name="Payables">Open payables; null without <c>reporting.read</c>.</param>
/// <param name="BalanceSheet">Balance sheet totals; null without <c>reporting.read</c>.</param>
/// <param name="ProfitAndLoss">Profit and loss; null without <c>reporting.read</c>.</param>
/// <param name="Vat">VAT of the period to file next; null without <c>reporting.read</c> or without a tax return.</param>
/// <param name="Work">What waits for a person.</param>
public sealed record KeyFigures(
    DateOnly AsOf,
    string Currency,
    CashFigures? Cash,
    OpenItemFigures? Receivables,
    OpenItemFigures? Payables,
    BalanceSheetFigures? BalanceSheet,
    ProfitAndLossFigures? ProfitAndLoss,
    VatFigures? Vat,
    IReadOnlyList<WorkFigure> Work);

/// <summary>The query parameters of <c>GET /home/key-figures</c>.</summary>
/// <param name="AsOf">The day the figures are as of; the company's today when left out.</param>
public sealed record KeyFiguresQuery(
    [Hint("en", "The day the figures are as of, as yyyy-MM-dd; the company's today when left out.")] DateOnly? AsOf);

/// <summary>A request for the key figures.</summary>
/// <param name="AsOf">The day; the company's today (<see cref="ReadScope.Today"/>) when null.</param>
public sealed record KeyFiguresRequest(DateOnly? AsOf = null);

/// <summary>
/// Reads the home page's key figures for one company (spec docs/specs/home-key-figures.md). Reads only, never writes;
/// deterministic: the same request on the same committed data gives the same answer. A section the caller is not
/// permitted (<c>reporting.read</c>) is null and is not computed: none of its reads run. Every ledger read is one batch
/// (one snapshot on PostgreSQL), and the read is bounded by the company's accounts, bank accounts, tax periods and due
/// dates, never by its journal lines, bank entries or open items. A bad request is a <see cref="ReportException"/>.
/// </summary>
public sealed class KeyFiguresService
{
    /// <summary>The route operation of <c>GET /home/key-figures</c>: a member read.</summary>
    public const string Operation = "home.read";

    /// <summary>The route's path.</summary>
    public const string Path = "/home/key-figures";

    /// <summary>The most accounts, fiscal years, posting groups or tax categories the read holds in memory.</summary>
    private const int MaxRows = 200_000;

    /// <summary>The most company bank accounts the read holds (as the bank account list).</summary>
    private const int MaxBankAccounts = 1000;

    /// <summary>A work count is exact up to this many; with more it says so (spec HK26).</summary>
    private const int WorkCap = 100;

    /// <summary>Days after the date that "due soon" includes: seven days, the date itself the first (open question 5).</summary>
    private const int DueSoonDays = 6;

    /// <summary>The first date a request may name, as every report (spec R28).</summary>
    private static readonly DateOnly FirstDate = new(1900, 1, 1);

    /// <summary>The last date a request may name, so the dates the figures derive from it exist.</summary>
    private static readonly DateOnly LastDate = new(9998, 12, 31);

    private readonly ModuleCatalog _catalog;
    private readonly ReadScope _scope;
    private readonly Func<string, bool> _permits;

    /// <summary>Creates the service.</summary>
    /// <param name="catalog">The installed modules (tax returns, bank, lists).</param>
    /// <param name="scope">The caller's tenant, company, stores and today.</param>
    /// <param name="permits">Whether the caller is permitted a route operation (e.g. <c>reporting.read</c>); null permits everything.</param>
    public KeyFiguresService(ModuleCatalog catalog, ReadScope scope, Func<string, bool>? permits = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(scope);
        _catalog = catalog;
        _scope = scope;
        _permits = permits ?? (_ => true);
    }

    private CommandContext ReadContext => new(_scope.Tenant, _scope.Company, new Actor("read", ActorKind.System));

    private bool Installed(string module) => _catalog.Modules.Contains(module, StringComparer.Ordinal);

    /// <summary>Reads the key figures.</summary>
    /// <param name="request">The date.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ReportException"><c>report.period-invalid</c> on <c>asOf</c>.</exception>
    public async Task<KeyFigures> ReadAsync(KeyFiguresRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var asOf = request.AsOf ?? _scope.Today;
        if (asOf < FirstDate || asOf > LastDate)
        {
            throw new ReportException([new TypedError(
                ReportingErrors.PeriodInvalid, "The date must be from 1 January 1900 to 31 December 9998.", "asOf", "period")]);
        }

        var company = (await _scope.State.GetStateAsync(_scope.Tenant, FinanceStreams.Company(_scope.Company), cancellationToken).ConfigureAwait(false))?.State as CompanyState;
        var currency = company?.BaseCurrency ?? string.Empty;
        var work = await WorkAsync(cancellationToken).ConfigureAwait(false);
        if (!_permits(NewDay.Host.Identity.NewDayScopes.ReportingRead))
        {
            // Open question 2 (decided): every financial section needs reporting.read; without it nothing of them is read.
            return new KeyFigures(asOf, currency, null, null, null, null, null, null, work);
        }

        var books = await BooksAsync(company, asOf, cancellationToken).ConfigureAwait(false);
        var ledger = await LedgerAsync(books, asOf, cancellationToken).ConfigureAwait(false);
        var decimals = company?.BaseCurrencyDecimals ?? 2;
        return new KeyFigures(
            asOf,
            currency,
            Cash(books, ledger, currency),
            OpenItems(books, ledger, OpenItemSide.Receivables, asOf),
            OpenItems(books, ledger, OpenItemSide.Payables, asOf),
            BalanceSheet(books, ledger, asOf, decimals),
            ProfitAndLoss(books, ledger, decimals),
            Vat(books, ledger, asOf),
            work);
    }

    // ---- What is read: states and read models first, then one ledger batch -----------------------------------------

    /// <summary>A bank account with its latest statement on or before the date and its uncleared entries now.</summary>
    private sealed record Bank(BankAccountState Account, BankStatementImported? Statement, int Uncleared);

    /// <summary>A P&amp;L period of the card.</summary>
    private sealed record Period(DateOnly From, DateOnly To);

    /// <summary>Everything the financial sections need besides the ledger.</summary>
    private sealed record Books(
        IReadOnlyList<AccountState> Chart,
        IReadOnlyList<Bank> Banks,
        IReadOnlyList<OpenAmountsDue> OpenAmounts,
        IReadOnlyList<string> ReceivablesAccounts,
        IReadOnlyList<string> PayablesAccounts,
        Period Month,
        Period? MonthLastYear,
        Period? YearToDate,
        Period? YearToDateLastYear,
        TaxPeriodSummary? VatPeriod,
        IReadOnlyList<string> TaxAccounts);

    private async Task<Books> BooksAsync(CompanyState? company, DateOnly asOf, CancellationToken cancellationToken)
    {
        var chart = (await StatesAsync<AccountState>(FinanceStreams.AccountCategory, MaxRows, cancellationToken).ConfigureAwait(false))
            .OrderBy(a => a.No, StringComparer.Ordinal)
            .ToList();
        var years = await StatesAsync<FiscalYearState>(FinanceStreams.FiscalYearCategory, MaxRows, cancellationToken).ConfigureAwait(false);
        DateOnly? YearStart(DateOnly day) => years.FirstOrDefault(y => y.Start <= day && day <= y.End)?.Start;

        // The P&L periods (spec "Profit and loss"): a year back of 29 Feb is 28 Feb (DateOnly.AddYears).
        var month = new Period(new DateOnly(asOf.Year, asOf.Month, 1), asOf);
        var yearAgo = asOf.AddYears(-1);
        var lastYearStart = YearStart(yearAgo);
        var monthLastYear = lastYearStart is null ? null : new Period(new DateOnly(yearAgo.Year, yearAgo.Month, 1), yearAgo);
        var yearToDate = YearStart(asOf) is { } start ? new Period(start, asOf) : null;
        var yearToDateLastYear = lastYearStart is { } lastStart ? new Period(lastStart, yearAgo) : null;

        var banks = new List<Bank>();
        if (Installed(BankModule.ModuleName))
        {
            var uncleared = await BankAccountFigures.UnclearedAsync(_scope, cancellationToken).ConfigureAwait(false);
            foreach (var account in (await StatesAsync<BankAccountState>(BankStreams.AccountCategory, MaxBankAccounts, cancellationToken).ConfigureAwait(false))
                .OrderBy(a => a.Code, StringComparer.Ordinal))
            {
                var statement = await BankAccountFigures.LatestStatementAsync(_scope, account.Code, asOf, cancellationToken).ConfigureAwait(false);
                banks.Add(new Bank(account, statement, uncleared.GetValueOrDefault(account.Code)));
            }
        }

        // The items open now (the read model, one row) less those posted after the date (open question 3).
        var open = (await _scope.State.GetStateAsync(_scope.Tenant, Payments.OpenAmounts.Row(_scope.Company), cancellationToken).ConfigureAwait(false))?.State as OpenAmountsState;
        var dates = (open?.Dates ?? []).ToDictionary(d => (d.Side, d.DueDate));
        if (open is not null)
        {
            foreach (var later in await Payments.OpenAmounts.PostedAfterAsync(_scope, asOf, cancellationToken).ConfigureAwait(false))
            {
                if (dates.TryGetValue((later.Side, later.DueDate), out var due))
                {
                    dates[(later.Side, later.DueDate)] = later.Amount > 0m
                        ? due with { OwedCount = due.OwedCount - 1, Owed = due.Owed - later.Amount }
                        : due with { Credits = due.Credits - later.Amount };
                }
            }
        }

        var receivables = (await StatesAsync<CustomerPostingGroupState>(FinanceStreams.CustomerPostingGroupCategory, MaxRows, cancellationToken).ConfigureAwait(false))
            .Select(g => g.ReceivablesAccount).OfType<string>();
        var payables = (await StatesAsync<VendorPostingGroupState>(FinanceStreams.VendorPostingGroupCategory, MaxRows, cancellationToken).ConfigureAwait(false))
            .Select(g => g.PayablesAccount).OfType<string>();

        TaxPeriodSummary? vat = null;
        IReadOnlyList<string> taxAccounts = [];
        if (company is not null && Installed(TaxReturnsModuleName))
        {
            vat = await new TaxReturnReader(_catalog, _scope).PeriodToFileAsync(asOf, cancellationToken).ConfigureAwait(false);
            if (vat is not null)
            {
                taxAccounts = Distinct((await StatesAsync<TaxCategoryState>(FinanceStreams.TaxCategoryCategory, MaxRows, cancellationToken).ConfigureAwait(false))
                    .SelectMany(t => new[] { t.PayableAccount, t.DeductibleAccount, t.ReverseChargePayableAccount }).OfType<string>());
            }
        }

        return new Books(
            chart,
            banks,
            [.. dates.Values.OrderBy(d => d.Side).ThenBy(d => d.DueDate)],
            Distinct(receivables),
            Distinct(payables),
            month,
            monthLastYear,
            yearToDate,
            yearToDateLastYear,
            vat,
            taxAccounts);
    }

    /// <summary>The tax returns module's name (it ships no constant of its own).</summary>
    private const string TaxReturnsModuleName = "tax-returns";

    /// <summary>The ledger totals the sections read, each query's totals by account.</summary>
    private sealed record Ledger(
        IReadOnlyDictionary<string, JournalAccountTotals> Balances,
        IReadOnlyDictionary<Period, IReadOnlyDictionary<string, JournalAccountTotals>> Periods,
        IReadOnlyDictionary<string, JournalAccountTotals> Vat,
        IReadOnlyDictionary<DateOnly, IReadOnlyDictionary<string, JournalAccountTotals>> OnStatementDates)
    {
        public decimal Balance(string account) => Balances.GetValueOrDefault(account)?.Net ?? 0m;
    }

    /// <summary>
    /// Every ledger read of the figures in one batch (one snapshot on PostgreSQL): the balances as of the date, the
    /// movements of each P&amp;L period and of the VAT period on the tax accounts, and the bank accounts' G/L balances on
    /// their statement dates. Balances come from the balance projection; only partial months read journal lines.
    /// </summary>
    private async Task<Ledger> LedgerAsync(Books books, DateOnly asOf, CancellationToken cancellationToken)
    {
        var queries = new List<JournalLineQuery> { new(null, null, asOf) };
        var periods = new[] { books.Month, books.MonthLastYear, books.YearToDate, books.YearToDateLastYear }.OfType<Period>().Distinct().ToList();
        // Profit and loss as the standard IS (column PERIOD): without closing entries (docs/specs/year-end-close.md); the
        // balances include them, as the standard BS.
        queries.AddRange(periods.Select(p => new JournalLineQuery(null, p.From, p.To, ClosingEntries: ClosingEntries.Exclude)));
        var vatIndex = -1;
        if (books.VatPeriod is { } vat && books.TaxAccounts.Count > 0)
        {
            vatIndex = queries.Count;
            queries.Add(new JournalLineQuery(books.TaxAccounts, vat.Start, VatTo(vat, asOf)));
        }

        var statementDates = books.Banks.Where(b => b.Statement is not null).Select(b => b.Statement!.ToDate).Distinct().Order().ToList();
        var statementAccounts = Distinct(books.Banks.Where(b => b.Statement is not null).Select(b => b.Account.GlAccount));
        var firstStatement = queries.Count;
        queries.AddRange(statementDates.Select(d => new JournalLineQuery(statementAccounts, null, d)));

        var read = await _scope.Explain.ReadJournalBatchAsync(ReadContext, new JournalReadBatch(queries), cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<string, JournalAccountTotals> Totals(int index) => read.Totals[index].ToDictionary(t => t.Account, StringComparer.Ordinal);
        return new Ledger(
            Totals(0),
            periods.Select((p, i) => (p, Totals(i + 1))).ToDictionary(x => x.p, x => x.Item2),
            vatIndex < 0 ? new Dictionary<string, JournalAccountTotals>(StringComparer.Ordinal) : Totals(vatIndex),
            statementDates.Select((d, i) => (d, Totals(firstStatement + i))).ToDictionary(x => x.d, x => x.Item2));
    }

    // ---- The sections ----------------------------------------------------------------------------------------------

    private static CashFigures Cash(Books books, Ledger ledger, string baseCurrency)
    {
        var bankGl = new HashSet<string>(books.Banks.Select(b => b.Account.GlAccount), StringComparer.Ordinal);
        var marked = books.Chart.Where(a => a.Cash).Select(a => a.No);
        var total = 0m;
        foreach (var account in Distinct(bankGl.Concat(marked)))
        {
            total += ledger.Balance(account);
        }

        var banks = books.Banks.Select(b =>
        {
            var statement = b.Statement;
            decimal? difference = statement is not null && string.Equals(b.Account.Currency, baseCurrency, StringComparison.Ordinal)
                ? statement.ClosingBalance - (ledger.OnStatementDates[statement.ToDate].GetValueOrDefault(b.Account.GlAccount)?.Net ?? 0m)
                : null;
            return new BankAccountFigure(
                b.Account.Code,
                b.Account.Name,
                b.Account.Currency,
                b.Account.GlAccount,
                ledger.Balance(b.Account.GlAccount),
                statement?.ToDate,
                statement?.ClosingBalance,
                difference,
                b.Uncleared,
                Link(KeyFigureLinkKind.Record, BankReadNames.Account, ("id", b.Account.Code)));
        }).ToList();
        var accounts = books.Chart
            .Where(a => a.Cash && !bankGl.Contains(a.No))
            .Select(a => new CashAccountFigure(a.No, a.Name, ledger.Balance(a.No), Link(KeyFigureLinkKind.Record, FinanceReadNames.Account, ("id", a.No))))
            .ToList();
        return new CashFigures(total, banks.Sum(b => b.UnclearedEntries), banks, accounts, Link(KeyFigureLinkKind.List, BankReadNames.AccountList));
    }

    private static OpenItemFigures OpenItems(Books books, Ledger ledger, OpenItemSide side, DateOnly asOf)
    {
        var dueSoonTo = asOf.AddDays(DueSoonDays);
        var dates = books.OpenAmounts.Where(d => d.Side == side).ToList();
        var overdue = dates.Where(d => d.DueDate < asOf).ToList();
        var soon = dates.Where(d => d.DueDate >= asOf && d.DueDate <= dueSoonTo).ToList();
        DateOnly? oldest = overdue.Where(d => d.OwedCount > 0).Select(d => (DateOnly?)d.DueDate).Min();
        var open = dates.Sum(d => d.Owed + d.Credits);

        var sign = side == OpenItemSide.Receivables ? 1m : -1m;
        var controls = side == OpenItemSide.Receivables ? books.ReceivablesAccounts : books.PayablesAccounts;
        var balance = 0m;
        foreach (var account in controls)
        {
            balance += ledger.Balance(account);
        }

        var owed = sign * balance;
        return new OpenItemFigures(
            open,
            overdue.Sum(d => d.Owed + d.Credits),
            overdue.Sum(d => d.OwedCount),
            oldest,
            oldest is { } date ? asOf.DayNumber - date.DayNumber : null,
            soon.Sum(d => d.Owed),
            soon.Sum(d => d.OwedCount),
            dueSoonTo,
            owed,
            owed - open,
            Link(KeyFigureLinkKind.AgedReport, side == OpenItemSide.Receivables ? "receivables" : "payables", ("asOf", Day(asOf))));
    }

    /// <summary>As the standard <c>BS</c> as of the date, column <c>BALANCE</c>: by account category, so it needs no fiscal year.</summary>
    private static BalanceSheetFigures BalanceSheet(Books books, Ledger ledger, DateOnly asOf, int decimals)
    {
        decimal Sum(params AccountCategory[] categories)
        {
            var sum = 0m;
            foreach (var account in books.Chart.Where(a => categories.Contains(a.Category)))
            {
                sum += ledger.Balance(account.No);
            }

            return sum;
        }

        var assets = Sum(AccountCategory.Asset);
        var liabilities = -1m * Sum(AccountCategory.Liability);
        var equity = -1m * Sum(AccountCategory.Equity);
        var result = -1m * Sum(AccountCategory.Income, AccountCategory.Expense);
        return new BalanceSheetFigures(
            assets,
            liabilities,
            equity,
            result,
            DefinitionCompiler.Round(liabilities + equity + result, decimals) ?? 0m,
            Link(KeyFigureLinkKind.Report, StandardReports.BalanceSheet, ("to", Day(asOf))));
    }

    private static ProfitAndLossFigures ProfitAndLoss(Books books, Ledger ledger, int decimals)
    {
        PeriodFigures? Figures(Period? period)
        {
            if (period is null)
            {
                return null;
            }

            var totals = ledger.Periods[period];
            decimal Sum(AccountCategory category)
            {
                var sum = 0m;
                foreach (var account in books.Chart.Where(a => a.Category == category))
                {
                    sum += totals.GetValueOrDefault(account.No)?.Net ?? 0m;
                }

                return sum;
            }

            var revenue = -1m * Sum(AccountCategory.Income);
            var expenses = Sum(AccountCategory.Expense);
            return new PeriodFigures(
                period.From,
                period.To,
                revenue,
                expenses,
                DefinitionCompiler.Round(revenue - expenses, decimals) ?? 0m,
                Link(KeyFigureLinkKind.Report, StandardReports.IncomeStatement, ("from", Day(period.From)), ("to", Day(period.To))));
        }

        return new ProfitAndLossFigures(Figures(books.Month)!, Figures(books.MonthLastYear), Figures(books.YearToDate), Figures(books.YearToDateLastYear));
    }

    private static VatFigures? Vat(Books books, Ledger ledger, DateOnly asOf)
    {
        if (books.VatPeriod is not { } period)
        {
            return null;
        }

        var movement = 0m;
        foreach (var account in books.TaxAccounts)
        {
            movement += ledger.Vat.GetValueOrDefault(account)?.Net ?? 0m;
        }

        return new VatFigures(
            period.ReturnCode,
            period.ReturnLabels,
            period.Start,
            period.End,
            VatTo(period, asOf),
            period.DueDate,
            period.Overdue,
            period.Ended,
            -1m * movement,
            Link(KeyFigureLinkKind.VatPeriod, period.ReturnCode, ("periodStart", Day(period.Start))));
    }

    /// <summary>The last day of the VAT figure: the period's end, or the date when the period has not ended.</summary>
    private static DateOnly VatTo(TaxPeriodSummary period, DateOnly asOf) => period.End < asOf ? period.End : asOf;

    // ---- Work waiting ------------------------------------------------------------------------------------------------

    /// <summary>One work item: its code, the list it counts (a query and its filters) and its labels.</summary>
    private sealed record WorkItem(string Code, string Query, (string Name, string Value)[] Filters, string En, string Et);

    // The "et" label of e-invoices follows the e-invoicing module's own wording ("elektroonilised arved"): the spec's
    // abbreviation is a format name the core may not mention (design rule 8, CountryNeutralityTests).
    private static readonly WorkItem[] WorkItems =
    [
        new("bank-entries", BankReadNames.EntryList, [("status", BankEntryListStatus.Unmatched)], "Bank entries to match", "Sobitamata pangakanded"),
        new("bank-proposals", BankReadNames.ProposalList, [], "Bank proposals to confirm", "Kinnitamata pangaettepanekud"),
        new("inbox", "inbox.items", [("status", "new")], "New in the inbox", "Uued sisendkaustas"),
        new("e-invoices", "e-invoice.inbound-list", [("status", "received")], "Received e-invoices", "Saabunud elektroonilised arved"),

        // The sales assistant's list (spec sales-assistant decision 18): the query resolves $me to its reader, so the
        // count is the reader's own follow-ups, 0 while the feature is off (the web hides a 0 item, HK85).
        new("follow-ups", "follow-up.list", [("ownerId", "$me")], "Follow-ups", "Järelkontaktid"),
    ];

    /// <summary>
    /// What waits for a person (spec "Work waiting"), in order, each only when its module is installed: the open queue
    /// items, then the lists. The bank's two counts come from its one row of open entries per company
    /// (<see cref="BankAccountFigures.OpenEntriesAsync"/>, the same row the money card reads), since a page of entries
    /// costs its 101 states; every other list reads one page of at most <see cref="WorkCap"/> + 1 rows.
    /// </summary>
    private async Task<IReadOnlyList<WorkFigure>> WorkAsync(CancellationToken cancellationToken)
    {
        var work = new List<WorkFigure>();
        if (_catalog.ListIndexes.ContainsKey(PolicyIndexes.QueueIndex))
        {
            var rows = await _scope.State.ListIndexAsync(
                _scope.Tenant,
                new ListIndexRead(PolicyIndexes.QueueIndex, ListKeys.Company(_scope.Company), WorkCap + 1) { Descending = true },
                cancellationToken).ConfigureAwait(false);
            work.Add(Work("approvals", rows.Count, "Waiting for approval", "Ootab kinnitamist", Link(KeyFigureLinkKind.Queue, "home")));
        }

        BankOpenEntryCounts? bank = null;
        foreach (var item in WorkItems)
        {
            if (_catalog.Queries.FirstOrDefault(q => string.Equals(q.Name, item.Query, StringComparison.Ordinal)) is not { } query)
            {
                continue;
            }

            if (item.Query is BankReadNames.EntryList or BankReadNames.ProposalList)
            {
                bank ??= await BankAccountFigures.OpenEntriesAsync(_scope, cancellationToken).ConfigureAwait(false);
                var open = item.Query == BankReadNames.EntryList ? bank.Unmatched : bank.Proposed;
                work.Add(Work(item.Code, open, item.En, item.Et, Link(KeyFigureLinkKind.List, item.Query, item.Filters)));
                continue;
            }

            var filters = item.Filters.ToDictionary(f => f.Name, f => f.Value, StringComparer.Ordinal);
            int count;
            try
            {
                var page = await query.Read(_scope, new QueryRequest(filters, null, WorkCap + 1), cancellationToken).ConfigureAwait(false);
                count = page.Rows.Count + (page.Next is null ? 0 : 1);
            }
            catch (Exception e) when (e is QueryRefusedException or ReadLimitExceededException)
            {
                // A work item's filters are fixed, so a refusal means the list is larger than its read covers (e.g.
                // follow-up.list-too-large): the item shows "more than the cap" instead of failing the home figures.
                count = WorkCap + 1;
            }

            work.Add(Work(item.Code, count, item.En, item.Et, Link(KeyFigureLinkKind.List, item.Query, item.Filters)));
        }

        if (_permits(PackApply) && _catalog.CompanyCountryPacks is not null)
        {
            var count = await PackUpdatesAsync(cancellationToken).ConfigureAwait(false);
            work.Add(Work("pack-updates", count, "Country pack updates", "Riigipaketi uuendused", Link(KeyFigureLinkKind.Page, "system-modules")));
        }

        return work;
    }

    /// <summary>The operation that may apply a country pack; only a caller permitted it sees the pack updates item.</summary>
    private const string PackApply = "countrypack.apply";

    /// <summary>
    /// The company's packs whose automatic update is unread, or whose status is <see cref="SystemPackStatus.NeedsConfirmation"/>
    /// or <see cref="SystemPackStatus.UpdateRefused"/> (spec auto-pack-updates section 7): the same pack rows and status
    /// rules as the System and modules page. It reads stored state only (the held keys of the last run, not the planner
    /// the page runs), so the home page stays cheap; a pack never applied is not counted.
    /// </summary>
    private async Task<int> PackUpdatesAsync(CancellationToken cancellationToken)
    {
        if (await CompanyCountryPackReader.ReadStoredAsync(_scope, cancellationToken).ConfigureAwait(false) is not { } company)
        {
            return 0;
        }

        // The core's versions are not part of the company's packs; the page reads them, this count does not.
        var overview = SystemOverview.Build(new SystemCoreInfo("", null, 0, ""), _catalog, company);
        return overview.Company?.Packs.Count(p =>
            p.Status is SystemPackStatus.NeedsConfirmation or SystemPackStatus.UpdateRefused
            || p.AutoUpdate is { Acknowledged: false }) ?? 0;
    }

    private static WorkFigure Work(string code, int rows, string en, string et, KeyFigureLink link) =>
        new(code, new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = en, ["et"] = et }, Math.Min(rows, WorkCap), rows > WorkCap, link);

    // ---- Helpers -----------------------------------------------------------------------------------------------------

    private async Task<IReadOnlyList<T>> StatesAsync<T>(string category, int max, CancellationToken cancellationToken) =>
        [.. (await _scope.AllStatesWithinCapAsync(category, _scope.CompanyPrefix, max, cancellationToken).ConfigureAwait(false)).Select(r => r.State).OfType<T>()];

    private static IReadOnlyList<string> Distinct(IEnumerable<string> accounts) => [.. accounts.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private static KeyFigureLink Link(KeyFigureLinkKind kind, string target, params (string Name, string Value)[] parameters) =>
        new(kind, target, [.. parameters.Select(p => new KeyFigureLinkParameter(p.Name, p.Value))]);

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
