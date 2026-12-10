using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Payments;

/// <summary>Checks, lookups and errors shared by the payments handlers. Pure; reads through the context.</summary>
internal static class PaymentRules
{
    /// <summary>Payment amounts stay below this, like sales quantities and prices; larger amounts are refused <see cref="PaymentErrors.AmountInvalid"/>.</summary>
    public const decimal MaxAmount = 1_000_000_000_000m;

    /// <summary>The contract name of a command type, for suggestions and period checks.</summary>
    public static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    /// <summary>The company's accounting currency, or null when the company has not been created (a value read).</summary>
    public static Currency? AccountingCurrency(CompanyId company, IReadContext reads) =>
        reads.Use<CompanyState, (string Code, int Decimals)?>(FinanceStreams.Company(company), s => s is null ? null : (s.BaseCurrency, s.BaseCurrencyDecimals)) is { } c
            ? new Currency(c.Code, c.Decimals)
            : null;

    /// <summary>A currency the company has (its base currency or a created one) with its precision, or null (a value read).</summary>
    public static Currency? CurrencyOf(CompanyId company, string code, Currency accounting, IReadContext reads)
    {
        if (string.Equals(code, accounting.Code, StringComparison.Ordinal))
        {
            return accounting;
        }

        var decimals = FinanceCodes.IsValid(code)
            ? reads.Use<CurrencyState, int?>(FinanceStreams.Currency(company, code), s => s?.Decimals)
            : null;
        return decimals is { } d ? new Currency(code, d) : null;
    }

    /// <summary>The refusal for a command whose company does not exist (finance's code).</summary>
    public static TypedError CompanyNotFound() => new(
        FinanceErrors.CompanyNotFound,
        "The company of this context has not been created.",
        rule: "company-exists",
        suggestion: new SuggestedCommand(Name<CreateCompany>(), "Create the company first."));

    /// <summary>The refusal for a customer that does not exist (sales' code).</summary>
    public static TypedError CustomerNotFound(Guid customerId, string field) => new(
        SalesErrors.CustomerNotFound,
        $"Customer {customerId:D} does not exist.",
        field,
        "customer-exists",
        new SuggestedCommand(Name<CreateCustomer>(), "Create the customer first."));

    /// <summary>The refusal for an account that does not exist (finance's code).</summary>
    public static TypedError AccountNotFound(string? accountNo, string field) => new(
        FinanceErrors.AccountNotFound,
        $"Account '{accountNo}' does not exist.",
        field,
        "account-exists",
        new SuggestedCommand(Name<CreateAccount>(), "Create the account first."),
        ErrorArgs.Of(("account", accountNo)));

    /// <summary>
    /// Checks a bank or cash account: it exists, allows direct posting (it is not a control account), is not blocked
    /// and is an asset account (spec payments Y23, refunds RF15: the bank line holds money). The checks run in that
    /// order, so a control asset account stays <see cref="PaymentErrors.AccountNotDirect"/>. The category is read when
    /// the command is decided. Returns the error, or null when the account can be used. Reversals do not call this:
    /// a correction by reversal works even when the account's category changed later.
    /// </summary>
    public static TypedError? CheckBankAccount(CompanyId company, string? accountNo, string field, IReadContext reads)
    {
        if (CheckDirectAccount(company, accountNo, field, "a payment needs a bank or cash account", reads) is { } error)
        {
            return error;
        }

        var category = reads.Use<AccountState, AccountCategory?>(FinanceStreams.Account(company, accountNo!), s => s?.Category);
        return category is AccountCategory.Asset
            ? null
            : new TypedError(
                PaymentErrors.BankAccountNotAsset,
                $"Account {accountNo} has category {category}; a payment's bank or cash account must be an asset account.",
                field,
                "bank-account-asset",
                new SuggestedCommand(Name<UpdateAccount>(), $"Use an asset account for the bank or cash, or change {accountNo}'s category to asset if it is a bank or cash account."),
                ErrorArgs.Of(("account", accountNo), ("category", category.ToString())));
    }

    /// <summary>
    /// Checks an account the payments module posts to directly (a bank or cash account, a realised exchange gains or
    /// losses account): it exists, allows direct posting and is not blocked. Returns the error, or null.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="accountNo">The account number.</param>
    /// <param name="field">The command field naming it.</param>
    /// <param name="purpose">Why it must allow direct posting, for the message.</param>
    /// <param name="reads">The read context.</param>
    public static TypedError? CheckDirectAccount(CompanyId company, string? accountNo, string field, string purpose, IReadContext reads)
    {
        var account = FinanceCodes.IsValid(accountNo)
            ? reads.Use<AccountState, (bool DirectPosting, bool Blocked)?>(FinanceStreams.Account(company, accountNo!), s => s is null ? null : (s.DirectPosting, s.Blocked))
            : null;
        if (account is not { } found)
        {
            return AccountNotFound(accountNo, field);
        }

        if (!found.DirectPosting)
        {
            return new TypedError(
                PaymentErrors.AccountNotDirect,
                $"Account {accountNo} allows no direct posting (it is a control account); {purpose}.",
                field,
                "account-direct-posting",
                new SuggestedCommand(Name<UpdateAccount>(), $"Allow direct posting on {accountNo} if it is a bank or cash account."));
        }

        return found.Blocked ? AccountBlocked(accountNo!, field) : null;
    }

    /// <summary>True when the account exists and is blocked (a value read).</summary>
    public static bool IsBlocked(CompanyId company, string accountNo, IReadContext reads) =>
        FinanceCodes.IsValid(accountNo) && reads.Use<AccountState, bool>(FinanceStreams.Account(company, accountNo), s => s?.Blocked ?? false);

    /// <summary>The refusal for a blocked account (finance's code).</summary>
    public static TypedError AccountBlocked(string accountNo, string? field) => new(
        FinanceErrors.AccountBlocked,
        $"Account {accountNo} is blocked.",
        field,
        "account-not-blocked",
        new SuggestedCommand(Name<UpdateAccount>(), $"Unblock account {accountNo}."));

    /// <summary>
    /// The period rule for a date a command changes balances on, even without journal lines (a settlement): the date
    /// must be in an open period (or a soft-closed one that lists the command). The same verdict and codes as the
    /// kernel's check of journal entries; a value read of the calendar.
    /// </summary>
    public static TypedError? CheckPeriod(CompanyId company, DateOnly date, string commandName, IReadContext reads)
    {
        var verdict = reads.Use<PeriodCalendar, PeriodVerdict>(Periods.Calendar(company), c => PeriodCalendar.Check(c, date, commandName));
        if (verdict.Allowed)
        {
            return null;
        }

        // The catalog's period opener, as the kernel suggests for journal entries (finance: company.open-fiscal-year).
        return PeriodRefusals.Of(date, verdict, reads.PeriodOpenerCommand, settling: true);
    }

    /// <summary>The company's payment setup, or the core's default (RF, no exchange accounts) when it has none.</summary>
    public static PaymentSetupState SetupOf(CompanyId company, IReadContext reads) =>
        reads.Get<PaymentSetupState>(PaymentStreams.Setup(company)) ?? Default;

    /// <summary>The setup a company without a payment setup works with.</summary>
    public static PaymentSetupState Default { get; } = new(PaymentReferences.Rf, null, null);

    /// <summary>Rounds to the currency's precision, half away from zero.</summary>
    public static decimal Round(decimal amount, Currency currency) => decimal.Round(amount, currency.Decimals, MidpointRounding.AwayFromZero);

    /// <summary>An amount at a precision, as explain and messages print it, e.g. <c>-124.00</c>.</summary>
    public static string Text(decimal amount, int decimals) =>
        decimal.Round(amount, decimals, MidpointRounding.AwayFromZero).ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
}
