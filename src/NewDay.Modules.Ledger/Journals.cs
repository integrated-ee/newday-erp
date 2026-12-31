using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Ledger;

/// <summary>One line of a general journal or a recurring journal template (spec docs/specs/slice-4/month-end.md).</summary>
/// <param name="Account">The G/L account; not a receivables, payables or VAT account, direct posting allowed.</param>
/// <param name="Amount">The amount in the base currency, debit positive, credit negative; not zero, at currency precision.</param>
/// <param name="Description">The line's text; null takes the journal's description.</param>
/// <param name="Dimensions">The line's dimension values; null or empty for none.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record JournalLineInput(
    [Label("en", "Account"), Label("et", "Konto"), Reference(FinanceReadNames.PostingAccount)] string Account,
    [Label("en", "Amount"), Label("et", "Summa")] decimal Amount,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null);

/// <summary>
/// Posts a general journal: one balanced entry in the base currency, numbered from the series
/// <see cref="LedgerNumberSeries.Journal"/>. With <paramref name="ReverseOn"/> the same command also posts the
/// entry's reversal on that date (an accrual that reverses itself).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PostingDate">The posting date: in an open period.</param>
/// <param name="Description">Why the entry is made; required.</param>
/// <param name="Lines">The lines; they sum to zero.</param>
/// <param name="ReverseOn">When set, the date the automatic reversal posts on: after the posting date, in an open period.</param>
[ContractName("journal.post")]
[RequiresReason]
[ConsequenceClass(ConsequenceClass.ManualJournal)]
[Keywords("en", "general journal", "manual entry", "accrual")]
[Keywords("et", "päevik", "käsitsi kanne", "viitkulu")]
[Label("en", "Post general journal")]
[Label("et", "Kirjenda pearaamatu kanne")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PostJournal(
    Guid CommandId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<JournalLineInput> Lines,
    [Label("en", "Reverse on"), Label("et", "Tühista kuupäeval")] DateOnly? ReverseOn = null) : Command(CommandId);

/// <summary>
/// Reverses a posted general journal (its compensating command): negates its entry on <paramref name="PostingDate"/>
/// and, when the journal reversed itself automatically, also that automatic reversal (on the later of its own date
/// and <paramref name="PostingDate"/>), so the journal's net effect on every account is zero. Once per journal.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="JournalNo">The journal's number, e.g. <c>GJ-1</c>.</param>
/// <param name="PostingDate">The reversal's date: not before the journal, in an open period.</param>
[ContractName("journal.reverse")]
[RequiresReason]
[ConsequenceClass(ConsequenceClass.ManualJournal)]
[Label("en", "Reverse general journal")]
[Label("et", "Storneeri pearaamatu kanne")]
public sealed record ReverseJournal(
    Guid CommandId,
    [Label("en", "Journal no."), Label("et", "Kande nr")] string JournalNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

/// <summary>Creates a recurring journal template, a versioned record; posting it is <see cref="PostRecurringJournal"/>.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The template's code: 1–20 upper-case letters, digits and hyphens, unique in the company.</param>
/// <param name="Description">The text of every journal posted from it; required.</param>
/// <param name="Lines">The lines; they sum to zero.</param>
/// <param name="ReverseNextDay">True when each posting also posts its reversal on the next day.</param>
[ContractName("journal.create-recurring")]
[Keywords("en", "recurring entry", "standard journal")]
[Keywords("et", "korduv kanne", "püsikanne")]
[Label("en", "Create recurring journal")]
[Label("et", "Loo korduv kanne")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateRecurringJournal(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<JournalLineInput> Lines,
    [Label("en", "Reverse next day"), Label("et", "Tühista järgmisel päeval")] bool ReverseNextDay = false) : Command(CommandId);

/// <summary>
/// Changes a recurring journal template: a new version of the record. A null member keeps its value (a template
/// always has a description, lines and the reversal flag).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The template's code.</param>
/// <param name="Description">The new description; null keeps it.</param>
/// <param name="Lines">The new lines; null keeps them.</param>
/// <param name="ReverseNextDay">The new reversal flag; null keeps it.</param>
/// <param name="ExpectedVersion">
/// The template version the caller edited; when given and not the current one, the command is refused
/// (<c>journal.recurring-version-conflict</c>). Null skips the check.
/// </param>
[ContractName("journal.update-recurring")]
[Label("en", "Change recurring journal")]
[Label("et", "Muuda korduvat kannet")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateRecurringJournal(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood"), Reference(LedgerReadNames.RecurringJournal)] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<JournalLineInput>? Lines = null,
    [Label("en", "Reverse next day"), Label("et", "Tühista järgmisel päeval")] bool? ReverseNextDay = null,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// Posts a recurring journal template's current lines as a general journal on <paramref name="PostingDate"/>; at most
/// once per template and date among the journals that hold. On a schedule, <see cref="RecurringJournalInput"/> fills
/// the posting date with the occurrence's date.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The template's code.</param>
/// <param name="PostingDate">The posting date: in an open period.</param>
[ContractName("journal.post-recurring")]
[Label("en", "Post recurring journal")]
[Label("et", "Kirjenda korduv kanne")]
public sealed record PostRecurringJournal(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood"), Reference(LedgerReadNames.RecurringJournal)] string Code,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

/// <summary>A general journal was posted (stream <see cref="LedgerStreams.Journal"/>).</summary>
/// <param name="No">The journal's number, e.g. <c>GJ-1</c>; also its entries' document number.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Description">The journal's description.</param>
/// <param name="Lines">The lines as given (or as the template had them).</param>
/// <param name="ReverseOn">The date of the automatic reversal, or null.</param>
/// <param name="RecurringCode">The recurring template it was posted from, or null.</param>
[ContractName("ledger.journal-posted")]
[Label("et", "Pearaamatu kanne kirjendatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record JournalPosted(
    string No,
    DateOnly PostingDate,
    string Description,
    IReadOnlyList<JournalLineInput> Lines,
    DateOnly? ReverseOn,
    string? RecurringCode) : Event;

/// <summary>A general journal was reversed by <see cref="ReverseJournal"/>.</summary>
/// <param name="No">The journal's number.</param>
/// <param name="PostingDate">The reversal's date.</param>
[ContractName("ledger.journal-reversed")]
[Label("et", "Pearaamatu kanne storneeritud")]
public sealed record JournalReversed(string No, DateOnly PostingDate) : Event;

/// <summary>A general journal: as posted, and the date it was reversed on, if it was.</summary>
/// <param name="Journal">The posting.</param>
/// <param name="ReversedOn">The date of <see cref="JournalReversed"/>, or null.</param>
public sealed record JournalState(JournalPosted Journal, DateOnly? ReversedOn);

/// <summary>A recurring journal template (record <see cref="LedgerStreams.RecurringJournal"/>; versions are the kernel's).</summary>
/// <param name="Code">The code.</param>
/// <param name="Description">The text of the journals posted from it.</param>
/// <param name="Lines">The lines.</param>
/// <param name="ReverseNextDay">True when each posting also reverses itself on the next day.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record RecurringJournalState(string Code, string Description, IReadOnlyList<JournalLineInput> Lines, bool ReverseNextDay);

/// <summary>The number series the ledger module draws from. A country pack defines them per company.</summary>
public static class LedgerNumberSeries
{
    /// <summary>General journals, e.g. <c>GJ-1</c>.</summary>
    public const string Journal = "GJ";

    /// <summary>Revaluations, e.g. <c>RV-1</c>.</summary>
    public const string Revaluation = "RV";

    /// <summary>The document kind of a journal in <c>numbering.series</c> (docs/specs/reservation-due-date-numbering-rules.md Model §3).</summary>
    public const string JournalKind = "journal";

    /// <summary>The document kind of a revaluation in <c>numbering.series</c>.</summary>
    public const string RevaluationKind = "revaluation";
}
