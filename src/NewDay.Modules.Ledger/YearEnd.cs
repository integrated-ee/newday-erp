using NewDay.Kernel;

namespace NewDay.Modules.Ledger;

// The contracts of docs/specs/year-end-close.md, increment B (#71): the commands, events, state and error codes of the
// year-end close. The handlers are YearEndHandlers, the fiscal year list and record YearEndReads.

/// <summary>
/// Closes a fiscal year (spec year-end-close decisions 1–17): one closing entry moves every income and expense net of the
/// year, per global slots, into the ledger setup's year-end result account, dated the year's last day and marked closing;
/// a ledger sync reactor then closes the year's last period. Refused, with every open precondition collected, while the
/// previous year is open, an earlier period is not closed, the last period cannot take it, the result account is not
/// usable, or the last period has a hard close blocker.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Start">The first day of the fiscal year.</param>
[ContractName("year-end.close")]
[Label("en", "Close fiscal year")]
[Label("et", "Sulge majandusaasta")]
public sealed record CloseFiscalYear(
    Guid CommandId,
    [Label("en", "Fiscal year start"), Label("et", "Majandusaasta algus")] DateOnly Start) : Command(CommandId);

/// <summary>
/// Reopens a closed fiscal year (its compensating command, decision 13): emits <see cref="YearReopened"/>; a ledger sync
/// reactor then reopens the year's last period and, when a closing entry holds, adds <see cref="ReverseYearEndClosing"/>.
/// Only a person signed in now (decision 15; the kernel refuses anyone else, #813), with a reason.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Start">The first day of the fiscal year.</param>
/// <param name="Reason">Why the year is reopened.</param>
[ContractName("year-end.reopen")]
[RequiresReason(Member = nameof(Reason))]
[RequiresSignedInPerson(YearEndErrors.PersonOnly, "person-only", Field = "start")]
[Hint("en", "Person only. Reopens a closed fiscal year: its last period opens again and its closing entry is reversed on the same date.")]
[Hint("et", "Ainult inimene. Avab suletud majandusaasta uuesti: selle viimane periood avatakse ja sulgemiskanne tühistatakse sama kuupäevaga.")]
[Label("en", "Reopen fiscal year")]
[Label("et", "Ava majandusaasta uuesti")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ReopenFiscalYear(
    Guid CommandId,
    [Label("en", "Fiscal year start"), Label("et", "Majandusaasta algus")] DateOnly Start,
    [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null) : Command(CommandId);

/// <summary>
/// Posts the exact reversal of the holding closing entry of a year that is being reopened (decision 13). Only acts while the
/// year state's <c>pendingReversal</c> is set, which is only within the reopen plan; refused
/// <c>year-end.nothing-to-reverse</c> otherwise. Internal: no REST or MCP caller may send it.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Start">The first day of the fiscal year.</param>
[ContractName("year-end.reverse-closing")]
[InternalCommand]
[Label("en", "Reverse closing entry")]
[Label("et", "Tühista sulgemiskanne")]
public sealed record ReverseYearEndClosing(
    Guid CommandId,
    [Label("en", "Fiscal year start"), Label("et", "Majandusaasta algus")] DateOnly Start) : Command(CommandId);

/// <summary>
/// Makes a closed fiscal year final (decision 14): it and its periods can never be reopened. Only a person signed in now
/// (decision 15; the kernel refuses anyone else, #813), with a reason and a recent sign-in. No undo.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Start">The first day of the fiscal year.</param>
/// <param name="Reason">Why the year is made final, e.g. the annual report was approved.</param>
[ContractName("year-end.hard-close")]
[RequiresReason(Member = nameof(Reason))]
[RequiresRecentSignIn]
[RequiresSignedInPerson(YearEndErrors.PersonOnly, "person-only", Field = "start")]
[Hint("en", "Person only. Makes a closed fiscal year final: the year and its periods can never be reopened.")]
[Hint("et", "Ainult inimene. Muudab suletud majandusaasta lõplikuks: aastat ega selle perioode ei saa enam kunagi uuesti avada.")]
[Label("en", "Hard-close fiscal year")]
[Label("et", "Lukusta majandusaasta")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record HardCloseFiscalYear(
    Guid CommandId,
    [Label("en", "Fiscal year start"), Label("et", "Majandusaasta algus")] DateOnly Start,
    [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null) : Command(CommandId);

/// <summary>A fiscal year was closed (stream <see cref="LedgerStreams.YearEnd"/>).</summary>
/// <param name="Start">The year's first day.</param>
/// <param name="End">The year's last day.</param>
/// <param name="DocumentNo">The closing entry's document number (<c>YE2026-12</c>, <c>YE2026-12/2</c>, …); null when nothing was closed.</param>
/// <param name="ResultAccount">The account that received the result.</param>
/// <param name="Result">Income minus expenses over the year (a profit is positive): minus the sum of the closed nets.</param>
/// <param name="Accounts">The number of distinct accounts closed.</param>
/// <param name="Close">1 for the year's first close, 2 for the second, …</param>
[ContractName("year-end.closed")]
[Label("en", "Fiscal year closed")]
[Label("et", "Majandusaasta suletud")]
public sealed record YearClosed(DateOnly Start, DateOnly End, string? DocumentNo, string ResultAccount, decimal Result, int Accounts, int Close) : Event;

/// <summary>A closed fiscal year was reopened; sets <c>pendingReversal</c> when <paramref name="DocumentNo"/> is not null.</summary>
/// <param name="Start">The year's first day.</param>
/// <param name="End">The year's last day.</param>
/// <param name="DocumentNo">The closing entry to be reversed, or null when the close had none.</param>
/// <param name="Reason">The reason given.</param>
[ContractName("year-end.reopened")]
[Label("en", "Fiscal year reopened")]
[Label("et", "Majandusaasta uuesti avatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record YearReopened(DateOnly Start, DateOnly End, string? DocumentNo, string Reason) : Event;

/// <summary>The holding closing entry was reversed; clears <c>pendingReversal</c> and the holding entry.</summary>
/// <param name="Start">The year's first day.</param>
/// <param name="DocumentNo">The reversed entry's document number (the reversal keeps it).</param>
[ContractName("year-end.closing-reversed")]
[Label("en", "Closing entry reversed")]
[Label("et", "Sulgemiskanne tühistatud")]
public sealed record YearClosingReversed(DateOnly Start, string DocumentNo) : Event;

/// <summary>A fiscal year was hard-closed.</summary>
/// <param name="Start">The year's first day.</param>
/// <param name="End">The year's last day.</param>
/// <param name="Reason">The reason given.</param>
[ContractName("year-end.hard-closed")]
[Label("en", "Fiscal year hard-closed")]
[Label("et", "Majandusaasta lõplikult suletud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record YearHardClosed(DateOnly Start, DateOnly End, string Reason) : Event;

/// <summary>The year-end status of a fiscal year (decision 9). On the wire: <c>open</c>, <c>closed</c>, <c>hard-closed</c>.</summary>
public enum YearEndStatus
{
    /// <summary>Not closed (no event yet, or reopened).</summary>
    Open,

    /// <summary>Closed and reversible: the design doc's "soft-closed year".</summary>
    Closed,

    /// <summary>Final: never reopened.</summary>
    HardClosed,
}

/// <summary>The year-end state of one fiscal year (stream <see cref="LedgerStreams.YearEnd"/>); null before its first close.</summary>
/// <param name="Start">The year's first day.</param>
/// <param name="End">The year's last day.</param>
/// <param name="Status">Open, closed or hard-closed.</param>
/// <param name="Closes">How many times the year was closed.</param>
/// <param name="DocumentNo">The holding closing entry's document number, or null (none holds, or the close had none).</param>
/// <param name="PendingReversal">True between <see cref="YearReopened"/> and <see cref="YearClosingReversed"/>, within one plan only.</param>
public sealed record YearEndState(DateOnly Start, DateOnly End, YearEndStatus Status, int Closes, string? DocumentNo, bool PendingReversal);

/// <summary>
/// The stable error codes of the year-end close (spec year-end-close "Errors"). Every error has texts in both UI languages
/// and a next step. The field is <c>start</c> unless stated; the args are <c>from</c> and <c>to</c> (the fiscal year)
/// unless stated.
/// </summary>
public static class YearEndErrors
{
    /// <summary>One or more preconditions of <c>year-end.close</c> are not met; the failures' own errors follow it. Args <c>count</c>, <c>blockers</c>.</summary>
    [Text("en", "The fiscal year {from:date}–{to:date} cannot be closed yet: {count} step(s) are not done.")]
    [Text("et", "Majandusaastat {from:date}–{to:date} ei saa veel sulgeda: {count} sammu on tegemata.")]
    [NextStep("en", "Do the steps listed with it, then close the year again.")]
    [NextStep("et", "Tee koos sellega loetletud sammud ja sulge siis aasta uuesti.")]
    public const string CloseBlocked = "year-end.close-blocked";

    /// <summary>No fiscal year starts on <c>start</c>. Rule <c>fiscal-year-exists</c>; args <c>start</c> only.</summary>
    [Text("en", "No fiscal year starts on {start:date}.")]
    [Text("et", "Kuupäeval {start:date} ei alga ühtegi majandusaastat.")]
    [NextStep("en", "Give the first day of a fiscal year, or open the fiscal year first.")]
    [NextStep("et", "Sisesta majandusaasta esimene päev või ava kõigepealt majandusaasta.")]
    public const string YearNotFound = "year-end.year-not-found";

    /// <summary>The year is already closed. Rule <c>year-open</c>.</summary>
    [Text("en", "The fiscal year {from:date}–{to:date} is already closed.")]
    [Text("et", "Majandusaasta {from:date}–{to:date} on juba suletud.")]
    [NextStep("en", "Reopen the year first if it must be closed again.")]
    [NextStep("et", "Kui aasta tuleb uuesti sulgeda, ava see kõigepealt uuesti.")]
    public const string AlreadyClosed = "year-end.already-closed";

    /// <summary>The year is hard-closed. Rule <c>year-not-hard-closed</c>.</summary>
    [Text("en", "The fiscal year {from:date}–{to:date} is hard-closed and can never be reopened.")]
    [Text("et", "Majandusaasta {from:date}–{to:date} on lõplikult suletud ja seda ei saa enam avada.")]
    [NextStep("en", "Post a correction in the current fiscal year instead.")]
    [NextStep("et", "Kirjenda parandus hoopis jooksvasse majandusaastasse.")]
    public const string YearHardClosed = "year-end.year-hard-closed";

    /// <summary>The year is not closed. Rule <c>year-closed</c>.</summary>
    [Text("en", "The fiscal year {from:date}–{to:date} is not closed.")]
    [Text("et", "Majandusaasta {from:date}–{to:date} ei ole suletud.")]
    [NextStep("en", "Close the year first.")]
    [NextStep("et", "Sulge kõigepealt majandusaasta.")]
    public const string NotClosed = "year-end.not-closed";

    /// <summary>The previous year is open. Rule <c>previous-year-closed</c>; arg <c>previous</c>.</summary>
    [Text("en", "The previous fiscal year, starting {previous:date}, is not closed.")]
    [Text("et", "Eelmine majandusaasta, mis algab {previous:date}, on sulgemata.")]
    [NextStep("en", "Close the fiscal year starting {previous:date} first.")]
    [NextStep("et", "Sulge kõigepealt majandusaasta, mis algab {previous:date}.")]
    public const string PreviousYearOpen = "year-end.previous-year-open";

    /// <summary>The previous year is not hard-closed. Rule <c>previous-year-hard-closed</c>; arg <c>previous</c>.</summary>
    [Text("en", "The previous fiscal year, starting {previous:date}, is not hard-closed.")]
    [Text("et", "Eelmine majandusaasta, mis algab {previous:date}, ei ole lõplikult suletud.")]
    [NextStep("en", "Hard-close the fiscal year starting {previous:date} first.")]
    [NextStep("et", "Lukusta kõigepealt majandusaasta, mis algab {previous:date}.")]
    public const string PreviousYearNotHardClosed = "year-end.previous-year-not-hard-closed";

    /// <summary>The next year is closed or hard-closed. Rule <c>later-year-open</c>; arg <c>next</c>.</summary>
    [Text("en", "The next fiscal year, starting {next:date}, is closed.")]
    [Text("et", "Järgmine majandusaasta, mis algab {next:date}, on suletud.")]
    [NextStep("en", "Reopen the fiscal year starting {next:date} first.")]
    [NextStep("et", "Ava kõigepealt uuesti majandusaasta, mis algab {next:date}.")]
    public const string LaterYearClosed = "year-end.later-year-closed";

    /// <summary>An earlier period of the year is not closed. Rule <c>earlier-periods-closed</c>; args <c>count</c>, <c>first</c>.</summary>
    [Text("en", "{count} period(s) of the fiscal year {from:date}–{to:date} are not closed, the first starting {first:date}.")]
    [Text("et", "Majandusaasta {from:date}–{to:date} {count} perioodi on sulgemata, esimene algab {first:date}.")]
    [NextStep("en", "Close the periods of the year up to its last one, starting with {first:date}.")]
    [NextStep("et", "Sulge aasta perioodid kuni viimaseni, alustades perioodist {first:date}.")]
    public const string PeriodsNotClosed = "year-end.periods-not-closed";

    /// <summary>The year's last period is closed. Rule <c>last-period-postable</c>; arg <c>period</c>.</summary>
    [Text("en", "The last period of the fiscal year {from:date}–{to:date}, starting {period:date}, is closed, so the closing entry cannot be posted.")]
    [Text("et", "Majandusaasta {from:date}–{to:date} viimane periood, mis algab {period:date}, on suletud, seega ei saa sulgemiskannet kirjendada.")]
    [NextStep("en", "Reopen the period starting {period:date}; closing the year closes it again.")]
    [NextStep("et", "Ava periood, mis algab {period:date}, uuesti; aasta sulgemine sulgeb selle taas.")]
    public const string LastPeriodClosed = "year-end.last-period-closed";

    /// <summary>The year's last period is soft-closed without <c>year-end.close</c>. Rule <c>last-period-postable</c>; arg <c>period</c>.</summary>
    [Text("en", "The last period of the fiscal year {from:date}–{to:date}, starting {period:date}, is partly closed and does not allow closing the year.")]
    [Text("et", "Majandusaasta {from:date}–{to:date} viimane periood, mis algab {period:date}, on osaliselt suletud ega luba aastat sulgeda.")]
    [NextStep("en", "Reopen the period starting {period:date}, or allow the year-end close in it.")]
    [NextStep("et", "Ava periood, mis algab {period:date}, uuesti või luba selles aasta sulgemine.")]
    public const string LastPeriodSoftClosed = "year-end.last-period-soft-closed";

    /// <summary>The ledger setup has no year-end result account. Rule <c>result-account-set</c>.</summary>
    [Text("en", "The ledger setup has no year-end result account.")]
    [Text("et", "Pearaamatu seadistuses puudub aruandeaasta tulemuse konto.")]
    [NextStep("en", "Set the year-end result account in the ledger setup.")]
    [NextStep("et", "Määra pearaamatu seadistuses aruandeaasta tulemuse konto.")]
    public const string NoResultAccount = "year-end.no-result-account";

    /// <summary>The year-end result account is not an equity account. Field <c>yearEndResultAccount</c>; rule <c>result-account-equity</c>; args <c>account</c>, <c>category</c>.</summary>
    [Text("en", "Account {account} is not an equity account, so it cannot receive the year's result.")]
    [Text("et", "Konto {account} ei ole omakapitali konto, seega ei saa sellele aasta tulemust kanda.")]
    [NextStep("en", "Choose an equity account as the year-end result account.")]
    [NextStep("et", "Vali aruandeaasta tulemuse kontoks omakapitali konto.")]
    public const string ResultAccountNotEquity = "ledger-setup.result-account-not-equity";

    /// <summary>Validator on <c>period.reopen</c>: the period is in a closed year. Rule <c>year-open</c>; arg <c>year</c>.</summary>
    [Text("en", "The fiscal year {from:date}–{to:date} is closed; its periods cannot be reopened.")]
    [Text("et", "Majandusaasta {from:date}–{to:date} on suletud; selle perioode ei saa uuesti avada.")]
    [NextStep("en", "Reopen the fiscal year starting {year:date} instead.")]
    [NextStep("et", "Ava selle asemel uuesti majandusaasta, mis algab {year:date}.")]
    public const string YearClosed = "year-end.year-closed";

    /// <summary>
    /// Someone other than a person signed in now reopens or hard-closes a fiscal year: the kernel's refusal of
    /// <c>year-end.reopen</c> and <c>year-end.hard-close</c> (<see cref="RequiresSignedInPersonAttribute"/>, #813). Field
    /// <c>start</c>, rule <c>person-only</c>, no args.
    /// </summary>
    [Text("en", "Only a person who is signed in can reopen or hard-close a fiscal year.")]
    [Text("et", "Majandusaastat saab uuesti avada või lukustada ainult sisse loginud inimene.")]
    [NextStep("en", "Ask a person with setup rights to do it.")]
    [NextStep("et", "Palu seda teha seadistusõigustega inimesel.")]
    public const string PersonOnly = "year-end.person-only";

    /// <summary><c>year-end.reverse-closing</c> without a pending reversal. Rule <c>reversal-pending</c>.</summary>
    [Text("en", "The fiscal year {from:date}–{to:date} has no closing entry waiting to be reversed.")]
    [Text("et", "Majandusaastal {from:date}–{to:date} pole tühistamist ootavat sulgemiskannet.")]
    [NextStep("en", "Reopen the fiscal year instead: it reverses its closing entry.")]
    [NextStep("et", "Ava selle asemel majandusaasta uuesti: see tühistab sulgemiskande.")]
    public const string NothingToReverse = "year-end.nothing-to-reverse";
}
