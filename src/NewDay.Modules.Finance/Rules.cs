using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Validation rules and shared errors of finance setup.</summary>
internal static partial class Rules
{
    /// <summary>True for a code; see <see cref="FinanceCodes.IsValid"/>.</summary>
    public static bool IsCode(string? value) => FinanceCodes.IsValid(value);

    /// <summary>True when the text is null, empty or whitespace.</summary>
    public static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);

    /// <summary>The contract name of a command type, for suggestions.</summary>
    public static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    /// <summary>True when the company of the context has been created (a value read: only its existence matters).</summary>
    public static bool CompanyExists(IReadContext reads) =>
        reads.Use<CompanyState, bool>(FinanceStreams.Company(reads.Context.Company), s => s is not null);

    /// <summary>The refusal for a command that needs a company that does not exist.</summary>
    public static TypedError CompanyNotFound() => new(
        FinanceErrors.CompanyNotFound,
        "The company of this context has not been created.",
        rule: "company-exists",
        suggestion: new SuggestedCommand(Name<CreateCompany>(), "Create the company first."));

    /// <summary>True when the account exists (a value read).</summary>
    public static bool AccountExists(CompanyId company, string? accountNo, IReadContext reads) =>
        IsCode(accountNo) && reads.Use<AccountState, bool>(FinanceStreams.Account(company, accountNo!), s => s is not null);

    /// <summary>The refusal for a reference to an account that does not exist.</summary>
    public static TypedError AccountNotFound(string? accountNo, string? field) => new(
        FinanceErrors.AccountNotFound,
        $"Account '{accountNo}' does not exist.",
        field,
        "account-exists",
        new SuggestedCommand(Name<CreateAccount>(), "Create the account first."),
        ErrorArgs.Of(("account", accountNo)));

    /// <summary>Adds an account-not-found error when <paramref name="accountNo"/> is given and does not exist.</summary>
    public static void CheckOptionalAccount(CompanyId company, string? accountNo, string field, IReadContext reads, List<TypedError> errors)
    {
        if (accountNo is not null && !AccountExists(company, accountNo, reads))
        {
            errors.Add(AccountNotFound(accountNo, field));
        }
    }

    /// <summary>A refusal with every error, or null when there are none.</summary>
    public static Decision? RefuseIfAny(List<TypedError> errors) => errors.Count > 0 ? Decision.Refuse(errors) : null;
}

/// <summary>
/// The format of finance codes: account numbers and the codes of dimensions, dimension values,
/// posting groups, tax categories, number series and packs. 1–20 characters, uppercase letters A–Z,
/// digits, '.', '-' or '_', starting with a letter or digit. Codes are part of stream keys, so check a
/// code with <see cref="IsValid"/> before building a <see cref="FinanceStreams"/> id from it.
/// </summary>
public static partial class FinanceCodes
{
    /// <summary>True when <paramref name="value"/> is a well-formed code.</summary>
    /// <param name="value">The candidate code.</param>
    public static bool IsValid(string? value) => value is not null && Pattern().IsMatch(value);

    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9._-]{0,19}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
