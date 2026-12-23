using NewDay.Kernel;

namespace NewDay.Modules.Reporting;

/// <summary>
/// The stable error and warning codes of the annual report (docs/specs/annual-report.md Model "Errors"). Never rename or
/// reuse a shipped code.
/// </summary>
public static class AnnualReportErrors
{
    /// <summary>The definition is not offered to the company. Field <c>definition</c>, rule <c>definition-offered</c>, arg <c>definition</c>.</summary>
    [Text("en", "No annual report {definition} is available to this company.")]
    [Text("et", "Majandusaasta aruande vormi {definition} sellel ettevõttel pole.")]
    [NextStep("en", "Choose one of the annual reports in the list.")]
    [NextStep("et", "Vali loetelust üks majandusaasta aruande vorm.")]
    public const string DefinitionUnknown = "annual-report.definition-unknown";

    /// <summary>
    /// The company's country cannot be corrected: an annual report is filed (spec parties P79). Field <c>country</c>, rule
    /// <c>no-annual-report-filed</c>, args <c>definition</c>, <c>fiscalYearStart</c>.
    /// </summary>
    [Text("en", "The country cannot be changed: the annual report {definition} for the year from {fiscalYearStart:date} is filed.")]
    [Text("et", "Riiki ei saa muuta: majandusaasta aruanne {definition} aasta kohta alates {fiscalYearStart:date} on esitatud.")]
    [NextStep("en", "Create a new company in the right country and archive this one.")]
    [NextStep("et", "Loo õige riigiga uus ettevõte ja arhiveeri see.")]
    public const string CountryReportFiled = "annual-report.country-report-filed";

    /// <summary>No version is in force on the date. Field <c>on</c>, rule <c>version-in-force</c>, args <c>definition</c>, <c>on</c>, <c>first</c>.</summary>
    [Text("en", "The annual report {definition} has no version in force on {on:date}; the first applies from {first:date}.")]
    [Text("et", "Majandusaasta aruande vormil {definition} pole kuupäeval {on:date} kehtivat versiooni; esimene kehtib alates {first:date}.")]
    [NextStep("en", "Choose a later date.")]
    [NextStep("et", "Vali hilisem kuupäev.")]
    public const string NoVersion = "annual-report.no-version";

    /// <summary>No fiscal year starts on the date. Field <c>fiscalYearStart</c>, rule <c>fiscal-year-exists</c>, arg <c>start</c>.</summary>
    [Text("en", "No fiscal year starts on {start:date}.")]
    [Text("et", "Ükski majandusaasta ei alga kuupäeval {start:date}.")]
    [NextStep("en", "Choose the first day of a fiscal year, or open the fiscal year.")]
    [NextStep("et", "Vali majandusaasta esimene päev või ava majandusaasta.")]
    public const string FiscalYearNotFound = "annual-report.fiscal-year-not-found";

    /// <summary>The line is not a mapped or year result line of the latest version. Rule <c>line-mappable</c>, args <c>line</c>, <c>definition</c>.</summary>
    [Text("en", "{line} is not a line of {definition} that accounts can feed.")]
    [Text("et", "{line} pole vormi {definition} rida, kuhu kontosid saab suunata.")]
    [NextStep("en", "Choose a line that takes accounts.")]
    [NextStep("et", "Vali rida, kuhu saab kontosid suunata.")]
    public const string LineUnknown = "annual-report.line-unknown";

    /// <summary>The line's statement does not fit the account's category. Rule <c>mapping-fits-statement</c>, args <c>account</c>, <c>category</c>, <c>line</c>, <c>statement</c>.</summary>
    [Text("en", "Account {account} ({category}) cannot feed {line} on statement {statement}.")]
    [Text("et", "Konto {account} ({category}) ei saa minna aruande {statement} reale {line}.")]
    [ArgText("category", "asset", "en", "asset"), ArgText("category", "asset", "et", "vara")]
    [ArgText("category", "liability", "en", "liability"), ArgText("category", "liability", "et", "kohustis")]
    [ArgText("category", "equity", "en", "equity"), ArgText("category", "equity", "et", "omakapital")]
    [ArgText("category", "income", "en", "income"), ArgText("category", "income", "et", "tulu")]
    [ArgText("category", "expense", "en", "expense"), ArgText("category", "expense", "et", "kulu")]
    [NextStep("en", "Map the account to a line of the right statement.")]
    [NextStep("et", "Suuna konto õige aruande reale.")]
    public const string MappingWrongStatement = "annual-report.mapping-wrong-statement";

    /// <summary>The company's row names a line the version in use no longer has. Field <c>mapping</c>, rule <c>line-mappable</c>, args <c>account</c>, <c>line</c>, <c>version</c>.</summary>
    [Text("en", "Account {account} is mapped to {line}, which version {version:date} no longer has.")]
    [Text("et", "Konto {account} on suunatud reale {line}, mida versioonis {version:date} enam pole.")]
    [NextStep("en", "Map the account to a line of the current version.")]
    [NextStep("et", "Suuna konto kehtiva versiooni reale.")]
    public const string MappingLineRetired = "annual-report.mapping-line-retired";

    /// <summary>An account appears twice in the rows. Rule <c>mapping-rows</c>, arg <c>account</c>.</summary>
    [Text("en", "Account {account} is listed twice.")]
    [Text("et", "Konto {account} on loetelus kaks korda.")]
    [NextStep("en", "List each account once.")]
    [NextStep("et", "Loetle iga konto üks kord.")]
    public const string MappingDuplicateAccount = "annual-report.mapping-duplicate-account";

    /// <summary>The mapping would have more than 2000 rows. Field <c>rows</c>, rule <c>mapping-rows</c>, arg <c>count</c>.</summary>
    [Text("en", "The mapping would have {count:number} rows; at most 2000 are allowed.")]
    [Text("et", "Vastavustabelis oleks {count:number} rida; lubatud on kuni 2000.")]
    [NextStep("en", "Remove rows that repeat the default.")]
    [NextStep("et", "Eemalda read, mis kordavad vaikimisi vastavust.")]
    public const string MappingTooManyRows = "annual-report.mapping-too-many-rows";

    /// <summary>The prior period is not before the year or longer than 18 months. Field <c>priorStart</c>, rule <c>comparatives-valid</c>, args <c>priorStart</c>, <c>fiscalYearStart</c>.</summary>
    [Text("en", "The prior year must start before {fiscalYearStart:date} and last at most 18 months; it starts on {priorStart:date}.")]
    [Text("et", "Eelmine aasta peab algama enne kuupäeva {fiscalYearStart:date} ja kestma kuni 18 kuud; see algab {priorStart:date}.")]
    [NextStep("en", "Enter the prior year's first day.")]
    [NextStep("et", "Sisesta eelmise aasta esimene päev.")]
    public const string ComparativesPeriodInvalid = "annual-report.comparatives-period-invalid";

    /// <summary>A line appears twice in the amounts. Rule <c>comparatives-valid</c>, arg <c>line</c>.</summary>
    [Text("en", "Line {line} is listed twice.")]
    [Text("et", "Rida {line} on loetelus kaks korda.")]
    [NextStep("en", "List each line once.")]
    [NextStep("et", "Loetle iga rida üks kord.")]
    public const string ComparativesDuplicateLine = "annual-report.comparatives-duplicate-line";

    /// <summary>An amount has more than two decimals. Rule <c>comparatives-valid</c>, arg <c>amount</c>.</summary>
    [Text("en", "The amount {amount} has more than two decimals.")]
    [Text("et", "Summal {amount} on rohkem kui kaks kohta pärast koma.")]
    [NextStep("en", "Enter the amount in cents.")]
    [NextStep("et", "Sisesta summa sentides.")]
    public const string AmountPrecision = "annual-report.amount-precision";

    /// <summary>An account with an amount feeds no line. Field <c>mapping</c>, rule <c>account-mapped</c>, args <c>account</c>, <c>name</c>, <c>amount</c>, <c>column</c>.</summary>
    [Text("en", "Account {account} {name} has {amount:amount} in the {column} year but feeds no line.")]
    [Text("et", "Kontol {account} {name} on {column} {amount:amount}, kuid see ei lähe ühelegi reale.")]
    [ArgText("column", "current", "en", "current"), ArgText("column", "current", "et", "aruandeaastal")]
    [ArgText("column", "prior", "en", "prior"), ArgText("column", "prior", "et", "eelmisel aastal")]
    [NextStep("en", "Map the account to a line.")]
    [NextStep("et", "Suuna konto reale.")]
    public const string AccountUnmapped = "annual-report.account-unmapped";

    /// <summary>
    /// Income or expense accounts have a balance at a column's first day. Field <c>fiscalYearStart</c>, rule
    /// <c>earlier-years-closed</c>, args <c>amount</c>, <c>asOf</c>, <c>column</c>.
    /// </summary>
    [Text("en", "Income and expense accounts hold {amount:amount} on {asOf:date}: an earlier year's result is not closed.")]
    [Text("et", "Tulu- ja kulukontodel on {asOf:date} seisuga {amount:amount}: varasema aasta tulemus on sulgemata.")]
    [NextStep("en", "Close the earlier fiscal year.")]
    [NextStep("et", "Sulge varasem majandusaasta.")]
    public const string EarlierResultNotClosed = "annual-report.earlier-result-not-closed";

    /// <summary>A definition check failed in a column. Field <c>statements</c>, rule the check's code, args <c>check</c>, <c>left</c>, <c>right</c>, <c>difference</c>, <c>column</c>.</summary>
    [Text("en", "Check {check} fails in the {column} year: {left:amount} and {right:amount} differ by {difference:amount}.")]
    [Text("et", "Kontroll {check} ei klapi {column}: {left:amount} ja {right:amount} erinevad {difference:amount} võrra.")]
    [ArgText("column", "current", "en", "current"), ArgText("column", "current", "et", "aruandeaastal")]
    [ArgText("column", "prior", "en", "prior"), ArgText("column", "prior", "et", "eelmisel aastal")]
    [NextStep("en", "Check the mapping and the entered comparatives.")]
    [NextStep("et", "Kontrolli vastavusi ja sisestatud võrdlusandmeid.")]
    public const string CheckFailed = "annual-report.check-failed";

    /// <summary>
    /// Someone other than a person signed in now records a filing: the kernel's refusal of
    /// <c>annual-report.record-filing</c> (<see cref="RequiresSignedInPersonAttribute"/>, #813). No field, rule
    /// <c>file-by-person</c>, no args.
    /// </summary>
    [Text("en", "Only a signed-in person can record that an annual report was filed.")]
    [Text("et", "Majandusaasta aruande saab esitatuks märkida ainult sisse loginud inimene.")]
    [NextStep("en", "Ask a person with the right to file annual reports to record it.")]
    [NextStep("et", "Palu see märkida inimesel, kellel on majandusaasta aruannete esitamise õigus.")]
    public const string PersonRequired = "annual-report.person-required";

    /// <summary>The file differs from the one the person uploaded. Field <c>expectedHash</c>, rule <c>file-unchanged</c>, args <c>expected</c>, <c>actual</c>.</summary>
    [Text("en", "The report's file has changed: its hash is {actual}, not {expected}.")]
    [Text("et", "Aruande fail on muutunud: selle räsi on {actual}, mitte {expected}.")]
    [NextStep("en", "Read the report again, and upload the new file before you record the filing.")]
    [NextStep("et", "Ava aruanne uuesti ja laadi uus fail üles, enne kui esitamise märgid.")]
    public const string FileChanged = "annual-report.file-changed";

    /// <summary>Warning: the fiscal year has not ended on the filing date. Field <c>on</c>, rule <c>year-ended</c>, args <c>end</c>, <c>on</c>.</summary>
    [Text("en", "The fiscal year ends on {end:date}; on {on:date} it has not ended yet.")]
    [Text("et", "Majandusaasta lõpeb {end:date}; kuupäeval {on:date} pole see veel lõppenud.")]
    [NextStep("en", "File the report after the year has ended.")]
    [NextStep("et", "Esita aruanne pärast majandusaasta lõppu.")]
    public const string YearNotEnded = "annual-report.year-not-ended";

    /// <summary>Warning: the fiscal year is open in the ledger. Field <c>fiscalYearStart</c>, rule <c>year-closed</c>, arg <c>start</c>.</summary>
    [Text("en", "The fiscal year starting on {start:date} is not closed yet.")]
    [Text("et", "Majandusaasta algusega {start:date} on veel sulgemata.")]
    [NextStep("en", "Close the fiscal year when its books are final.")]
    [NextStep("et", "Sulge majandusaasta, kui selle kanded on lõplikud.")]
    public const string YearNotClosed = "annual-report.year-not-closed";

    /// <summary>Warning: there is no prior column. Field <c>fiscalYearStart</c>, rule <c>comparatives</c>, arg <c>priorStart</c>.</summary>
    [Text("en", "The report has no comparatives for the prior year.")]
    [Text("et", "Aruandes pole eelmise aasta võrdlusandmeid.")]
    [NextStep("en", "Enter the prior year's figures if the company existed then.")]
    [NextStep("et", "Sisesta eelmise aasta andmed, kui ettevõte siis tegutses.")]
    public const string NoComparatives = "annual-report.no-comparatives";

    /// <summary>Warning: the entered comparatives are shown although the prior year is in the books. Field <c>fiscalYearStart</c>, rule <c>comparatives</c>, arg <c>priorStart</c>.</summary>
    [Text("en", "The prior year from {priorStart:date} is shown as entered, not from the books.")]
    [Text("et", "Eelmine aasta alates {priorStart:date} on näidatud sisestatud andmetest, mitte raamatupidamisest.")]
    [NextStep("en", "Remove the entered figures to show the books.")]
    [NextStep("et", "Eemalda sisestatud andmed, et näidata raamatupidamise andmeid.")]
    public const string ComparativesEntered = "annual-report.comparatives-entered";

    /// <summary>Warning: the year's first month has no journal line and a later date has one. Field <c>fiscalYearStart</c>, rule <c>year-booked</c>, arg <c>firstEntry</c>.</summary>
    [Text("en", "The year's first entry is on {firstEntry:date}; the months before it have no entries.")]
    [Text("et", "Aasta esimene kanne on {firstEntry:date}; varasematel kuudel kandeid pole.")]
    [NextStep("en", "Book the months before, for example as an opening balance and monthly summaries.")]
    [NextStep("et", "Kirjenda varasemad kuud, näiteks algsaldode ja kuu kokkuvõtetena.")]
    public const string YearPartlyBooked = "annual-report.year-partly-booked";

    /// <summary>
    /// No installed module writes the definition's format (the slot <c>reporting.annual-report-format</c> answered null).
    /// Field <c>definition</c>, rule <c>format-installed</c>, arg <c>format</c>. Not in the spec's table: a definition
    /// whose localization offers no format is a deployment error, reported rather than leaving the file silently empty.
    /// </summary>
    [Text("en", "No installed module writes the annual report format {format}.")]
    [Text("et", "Ükski paigaldatud moodul ei koosta majandusaasta aruande vormingut {format}.")]
    [NextStep("en", "Install the localization that offers the annual report.")]
    [NextStep("et", "Paigalda lokaliseering, mis majandusaasta aruande vormi pakub.")]
    public const string FormatUnavailable = "annual-report.format-unavailable";

    /// <summary>
    /// The format built an XBRL instance the writer refuses (<see cref="XbrlInstanceWriter.Check"/>): a reserved or
    /// duplicate namespace prefix, an undeclared prefix, an unknown context or an amount with more than two decimals.
    /// Field <c>definition</c>, rule <c>format-valid</c>, args <c>reason</c> and, where known, <c>prefix</c> or <c>element</c>.
    /// Not in the spec's first table (erratum).
    /// </summary>
    [Text("en", "The annual report format wrote an invalid file: {reason}")]
    [Text("et", "Majandusaasta aruande vorming koostas vigase faili: {reason}")]
    [NextStep("en", "Report it to the maker of the localization that offers the format.")]
    [NextStep("et", "Teata sellest vormingut pakkuva lokaliseeringu tegijale.")]
    public const string FormatInvalid = "annual-report.format-invalid";

    /// <summary>
    /// A total of the definition has a formula the annual report does not have: division, <c>abs</c>, <c>divnz</c>, or
    /// one that does not parse. Field <c>statements[i].lines[j].formula</c>, rule <c>formula-valid</c>, args
    /// <c>definition</c>, <c>line</c>, <c>formula</c>.
    /// </summary>
    [Text("en", "Report form {definition}: line {line} has a formula the annual report cannot use: {formula}")]
    [Text("et", "Aruande vormi {definition} real {line} on valem, mida majandusaasta aruanne ei toeta: {formula}")]
    [NextStep("en", "Report it to the maker of the localization that offers the report form.")]
    [NextStep("et", "Teata sellest aruande vormi pakkuva lokaliseeringu tegijale.")]
    public const string FormulaInvalid = "annual-report.formula-invalid";

    /// <summary>Totals of the definition refer to each other in a circle. Field and args as <see cref="FormulaInvalid"/>, rule <c>formula-acyclic</c>.</summary>
    [Text("en", "Report form {definition}: the totals refer to each other in a circle through line {line}.")]
    [Text("et", "Aruande vormi {definition} kokkuvõtteread viitavad üksteisele ringiga läbi rea {line}.")]
    [NextStep("en", "Report it to the maker of the localization that offers the report form.")]
    [NextStep("et", "Teata sellest aruande vormi pakkuva lokaliseeringu tegijale.")]
    public const string FormulaCircular = "annual-report.formula-circular";
}

/// <summary>A read of the annual report was refused (definition unknown, year not found, no version, known-at too recent, a rule refused).</summary>
public sealed class AnnualReportReadException : Exception
{
    /// <summary>Creates the exception.</summary>
    public AnnualReportReadException()
        : this([])
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What is wrong.</param>
    public AnnualReportReadException(string message)
        : base(message) => Errors = [];

    /// <summary>Creates the exception with a message and an inner exception.</summary>
    /// <param name="message">What is wrong.</param>
    /// <param name="innerException">The cause.</param>
    public AnnualReportReadException(string message, Exception innerException)
        : base(message, innerException) => Errors = [];

    /// <summary>Creates the exception for typed errors.</summary>
    /// <param name="errors">The errors.</param>
    public AnnualReportReadException(IReadOnlyList<TypedError> errors)
        : base(errors is { Count: > 0 } ? errors[0].Message : "The annual report read was refused.") => Errors = errors ?? [];

    /// <summary>Why the read was refused.</summary>
    public IReadOnlyList<TypedError> Errors { get; }
}
