using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Where an account belongs in the financial statements.</summary>
public enum AccountCategory
{
    /// <summary>Balance sheet: assets.</summary>
    Asset,

    /// <summary>Balance sheet: liabilities.</summary>
    Liability,

    /// <summary>Balance sheet: equity.</summary>
    Equity,

    /// <summary>Income statement: income.</summary>
    Income,

    /// <summary>Income statement: expenses.</summary>
    Expense,
}

/// <summary>Creates a G/L account in the company's chart of accounts. Version 1.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="No">The account number: 1–20 characters, uppercase letters, digits, '.', '-' or '_'; unique per company.</param>
/// <param name="Name">The account name; required.</param>
/// <param name="Category">Where the account belongs in the financial statements.</param>
/// <param name="DirectPosting">False when only posting rules (through posting groups and tax categories) may post to it, not manual journals.</param>
/// <param name="Cash">
/// True when the account holds money (a till, a card or broker cash account): it counts as money in bank and cash on the
/// home page (spec docs/specs/home-key-figures.md). Only an asset account can be one. Bank accounts' G/L accounts count
/// without it.
/// </param>
[ContractName("account.create")]
[Keywords("en", "new account")]
[Keywords("et", "uus konto")]
[Keywords("en", "g/l account", "chart of accounts")]
[Keywords("et", "konto", "kontoplaan")]
[Label("en", "Create G/L account")]
[Label("et", "Loo pearaamatukonto")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateAccount(
    Guid CommandId,
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Category"), Label("et", "Kategooria")] AccountCategory Category,
    [Label("en", "Direct posting"), Label("et", "Otsekonteerimine")] bool DirectPosting = true,
    [Label("en", "Cash account"), Label("et", "Rahakonto"), Hint("en", CashHints.En), Hint("et", CashHints.Et)] bool Cash = false) : Command(CommandId);

/// <summary>The hint of the cash marker on <see cref="CreateAccount"/> and <see cref="UpdateAccount"/> (spec home-key-figures HK5).</summary>
internal static class CashHints
{
    /// <summary>The hint in en.</summary>
    public const string En = "Counts as money in bank and cash on the home page (a till, a card or broker cash account). Bank accounts' G/L accounts count without it.";

    /// <summary>The hint in et.</summary>
    public const string Et = "Arvestatakse avalehel raha hulka (kassa, kaardi- või maaklerikonto). Pangakontode pearaamatukontod arvestatakse ka ilma selleta.";
}

/// <summary>
/// Changes a G/L account. Fields left null stay as they are. Every accepted change makes a new
/// version; the account's event stream is its version history. A change that changes nothing is
/// accepted and emits nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="No">The account number; the number itself cannot change.</param>
/// <param name="Name">The new name, or null to keep it; must not be empty.</param>
/// <param name="Category">The new category, or null to keep it.</param>
/// <param name="DirectPosting">The new direct-posting flag, or null to keep it.</param>
/// <param name="Blocked">True blocks the account for posting, false unblocks it, null keeps it.</param>
/// <param name="ExpectedVersion">The version the caller edited; when given and not the current one, the command is refused. Null skips the check.</param>
/// <param name="Cash">True marks the account as a cash account; false or given as null unmarks it; left out keeps it (spec home-key-figures).</param>
[ContractName("account.update")]
[Label("en", "Change G/L account")]
[Label("et", "Muuda pearaamatukontot")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateAccount(
    Guid CommandId,
    [Label("en", "No."), Label("et", "Nr"), Reference(FinanceReadNames.Account)] string No,
    [Label("en", "Name"), Label("et", "Nimi")] string? Name = null,
    [Label("en", "Category"), Label("et", "Kategooria")] AccountCategory? Category = null,
    [Label("en", "Direct posting"), Label("et", "Otsekonteerimine")] bool? DirectPosting = null,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool? Blocked = null,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null,
    [Label("en", "Cash account"), Label("et", "Rahakonto"), Hint("en", CashHints.En), Hint("et", CashHints.Et)] Optional<bool?>? Cash = null) : Command(CommandId);

/// <summary>A G/L account was created (version 1, not blocked).</summary>
/// <param name="No">The account number.</param>
/// <param name="Name">The name.</param>
/// <param name="Category">The category.</param>
/// <param name="DirectPosting">Whether manual journals may post to it.</param>
[ContractName("account.created")]
[Label("et", "Konto loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AccountCreated(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Category"), Label("et", "Kategooria")] AccountCategory Category,
    [Label("en", "Direct posting"), Label("et", "Otsekonteerimine")] bool DirectPosting) : Event
{
    /// <summary>True when the account is a cash account (spec home-key-figures); false in events stored before the marker existed.</summary>
    [Label("en", "Cash account"), Label("et", "Rahakonto")]
    public bool Cash { get; init; }
}

/// <summary>A G/L account changed; carries the whole new version, so the history needs no folding to read.</summary>
/// <param name="No">The account number.</param>
/// <param name="Version">The new version number.</param>
/// <param name="Name">The name.</param>
/// <param name="Category">The category.</param>
/// <param name="DirectPosting">Whether manual journals may post to it.</param>
/// <param name="Blocked">Whether the account is blocked.</param>
[ContractName("account.updated")]
[Label("et", "Konto muudetud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AccountUpdated(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Category"), Label("et", "Kategooria")] AccountCategory Category,
    [Label("en", "Direct posting"), Label("et", "Otsekonteerimine")] bool DirectPosting,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked) : Event
{
    /// <summary>True when the account is a cash account (spec home-key-figures); false in events stored before the marker existed.</summary>
    [Label("en", "Cash account"), Label("et", "Rahakonto")]
    public bool Cash { get; init; }
}

/// <summary>The state of a G/L account.</summary>
/// <param name="No">The account number.</param>
/// <param name="Name">The name.</param>
/// <param name="Category">The category.</param>
/// <param name="DirectPosting">Whether manual journals may post to it.</param>
/// <param name="Blocked">Whether the account is blocked.</param>
/// <param name="Version">1 after creation, plus one per change.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AccountState(string No, string Name, AccountCategory Category, bool DirectPosting, bool Blocked, long Version)
{
    /// <summary>True when the account is a cash account (spec home-key-figures); false for accounts stored before the marker existed.</summary>
    public bool Cash { get; init; }
}
