using NewDay.Kernel;

namespace NewDay.Modules.Reporting;

/// <summary>
/// The stable error codes of the reporting module (spec docs/specs/slice-4/reporting.md). Never rename or reuse a
/// shipped code. <c>report-definition.*</c> refuse <c>reporting.define-report</c> (and a preview of a definition);
/// <c>report.*</c> refuse a run, an explanation, the G/L detail or an aged report (<see cref="ReportException"/>).
/// </summary>
public static class ReportingErrors
{
    /// <summary>The report code is empty, too long or has characters other than uppercase letters, digits, '-' and '_'.</summary>
    [Text("en", "The report code must be 1–20 uppercase letters, digits, '-' or '_'.")]
    [Text("et", "Aruande kood peab olema 1–20 suurtähte, numbrit, '-' või '_'.")]
    public const string CodeInvalid = "report-definition.code-invalid";

    /// <summary>The code is a standard report's.</summary>
    [Text("en", "The code[ {code}] belongs to a standard report.")]
    [Text("et", "Kood[ {code}] on standardaruande oma.")]
    [NextStep("en", "Choose another code; copy the standard report's rows into it to change them.")]
    [NextStep("et", "Vali teine kood; standardaruande muutmiseks kopeeri selle read uude aruandesse.")]
    public const string CodeReserved = "report-definition.code-reserved";

    /// <summary>The report has no name.</summary>
    [Text("en", "The report needs a name.")]
    [Text("et", "Aruandel peab olema nimi.")]
    public const string NameRequired = "report-definition.name-required";

    /// <summary>The definition has no rows.</summary>
    [Text("en", "The report needs at least one row.")]
    [Text("et", "Aruandel peab olema vähemalt üks rida.")]
    public const string NoRows = "report-definition.no-rows";

    /// <summary>The definition has no columns.</summary>
    [Text("en", "The report needs at least one column.")]
    [Text("et", "Aruandel peab olema vähemalt üks veerg.")]
    public const string NoColumns = "report-definition.no-columns";

    /// <summary>A row or column code is malformed.</summary>
    [Text("en", "A row or column code must be 1–20 uppercase letters, digits or '_', starting with a letter.")]
    [Text("et", "Rea või veeru kood peab olema 1–20 suurtähte, numbrit või '_' ja algama tähega.")]
    public const string LineCodeInvalid = "report-definition.line-code-invalid";

    /// <summary>Two rows, or two columns, have the same code.</summary>
    [Text("en", "The code[ {code}] is used twice.")]
    [Text("et", "Koodi[ {code}] on kasutatud kaks korda.")]
    public const string DuplicateCode = "report-definition.duplicate-code";

    /// <summary>An account row has no selector or a malformed one, or another row type has one.</summary>
    [Text("en", "The account selector[ {selector}] is not valid.")]
    [Text("et", "Kontode valik[ {selector}] ei sobi.")]
    public const string SelectorInvalid = "report-definition.selector-invalid";

    /// <summary>A total or formula row, or a formula column, has no formula or one that does not parse; or another row or column type has one.</summary>
    [Text("en", "The formula[ {formula}] is not valid.")]
    [Text("et", "Valem[ {formula}] ei sobi.")]
    public const string FormulaInvalid = "report-definition.formula-invalid";

    /// <summary>A formula names a row (or column) the definition does not have, or a heading.</summary>
    [Text("en", "The formula names[ {code},] a row or column the report does not have.")]
    [Text("et", "Valemis on[ {code},] rida või veerg, mida aruandes pole.")]
    public const string FormulaUnknownCode = "report-definition.formula-unknown-code";

    /// <summary>Formulas refer to each other in a circle.</summary>
    [Text("en", "The formulas refer to each other in a circle[ through {code}].")]
    [Text("et", "Valemid viitavad üksteisele ringiga[ läbi {code}].")]
    public const string FormulaCircular = "report-definition.formula-circular";

    /// <summary>The coverage check names an account no account row maps.</summary>
    [Text("en", "Account[ {account}] is not mapped to any row of the statement.")]
    [Text("et", "Konto[ {account}] pole aruande ühelgi real.")]
    [NextStep("en", "Add the account to the selector of the row it belongs to.")]
    [NextStep("et", "Lisa konto selle rea kontode valikusse, kuhu see kuulub.")]
    public const string AccountNotCovered = "report-definition.account-not-covered";

    /// <summary>The coverage check names an account more than one account row maps.</summary>
    [Text("en", "Account[ {account}] is mapped to more than one row of the statement.")]
    [Text("et", "Konto[ {account}] on aruande mitmel real.")]
    [NextStep("en", "Remove the account from all rows but one.")]
    [NextStep("et", "Eemalda konto kõigilt ridadelt peale ühe.")]
    public const string AccountCoveredTwice = "report-definition.account-covered-twice";

    /// <summary>No report of the company or standard report has this code.</summary>
    [Text("en", "There is no report[ with the code {code}].")]
    [Text("et", "Aruannet[ koodiga {code}] pole.")]
    public const string NotFound = "report.not-found";

    /// <summary>The period's first day is after its last.</summary>
    [Text("en", "The period's start must not be after its end.")]
    [Text("et", "Perioodi algus ei tohi olla pärast selle lõppu.")]
    public const string PeriodInvalid = "report.period-invalid";

    /// <summary>A year-to-date column, or a run without a start date, needs the fiscal year of the run's last day, and the company has none.</summary>
    [Text("en", "No fiscal year contains[ {date}].")]
    [Text("et", "Ükski majandusaasta ei sisalda kuupäeva[ {date}].")]
    [NextStep("en", "Open the fiscal year, or give the period's start date.")]
    [NextStep("et", "Ava majandusaasta või anna perioodi alguskuupäev.")]
    public const string NoFiscalYear = "report.no-fiscal-year";

    /// <summary>A dimension filter names a dimension the company does not have.</summary>
    [Text("en", "There is no dimension[ {dimension}].")]
    [Text("et", "Dimensiooni[ {dimension}] pole.")]
    public const string DimensionNotFound = "report.dimension-not-found";

    /// <summary>A dimension filter names a dimension that is not one of the company's global dimensions.</summary>
    [Text("en", "Dimension[ {dimension}] is not a global dimension; reports filter by global dimensions only.")]
    [Text("et", "Dimensioon[ {dimension}] pole globaalne; aruandeid saab filtreerida ainult globaalsete dimensioonide järgi.")]
    [NextStep("en", "Make the dimension one of the four global dimensions.")]
    [NextStep("et", "Määra dimensioon üheks neljast globaalsest dimensioonist.")]
    public const string DimensionNotGlobal = "report.dimension-not-global";

    /// <summary>A dimension filter names a value the dimension does not have.</summary>
    [Text("en", "Dimension[ {dimension}] has no value[ {value}].")]
    [Text("et", "Dimensioonil[ {dimension}] pole väärtust[ {value}].")]
    public const string DimensionValueNotFound = "report.dimension-value-not-found";

    /// <summary>The aged report's bucket bounds are not ascending numbers above zero, or there are more than 10.</summary>
    [Text("en", "The bucket bounds must be 1 to 10 ascending numbers of days above 0.")]
    [Text("et", "Vahemike piirid peavad olema 1 kuni 10 kasvavat päevade arvu, suuremad kui 0.")]
    public const string BucketsInvalid = "report.buckets-invalid";

    /// <summary>The G/L detail page size is outside 1–5000, or the cursor is malformed.</summary>
    [Text("en", "The page size must be 1–5000 and the cursor one this report gave.")]
    [Text("et", "Lehe suurus peab olema 1–5000 ja kursor selle aruande antud.")]
    public const string PageInvalid = "report.page-invalid";

    /// <summary>The definition has more than 500 rows (spec R14).</summary>
    [Text("en", "A report can have at most 500 rows.")]
    [Text("et", "Aruandel võib olla kuni 500 rida.")]
    public const string TooManyRows = "report-definition.too-many-rows";

    /// <summary>The definition has more than 50 columns (spec R14).</summary>
    [Text("en", "A report can have at most 50 columns.")]
    [Text("et", "Aruandel võib olla kuni 50 veergu.")]
    public const string TooManyColumns = "report-definition.too-many-columns";

    /// <summary>A formula row (or column) depends on a chain of more than 32 formula rows (or columns) (spec R14).</summary>
    [Text("en", "The formula depends on a chain of more than 32 formulas[ through {code}].")]
    [Text("et", "Valem sõltub enam kui 32 valemi ahelast[ läbi {code}].")]
    public const string FormulaTooDeep = "report-definition.formula-too-deep";

    /// <summary>An explicit "known at" instant is less than 5 seconds before now, or in the future (spec R48): commits in flight may still be stamped earlier.</summary>
    [Text("en", "\"Known at\" must be at least 5 seconds in the past.")]
    [Text("et", "\"Seisuga\" peab olema vähemalt 5 sekundit minevikus.")]
    [NextStep("en", "Leave \"known at\" empty to read everything committed now.")]
    [NextStep("et", "Jäta \"seisuga\" tühjaks, et lugeda kõike praegu kinnitatut.")]
    public const string KnownAtTooRecent = "report.known-at-too-recent";
}

/// <summary>A report run, explanation, G/L detail or aged report was refused; <see cref="Errors"/> says why.</summary>
public sealed class ReportException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ReportException()
        : this([])
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What is wrong.</param>
    public ReportException(string message)
        : base(message) => Errors = [];

    /// <summary>Creates the exception with a message and an inner exception.</summary>
    /// <param name="message">What is wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ReportException(string message, Exception innerException)
        : base(message, innerException) => Errors = [];

    /// <summary>Creates the exception for typed errors.</summary>
    /// <param name="errors">The errors; at least one in practice.</param>
    public ReportException(IReadOnlyList<TypedError> errors)
        : base(errors is { Count: > 0 } ? errors[0].Message : "The report was refused.") => Errors = errors ?? [];

    /// <summary>Why the request was refused, each with its code, field and rule.</summary>
    public IReadOnlyList<TypedError> Errors { get; }
}
