using NewDay.Kernel;

namespace NewDay.Modules.TaxReturns;

/// <summary>
/// Files the return of one period (spec slice-3/tax-returns K1, K11–K17): computes it from the period's tax lines,
/// writes it in the definition's format, and records the filing with the exact file. Through the manual channel the
/// person states they upload the file themselves; through an electronic channel the filing worker submits it after
/// commit. Simulate it to see the return and the file first; pass the simulated file's hash as
/// <paramref name="ExpectedHash"/> so only what was seen is filed. Only a signed-in person files.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ReturnCode">The return code; one the company's localization offers.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="Channel">The channel code; null means <c>manual</c>.</param>
/// <param name="ExpectedHash">The hash of the file the person saw; refused when the file now differs. Optional.</param>
/// <param name="ConfirmedWarnings">
/// The <c>confirmKey</c>s of the preview's <c>vat.annex-identifier-missing</c> warnings the person confirms: filing leaves
/// those parties out of the annex knowingly (spec issued-numbers-and-annex-warnings IN31–IN41). Null or empty confirms
/// nothing; a key no warning has is ignored.
/// </param>
[ContractName("vat.file-return")]
[Label("en", "File tax return")]
[Label("et", "Esita maksudeklaratsioon")]
[RequiresSignedInPerson(TaxReturnErrors.PersonRequired, "file-by-person")]
public sealed record FileTaxReturn(
    Guid CommandId,
    [Label("en", "Return"), Label("et", "Deklaratsioon")] string ReturnCode,
    [Label("en", "Period start"), Label("et", "Perioodi algus")] DateOnly PeriodStart,
    [Label("en", "Channel"), Label("et", "Esitamise viis")] string? Channel = null,
    [Label("en", "Expected file hash"), Label("et", "Oodatud faili räsi")] string? ExpectedHash = null,
    [Label("en", "Confirmed warnings"), Label("et", "Kinnitatud hoiatused")] IReadOnlyList<string>? ConfirmedWarnings = null) : Command(CommandId);

/// <summary>
/// Files an amended return for a filed period (spec K23–K26, K53): the whole new declaration, computed now, with its
/// difference against the last counting filing; nothing filed is edited. With no difference nothing is filed. Only a
/// signed-in person amends.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="Channel">The channel code; null means <c>manual</c>.</param>
/// <param name="ExpectedHash">The hash of the file the person saw. Optional.</param>
/// <param name="ConfirmedWarnings">
/// The <c>confirmKey</c>s of the preview's <c>vat.annex-identifier-missing</c> warnings the person confirms: filing leaves
/// those parties out of the annex knowingly (spec issued-numbers-and-annex-warnings IN31–IN41). Null or empty confirms
/// nothing; a key no warning has is ignored.
/// </param>
[ContractName("vat.amend-return")]
[Label("en", "Amend tax return")]
[Label("et", "Paranda maksudeklaratsiooni")]
[RequiresSignedInPerson(TaxReturnErrors.PersonRequired, "file-by-person")]
public sealed record AmendTaxReturn(
    Guid CommandId,
    [Label("en", "Return"), Label("et", "Deklaratsioon")] string ReturnCode,
    [Label("en", "Period start"), Label("et", "Perioodi algus")] DateOnly PeriodStart,
    [Label("en", "Channel"), Label("et", "Esitamise viis")] string? Channel = null,
    [Label("en", "Expected file hash"), Label("et", "Oodatud faili räsi")] string? ExpectedHash = null,
    [Label("en", "Confirmed warnings"), Label("et", "Kinnitatud hoiatused")] IReadOnlyList<string>? ConfirmedWarnings = null) : Command(CommandId);

/// <summary>
/// Records an electronic channel's answer to a pending filing (spec K36–K42). Only the filing worker runs it, as the
/// system actor; no scope offers it to people or agents.
/// </summary>
/// <param name="CommandId">The idempotency key (derived from the filing event).</param>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="FilingNo">The pending filing.</param>
/// <param name="Outcome">Accepted, rejected or failed.</param>
/// <param name="Reference">The authority's reference, or null.</param>
/// <param name="Problems">Problem codes; null for none.</param>
[ContractName("vat.record-filing-result")]
[InternalCommand]
[Label("en", "Record filing result")]
[Label("et", "Salvesta esitamise tulemus")]
public sealed record RecordTaxFilingResult(
    Guid CommandId,
    [Label("en", "Return"), Label("et", "Deklaratsioon")] string ReturnCode,
    [Label("en", "Period start"), Label("et", "Perioodi algus")] DateOnly PeriodStart,
    [Label("en", "Filing no."), Label("et", "Esitamise nr")] int FilingNo,
    [Label("en", "Outcome"), Label("et", "Tulemus")] TaxFilingOutcome Outcome,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference = null,
    [Label("en", "Problems"), Label("et", "Probleemid")] IReadOnlyList<string>? Problems = null) : Command(CommandId);

/// <summary>An original return was filed (in the period's stream).</summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="PeriodEnd">The period's last day.</param>
/// <param name="FilingNo">The filing's number in the period.</param>
/// <param name="Channel">The channel code.</param>
/// <param name="Status">Pending (electronic) or filed by hand (manual).</param>
/// <param name="Filer">The company as filed.</param>
/// <param name="Return">The return with every box's sources.</param>
/// <param name="File">The exact file.</param>
/// <param name="ConfirmedWarnings">The <c>confirmKey</c>s of the warnings this filing needed confirmed and the command confirmed, in the warnings' order; null when it needed none (spec IN32).</param>
[ContractName("vat.return-filed")]
[Label("en", "Tax return filed")]
[Label("et", "Maksudeklaratsioon esitatud")]
public sealed record TaxReturnFiled(
    string ReturnCode,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    int FilingNo,
    string Channel,
    TaxFilingStatus Status,
    TaxReturnFiler Filer,
    TaxReturn Return,
    TaxReturnFile File,
    IReadOnlyList<string>? ConfirmedWarnings = null) : Event;

/// <summary>An amended return was filed (in the period's stream).</summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="PeriodEnd">The period's last day.</param>
/// <param name="FilingNo">The filing's number in the period.</param>
/// <param name="AmendsFilingNo">The counting filing it replaces.</param>
/// <param name="Channel">The channel code.</param>
/// <param name="Status">Pending or filed by hand.</param>
/// <param name="Filer">The company as filed.</param>
/// <param name="Return">The whole new return.</param>
/// <param name="Difference">The difference against the amended filing; never empty.</param>
/// <param name="CoveredLateDocuments">The late documents this amendment covers.</param>
/// <param name="File">The exact file (the whole new declaration).</param>
/// <param name="ConfirmedWarnings">The <c>confirmKey</c>s of the warnings this filing needed confirmed and the command confirmed, in the warnings' order; null when it needed none (spec IN32).</param>
[ContractName("vat.return-amended")]
[Label("en", "Tax return amended")]
[Label("et", "Maksudeklaratsioon parandatud")]
public sealed record TaxReturnAmended(
    string ReturnCode,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    int FilingNo,
    int AmendsFilingNo,
    string Channel,
    TaxFilingStatus Status,
    TaxReturnFiler Filer,
    TaxReturn Return,
    TaxReturnDifference Difference,
    IReadOnlyList<TaxDocumentRef> CoveredLateDocuments,
    TaxReturnFile File,
    IReadOnlyList<string>? ConfirmedWarnings = null) : Event;

/// <summary>An electronic channel answered a pending filing.</summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="FilingNo">The filing.</param>
/// <param name="Outcome">Accepted, rejected or failed.</param>
/// <param name="Reference">The authority's reference, or null.</param>
/// <param name="Problems">Problem codes; empty when accepted.</param>
[ContractName("vat.filing-result-recorded")]
[Label("en", "Filing result recorded")]
[Label("et", "Esitamise tulemus salvestatud")]
public sealed record TaxFilingResultRecorded(
    string ReturnCode,
    DateOnly PeriodStart,
    int FilingNo,
    TaxFilingOutcome Outcome,
    string? Reference,
    IReadOnlyList<string> Problems) : Event;

/// <summary>A posted document put tax lines into a period that has a counting filing: the period needs <c>vat.amend-return</c>.</summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="Document">The posted document.</param>
[ContractName("vat.amendment-due")]
[Label("en", "Tax return amendment due")]
[Label("et", "Maksudeklaratsiooni parandus vajalik")]
public sealed record TaxReturnAmendmentDue(string ReturnCode, DateOnly PeriodStart, TaxDocumentRef Document) : Event;

/// <summary>
/// <c>vat.amend-return</c> found no difference from the last counting filing in any box or any annex row: the late
/// documents change nothing that was filed (spec K25); they are no longer listed.
/// </summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="Documents">The late documents that were listed.</param>
[ContractName("vat.amendment-not-needed")]
[Label("en", "Tax return amendment not needed")]
[Label("et", "Maksudeklaratsiooni parandus pole vajalik")]
public sealed record TaxReturnAmendmentNotNeeded(string ReturnCode, DateOnly PeriodStart, IReadOnlyList<TaxDocumentRef> Documents) : Event;

/// <summary>The stable error codes of the tax returns module. Never rename or reuse a shipped code.</summary>
public static partial class TaxReturnErrors
{
    /// <summary>
    /// Close warning (spec period-close PC40–PC44): a tax period ending in the accounting period has no counting filing.
    /// Field <c>start</c>, rule <c>tax-return-filed</c>. Args: <c>returnCode</c>, <c>periodStart</c>. Suggests <c>vat.file-return</c>.
    /// </summary>
    [Text("en", "The {returnCode} return for the period from {periodStart:date} is not filed.")]
    [Text("et", "Deklaratsioon {returnCode} perioodi kohta alates {periodStart:date} on esitamata.")]
    [NextStep("en", "File the return once the period is final.")]
    [NextStep("et", "Esita deklaratsioon, kui periood on lõplik.")]
    public const string PeriodNotFiled = "vat.period-not-filed";

    /// <summary>
    /// Close warning (spec period-close PC42): a filed tax period ending in the accounting period lists late documents.
    /// Field <c>start</c>, rule <c>tax-return-amended</c>. Args: <c>returnCode</c>, <c>periodStart</c>, <c>count</c>. Suggests
    /// <c>vat.amend-return</c>. Also a warning of the VAT reconciliation over a range (spec standard-reports SRE9), with the
    /// field <c>periods[i]</c>.
    /// </summary>
    [Text("en", "{count} document(s) posted after the {returnCode} return for the period from {periodStart:date} was filed are not in an amendment yet.")]
    [Text("et", "{count} dokumenti, mis kirjendati pärast deklaratsiooni {returnCode} esitamist perioodi kohta alates {periodStart:date}, ei ole veel parandusdeklaratsioonis.")]
    [NextStep("en", "Amend the return for this period.")]
    [NextStep("et", "Esita selle perioodi kohta parandusdeklaratsioon.")]
    public const string AmendmentPending = "vat.amendment-pending";

    /// <summary>No definition with this code is offered to the company (<c>returnCode</c>).</summary>
    [Text("en", "This tax return is not offered to the company.")]
    [Text("et", "Seda maksudeklaratsiooni ettevõttele ei pakuta.")]
    public const string ReturnUnknown = "vat.return-unknown";

    /// <summary>The date is not the first day of a period of the definition (<c>periodStart</c>).</summary>
    [Text("en", "The date is not the first day of a period of this return.")]
    [Text("et", "Kuupäev ei ole selle deklaratsiooni perioodi esimene päev.")]
    public const string PeriodStartInvalid = "vat.period-start-invalid";

    /// <summary>The period starts before the definition applies (<c>periodStart</c>).</summary>
    [Text("en", "The period starts before this return applies.")]
    [Text("et", "Periood algab enne, kui see deklaratsioon kehtib.")]
    public const string PeriodBeforeDefinition = "vat.period-before-definition";

    /// <summary>No channel with this code, or it does not carry the definition's format (<c>channel</c>).</summary>
    [Text("en", "The filing channel is not installed or does not carry this return's format.")]
    [Text("et", "Esitamise kanal pole paigaldatud või ei edasta selle deklaratsiooni vormingut.")]
    public const string ChannelUnknown = "vat.channel-unknown";

    /// <summary>The definition's format is not installed.</summary>
    [Text("en", "The return's format is not installed.")]
    [Text("et", "Deklaratsiooni vorming pole paigaldatud.")]
    public const string FormatUnknown = "vat.format-unknown";

    /// <summary>The period already has a counting filing (<c>periodStart</c>); suggests <c>vat.amend-return</c>.</summary>
    [Text("en", "The return for this period is already filed.")]
    [Text("et", "Selle perioodi deklaratsioon on juba esitatud.")]
    [NextStep("en", "Amend the return instead.")]
    [NextStep("et", "Esita hoopis parandusdeklaratsioon.")]
    public const string AlreadyFiled = "vat.return-already-filed";

    /// <summary>The period has no counting filing to amend (<c>periodStart</c>); suggests <c>vat.file-return</c>.</summary>
    [Text("en", "The return for this period has not been filed yet.")]
    [Text("et", "Selle perioodi deklaratsiooni pole veel esitatud.")]
    [NextStep("en", "File the return first.")]
    [NextStep("et", "Esita kõigepealt deklaratsioon.")]
    public const string NotFiled = "vat.return-not-filed";

    /// <summary>A filing of the period awaits the channel's answer (<c>periodStart</c>).</summary>
    [Text("en", "A filing of this period is waiting for the channel's answer.")]
    [Text("et", "Selle perioodi esitamine ootab kanali vastust.")]
    public const string FilingPending = "vat.filing-pending";

    /// <summary>The file differs from the one previewed (<c>expectedHash</c>, rule <c>filed-as-previewed</c>).</summary>
    [Text("en", "The return differs from the one previewed.")]
    [Text("et", "Deklaratsioon erineb eelvaates nähtust.")]
    [NextStep("en", "Preview the return again, then file it.")]
    [NextStep("et", "Vaata deklaratsiooni uuesti eelvaates ja esita see siis.")]
    public const string ReturnChanged = "vat.return-changed";

    /// <summary>
    /// Someone other than a person signed in now (an agent, a plugin, the system, a schedule's or a follow-up's run) files,
    /// amends or sets the first period: the kernel's refusal of <c>vat.file-return</c>, <c>vat.amend-return</c> and
    /// <c>vat.set-first-period</c> (<see cref="RequiresSignedInPersonAttribute"/>, #813). No field, rule
    /// <c>file-by-person</c>, no args.
    /// </summary>
    [Text("en", "Only a signed-in person can file or amend a tax return.")]
    [Text("et", "Maksudeklaratsiooni saab esitada või parandada ainult sisse loginud inimene.")]
    public const string PersonRequired = "vat.person-required";

    /// <summary>Only the system (the filing worker) records a channel's answer (rule <c>channel-receipts-only</c>).</summary>
    [Text("en", "Only the system records the channel's answer to a filing.")]
    [Text("et", "Kanali vastuse esitamisele registreerib ainult süsteem.")]
    public const string FilingResultSystemOnly = "vat.filing-result-system-only";

    /// <summary>The period has no filing with this number (<c>filingNo</c>).</summary>
    [Text("en", "The period has no filing with this number.")]
    [Text("et", "Perioodil pole selle numbriga esitamist.")]
    public const string FilingNotFound = "vat.filing-not-found";

    /// <summary>The filing is not pending (<c>filingNo</c>).</summary>
    [Text("en", "The filing is not waiting for an answer.")]
    [Text("et", "Esitamine ei oota vastust.")]
    public const string FilingNotPending = "vat.filing-not-pending";

    /// <summary>
    /// The return does not declare the tax its lines booked: the payable boxes differ from the booked tax by more than
    /// rounding (rule <c>declared-equals-booked</c>, spec slice-4/vat-settlement V10).
    /// </summary>
    [Text("en", "The return does not declare the tax booked on the tax accounts; the difference is more than rounding.")]
    [Text("et", "Deklaratsioon ei deklareeri maksukontodele kirjendatud maksu; vahe on suurem kui ümardus.")]
    [NextStep("en", "Check that every tax category that books tax is in a box of the return and in its settlement setup.")]
    [NextStep("et", "Kontrolli, et iga maksu kirjendav maksukategooria oleks deklaratsiooni lahtris ja selle tasaarvelduse seadistuses.")]
    public const string SettlementDifference = "vat.settlement-difference";

    /// <summary>
    /// A warning of the return (its preview is the simulation): a bank posting an annex lists has no vendor document number,
    /// so the annex names the posting's own number (args <c>annex</c>, <c>documentNo</c>; review of #370).
    /// </summary>
    [Text("en", "A bank posting in the annex has no vendor document number.")]
    [Text("et", "Lisas oleval pangakirjendusel pole hankija dokumendi numbrit.")]
    [NextStep("en", "Reverse the posting and post it again with the vendor's invoice number.")]
    [NextStep("et", "Tühista kirjendus ja kirjenda uuesti koos hankija arve numbriga.")]
    public const string BankPostingWithoutVendorDocument = "vat.bank-posting-without-vendor-document";

    /// <summary>
    /// The settlement has no open accounting period to post on: the period's last day is closed and no open period
    /// follows (<c>periodStart</c>, rule <c>settlement-open-period</c>, spec slice-4/vat-settlement V6b, V25).
    /// </summary>
    [Text("en", "No open accounting period is left to post the tax return's settlement on.")]
    [Text("et", "Maksudeklaratsiooni tasaarvelduse kirjendamiseks pole avatud raamatupidamisperioodi.")]
    [NextStep("en", "Open the next accounting period, then try again.")]
    [NextStep("et", "Ava järgmine raamatupidamisperiood ja proovi uuesti.")]
    public const string SettlementNoOpenPeriod = "vat.settlement-no-open-period";

    /// <summary>
    /// <c>vat.post-settlement-reversal</c> for a filing whose settlement reversal is not pending (already posted, or
    /// never pending): field <c>filingNo</c>, rule <c>reversal-pending-only</c> (spec durable-filing-answer DF7).
    /// </summary>
    [Text("en", "This filing has no settlement reversal waiting to be posted.")]
    [Text("et", "Selle esitamise tulemuse kirjenduse tühistamine ei oota kirjendamist.")]
    [NextStep("en", "Nothing to do: the reversal has been posted already.")]
    [NextStep("et", "Midagi pole vaja teha: tulemuse kirjenduse tühistamine on juba kirjendatud.")]
    public const string ReversalNotPending = "vat.reversal-not-pending";

    /// <summary>
    /// Preview warning, never a refusal (spec vat-returns-web VR35): a reconciliation check's boxes declare more or less
    /// than the period's documents booked on its accounts, beyond rounding. Field <c>reconciliation[i]</c>, rule
    /// <c>declared-equals-booked</c>. Args: <c>check</c>, <c>declared</c>, <c>booked</c>, <c>difference</c> (declared − booked).
    /// </summary>
    [Text("en", "The {check} boxes declare {declared:amount}, but the documents booked {booked:amount} on the accounts (difference {difference:amount}).")]
    [Text("et", "Lahtrid ({check}) deklareerivad {declared:amount}, kuid dokumendid kirjendasid kontodele {booked:amount} (vahe {difference:amount}).")]
    [NextStep("en", "Check that every tax category is in the right box.")]
    [NextStep("et", "Kontrolli, et iga maksukategooria oleks õiges lahtris.")]
    public const string ReconciliationBoxDiffers = "vat.reconciliation-box-differs";

    /// <summary>
    /// Preview warning, never a refusal (spec vat-returns-web VR32): the ledger has another amount on a reconciliation
    /// check's accounts for the period than the period's documents booked (an entry that is not from a document). Field
    /// <c>reconciliation[i]</c>, rule <c>booked-equals-ledger</c>. Args: <c>check</c>, <c>booked</c>, <c>ledger</c>,
    /// <c>difference</c> (ledger − booked).
    /// </summary>
    [Text("en", "The ledger has {ledger:amount} on the {check} accounts for this period, but the documents booked {booked:amount} (difference {difference:amount}).")]
    [Text("et", "Pearaamatus on perioodi kontodel ({check}) {ledger:amount}, kuid dokumendid kirjendasid {booked:amount} (vahe {difference:amount}).")]
    [NextStep("en", "Find the entries on these accounts that are not from documents.")]
    [NextStep("et", "Leia nendel kontodel kanded, mis ei ole dokumentidest.")]
    public const string ReconciliationLedgerDiffers = "vat.reconciliation-ledger-differs";

    /// <summary>
    /// Preview warning, never a refusal (review of #373, M1): the ledger side of the reconciliation was not read, because
    /// the accounts have more journal lines than one read holds; the boxes and the booked tax are still checked. Field
    /// <c>reconciliation</c>, rule <c>ledger-readable</c>.
    /// </summary>
    [Text("en", "The ledger was not compared with the return: the tax accounts have too many journal lines to read here.")]
    [Text("et", "Pearaamatut deklaratsiooniga ei võrreldud: maksukontodel on siin lugemiseks liiga palju kanderidu.")]
    [NextStep("en", "Compare the tax accounts with the return in the G/L detail report.")]
    [NextStep("et", "Võrdle maksukontosid deklaratsiooniga aruandes „Pearaamatu kanded“.")]
    public const string ReconciliationUnavailable = "vat.reconciliation-unavailable";

    /// <summary>
    /// The range of a VAT reconciliation ends before it starts or starts before 1 January 1900 (spec standard-reports,
    /// <i>Errors</i>). Field <c>from</c> in both cases, rule <c>reconciliation-range</c>.
    /// </summary>
    [Text("en", "The range must not start before 1 January 1900 or end before it starts.")]
    [Text("et", "Vahemik ei tohi alata enne 1. jaanuari 1900 ega lõppeda enne algust.")]
    public const string ReconciliationRangeInvalid = "vat.reconciliation-range-invalid";

    /// <summary>
    /// The range of a VAT reconciliation has more periods than one read holds (spec standard-reports section 5). Field
    /// <c>to</c>, rule <c>reconciliation-at-most-24-periods</c>, args <c>max</c>.
    /// </summary>
    [Text("en", "The range has more than {max} periods.")]
    [Text("et", "Vahemikus on rohkem kui {max} perioodi.")]
    [NextStep("en", "Read a shorter range.")]
    [NextStep("et", "Vali lühem vahemik.")]
    public const string ReconciliationRangeTooLong = "vat.reconciliation-range-too-long";

    /// <summary>
    /// Warning of the VAT reconciliation over a range (spec standard-reports SRE9): no period of the return starts in it, so
    /// the report does not reconcile. Field <c>periods</c>, rule <c>range-has-period</c>.
    /// </summary>
    [Text("en", "No period of this return starts in the range, so nothing was compared.")]
    [Text("et", "Ükski selle deklaratsiooni periood ei alga selles vahemikus, seega ei võrreldud midagi.")]
    [NextStep("en", "Choose a range that holds the first day of a period.")]
    [NextStep("et", "Vali vahemik, millesse jääb mõne perioodi esimene päev.")]
    public const string ReconciliationNoPeriod = "vat.reconciliation-no-period";

    /// <summary>
    /// Warning of the VAT reconciliation over a range (spec standard-reports SRE9): the return has no settlement setup, or one
    /// without checks, so the report does not reconcile. Field <c>reconciliation</c>, rule <c>return-has-checks</c>.
    /// </summary>
    [Text("en", "This return has no checks against the tax accounts, so nothing was compared.")]
    [Text("et", "Sellel deklaratsioonil pole kontrolle, mis võrdleksid seda maksukontodega, seega ei võrreldud midagi.")]
    public const string ReconciliationNoChecks = "vat.reconciliation-no-checks";

    /// <summary>
    /// Warning of the VAT reconciliation over a range (spec standard-reports SRE9): a filed period without a late document
    /// would be filed otherwise now. Field <c>periods[i]</c>, rule <c>filed-equals-declared</c>. Args: <c>returnCode</c>,
    /// <c>periodStart</c>. Suggests <c>vat.amend-return</c>.
    /// </summary>
    [Text("en", "The {returnCode} return filed for the period from {periodStart:date} differs from what the books declare now.")]
    [Text("et", "Perioodi kohta alates {periodStart:date} esitatud deklaratsioon {returnCode} erineb sellest, mis raamatupidamise järgi praegu deklareeritaks.")]
    [NextStep("en", "Amend the return for this period.")]
    [NextStep("et", "Esita selle perioodi kohta parandusdeklaratsioon.")]
    public const string ReconciliationFiledDiffers = "vat.reconciliation-filed-differs";

    /// <summary>
    /// A VAT reconciliation over a range got no slot in time (<see cref="TaxReturnReadOptions.MaxConcurrentReconciliations"/>):
    /// HTTP 503 with Retry-After. Rule <c>reconciliation-slots</c>.
    /// </summary>
    [Text("en", "The server is already reading as many VAT reconciliations as it can at once.")]
    [Text("et", "Server loeb juba nii palju käibemaksu võrdlusi, kui korraga saab.")]
    [NextStep("en", "Try again in a moment.")]
    [NextStep("et", "Proovi hetke pärast uuesti.")]
    public const string ReconciliationBusy = "vat.reconciliation-busy";

    /// <summary>
    /// Preview warning (spec issued-numbers-and-annex-warnings IN30): a party that is not known to be a natural person reaches
    /// an annex's threshold, but the annex leaves it out because it has no registration number matching the annex's pattern.
    /// Only for an annex whose <see cref="TaxReturnAnnexDefinition.MissingIdentifier"/> is
    /// <see cref="TaxReturnMissingIdentifier.Confirm"/>; filing is refused with <see cref="AnnexIdentifierUnconfirmed"/> until
    /// the command confirms its <c>confirmKey</c>. Field <c>annexes</c>, rule <c>annex-identifier</c>. Args: <c>annex</c>,
    /// <c>partyKind</c> (<c>customer</c> or <c>vendor</c>), <c>partyId</c> (the party of the partner's latest document),
    /// <c>partyNumber</c> (that party record's number, left out without one; never the name, spec command-warnings section
    /// 7), <c>amount</c> (its documents' net in the period),
    /// <c>threshold</c>, <c>documents</c> (our numbers, comma and space separated, by document date then number),
    /// <c>confirmKey</c> (the partner's key in the annex: <c>{annex}:r:{party kind}:{party id}</c> naming the lowest party id among the documents of a partner grouped by registration number, never the number itself, or <c>{annex}:p:{party kind}:{party id}</c> when it has none).
    /// </summary>
    [Text("en", "A party[ ({partyNumber})] reaches the {annex} threshold with {amount:amount}, but has no registration number the annex can list, so its documents {documents} are left out.")]
    [Text("et", "Osapool[ ({partyNumber})] ületab lisa {annex} piirmäära ({amount:amount}), kuid tal pole registrikoodi, mida lisas näidata, seega jäävad tema dokumendid {documents} lisast välja.")]
    [NextStep("en", "Add the party's registration number and correct its documents with a credit memo and a new invoice, or confirm that the annex leaves them out.")]
    [NextStep("et", "Lisa osapoole registrikood ja paranda tema dokumendid kreeditarve ja uue arvega või kinnita, et lisa jätab need välja.")]
    public const string AnnexIdentifierMissing = "vat.annex-identifier-missing";

    /// <summary>
    /// Filing refused (spec IN31): a <see cref="AnnexIdentifierMissing"/> warning of the return is not confirmed by the
    /// command. One error per unconfirmed party. Field <c>confirmedWarnings</c>, rule <c>annex-identifier-confirmed</c>. Args:
    /// <c>annex</c>, <c>partyKind</c>, <c>partyId</c>, <c>partyNumber</c> and <c>confirmKey</c> of the first warning with the
    /// key. Suggests the same command (<c>vat.file-return</c> or <c>vat.amend-return</c>).
    /// </summary>
    [Text("en", "The return leaves a party[ ({partyNumber})] out of {annex}; confirm it or correct the party's documents first.")]
    [Text("et", "Deklaratsioon jätab osapoole[ ({partyNumber})] lisast {annex} välja; kinnita see või paranda enne osapoole dokumendid.")]
    [NextStep("en", "Confirm the listed parties on the VAT return and file again.")]
    [NextStep("et", "Kinnita loetletud osapooled käibedeklaratsioonil ja esita uuesti.")]
    public const string AnnexIdentifierUnconfirmed = "vat.annex-identifier-unconfirmed";
}
