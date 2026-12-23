using System.Globalization;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// A structured postal address (of the company) (spec docs/specs/slice-4/seller-master-data.md). The country is the
/// company's country (<see cref="CompanyState.Country"/>), so the address has none of its own.
/// </summary>
/// <param name="Street">The street and house, e.g. "Narva mnt 5"; required.</param>
/// <param name="Street2">A second address line, or null.</param>
/// <param name="PostalCode">The postal code, or null.</param>
/// <param name="City">The city, or null.</param>
/// <param name="Region">The region or county, or null.</param>
[Label("en", "Address")]
[Label("et", "Aadress")]
public sealed record PostalAddress(
    [Label("en", "Street"), Label("et", "Tänav")] string Street,
    [Label("en", "Address line 2"), Label("et", "Aadressi 2. rida")] string? Street2 = null,
    [Label("en", "Postal code"), Label("et", "Postiindeks")] string? PostalCode = null,
    [Label("en", "City"), Label("et", "Linn")] string? City = null,
    [Label("en", "Region"), Label("et", "Maakond")] string? Region = null);

/// <summary>
/// Sets the company's details as a seller (record <see cref="FinanceStreams.CompanyDetails"/>): what documents,
/// e-invoices and tax returns name the company by. The whole record is set: an optional member left out is cleared.
/// Saving the same values again saves nothing. Spec docs/specs/slice-4/seller-master-data.md SM1–SM7.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="LegalName">The legal name printed on documents; required.</param>
/// <param name="RegistrationNumber">The business register code, or null.</param>
/// <param name="VatNumber">The VAT registration number with its country prefix, or null; stored without spaces in upper case.</param>
/// <param name="Address">The registered address, or null.</param>
/// <param name="Email">The e-mail address printed, or null.</param>
/// <param name="Phone">The phone number printed, or null.</param>
/// <param name="Website">The website printed, or null.</param>
/// <param name="BankAccounts">The IBANs of the company bank accounts printed on documents, in order; each must be a bank account of the company that is not blocked. Null for none.</param>
/// <param name="ExpectedVersion">The version the caller edited; when given and not the current one, the command is refused.</param>
[ContractName("company.set-details")]
[ConsequenceClass(ConsequenceClass.BankAccount)]
[ConsequenceClass(ConsequenceClass.VatNumber)]
[ConsequenceClass(ConsequenceClass.Address)]
[Keywords("en", "seller", "VAT number", "address", "bank account")]
[Keywords("et", "müüja", "KMKR", "aadress", "pangakonto")]
[Label("en", "Set company details")]
[Label("et", "Määra ettevõtte andmed")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SetCompanyDetails(
    Guid CommandId,
    [Label("en", "Legal name"), Label("et", "Ärinimi")] string LegalName,
    [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNumber = null,
    [Label("en", "VAT number"), Label("et", "KMKR number")] string? VatNumber = null,
    [NotPersonalData("the company's own contact details, printed on its documents")] [Label("en", "Address"), Label("et", "Aadress")] PostalAddress? Address = null,
    [NotPersonalData("the company's own contact details, printed on its documents")] [Label("en", "E-mail"), Label("et", "E-post")] string? Email = null,
    [NotPersonalData("the company's own contact details, printed on its documents")] [Label("en", "Phone"), Label("et", "Telefon")] string? Phone = null,
    [Label("en", "Website"), Label("et", "Veebileht")] string? Website = null,
    [Label("en", "Bank accounts on documents"), Label("et", "Pangakontod dokumentidel")] IReadOnlyList<string>? BankAccounts = null,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// Sets the company details back to an earlier version: that version's values are saved as a new version (with the new
/// version number), so the history keeps every change (design rule 4). The kernel's generic
/// <c>record.restore-version</c> is refused for company details, because it would keep the old version number in the
/// state. Refuses <c>record.not-found</c> without details and <c>record.version-not-found</c> (field <c>version</c>) for a
/// version that does not exist. Spec seller-master-data SM6.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Version">The version to set back to, from 1.</param>
[ContractName("company.restore-details-version")]
[Label("en", "Restore company details version")]
[Label("et", "Taasta ettevõtte andmete versioon")]
public sealed record RestoreCompanyDetailsVersion(
    Guid CommandId,
    [Label("en", "Version"), Label("et", "Versioon")] long Version) : Command(CommandId);

/// <summary>The company's details as a seller (versioned record <see cref="FinanceStreams.CompanyDetails"/>).</summary>
/// <param name="LegalName">The legal name.</param>
/// <param name="RegistrationNumber">The registration number, or null.</param>
/// <param name="VatNumber">The VAT number, without spaces, upper case, or null.</param>
/// <param name="Address">The address, or null.</param>
/// <param name="Email">The e-mail, or null.</param>
/// <param name="Phone">The phone, or null.</param>
/// <param name="Website">The website, or null.</param>
/// <param name="BankAccounts">The IBANs printed on documents, without spaces, upper case, in order (empty for none).</param>
/// <param name="Version">1 after the first save, plus one per change.</param>
[AgentVisible(TrustReasons.CompanyText)]
[Label("en", "Company details"), Label("et", "Ettevõtte andmed")]
public sealed record CompanyDetails(
    string LegalName,
    string? RegistrationNumber,
    string? VatNumber,
    [NotPersonalData("the company's own contact details, printed on its documents")] PostalAddress? Address,
    [NotPersonalData("the company's own contact details, printed on its documents")] string? Email,
    [NotPersonalData("the company's own contact details, printed on its documents")] string? Phone,
    string? Website,
    IReadOnlyList<string> BankAccounts,
    long Version);

/// <summary>What <see cref="CompanyBankAccounts.Slot"/> is asked: a bank account of a company by its IBAN.</summary>
/// <param name="Company">The company.</param>
/// <param name="Iban">The IBAN, without spaces, upper case.</param>
public sealed record CompanyBankAccountRequest(CompanyId Company, string Iban);

/// <summary>A company bank account as the slot answers it.</summary>
/// <param name="Code">The bank account's code.</param>
/// <param name="Name">The bank account's name (printed as the bank name).</param>
/// <param name="Iban">The IBAN, without spaces, upper case.</param>
/// <param name="Bic">The BIC, or null.</param>
/// <param name="Blocked">True when the account is blocked.</param>
public sealed record CompanyBankAccountInfo(string Code, string Name, string Iban, string? Bic, bool Blocked);

/// <summary>
/// The company bank accounts the details can name (spec seller-master-data decision 4). The core keeps no bank
/// accounts of its own: the module that owns them (the bank module) answers the chained slot.
/// </summary>
public static class CompanyBankAccounts
{
    /// <summary>The chained slot <c>finance.company-bank-account</c>: a bank account of the company by IBAN, or null when none.</summary>
    public static readonly ProviderSlot<CompanyBankAccountRequest, CompanyBankAccountInfo?> Slot =
        ProviderSlot.Chained<CompanyBankAccountRequest, CompanyBankAccountInfo?>("finance.company-bank-account", _ => null);
}

/// <summary>A bank account as the seller prints it.</summary>
/// <param name="Iban">The IBAN, without spaces.</param>
/// <param name="Name">The bank account's name.</param>
/// <param name="Bic">The BIC, or null.</param>
public sealed record CompanySellerBankAccount(string Iban, string Name, string? Bic);

/// <summary>The company as a seller, as documents, e-invoicing and tax returns read it (spec decision 5).</summary>
/// <param name="Name">The legal name (the company's name without details).</param>
/// <param name="RegistrationNumber">The registration number, or null.</param>
/// <param name="VatNumber">The VAT number, or null.</param>
/// <param name="Address">The structured address, or null.</param>
/// <param name="AddressLine">The address as one line (spec SM12), or null.</param>
/// <param name="Email">The e-mail, or null.</param>
/// <param name="Phone">The phone, or null.</param>
/// <param name="Website">The website, or null.</param>
/// <param name="BankAccounts">The details' bank accounts that exist and are not blocked, in the details' order.</param>
/// <param name="CompanyVersion">The company stream's version.</param>
/// <param name="DetailsVersion">The details record's version; null when the company has no details.</param>
public sealed record CompanySeller(
    string Name,
    string? RegistrationNumber,
    string? VatNumber,
    PostalAddress? Address,
    string? AddressLine,
    string? Email,
    string? Phone,
    string? Website,
    IReadOnlyList<CompanySellerBankAccount> BankAccounts,
    long CompanyVersion,
    long? DetailsVersion);

/// <summary>Reads the company as a seller (spec seller-master-data decision 5). Pure.</summary>
public static class CompanySellers
{
    /// <summary>
    /// The seller of <paramref name="company"/>: its details, or without details its name and registration number; the
    /// address as one line; the bank accounts resolved through <see cref="CompanyBankAccounts.Slot"/>, leaving out those
    /// missing or blocked. Every read goes through <paramref name="reads"/>, so it is recorded. Null without a company.
    /// </summary>
    /// <param name="reads">The read context of the command being decided.</param>
    /// <param name="company">The company.</param>
    public static CompanySeller? Read(IReadContext reads, CompanyId company)
    {
        ArgumentNullException.ThrowIfNull(reads);
        if (reads.Get<CompanyState>(FinanceStreams.Company(company)) is not { } state)
        {
            return null;
        }

        if (reads.Get<CompanyDetails>(FinanceStreams.CompanyDetails(company)) is not { } details)
        {
            return new CompanySeller(state.Name, Text(state.RegistrationNo), null, null, null, null, null, null, [], state.Version, null);
        }

        var accounts = new List<CompanySellerBankAccount>();
        foreach (var iban in details.BankAccounts)
        {
            if (reads.Provide(CompanyBankAccounts.Slot, new CompanyBankAccountRequest(company, iban)) is { Blocked: false } account)
            {
                accounts.Add(new CompanySellerBankAccount(account.Iban, account.Name, account.Bic));
            }
        }

        return new CompanySeller(
            details.LegalName,
            details.RegistrationNumber,
            details.VatNumber,
            details.Address,
            details.Address is null ? null : AddressLine(details.Address),
            details.Email,
            details.Phone,
            details.Website,
            accounts,
            state.Version,
            details.Version);
    }

    /// <summary>The address as one line: street, street 2, "postal code city" and region, the non-blank ones joined by ", " (spec SM12).</summary>
    /// <param name="address">The address.</param>
    public static string AddressLine(PostalAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var town = string.Join(' ', new[] { address.PostalCode, address.City }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
        return string.Join(", ", new[] { address.Street, address.Street2, town, address.Region }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>The handlers of <see cref="SetCompanyDetails"/> and <see cref="RestoreCompanyDetailsVersion"/>.</summary>
internal static partial class CompanyDetailsHandlers
{
    /// <summary>The contract name of the bank module's command that creates a company bank account (a suggestion only).</summary>
    private const string CreateBankAccountCommand = "bank-account.create";

    /// <summary>The contract name of the bank module's command that changes (and unblocks) a company bank account.</summary>
    private const string UpdateBankAccountCommand = "bank-account.update";

    /// <summary>
    /// Refuses the kernel's generic <c>record.restore-version</c> for company details: it would save an old state with its
    /// old version number. <c>company.restore-details-version</c> saves the old values as a new version.
    /// </summary>
    internal sealed class GenericRestoreGuard : ICommandValidator<RestoreRecordVersion>
    {
        public IEnumerable<TypedError> Validate(RestoreRecordVersion command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return command.Record is { } record && record.StartsWith(FinanceStreams.CompanyDetailsCategory + "/", StringComparison.Ordinal)
                ?
                [
                    new TypedError(
                        FinanceErrors.CompanyDetailsRestoreNotSupported,
                        "Company details are set back with company.restore-details-version, which saves the old values as a new version.",
                        "record",
                        "company-details-restore-command",
                        new SuggestedCommand(Rules.Name<RestoreCompanyDetailsVersion>(), "Restore the version with the company details command.")),
                ]
                : [];
        }
    }

    public static Decision Set(SetCompanyDetails command, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(reads);
        if (CompanyRefusal(reads) is { } refusal)
        {
            return refusal;
        }

        var company = reads.Context.Company;
        var record = FinanceStreams.CompanyDetails(company);
        var current = reads.Get<CompanyDetails>(record);
        var vatNumber = Compact(command.VatNumber);
        var ibans = (command.BankAccounts ?? []).Select(i => Compact(i) ?? string.Empty).ToArray();
        if (StepUp(reads, current, vatNumber, ibans, Rules.Name<SetCompanyDetails>()) is { } stepUp)
        {
            return stepUp;
        }

        var errors = new List<TypedError>();
        var legalName = Text(command.LegalName);
        if (legalName is null)
        {
            errors.Add(new TypedError(FinanceErrors.CompanyLegalNameRequired, "The company needs a legal name.", "legalName", "legal-name-required"));
        }

        var registrationNumber = Text(command.RegistrationNumber);
        if (registrationNumber is not null && !RegistrationNumberPattern().IsMatch(registrationNumber))
        {
            errors.Add(new TypedError(
                FinanceErrors.CompanyRegistrationNumberInvalid,
                $"'{registrationNumber}' is not a registration number: 1 to 35 letters, digits, spaces, '-', '.' or '/'.",
                "registrationNumber",
                "registration-number-shape"));
        }

        if (vatNumber is not null && !VatNumberPattern().IsMatch(vatNumber))
        {
            errors.Add(new TypedError(
                FinanceErrors.CompanyVatNumberInvalid,
                $"'{command.VatNumber}' is not a VAT number: a two-letter country prefix and 2 to 13 letters or digits.",
                "vatNumber",
                "vat-number-shape"));
        }

        PostalAddress? address = null;
        if (command.Address is { } givenAddress)
        {
            var street = Text(givenAddress.Street);
            if (street is null)
            {
                errors.Add(new TypedError(FinanceErrors.CompanyAddressStreetRequired, "The address needs a street.", "address.street", "address-street-required"));
            }

            address = new PostalAddress(street ?? string.Empty, Text(givenAddress.Street2), Text(givenAddress.PostalCode), Text(givenAddress.City), Text(givenAddress.Region));
        }

        var email = Text(command.Email);
        if (email is not null && !IsEmail(email))
        {
            errors.Add(new TypedError(
                FinanceErrors.CompanyEmailInvalid,
                $"'{email}' is not an e-mail address: one '@' with text before it and a domain with a dot after it, no spaces.",
                "email",
                "email-shape"));
        }

        var accounts = CheckBankAccounts(company, ibans, command.BankAccounts ?? [], reads, errors);

        if (command.ExpectedVersion is { } expected && expected != (current?.Version ?? 0))
        {
            errors.Add(new TypedError(
                FinanceErrors.CompanyDetailsVersionConflict,
                string.Create(CultureInfo.InvariantCulture, $"The company details are at version {current?.Version ?? 0}, not {expected}; open them again and repeat the change."),
                "expectedVersion",
                "version-current"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var next = new CompanyDetails(legalName!, registrationNumber, vatNumber, address, email, Text(command.Phone), Text(command.Website), accounts, (current?.Version ?? 0) + 1);
        return current is not null && SameValues(current, next) ? Decision.None : Decision.Save(record, next);
    }

    public static Decision Restore(RestoreCompanyDetailsVersion command, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(reads);
        if (CompanyRefusal(reads) is { } refusal)
        {
            return refusal;
        }

        var record = FinanceStreams.CompanyDetails(reads.Context.Company);
        if (reads.Get<CompanyDetails>(record) is not { } current)
        {
            return Decision.Refuse(new TypedError(
                RecordErrorCodes.NotFound,
                "The company has no details yet.",
                "record",
                "record-exists"));
        }

        var old = command.Version >= 1 && command.Version <= current.Version ? reads.GetVersion<CompanyDetails>(record, command.Version) : null;
        if (old is null)
        {
            return Decision.Refuse(new TypedError(
                RecordErrorCodes.VersionNotFound,
                string.Create(CultureInfo.InvariantCulture, $"The company details have versions 1 to {current.Version}, not {command.Version}."),
                "version",
                "record-version-exists"));
        }

        if (StepUp(reads, current, old.VatNumber, old.BankAccounts, Rules.Name<RestoreCompanyDetailsVersion>()) is { } stepUp)
        {
            return stepUp;
        }

        // A set-back re-checks the bank accounts like a set (review decision 11, SM6b): one blocked since is refused.
        var errors = new List<TypedError>();
        CheckBankAccounts(reads.Context.Company, old.BankAccounts, old.BankAccounts, reads, errors);
        return errors.Count > 0 ? Decision.Refuse(errors) : Decision.Save(record, old with { Version = current.Version + 1 });
    }

    /// <summary>
    /// Checks the printed bank accounts (compact <paramref name="ibans"/>, <paramref name="given"/> as typed for the
    /// messages): each once, each a bank account of the company through <see cref="CompanyBankAccounts.Slot"/>, none
    /// blocked. Returns the list to save (duplicates left out).
    /// </summary>
    private static List<string> CheckBankAccounts(CompanyId company, IReadOnlyList<string> ibans, IReadOnlyList<string> given, IReadContext reads, List<TypedError> errors)
    {
        var accounts = new List<string>();
        for (var i = 0; i < ibans.Count; i++)
        {
            var field = string.Create(CultureInfo.InvariantCulture, $"bankAccounts[{i}]");
            var iban = ibans[i];
            if (accounts.Contains(iban, StringComparer.Ordinal))
            {
                errors.Add(new TypedError(FinanceErrors.CompanyBankAccountDuplicate, $"Bank account {iban} is already in the list.", field, "bank-account-once"));
                continue;
            }

            accounts.Add(iban);
            var account = iban.Length == 0 ? null : reads.Provide(CompanyBankAccounts.Slot, new CompanyBankAccountRequest(company, iban));
            if (account is null)
            {
                errors.Add(new TypedError(
                    FinanceErrors.CompanyBankAccountNotFound,
                    $"The company has no bank account with IBAN '{given[i]}'.",
                    field,
                    "bank-account-exists",
                    new SuggestedCommand(CreateBankAccountCommand, "Create the bank account first.")));
            }
            else if (account.Blocked)
            {
                errors.Add(new TypedError(
                    FinanceErrors.CompanyBankAccountBlocked,
                    $"Bank account {account.Code} ({iban}) is blocked.",
                    field,
                    "bank-account-in-effect",
                    new SuggestedCommand(UpdateBankAccountCommand, "Unblock the bank account, or choose another one.")));
            }
        }

        return accounts;
    }

    /// <summary>
    /// The step-up refusal (review decision 12, SM8a) when a person without a recent sign-in changes the VAT number or the
    /// printed IBANs (compared as stored; from no details any VAT number or IBAN is a change); null otherwise. An address
    /// or contact change needs none; system actors are exempt (agents and plugins are refused before).
    /// </summary>
    private static Decision? StepUp(IReadContext reads, CompanyDetails? current, string? vatNumber, IReadOnlyList<string> ibans, string commandName)
    {
        var changed = vatNumber != current?.VatNumber || !ibans.SequenceEqual(current?.BankAccounts ?? [], StringComparer.Ordinal);
        return changed && reads.Context.Actor.Kind == ActorKind.Person && !reads.RecentSignIn
            ? Decision.Refuse(RequiresRecentSignInAttribute.Refusal(commandName, reads.Context))
            : null;
    }

    /// <summary>
    /// The refusal when an agent or plugin runs the command (review decision 12: only people change what documents print
    /// about the seller, also when an agent acts for one; system actors are in-process host code), when the context has
    /// no company, or when the company does not exist; else null.
    /// </summary>
    private static Decision? CompanyRefusal(IReadContext reads)
    {
        if (reads.Context.Actor.Kind is ActorKind.Agent or ActorKind.Plugin)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.CompanyDetailsNeedsPerson,
                "Only a person can change the company details (the VAT number and bank accounts printed on documents).",
                rule: "person-required"));
        }

        if (reads.Context.Company.Value == Guid.Empty)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.CompanyContextRequired, "Company details belong to a company: run the command in the company's context.", rule: "company-context"));
        }

        return Rules.CompanyExists(reads) ? null : Decision.Refuse(Rules.CompanyNotFound());
    }

    private static bool SameValues(CompanyDetails a, CompanyDetails b) =>
        a.LegalName == b.LegalName
        && a.RegistrationNumber == b.RegistrationNumber
        && a.VatNumber == b.VatNumber
        && a.Address == b.Address
        && a.Email == b.Email
        && a.Phone == b.Phone
        && a.Website == b.Website
        && a.BankAccounts.SequenceEqual(b.BankAccounts, StringComparer.Ordinal);

    /// <summary>True for one '@' with text before it, a domain with a dot that is neither first nor last after it, and no whitespace.</summary>
    private static bool IsEmail(string value)
    {
        var at = value.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at != value.LastIndexOf('@') || value.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var domain = value[(at + 1)..];
        return domain.IndexOf('.', StringComparison.Ordinal) > 0 && !domain.EndsWith('.');
    }

    /// <summary>The text trimmed, or null when blank.</summary>
    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>The text without whitespace, upper case, or null when blank.</summary>
    private static string? Compact(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : string.Concat(value.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    [GeneratedRegex(@"^[\p{L}0-9 ./-]{1,35}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RegistrationNumberPattern();

    [GeneratedRegex(@"^[A-Z]{2}[A-Z0-9]{2,13}\z", RegexOptions.CultureInvariant)]
    private static partial Regex VatNumberPattern();
}

