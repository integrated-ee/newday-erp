using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Banking;

/// <summary>Checks, lookups and errors shared by the bank handlers. Pure; reads through the context.</summary>
internal static class BankRules
{
    /// <summary>The contract name of a command type, for suggestions.</summary>
    public static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    /// <summary>The company, or null when it has not been created (a value read of what the bank module uses of it).</summary>
    public static (string Name, string BaseCurrency, int Decimals)? Company(IReadContext reads) =>
        reads.Use<CompanyState, (string, string, int)?>(FinanceStreams.Company(reads.Context.Company), s => s is null ? null : (s.Name, s.BaseCurrency, s.BaseCurrencyDecimals));

    /// <summary>
    /// The reason of the suggestion to create a bank account for a statement's IBAN: it quotes the IBAN only when it is one
    /// (check digits correct), so the agent-visible suggestion never carries other text from the file (#740 review).
    /// </summary>
    /// <param name="iban">The statement's IBAN as read from the file.</param>
    /// <param name="then">What to do after creating the account, ending with a full stop.</param>
    public static string CreateAccountReason(string? iban, string then)
    {
        var compact = BankIdentifiers.Compact(iban);
        return BankIdentifiers.IsIban(compact)
            ? $"Create a bank account with IBAN {compact}, {then}"
            : $"Create a bank account with the statement's IBAN, {then}";
    }

    /// <summary>The refusal for a command whose company does not exist (finance's code).</summary>
    public static TypedError CompanyNotFound() => new(
        FinanceErrors.CompanyNotFound,
        "The company of this context has not been created.",
        rule: "company-exists",
        suggestion: new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateCompany))!, "Create the company first."));

    /// <summary>The decimals of a currency the company has (its base currency or a created one), or null (a value read).</summary>
    public static int? Decimals(string? code, (string Name, string BaseCurrency, int Decimals) company, IReadContext reads)
    {
        if (code == company.BaseCurrency)
        {
            return company.Decimals;
        }

        return FinanceCodes.IsValid(code)
            ? reads.Use<CurrencyState, int?>(FinanceStreams.Currency(reads.Context.Company, code!), s => s?.Decimals)
            : null;
    }

    /// <summary>
    /// The decimals of bank account <paramref name="code"/>'s currency as <c>bank-statement.import</c> judges its amounts:
    /// <see cref="Decimals"/> of the account's currency, 2 when the company, the account or the currency's precision is
    /// missing.
    /// </summary>
    public static int AccountDecimals(string? code, IReadContext reads) =>
        Company(reads) is { } company && Account(code, reads) is { } account ? Decimals(account.Currency, company, reads) ?? 2 : 2;

    /// <summary>The company bank account with this code, or null (a version read: a change of the account reruns the command).</summary>
    public static BankAccountState? Account(string? code, IReadContext reads) =>
        string.IsNullOrWhiteSpace(code) ? null : reads.Get<BankAccountState>(BankStreams.Account(reads.Context.Company, code));

    /// <summary>The refusal for an unknown bank account.</summary>
    public static TypedError AccountNotFound(string? code, string field) => new(
        BankErrors.AccountNotFound,
        $"No bank account has the code '{code}'.",
        field,
        "bank-account-exists",
        new SuggestedCommand(Name<CreateBankAccount>(), "Create the bank account first."));

    /// <summary>The refusal for a blocked bank account.</summary>
    public static TypedError AccountBlocked(string code, string field) => new(
        BankErrors.AccountBlocked,
        $"Bank account {code} is blocked.",
        field,
        "bank-account-not-blocked",
        new SuggestedCommand(Name<UpdateBankAccount>(), $"Unblock bank account {code}."));

    /// <summary>
    /// Checks the G/L account a bank account posts to: it exists, allows direct posting and is not blocked (finance's
    /// codes on <paramref name="field"/>). Null when it can be used.
    /// </summary>
    public static TypedError? CheckGlAccount(string? accountNo, string field, IReadContext reads)
    {
        var account = FinanceCodes.IsValid(accountNo)
            ? reads.Use<AccountState, (bool DirectPosting, bool Blocked)?>(FinanceStreams.Account(reads.Context.Company, accountNo!), s => s is null ? null : (s.DirectPosting, s.Blocked))
            : null;
        if (account is not { } found)
        {
            return new TypedError(
                FinanceErrors.AccountNotFound,
                $"G/L account '{accountNo}' does not exist.",
                field,
                "account-exists",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateAccount))!, $"Create G/L account {accountNo} first, or pick an existing one."));
        }

        if (!found.DirectPosting)
        {
            return new TypedError(
                FinanceErrors.AccountNoDirectPosting,
                $"G/L account {accountNo} allows no direct posting (it is a control account); a bank account posts to it directly.",
                field,
                "account-direct-posting",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(UpdateAccount))!, $"Allow direct posting on {accountNo} if it is a bank account."));
        }

        return found.Blocked
            ? new TypedError(
                FinanceErrors.AccountBlocked,
                $"G/L account {accountNo} is blocked.",
                field,
                "account-not-blocked",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(UpdateAccount))!, $"Unblock G/L account {accountNo}."))
            : null;
    }

    /// <summary>A JSON path of a list item's member, e.g. <c>lines[2].amount</c>.</summary>
    public static string At(string list, int index, string member) => string.Create(CultureInfo.InvariantCulture, $"{list}[{index}].{member}");

    /// <summary>An amount as messages write it.</summary>
    public static string Text(decimal amount) => amount.ToString("0.00##", CultureInfo.InvariantCulture);

    /// <summary>A date as messages write it.</summary>
    public static string Text(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
