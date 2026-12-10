using NewDay.Kernel;

namespace NewDay.Modules.Banking;

/// <summary>
/// Creates a company bank account (spec docs/specs/slice-3/bank.md B1–B4): version 1 of the versioned record
/// <see cref="BankStreams.Account"/>. The IBAN (ISO 13616) and BIC (ISO 9362) are stored without spaces in upper case;
/// the currency is the company's base currency when not given. The G/L account must exist, allow direct posting and
/// not be blocked. IBAN and currency never change afterwards.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The bank account's code, unique in the company: upper-case letters, digits and hyphens, e.g. <c>LHV</c>.</param>
/// <param name="Name">A name for people, e.g. "LHV arveldus"; required.</param>
/// <param name="Iban">The account's IBAN; spaces are ignored, letters may be lower case.</param>
/// <param name="GlAccount">The G/L account statements and payments of this account post to, e.g. <c>1020</c>.</param>
/// <param name="Currency">ISO 4217 code of the account; null for the company's base currency.</param>
/// <param name="Bic">The bank's BIC (8 or 11 characters), or null.</param>
[ContractName("bank-account.create")]
[ConsequenceClass(ConsequenceClass.BankAccount)]
[Keywords("en", "new bank account")]
[Keywords("et", "uus pangakonto")]
[Label("en", "Create bank account")]
[Label("et", "Loo pangakonto")]
public sealed record CreateBankAccount(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "IBAN"), Label("et", "IBAN")] string Iban,
    [Label("en", "G/L account"), Label("et", "Pearaamatu konto")] string GlAccount,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "BIC"), Label("et", "BIC")] string? Bic = null) : Command(CommandId);

/// <summary>
/// Changes a company bank account (spec B5). A member left out keeps its value; the BIC given as null is cleared; name,
/// G/L account and blocked keep their value on null. IBAN and currency cannot change. A change that changes nothing
/// saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The bank account.</param>
/// <param name="Name">The new name, or null to keep it.</param>
/// <param name="Bic">The new BIC; null clears it; left out keeps it.</param>
/// <param name="GlAccount">The new G/L account, or null to keep it.</param>
/// <param name="Blocked">True blocks the account for imports and payment files; null keeps it.</param>
/// <param name="ExpectedVersion">The version the caller edited; when given and not the current one, the command is refused.</param>
[ContractName("bank-account.update")]
[ConsequenceClass(ConsequenceClass.BankAccount)]
[Label("en", "Change bank account")]
[Label("et", "Muuda pangakontot")]
public sealed record UpdateBankAccount(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi")] string? Name = null,
    [Label("en", "BIC"), Label("et", "BIC")] Optional<string?>? Bic = null,
    [Label("en", "G/L account"), Label("et", "Pearaamatu konto")] string? GlAccount = null,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool? Blocked = null,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>A company bank account (versioned record <see cref="BankStreams.Account"/>).</summary>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="Iban">The IBAN, without spaces, upper case.</param>
/// <param name="Bic">The BIC, upper case, or null.</param>
/// <param name="Currency">The account currency.</param>
/// <param name="GlAccount">The G/L account.</param>
/// <param name="Blocked">True when blocked for imports and payment files.</param>
/// <param name="Version">1 after creation, plus one per change.</param>
public sealed record BankAccountState(
    string Code,
    [AgentVisible(TrustReasons.CompanyText)] string Name,
    string Iban,
    string? Bic,
    string Currency,
    string GlAccount,
    bool Blocked,
    long Version);
