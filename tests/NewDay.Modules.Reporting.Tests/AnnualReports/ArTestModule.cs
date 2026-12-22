using System.Text;
using NewDay.Kernel;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>
/// What the test module offers. <see cref="WithVersion2027"/> is mutable on purpose: AR33(b) "rebuilds the test host with
/// the test module also offering version 2027-01-01", which the in-memory kernel stands in for by switching the offer
/// between two reads (each provider call stays a pure function of the request and this switch).
/// </summary>
public sealed class ArModuleOptions
{
    /// <summary>Also offer version 2027-01-01 of T-AR (no RETAINED line; EQUITY = CAPITAL + RESULT).</summary>
    public bool WithVersion2027 { get; set; }

    /// <summary>Offer version 2027-01-01 only: a filing date before it has no version in force (increment C).</summary>
    public bool OnlyVersion2027 { get; init; }

    /// <summary>
    /// Also offer <see cref="TestAnnualReportModule.OtherCode"/>: T-AR's lines with another element for cash, so the same
    /// books give another file (increment C: filings of two definitions do not mix).
    /// </summary>
    public bool WithOtherDefinition { get; init; }

    /// <summary>Formulas that replace those of T-AR 2020-01-01's totals, by line code (increment C: unusable definitions).</summary>
    public IReadOnlyDictionary<string, string>? Formulas { get; init; }

    /// <summary>The test format refuses with <c>t.format-refused</c> (AR35).</summary>
    public bool RefuseFormat { get; init; }

    /// <summary>T-AR's RESULT line carries the member t:ScopeAxis = t:Separate (AR50a).</summary>
    public bool ResultMember { get; init; }

    /// <summary>
    /// A namespace the test format declares after <c>t</c> (the format-invalid erratum): a reserved prefix makes the
    /// instance one the core writer refuses, so <see cref="XbrlInstanceWriter.Write"/> throws inside the format.
    /// </summary>
    public XbrlNamespace? ExtraNamespace { get; init; }

    /// <summary>The media type the test format gives its file (the download route's media type erratum).</summary>
    public string MediaType { get; init; } = "application/xml";
}

/// <summary>
/// The test definition <c>T-AR</c> of docs/specs/annual-report.md (Givens, increment A), offered to every company, with
/// its format <c>t-xbrl</c>. Written as a localization would write one: data and a pure format over the core writer.
/// </summary>
public sealed class TestAnnualReportModule(ArModuleOptions? options = null) : IModule
{
    public const string Code = "T-AR";

    /// <summary>The second definition's code (<see cref="ArModuleOptions.WithOtherDefinition"/>).</summary>
    public const string OtherCode = "T-OTHER";

    public const string FormatCode = "t-xbrl";

    public const string Namespace = "http://example.test/t";

    public const string SchemaRef = "http://example.test/t-2020.xsd";

    public const string EntityScheme = "http://example.test/id";

    public static readonly DateOnly V2020 = new(2020, 1, 1);

    public static readonly DateOnly V2027 = new(2027, 1, 1);

    public static readonly XbrlMember ScopeMember = new("t:ScopeAxis", "t:Separate");

    private readonly ArModuleOptions _options = options ?? new ArModuleOptions();

    public ArModuleOptions Options => _options;

    public string Name => "test-annual-report";

    public static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static AnnualReportLine Mapped(string code, AnnualReportSign sign, string element) =>
        new(code, Labels(code, code), element, AnnualReportLineKind.Mapped, sign);

    private static AnnualReportLine Total(string code, string element, string formula, bool required = false) =>
        new(code, Labels(code, code), element, AnnualReportLineKind.Total, Formula: formula, Required: required);

    /// <summary>The balance sheet lines of version 2020-01-01 (spec Givens table).</summary>
    public static AnnualReportLine[] BalanceSheet2020(bool resultMember = false) =>
    [
        Mapped("CASH", AnnualReportSign.Debit, "t:Cash"),
        Mapped("RECEIVABLES", AnnualReportSign.Debit, "t:Receivables"),
        Total("ASSETS", "t:Assets", "CASH + RECEIVABLES", required: true),
        Mapped("PAYABLES", AnnualReportSign.Credit, "t:Payables"),
        Mapped("CAPITAL", AnnualReportSign.Credit, "t:Capital"),
        Mapped("RETAINED", AnnualReportSign.Credit, "t:Retained"),
        new AnnualReportLine("RESULT", Labels("RESULT", "RESULT"), "t:YearResult", AnnualReportLineKind.YearResult, AnnualReportSign.Credit)
        {
            Members = resultMember ? [ScopeMember] : [],
        },
        Total("EQUITY", "t:Equity", "CAPITAL + RETAINED + RESULT"),
        Total("LIAB_EQ", "t:LiabilitiesAndEquity", "PAYABLES + EQUITY", required: true),
    ];

    public static AnnualReportLine[] IncomeStatement() =>
    [
        Mapped("REVENUE", AnnualReportSign.Credit, "t:Revenue"),
        Mapped("OTHER_INCOME", AnnualReportSign.Credit, "t:OtherIncome"),
        Mapped("MATERIALS", AnnualReportSign.Credit, "t:Materials"),
        Mapped("STAFF", AnnualReportSign.Credit, "t:Staff"),
        Total("PROFIT", "t:Profit", "REVENUE + OTHER_INCOME + MATERIALS + STAFF", required: true),
    ];

    public static AnnualReportCheck[] Checks() =>
    [
        new("balance-sheet-balances", "ASSETS", "LIAB_EQ"),
        new("result-matches", "RESULT", "PROFIT"),
    ];

    public static AnnualReportDefaultMapping[] DefaultMapping(bool withRetained = true) =>
    [
        new("1000..1099", "CASH"),
        new("12*,13*,14*", "RECEIVABLES"),
        new("21*,24*", "PAYABLES"),
        new("2900", "CAPITAL"),
        .. withRetained ? new AnnualReportDefaultMapping[] { new("2950", "RETAINED") } : [],
        new("3000", "REVENUE"),
        new("31*", "OTHER_INCOME"),
        new("40*", "MATERIALS"),
        new("41*", "STAFF"),
    ];

    /// <summary>T-AR, version 2020-01-01, taxonomy test-2020, format t-xbrl.</summary>
    public static AnnualReportDefinition Definition2020(bool resultMember = false) => new(
        Code,
        Labels("Test annual report", "Test majandusaasta aruanne"),
        V2020,
        "test-2020",
        FormatCode,
        [
            new("BS", Labels("Balance sheet", "Bilanss"), StatementKind.BalanceAtEnd, BalanceSheet2020(resultMember)),
            new("IS", Labels("Income statement", "Kasumiaruanne"), StatementKind.ChangeOverYear, IncomeStatement()),
        ],
        Checks(),
        DefaultMapping());

    /// <summary>AR33(b)'s newer version: no RETAINED line, EQUITY = CAPITAL + RESULT, no default for 2950.</summary>
    public static AnnualReportDefinition Definition2027() => Definition2020() with
    {
        ValidFrom = V2027,
        Taxonomy = "test-2027",
        Statements =
        [
            new("BS", Labels("Balance sheet", "Bilanss"), StatementKind.BalanceAtEnd,
                [.. BalanceSheet2020().Where(l => l.Code != "RETAINED").Select(l => l.Code == "EQUITY" ? l with { Formula = "CAPITAL + RESULT" } : l)]),
            new("IS", Labels("Income statement", "Kasumiaruanne"), StatementKind.ChangeOverYear, IncomeStatement()),
        ],
        DefaultMapping = DefaultMapping(withRetained: false),
    };

    /// <summary>T-OTHER: as T-AR 2020, but cash is written as <c>t:CashAndBank</c>.</summary>
    public static AnnualReportDefinition OtherDefinition()
    {
        var report = Definition2020();
        return report with
        {
            Code = OtherCode,
            Statements = [.. report.Statements.Select(s => s with { Lines = [.. s.Lines.Select(l => l.Code == "CASH" ? l with { Element = "t:CashAndBank" } : l)] })],
        };
    }

    /// <summary><paramref name="definition"/> with the given totals' formulas replaced.</summary>
    public static AnnualReportDefinition WithFormulas(AnnualReportDefinition definition, IReadOnlyDictionary<string, string> formulas) => definition with
    {
        Statements = [.. definition.Statements.Select(s => s with { Lines = [.. s.Lines.Select(l => formulas.TryGetValue(l.Code, out var formula) ? l with { Formula = formula } : l)] })],
    };

    public void Register(IModuleBuilder builder) => builder
        .Provide(AnnualReportSlots.Definitions, new Definitions(_options))
        .Provide(AnnualReportSlots.Format, new Formats(_options));

    private sealed class Definitions(ArModuleOptions options) : IChainedProvider<AnnualReportDefinitionRequest, IReadOnlyList<AnnualReportDefinition>>
    {
        public IReadOnlyList<AnnualReportDefinition> Provide(AnnualReportDefinitionRequest request, IReadOnlyList<AnnualReportDefinition> previous, IReadContext reads) =>
            options.Formulas is { } formulas ? [.. previous, WithFormulas(Definition2020(), formulas)]
            : options.OnlyVersion2027 ? [.. previous, Definition2027()]
            : options.WithOtherDefinition ? [.. previous, Definition2020(options.ResultMember), OtherDefinition()]
            : options.WithVersion2027
                ? [.. previous, Definition2020(options.ResultMember), Definition2027()]
                : [.. previous, Definition2020(options.ResultMember)];
    }

    private sealed class Formats(ArModuleOptions options) : IChainedProvider<AnnualReportFormatRequest, IAnnualReportFormat?>
    {
        public IAnnualReportFormat? Provide(AnnualReportFormatRequest request, IAnnualReportFormat? previous, IReadContext reads) =>
            request.Code == FormatCode ? new TestXbrlFormat(options) : previous;
    }
}

/// <summary>
/// The test format <c>t-xbrl</c>: schema reference <c>http://example.test/t-2020.xsd</c>, namespace <c>t</c>, entity scheme
/// <c>http://example.test/id</c>, the registration number as identifier, file <c>t-{registration}-{yyyy}.xbrl</c>,
/// <c>application/xml</c>. Refuses <c>t.registration-required</c> without a registration number (AR34) and
/// <c>t.format-refused</c> when told to (AR35). It never writes the company name (AR58).
/// </summary>
public sealed class TestXbrlFormat(ArModuleOptions options) : IAnnualReportFormat
{
    public const string RegistrationRequired = "t.registration-required";

    public const string Refused = "t.format-refused";

    public string Code => TestAnnualReportModule.FormatCode;

    public AnnualReportFormatResult Write(AnnualReportFormatInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new List<TypedError>();
        if (input.Filer.RegistrationNumber is null)
        {
            errors.Add(new TypedError(
                RegistrationRequired,
                "The test format needs the company's registration number.",
                field: "registrationNumber",
                rule: "registration-required",
                suggestion: new SuggestedCommand("company.set-details", "Enter the registration number.")));
        }

        if (options.RefuseFormat)
        {
            errors.Add(new TypedError(Refused, "The test format refused.", rule: "format-refused"));
        }

        if (errors.Count > 0)
        {
            return new AnnualReportFormatResult(null, errors);
        }

        var registration = input.Filer.RegistrationNumber!;
        var instance = new XbrlInstance(
            TestAnnualReportModule.SchemaRef,
            [new XbrlNamespace("t", TestAnnualReportModule.Namespace), .. options.ExtraNamespace is { } extra ? new[] { extra } : []],
            TestAnnualReportModule.EntityScheme,
            registration,
            new XbrlPeriod(input.FiscalYear.Start, input.FiscalYear.End),
            input.PriorYear is { } prior ? new XbrlPeriod(prior.Start, prior.End) : null,
            AnnualReportXbrl.Facts(input));
        var content = new UTF8Encoding(false).GetString(XbrlInstanceWriter.Write(instance));
        return new AnnualReportFormatResult(
            AnnualReportFile.Of($"t-{registration}-{input.FiscalYear.Start.Year:D4}.xbrl", options.MediaType, content),
            []);
    }
}

/// <summary>
/// AR26's outside rule: provider <c>t.by-name</c> on <c>reporting.annual-report-line</c> maps every account whose name
/// contains "Bank" to CASH and otherwise passes <c>previous</c> on; with <paramref name="mapRevenueToCash"/> (AR27) it
/// also maps 3000 to CASH, which the slot's check refuses.
/// </summary>
public sealed class TestLineRuleModule(bool mapRevenueToCash = false) : IModule
{
    public const string Provider = "t.by-name";

    public string Name => "test-line-rule";

    public void Register(IModuleBuilder builder) => builder.Rule(
        AnnualReportSlots.Line,
        new RuleProviderDefinition(
            Provider,
            TestAnnualReportModule.Labels("By account name", "Konto nime järgi"),
            TestAnnualReportModule.Labels("Bank accounts to cash.", "Pangakontod rahasse.")),
        new ByName(mapRevenueToCash));

    private sealed class ByName(bool mapRevenueToCash) : IChainedProvider<AnnualReportLineRequest, AnnualReportLineResult>
    {
        public AnnualReportLineResult Provide(AnnualReportLineRequest request, AnnualReportLineResult previous, IReadContext reads)
        {
            if (mapRevenueToCash && request.Account == "3000")
            {
                return new AnnualReportLineResult("CASH", AnnualReportLineSource.Rule);
            }

            return request.AccountName.Contains("Bank", StringComparison.Ordinal)
                ? new AnnualReportLineResult("CASH", AnnualReportLineSource.Rule)
                : previous;
        }
    }
}
