using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Banking;

/// <summary>
/// Handlers of company bank accounts (spec docs/specs/slice-3/bank.md §1): versioned master data, with an IBAN index row
/// saved beside the account. IBAN and BIC are checked by the international standards only.
/// </summary>
internal static partial class BankAccountHandlers
{
    /// <summary>
    /// Refuses the kernel's generic <c>record.restore-version</c> for bank accounts and their IBAN index: it would save an
    /// old state with its old version number, and an index row must follow its account.
    /// </summary>
    internal sealed class GenericRestoreGuard : ICommandValidator<RestoreRecordVersion>
    {
        public IEnumerable<TypedError> Validate(RestoreRecordVersion command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return command.Record is { } record
                && (record.StartsWith(BankStreams.AccountCategory + "/", StringComparison.Ordinal)
                    || record.StartsWith(BankStreams.AccountIbanCategory + "/", StringComparison.Ordinal)
                    || record.StartsWith(BankStreams.PostingCategory + "/", StringComparison.Ordinal))
                ?
                [
                    new TypedError(
                        BankErrors.AccountRestoreNotSupported,
                        "Company bank accounts and bank postings are not set back to an earlier version; change an account with bank-account.update, reverse a posting with bank-entry.reverse-posting.",
                        "record",
                        "bank-account-update-command",
                        new SuggestedCommand(BankRules.Name<UpdateBankAccount>(), "Change the bank account with its own command.")),
                ]
                : [];
        }
    }

    /// <summary>
    /// Answers finance's <see cref="CompanyBankAccounts.Slot"/> (spec seller-master-data decision 4): the company bank
    /// account with an IBAN, through the IBAN index and the account record, both read through the context so the reads are
    /// recorded. An earlier provider's answer wins.
    /// </summary>
    internal sealed class CompanyBankAccountProvider : IChainedProvider<CompanyBankAccountRequest, CompanyBankAccountInfo?>
    {
        public CompanyBankAccountInfo? Provide(CompanyBankAccountRequest request, CompanyBankAccountInfo? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(reads);
            if (previous is not null || string.IsNullOrEmpty(request.Iban))
            {
                return previous;
            }

            return reads.Get<BankAccountIbanState>(BankStreams.AccountIban(request.Company, request.Iban)) is { } row
                && reads.Get<BankAccountState>(BankStreams.Account(request.Company, row.BankAccount)) is { } account
                ? new CompanyBankAccountInfo(account.Code, account.Name, account.Iban, account.Bic, account.Blocked)
                : null;
        }
    }

    public static Decision Create(CreateBankAccount c, IReadContext reads)
    {
        if (PersonSignedInRecently(reads, c) is { } person)
        {
            return Decision.Refuse(person);
        }

        if (BankRules.Company(reads) is not { } company)
        {
            return Decision.Refuse(BankRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (c.Code is null || !CodePattern().IsMatch(c.Code))
        {
            errors.Add(new TypedError(
                BankErrors.AccountCodeInvalid,
                $"'{c.Code}' is not a bank account code: 1 to 20 upper-case letters, digits and hyphens, e.g. LHV.",
                "code",
                "bank-account-code"));
        }

        if (string.IsNullOrWhiteSpace(c.Name))
        {
            errors.Add(NameRequired());
        }

        var iban = BankIdentifiers.Compact(c.Iban);
        if (!BankIdentifiers.IsIban(iban))
        {
            errors.Add(new TypedError(
                BankErrors.AccountIbanInvalid,
                $"'{c.Iban}' is not a valid IBAN: two letters, two check digits and up to 30 letters or digits whose ISO 13616 check gives 1.",
                "iban",
                "iban-valid"));
        }

        var bic = Bic(c.Bic, errors);
        var currency = string.IsNullOrWhiteSpace(c.Currency) ? company.BaseCurrency : c.Currency;
        if (BankRules.Decimals(currency, company, reads) is null)
        {
            errors.Add(new TypedError(
                FinanceErrors.CurrencyNotFound,
                $"Currency '{c.Currency}' does not exist in the company.",
                "currency",
                "currency-exists",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateCurrency))!, $"Create currency {c.Currency} first.")));
        }

        if (BankRules.CheckGlAccount(c.GlAccount, "glAccount", reads) is { } glError)
        {
            errors.Add(glError);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = BankStreams.Account(reads.Context.Company, c.Code!);
        if (reads.Get<BankAccountState>(stream) is not null)
        {
            errors.Add(new TypedError(
                BankErrors.AccountExists,
                $"Bank account {c.Code} already exists.",
                "code",
                "bank-account-unique",
                new SuggestedCommand(BankRules.Name<UpdateBankAccount>(), "Change the existing bank account instead.")));
        }

        var ibanRow = BankStreams.AccountIban(reads.Context.Company, iban);
        if (reads.Get<BankAccountIbanState>(ibanRow) is { } taken)
        {
            errors.Add(new TypedError(
                BankErrors.AccountIbanInUse,
                $"IBAN {iban} is already bank account {taken.BankAccount}.",
                "iban",
                "iban-unique"));
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision
                .Save(stream, new BankAccountState(c.Code!, c.Name.Trim(), iban, bic, currency!, c.GlAccount, false, 1))
                .AndSave(ibanRow, new BankAccountIbanState(iban, c.Code!));
    }

    public static Decision Update(UpdateBankAccount c, IReadContext reads)
    {
        if (PersonSignedInRecently(reads, c) is { } person)
        {
            return Decision.Refuse(person);
        }

        if (BankRules.Company(reads) is null)
        {
            return Decision.Refuse(BankRules.CompanyNotFound());
        }

        var state = BankRules.Account(c.Code, reads);
        if (state is null)
        {
            return Decision.Refuse(new TypedError(
                BankErrors.AccountNotFound,
                $"No bank account has the code '{c.Code}'.",
                "code",
                "bank-account-exists",
                new SuggestedCommand(BankRules.Name<CreateBankAccount>(), "Create the bank account instead.")));
        }

        var errors = new List<TypedError>();
        if (c.Name is not null && string.IsNullOrWhiteSpace(c.Name))
        {
            errors.Add(NameRequired());
        }

        var bic = c.Bic is { } given ? Bic(given.Value, errors) : state.Bic;
        if (c.GlAccount is not null && c.GlAccount != state.GlAccount && BankRules.CheckGlAccount(c.GlAccount, "glAccount", reads) is { } glError)
        {
            errors.Add(glError);
        }

        if (c.ExpectedVersion is { } expected && expected != state.Version)
        {
            errors.Add(new TypedError(
                BankErrors.AccountVersionConflict,
                FormattableString.Invariant($"Bank account {state.Code} is at version {state.Version}, not {expected}; reload it and look at it again."),
                "expectedVersion",
                "version-current"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var next = state with
        {
            Name = c.Name?.Trim() ?? state.Name,
            Bic = bic,
            GlAccount = c.GlAccount ?? state.GlAccount,
            Blocked = c.Blocked ?? state.Blocked,
        };
        return next == state ? Decision.None : Decision.Save(BankStreams.Account(reads.Context.Company, state.Code), next with { Version = state.Version + 1 });
    }

    /// <summary>The BIC as stored (null when blank), or an error on <c>bic</c>.</summary>
    private static string? Bic(string? given, List<TypedError> errors)
    {
        if (string.IsNullOrWhiteSpace(given))
        {
            return null;
        }

        var bic = BankIdentifiers.Compact(given);
        if (!BankIdentifiers.IsBic(bic))
        {
            errors.Add(new TypedError(
                BankErrors.AccountBicInvalid,
                $"'{given}' is not a valid BIC: 8 or 11 characters, 4 letters for the bank, 2 for the country, then letters or digits.",
                "bic",
                "bic-valid"));
        }

        return bic;
    }

    /// <summary>
    /// The refusal for an agent or plugin, also one acting for a person, and for a person without a sign-in in the last
    /// 15 minutes (spec seller-master-data decision 12): a company bank account is printed on documents and paid into.
    /// The step-up is the kernel's rule (<see cref="IReadContext.RecentSignIn"/>) checked here rather than by marking the
    /// commands, which would add them to the marked commands of bank B97. System actors are in-process host code (seeds).
    /// </summary>
    private static TypedError? PersonSignedInRecently(IReadContext reads, Command command) =>
        reads.Context.Actor.Kind switch
        {
            ActorKind.Agent or ActorKind.Plugin => new TypedError(BankErrors.AccountNeedsPerson, "Only a person can create or change a company bank account.", rule: "person-required"),
            ActorKind.Person when !reads.RecentSignIn => RequiresRecentSignInAttribute.Refusal(ContractNameAttribute.Of(command.GetType())!, reads.Context),
            _ => null,
        };

    private static TypedError NameRequired() =>
        new(BankErrors.AccountNameRequired, "The bank account needs a name.", "name", "name-required");

    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9-]{0,19}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
