using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Ledger;

/// <summary>
/// Revalues the open foreign-currency invoices and credit memos (receivables and payables) at the rate valid on
/// <paramref name="PostingDate"/>, the last day of an accounting period: one entry with a line per item and the
/// unrealised gains and losses, numbered from <see cref="LedgerNumberSeries.Revaluation"/>, and its reversal on the
/// next day. Once per date unless reversed.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PostingDate">The revaluation date: the last day of a period; the next day must be in an open period.</param>
[ContractName("revaluation.post")]
[Keywords("en", "exchange rate", "unrealised", "period end")]
[Keywords("et", "valuutakurss", "ümberhindlus", "perioodi lõpp")]
[Label("en", "Revalue foreign currency items")]
[Label("et", "Hinda valuutakanded ümber")]
public sealed record PostRevaluation(
    Guid CommandId,
    [Label("en", "Revaluation date"), Label("et", "Ümberhindluse kuupäev")] DateOnly PostingDate) : Command(CommandId);

/// <summary>Reverses a revaluation (its compensating command): negates its entry and its automatic reversal, each on its own date.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="RevaluationNo">The revaluation's number, e.g. <c>RV-1</c>.</param>
[ContractName("revaluation.reverse")]
[RequiresReason]
[Label("en", "Reverse revaluation")]
[Label("et", "Storneeri ümberhindlus")]
public sealed record ReverseRevaluation(
    Guid CommandId,
    [Label("en", "Revaluation no."), Label("et", "Ümberhindluse nr")] string RevaluationNo) : Command(CommandId);

/// <summary>
/// Sets the company's ledger setup (a versioned record): the accounts unrealised exchange gains and losses post
/// to. Null keeps a value; an empty text clears it.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="UnrealizedGainsAccount">The account unrealised gains are credited to; null keeps it, empty clears it.</param>
/// <param name="UnrealizedLossesAccount">The account unrealised losses are debited to; null keeps it, empty clears it.</param>
/// <param name="YearEndResultAccount">The equity account the year-end close moves the year's result to (spec year-end-close decision 1); null keeps it, empty clears it.</param>
[ContractName("ledger-setup.set")]
[RequiresReason]
[Label("en", "Set ledger setup")]
[Label("et", "Määra pearaamatu seadistus")]
public sealed record SetLedgerSetup(
    Guid CommandId,
    [Label("en", "Unrealised exchange gains account"), Label("et", "Realiseerimata kursikasumi konto"), Reference(Finance.FinanceReadNames.Account)] string? UnrealizedGainsAccount = null,
    [Label("en", "Unrealised exchange losses account"), Label("et", "Realiseerimata kursikahjumi konto"), Reference(Finance.FinanceReadNames.Account)] string? UnrealizedLossesAccount = null,
    [Label("en", "Year-end result account"), Label("et", "Aruandeaasta tulemuse konto"), Hint("en", "Equity account that receives the year's result"), Hint("et", "Omakapitali konto, kuhu kantakse aasta tulem"), Reference(Finance.FinanceReadNames.PostingAccount)] string? YearEndResultAccount = null) : Command(CommandId);

/// <summary>One item a revaluation revalued. Amounts are signed as on the control account.</summary>
/// <param name="DocumentNo">The item's document number, e.g. <c>SI-1</c>.</param>
/// <param name="Party">The item's party.</param>
/// <param name="Account">The item's control account.</param>
/// <param name="Currency">The item's currency.</param>
/// <param name="Remaining">The amount open on the revaluation date, in the item's currency.</param>
/// <param name="RemainingAccounting">The same in the base currency, as booked.</param>
/// <param name="Rate">The rate valid on the revaluation date.</param>
/// <param name="Revalued">Remaining × rate, rounded half away from zero to base-currency precision.</param>
/// <param name="Difference">Revalued − remaining accounting; positive is a debit on the control account (a gain).</param>
public sealed record RevaluedItem(
    string DocumentNo,
    PartyRef Party,
    string Account,
    string Currency,
    decimal Remaining,
    decimal RemainingAccounting,
    [Label("en", "Rate"), Label("et", "Kurss")] decimal Rate,
    decimal Revalued,
    decimal Difference);

/// <summary>A revaluation was posted (stream <see cref="LedgerStreams.Revaluation"/>).</summary>
/// <param name="No">The revaluation's number, e.g. <c>RV-1</c>; also its entries' document number.</param>
/// <param name="PostingDate">The revaluation date.</param>
/// <param name="ReversalDate">The date of the automatic reversal: the next day.</param>
/// <param name="Items">The items with a difference, in line order (currency, then document number).</param>
/// <param name="Gains">The total of positive differences, credited to the unrealised gains account.</param>
/// <param name="Losses">The total of negative differences as a positive amount, debited to the unrealised losses account.</param>
[ContractName("ledger.revaluation-posted")]
[Label("et", "Ümberhindlus kirjendatud")]
public sealed record RevaluationPosted(
    string No,
    DateOnly PostingDate,
    DateOnly ReversalDate,
    IReadOnlyList<RevaluedItem> Items,
    decimal Gains,
    decimal Losses) : Event;

/// <summary>A revaluation was reversed by <see cref="ReverseRevaluation"/>.</summary>
/// <param name="No">The revaluation's number.</param>
[ContractName("ledger.revaluation-reversed")]
[Label("et", "Ümberhindlus storneeritud")]
public sealed record RevaluationReversed(string No) : Event;

/// <summary>A revaluation: as posted, and whether it was reversed.</summary>
/// <param name="Revaluation">The posting.</param>
/// <param name="Reversed">True after <see cref="RevaluationReversed"/>.</param>
public sealed record RevaluationState(RevaluationPosted Revaluation, bool Reversed);

/// <summary>The company's ledger setup (record <see cref="LedgerStreams.Setup"/>).</summary>
/// <param name="UnrealizedGainsAccount">The unrealised exchange gains account, or null.</param>
/// <param name="UnrealizedLossesAccount">The unrealised exchange losses account, or null.</param>
/// <param name="YearEndResultAccount">The year-end result account (an equity account), or null.</param>
[Label("en", "Ledger setup"), Label("et", "Pearaamatu seadistus")]
public sealed record LedgerSetupState(string? UnrealizedGainsAccount, string? UnrealizedLossesAccount, string? YearEndResultAccount = null);

/// <summary>Asks a localization for the ledger setup a company gets when its country pack is applied.</summary>
/// <param name="PackCode">The pack applied.</param>
public sealed record LedgerPackSetupRequest(string PackCode);

/// <summary>The ledger setup a country pack gives a company that has none.</summary>
/// <param name="UnrealizedGainsAccount">The unrealised exchange gains account, or null.</param>
/// <param name="UnrealizedLossesAccount">The unrealised exchange losses account, or null.</param>
/// <param name="YearEndResultAccount">The year-end result account, or null.</param>
public sealed record LedgerSetupDefaults(string? UnrealizedGainsAccount, string? UnrealizedLossesAccount, string? YearEndResultAccount = null);

/// <summary>The provider slots the ledger module declares.</summary>
public static class LedgerSlots
{
    /// <summary>
    /// The ledger setup of a country pack: chained, starting from null. When a pack is applied to a company without
    /// a ledger setup, the ledger module saves these defaults with <see cref="SetLedgerSetup"/>.
    /// </summary>
    public static readonly ProviderSlot<LedgerPackSetupRequest, LedgerSetupDefaults?> PackSetup =
        ProviderSlot.Chained<LedgerPackSetupRequest, LedgerSetupDefaults?>("ledger.pack-setup", _ => null);

    /// <summary>
    /// True when the ledger module is part of the system: it answers true, the default is false. A country pack skips its
    /// steps on the ledger setup without it (the year-end result account, docs/specs/year-end-close.md YE4), so a system
    /// without the ledger module can still apply the pack.
    /// </summary>
    public static readonly ProviderSlot<CompanyId, bool> Registered =
        ProviderSlot.Chained<CompanyId, bool>("ledger.registered", _ => false);
}

/// <summary>The rules of the ledger setup that a country pack checks before it names an account.</summary>
public static class LedgerSetupRules
{
    /// <summary>
    /// True when <c>ledger-setup.set</c> would accept <paramref name="account"/> as the year-end result account: an
    /// existing equity account, not blocked, open for direct posting and no control account (docs/specs/year-end-close.md
    /// YE2). An account not created yet counts as usable: the pack creates it in the same apply.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="account">The account number.</param>
    /// <param name="reads">The read context.</param>
    public static bool CanBeYearEndResultAccount(CompanyId company, string account, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var usable = reads.Use<AccountState, bool>(
            FinanceStreams.Account(company, account),
            a => a is null || (a.Category == AccountCategory.Equity && !a.Blocked && a.DirectPosting));
        return usable && !LedgerRules.ControlAccounts(company, reads).Contains(account);
    }
}

/// <summary>Answers <see cref="LedgerSlots.Registered"/>: the ledger module is registered.</summary>
internal sealed class LedgerRegisteredProvider : IChainedProvider<CompanyId, bool>
{
    public bool Provide(CompanyId request, bool previous, IReadContext reads) => true;
}
