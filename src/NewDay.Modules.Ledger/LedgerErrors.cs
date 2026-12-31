using NewDay.Kernel;

namespace NewDay.Modules.Ledger;

/// <summary>
/// The stable error codes of the ledger module. Never rename or reuse a shipped code. Every error carries the
/// offending field (JSON path, camelCase), the rule and, where one exists, the command that fixes it. Ledger
/// handlers also pass on finance's <c>account.*</c>, <c>dimension.*</c> and <c>setup.missing-account</c>, and the
/// kernel's <c>period.*</c> and <c>kernel.unknown-number-series</c>.
/// </summary>
public static class LedgerErrors
{
    /// <summary>
    /// Close blocker (hard, spec period-close PC20–PC29): foreign-currency items open on the period end are not revalued.
    /// Field <c>start</c>, rule <c>revaluation-posted</c>. Args: <c>date</c>; <c>no</c> when a holding revaluation misses an item.
    /// Suggests <c>revaluation.post</c>, or <c>revaluation.reverse</c> with <c>no</c>.
    /// </summary>
    [Text("en", "The foreign-currency items open on {date:date} are not revalued[; {no} does not cover all of them].")]
    [Text("et", "Kuupäeval {date:date} avatud valuutakirjed on ümber hindamata[; {no} ei hõlma neid kõiki].")]
    [NextStep("en", "Post the revaluation on {date:date}[, after reversing {no}].")]
    [NextStep("et", "Kirjenda ümberhindamine kuupäevaga {date:date}[, pärast {no} stornot].")]
    public const string RevaluationNotPosted = "revaluation.not-posted";

    /// <summary>
    /// Close blocker (hard, spec period-close PC28, decision 14): an item open on the period end is in a currency without a
    /// usable rate on that date. Field <c>start</c>, rule <c>rate-usable</c>. Args: <c>currency</c>, <c>date</c>. Suggests
    /// <c>currency.set-exchange-rate</c>.
    /// </summary>
    [Text("en", "There is no usable {currency} rate for {date:date}, so the open {currency} items cannot be revalued.")]
    [Text("et", "Valuutal {currency} puudub kuupäevaks {date:date} kasutatav kurss, seega ei saa avatud {currency} kirjeid ümber hinnata.")]
    [NextStep("en", "Set or import the {currency} rate for {date:date}, then post the revaluation.")]
    [NextStep("et", "Sisesta või impordi valuuta {currency} kurss kuupäevaks {date:date} ja kirjenda siis ümberhindamine.")]
    public const string RateMissing = "revaluation.rate-missing";

    /// <summary>
    /// Close warning (spec period-close PC50–PC52): a recurring template posted in the previous period has no posting in
    /// this one. Field <c>start</c>, rule <c>recurring-posted</c>. Args: <c>code</c>, <c>date</c> (its latest posting in the
    /// previous period). Suggests <c>journal.post-recurring</c>.
    /// </summary>
    [Text("en", "Recurring journal {code} was posted on {date:date} in the previous period but not in this one.")]
    [Text("et", "Korduv kanne {code} kirjendati eelmises perioodis kuupäevaga {date:date}, kuid selles perioodis mitte.")]
    [NextStep("en", "Post {code} for this period if it is still due.")]
    [NextStep("et", "Kirjenda {code} selle perioodi kohta, kui see on endiselt tähtaegne.")]
    public const string RecurringNotPosted = "journal.recurring-not-posted";

    /// <summary>A journal or template has no description.</summary>
    [Text("en", "Say what the entry is for.")]
    [Text("et", "Kirjuta, milleks kanne on.")]
    public const string DescriptionRequired = "journal.description-required";

    /// <summary>A journal or template has no lines.</summary>
    [Text("en", "The entry has no lines.")]
    [Text("et", "Kandel pole ridu.")]
    public const string NoLines = "journal.no-lines";

    /// <summary>A line's amount is zero or has more decimals than the base currency.</summary>
    [Text("en", "A line amount must not be zero and must have no more decimals than the currency.")]
    [Text("et", "Rea summa ei tohi olla null ega sisaldada rohkem komakohti, kui valuuta lubab.")]
    public const string AmountInvalid = "journal.amount-invalid";

    /// <summary>The lines do not sum to zero. Args: <c>difference</c>.</summary>
    [Text("en", "The lines do not balance; the difference is {difference:amount}.")]
    [Text("et", "Read ei ole tasakaalus; vahe on {difference:amount}.")]
    public const string Unbalanced = "journal.unbalanced";

    /// <summary>
    /// A line names an account a customer or vendor posting group or a tax category uses (receivables, payables,
    /// VAT); only documents post there. Args: <c>account</c>.
    /// </summary>
    [Text("en", "Account {account} is a receivables, payables or VAT account; only documents post to it.")]
    [Text("et", "Konto {account} on nõuete, võlgade või käibemaksu konto; sellele kirjendavad ainult dokumendid.")]
    [NextStep("en", "Use a document (invoice, credit memo, payment) for this, or choose another account.")]
    [NextStep("et", "Kasuta selleks dokumenti (arvet, kreeditarvet, makset) või vali teine konto.")]
    public const string ControlAccount = "journal.control-account";

    /// <summary>The automatic reversal date is not after the posting date.</summary>
    [Text("en", "The reversal date must be after the posting date.")]
    [Text("et", "Tühistamise kuupäev peab olema pärast kande kuupäeva.")]
    public const string ReverseDateInvalid = "journal.reverse-date-invalid";

    /// <summary>No general journal has this number. Args: <c>no</c>.</summary>
    [Text("en", "There is no general journal[ with the number {no}].")]
    [Text("et", "Pearaamatu kannet[ numbriga {no}] pole.")]
    public const string JournalNotFound = "journal.not-found";

    /// <summary>The journal has already been reversed.</summary>
    [Text("en", "The journal has already been reversed.")]
    [Text("et", "Kanne on juba storneeritud.")]
    public const string AlreadyReversed = "journal.already-reversed";

    /// <summary>The reversal is dated before the journal.</summary>
    [Text("en", "The reversal cannot be dated before the journal.")]
    [Text("et", "Storneerimise kuupäev ei saa olla enne kannet.")]
    public const string ReverseBeforePosting = "journal.reverse-before-posting";

    /// <summary>A recurring journal code is not 1–20 upper-case letters, digits and hyphens.</summary>
    [Text("en", "The code may have 1–20 upper-case letters, digits and hyphens.")]
    [Text("et", "Koodis võib olla 1–20 suurtähte, numbrit ja sidekriipsu.")]
    public const string CodeInvalid = "journal.code-invalid";

    /// <summary>A recurring journal with this code already exists.</summary>
    [Text("en", "A recurring journal with this code already exists.")]
    [Text("et", "Selle koodiga korduv kanne on juba olemas.")]
    public const string RecurringExists = "journal.recurring-exists";

    /// <summary>No recurring journal has this code. Args: <c>code</c>.</summary>
    [Text("en", "There is no recurring journal[ with the code {code}].")]
    [Text("et", "Korduvat kannet[ koodiga {code}] pole.")]
    [NextStep("en", "Create the recurring journal first.")]
    [NextStep("et", "Loo kõigepealt korduv kanne.")]
    public const string RecurringNotFound = "journal.recurring-not-found";

    /// <summary>
    /// The template changed since the version the caller edited (spec recurring-journal-ui RJ52). Field
    /// <c>expectedVersion</c>, rule <c>version-current</c>. Args: <c>code</c>, <c>version</c> (the current one).
    /// </summary>
    [Text("en", "Recurring journal {code} was changed meanwhile[ (it is now at version {version})]. Open it again and repeat the change.")]
    [Text("et", "Korduvat kannet {code} on vahepeal muudetud[ (praegu versioon {version})]. Ava see uuesti ja tee muudatus uuesti.")]
    [NextStep("en", "Open the recurring journal again and repeat the change.")]
    [NextStep("et", "Ava korduv kanne uuesti ja tee muudatus uuesti.")]
    public const string RecurringVersionConflict = "journal.recurring-version-conflict";

    /// <summary>The template was already posted for this date and that journal holds. Args: <c>code</c>, <c>date</c>, <c>no</c>.</summary>
    [Text("en", "Recurring journal {code} was already posted for {date:date} as {no}.")]
    [Text("et", "Korduv kanne {code} on kuupäevaga {date:date} juba kirjendatud numbriga {no}.")]
    [NextStep("en", "Reverse {no} first if it should be posted again.")]
    [NextStep("et", "Storneeri kõigepealt {no}, kui see tuleb uuesti kirjendada.")]
    public const string RecurringAlreadyPosted = "journal.recurring-already-posted";

    /// <summary>The revaluation date is not the last day of an accounting period. Args: <c>date</c>.</summary>
    [Text("en", "{date:date} is not the last day of an accounting period.")]
    [Text("et", "{date:date} ei ole aruandeperioodi viimane päev.")]
    public const string NotPeriodEnd = "revaluation.not-period-end";

    /// <summary>No open foreign-currency item has an exchange difference on the date.</summary>
    [Text("en", "Nothing to revalue: no open foreign-currency item has an exchange difference on this date.")]
    [Text("et", "Pole midagi ümber hinnata: ühelgi avatud valuutakandel pole sel kuupäeval kursivahet.")]
    public const string NothingToRevalue = "revaluation.nothing-to-revalue";

    /// <summary>The date was already revalued and that revaluation holds. Args: <c>no</c>.</summary>
    [Text("en", "This date was already revalued as {no}.")]
    [Text("et", "See kuupäev on juba ümber hinnatud numbriga {no}.")]
    [NextStep("en", "Reverse {no} first to revalue again.")]
    [NextStep("et", "Uuesti ümberhindamiseks storneeri kõigepealt {no}.")]
    public const string AlreadyPosted = "revaluation.already-posted";

    /// <summary>No revaluation has this number. Args: <c>no</c>.</summary>
    [Text("en", "There is no revaluation[ with the number {no}].")]
    [Text("et", "Ümberhindlust[ numbriga {no}] pole.")]
    public const string RevaluationNotFound = "revaluation.not-found";

    /// <summary>The revaluation has already been reversed.</summary>
    [Text("en", "The revaluation has already been reversed.")]
    [Text("et", "Ümberhindlus on juba storneeritud.")]
    public const string RevaluationAlreadyReversed = "revaluation.already-reversed";

    /// <summary>A command on a recurring journal was issued by an agent (spec month-end G52, agent-journals decision 9).</summary>
    [Text("en", "Only a person can post a recurring journal or change its template.")]
    [Text("et", "Püsikannet saab postitada ja selle malli muuta ainult inimene.")]
    [NextStep("en", "Ask a person to do it, or send a general journal, which waits for approval.")]
    [NextStep("et", "Palu seda teha inimesel või saada pearaamatu kanne, mis ootab kinnitamist.")]
    public const string PersonOnly = "journal.person-only";

    /// <summary>
    /// The journal reversed itself automatically on or before the reversal date asked for (spec G17). Args: <c>no</c>,
    /// <c>reverseOn</c>.
    /// </summary>
    [Text("en", "{no} already reversed itself on {reverseOn:date}; reverse it before that day.")]
    [Text("et", "{no} tühistas end juba {reverseOn:date}; storneeri see enne seda päeva.")]
    [NextStep("en", "Reverse it with a date before {reverseOn:date}, or post a new journal.")]
    [NextStep("et", "Storneeri see kuupäevaga enne {reverseOn:date} või kirjenda uus kanne.")]
    public const string ReverseAfterAutomaticReversal = "journal.reverse-after-automatic-reversal";

    /// <summary>An unrealised gains or losses account is a receivables, payables or VAT account (spec G47). Args: <c>account</c>.</summary>
    [Text("en", "Account {account} is a receivables, payables or VAT account and cannot take unrealised exchange differences.")]
    [Text("et", "Konto {account} on nõuete, võlgade või käibemaksu konto ega sobi realiseerimata kursivahede jaoks.")]
    [NextStep("en", "Choose an income or expense account.")]
    [NextStep("et", "Vali tulu- või kulukonto.")]
    public const string SetupControlAccount = "ledger-setup.control-account";
}
