using System.Globalization;
using System.Text;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Reporting;

namespace NewDay.Localization.EE;

/// <summary>
/// The Estonian annual report <c>EE-ANNUAL</c> of a private limited company (docs/specs/annual-report.md section 6, #89):
/// the balance sheet and the income statement (scheme 1) with the et-gaap taxonomy's elements, and the default mapping of
/// the pack's chart of accounts. The Estonian labels are those of the Accounting Act's annexes 1 and 2, the English ones our
/// own (E2). Offered through <see cref="AnnualReportSlots.Definitions"/> to a company whose country is EE.
/// </summary>
public static class EstonianAnnualReport
{
    /// <summary>The definition's code; the taxonomy years are its versions.</summary>
    public const string Code = "EE-ANNUAL";

    /// <summary>The prefix the file declares for the taxonomy's namespace, and every element's.</summary>
    internal const string Prefix = "et-gaap";

    /// <summary>The namespace of the 2026 taxonomy (E1).</summary>
    internal const string Namespace = "http://xbrl.eesti.ee/taxonomy/et-gaap_2026-01-01/";

    /// <summary>The schema reference: where the taxonomy's elements are served (E1).</summary>
    internal const string SchemaRef = Namespace + "et-gaap-cor_2026-01-01.xsd";

    /// <summary>The first day a fiscal year of the 2026 taxonomy may start (regulation no. 99 section 6(4), E8).</summary>
    internal static readonly DateOnly FirstPeriodStart = new(2025, 1, 1);

    /// <summary>Version 2026-01-01: the taxonomy et-gaap 2026.</summary>
    public static AnnualReportDefinition Version2026 { get; } = new(
        Code,
        Labels("Annual report (private limited company)", "Majandusaasta aruanne (osaühing)"),
        new DateOnly(2026, 1, 1),
        "et-gaap 2026-01-01",
        EstonianAnnualReportFormat.FormatCode,
        [
            new("BS", Labels("Balance sheet", "Bilanss"), StatementKind.BalanceAtEnd, BalanceSheet()),
            new("IS", Labels("Income statement", "Kasumiaruanne"), StatementKind.ChangeOverYear, IncomeStatement()),
        ],
        [
            // The taxonomy has no relation for either: only these checks find such an error (E4).
            new("balance-sheet-balances", "ASSETS", "LIAB_EQUITY"),
            new("result-matches", "YEAR_RESULT", "PROFIT"),
        ],
        DefaultMapping());

    private static AnnualReportLine[] BalanceSheet() =>
    [
        Asset("CASH", "CashAndCashEquivalents", "Cash", "Raha"),
        Asset("ST_INVESTMENTS", "ShortTermFinancialInvestments", "Financial investments (current)", "Finantsinvesteeringud (lühiajalised)"),
        Asset("ST_RECEIVABLES", "ShortTermReceivablesAndPrepayments", "Receivables and prepayments (current)", "Nõuded ja ettemaksed (lühiajalised)"),
        Asset("INVENTORIES", "Inventories", "Inventories", "Varud"),
        Asset("ST_BIOLOGICAL", "ShortTermBiologicalAssets", "Biological assets (current)", "Bioloogilised varad (lühiajalised)"),
        Total("CURRENT_ASSETS", "CurrentAssets", "Total current assets", "Kokku käibevarad",
            "CASH + ST_INVESTMENTS + ST_RECEIVABLES + INVENTORIES + ST_BIOLOGICAL"),
        Asset("SUBS_AND_ASSOCIATES", "InvestmentsInSubsidiariesAndAssociates", "Investments in subsidiaries and associates", "Investeeringud tütar- ja sidusettevõtjatesse"),
        Asset("LT_INVESTMENTS", "LongTermFinancialInvestments", "Financial investments (non-current)", "Finantsinvesteeringud (pikaajalised)"),
        Asset("LT_RECEIVABLES", "LongTermReceivablesAndPrepayments", "Receivables and prepayments (non-current)", "Nõuded ja ettemaksed (pikaajalised)"),
        Asset("INVESTMENT_PROPERTY", "InvestmentProperty", "Investment property", "Kinnisvarainvesteeringud"),
        Asset("PPE", "PropertyPlantAndEquipment", "Property, plant and equipment", "Materiaalsed põhivarad"),
        Asset("LT_BIOLOGICAL", "LongTermBiologicalAssets", "Biological assets (non-current)", "Bioloogilised varad (pikaajalised)"),
        Asset("INTANGIBLES", "IntangibleAssets", "Intangible assets", "Immateriaalsed põhivarad"),
        Total("NONCURRENT_ASSETS", "NonCurrentAssets", "Total non-current assets", "Kokku põhivarad",
            "SUBS_AND_ASSOCIATES + LT_INVESTMENTS + LT_RECEIVABLES + INVESTMENT_PROPERTY + PPE + LT_BIOLOGICAL + INTANGIBLES"),
        Total("ASSETS", "Assets", "Total assets", "Kokku varad", "CURRENT_ASSETS + NONCURRENT_ASSETS", required: true),
        Credit("ST_LOANS", "ShortTermLoanLiabilities", "Borrowings (current)", "Laenukohustised (lühiajalised)"),
        Credit("ST_PAYABLES", "ShortTermPayablesAndPrepayments", "Payables and advances received (current)", "Võlad ja ettemaksed (lühiajalised)"),
        Credit("ST_PROVISIONS", "ShortTermProvisions", "Provisions (current)", "Eraldised (lühiajalised)"),
        Credit("ST_GRANTS", "ShortTermGovernmentGrants", "Government grants (current)", "Sihtfinantseerimine (lühiajaline)"),
        Total("CURRENT_LIABILITIES", "CurrentLiabilities", "Total current liabilities", "Kokku lühiajalised kohustised",
            "ST_LOANS + ST_PAYABLES + ST_PROVISIONS + ST_GRANTS"),
        Credit("LT_LOANS", "LongTermLoanLiabilities", "Borrowings (non-current)", "Laenukohustised (pikaajalised)"),
        Credit("LT_PAYABLES", "LongTermPayablesAndPrepayments", "Payables and advances received (non-current)", "Võlad ja ettemaksed (pikaajalised)"),
        Credit("LT_PROVISIONS", "LongTermProvisions", "Provisions (non-current)", "Eraldised (pikaajalised)"),
        Credit("LT_GRANTS", "LongTermGovernmentGrants", "Government grants (non-current)", "Sihtfinantseerimine (pikaajaline)"),
        Total("LT_LIABILITIES", "NonCurrentLiabilities", "Total non-current liabilities", "Kokku pikaajalised kohustised",
            "LT_LOANS + LT_PAYABLES + LT_PROVISIONS + LT_GRANTS"),
        Total("LIABILITIES", "Liabilities", "Total liabilities", "Kokku kohustised", "CURRENT_LIABILITIES + LT_LIABILITIES"),
        Credit("ISSUED_CAPITAL", "IssuedCapital", "Share capital at nominal value", "Osakapital nimiväärtuses"),
        Credit("UNREGISTERED_CAPITAL", "UnregisteredEquity", "Share capital not yet registered", "Registreerimata osakapital"),

        // Unpaid capital and own shares reduce equity: with the credit sign their debit balances are negative (E3).
        Credit("UNPAID_CAPITAL", "UnpaidCapital", "Unpaid share capital", "Sissemaksmata osakapital"),
        Credit("SHARE_PREMIUM", "SharePremium", "Share premium", "Ülekurss"),
        Credit("TREASURY_SHARES", "TreasuryShares", "Own shares", "Oma osad"),
        Credit("STATUTORY_RESERVE", "StatutoryReserveCapital", "Statutory reserve", "Kohustuslik reservkapital"),
        Credit("OTHER_RESERVES", "OtherReserves", "Other reserves", "Muud reservid"),
        Credit("OTHER_EQUITY", "OtherEquity", "Other equity", "Muu omakapital"),
        Credit("RETAINED", "RetainedEarningsLoss", "Retained earnings (loss)", "Eelmiste perioodide jaotamata kasum (kahjum)"),
        new("YEAR_RESULT", Labels("Profit (loss) for the year", "Aruandeaasta kasum (kahjum)"), Element("AnnualPeriodProfitLoss"), AnnualReportLineKind.YearResult, AnnualReportSign.Credit),
        Total("EQUITY", "Equity", "Total equity", "Kokku omakapital",
            "ISSUED_CAPITAL + UNREGISTERED_CAPITAL + UNPAID_CAPITAL + SHARE_PREMIUM + TREASURY_SHARES + STATUTORY_RESERVE + OTHER_RESERVES + OTHER_EQUITY + RETAINED + YEAR_RESULT"),
        Total("LIAB_EQUITY", "LiabilitiesAndEquity", "Total liabilities and equity", "Kokku kohustised ja omakapital", "LIABILITIES + EQUITY", required: true),
    ];

    /// <summary>The income statement; every line has the credit sign, so costs are negative and each total is a plain sum (E3).</summary>
    private static AnnualReportLine[] IncomeStatement() =>
    [
        Credit("REVENUE", "Revenue", "Revenue", "Müügitulu"),
        Credit("OTHER_INCOME", "OtherIncome", "Other income", "Muud äritulud"),
        Credit("AGRI_STOCK_CHANGE", "ChangesInInventoriesOfAgriculturalProduction", "Change in inventories of agricultural produce", "Põllumajandusliku toodangu varude jääkide muutus"),
        Credit("BIOLOGICAL_RESULT", "ProfitLossFromBiologicalAssets", "Gains (losses) on biological assets", "Kasum (kahjum) bioloogilistelt varadelt"),
        Credit("INVENTORY_CHANGE", "ChangesInInventoriesOfFinishedGoodsAndWorkInProgress", "Change in inventories of finished goods and work in progress", "Valmis- ja lõpetamata toodangu varude jääkide muutus"),
        Credit("CAPITALISED_WORK", "WorkPerformedByEntityAndCapitalised", "Own work capitalised", "Kapitaliseeritud väljaminekud oma tarbeks põhivarade valmistamisel"),
        Credit("MATERIALS", "RawMaterialsAndConsumablesUsed", "Goods, raw materials and services", "Kaubad, toore, materjal ja teenused"),
        Credit("OTHER_OPEX", "OtherOperatingExpense", "Miscellaneous operating expenses", "Mitmesugused tegevuskulud"),
        Credit("STAFF", "EmployeeExpense", "Staff costs", "Tööjõukulud"),
        Credit("DEPRECIATION", "DepreciationAndImpairmentLossReversal", "Depreciation and impairment of non-current assets", "Põhivarade kulum ja väärtuse langus"),
        Credit("CURRENT_IMPAIRMENT", "SignificantImpairmentOfCurrentAssets", "Significant write-downs of current assets", "Olulised käibevara allahindlused"),
        Credit("OTHER_EXPENSES", "OtherExpense", "Other expenses", "Muud ärikulud"),
        Total("OPERATING_PROFIT", "TotalProfitLoss", "Operating profit (loss)", "Kokku ärikasum (-kahjum)",
            "REVENUE + OTHER_INCOME + AGRI_STOCK_CHANGE + BIOLOGICAL_RESULT + INVENTORY_CHANGE + CAPITALISED_WORK + MATERIALS + OTHER_OPEX + STAFF + DEPRECIATION + CURRENT_IMPAIRMENT + OTHER_EXPENSES"),
        Credit("SUBSIDIARIES_RESULT", "ProfitLossFromSubsidiaries", "Profit (loss) from subsidiaries", "Kasum (kahjum) tütarettevõtjatelt"),
        Credit("ASSOCIATES_RESULT", "ProfitLossFromAssociates", "Profit (loss) from associates", "Kasum (kahjum) sidusettevõtjatelt"),
        Credit("INVESTMENTS_RESULT", "GainLossFromFinancialInvestments", "Gains (losses) on financial investments", "Kasum (kahjum) finantsinvesteeringutelt"),
        Credit("INTEREST_INCOME", "InterestIncome", "Interest income", "Intressitulud"),
        Credit("INTEREST_EXPENSE", "InterestExpenses", "Interest expense", "Intressikulud"),
        Credit("OTHER_FINANCE", "OtherFinancialIncomeAndExpense", "Other finance income and costs", "Muud finantstulud ja -kulud"),
        Total("PROFIT_BEFORE_TAX", "TotalProfitLossBeforeTax", "Profit (loss) before tax", "Kasum (kahjum) enne tulumaksustamist",
            "OPERATING_PROFIT + SUBSIDIARIES_RESULT + ASSOCIATES_RESULT + INVESTMENTS_RESULT + INTEREST_INCOME + INTEREST_EXPENSE + OTHER_FINANCE"),
        Credit("INCOME_TAX", "IncomeTaxExpense", "Income tax", "Tulumaks"),
        Total("PROFIT", "TotalAnnualPeriodProfitLoss", "Profit (loss) for the year", "Aruandeaasta kasum (kahjum)", "PROFIT_BEFORE_TAX + INCOME_TAX", required: true),
    ];

    /// <summary>The first row that picks an account wins.</summary>
    private static AnnualReportDefaultMapping[] DefaultMapping() =>
    [
        // Exchange differences on customer and vendor items are operating items (E12): before OTHER_FINANCE, whose ranges
        // contain these four accounts.
        new("3510, 3520", "OTHER_INCOME"),
        new("4510, 4520", "OTHER_EXPENSES"),

        new("1000..1099", "CASH"),
        new("1200..1499", "ST_RECEIVABLES"),
        new("1500..1599", "INVENTORIES"),
        new("1600..1649", "LT_INVESTMENTS"),
        new("1650..1699", "LT_RECEIVABLES"),
        new("1700..1799", "PPE"),
        new("1800..1899", "INTANGIBLES"),
        new("2000..2099", "ST_LOANS"),
        new("2100..2499", "ST_PAYABLES"),
        new("2500..2599", "LT_LOANS"),
        new("2600..2699", "LT_PAYABLES"),
        new("2700..2799", "LT_PROVISIONS"),
        new("2800..2849", "ISSUED_CAPITAL"),
        new("2850..2899", "STATUTORY_RESERVE"),

        // With 2990: before the year's own close it holds the results of earlier years (decision 7).
        new("2900..2999", "RETAINED"),
        new("3000..3099", "REVENUE"),
        new("3100..3499", "OTHER_INCOME"),
        new("3500..3999, 4500..4599", "OTHER_FINANCE"),
        new("4000..4099", "MATERIALS"),
        new("4100..4199", "OTHER_OPEX"),
        new("4200..4299", "STAFF"),
        new("4300..4399", "DEPRECIATION"),
        new("4400", "INVENTORY_CHANGE"),
        new("4600..4799, 4900..4999", "OTHER_EXPENSES"),
        new("4800..4899", "INCOME_TAX"),
    ];

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static string Element(string name) => Prefix + ":" + name;

    private static AnnualReportLine Asset(string code, string element, string en, string et) =>
        new(code, Labels(en, et), Element(element), AnnualReportLineKind.Mapped);

    private static AnnualReportLine Credit(string code, string element, string en, string et) =>
        new(code, Labels(en, et), Element(element), AnnualReportLineKind.Mapped, AnnualReportSign.Credit);

    private static AnnualReportLine Total(string code, string element, string en, string et, string formula, bool required = false) =>
        new(code, Labels(en, et), Element(element), AnnualReportLineKind.Total, Formula: formula, Required: required);
}

/// <summary>
/// What the e-Business Register's portal expects of an uploaded annual report file (docs/specs/annual-report.md E6). Not
/// confirmed yet: the shipped module passes none, and no setting or command supplies them.
/// </summary>
/// <param name="EntityScheme">The scheme of the entity identifier in every context.</param>
/// <param name="MediaType">The file's media type.</param>
/// <param name="Extension">The file name's extension, without the dot.</param>
public sealed record EstonianAnnualReportPortalValues(string EntityScheme, string MediaType, string Extension);

/// <summary>
/// The format <c>ee-xbrl</c> (docs/specs/annual-report.md section 6): the computed report as an XBRL instance of the et-gaap
/// taxonomy, written with the core writer. Pure.
/// </summary>
/// <param name="portal">What the portal expects of the file; null while it is not confirmed, and then no file is written (EE12).</param>
public sealed class EstonianAnnualReportFormat(EstonianAnnualReportPortalValues? portal) : IAnnualReportFormat
{
    /// <summary>The format's code.</summary>
    public const string FormatCode = "ee-xbrl";

    /// <summary>What the portal expects of the file, or null while it is not confirmed.</summary>
    public EstonianAnnualReportPortalValues? Portal { get; } = portal;

    /// <inheritdoc />
    public string Code => FormatCode;

    /// <inheritdoc />
    public AnnualReportFormatResult Write(AnnualReportFormatInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = Check(input);
        if (Portal is null || errors.Count > 0)
        {
            return new AnnualReportFormatResult(null, errors);
        }

        var registryCode = input.Filer.RegistrationNumber!.Trim();
        var instance = new XbrlInstance(
            EstonianAnnualReport.SchemaRef,
            [new XbrlNamespace(EstonianAnnualReport.Prefix, EstonianAnnualReport.Namespace)],
            Portal.EntityScheme,
            registryCode,
            new XbrlPeriod(input.FiscalYear.Start, input.FiscalYear.End),
            input.PriorYear is { } prior ? new XbrlPeriod(prior.Start, prior.End) : null,
            AnnualReportXbrl.Facts(input));
        var content = new UTF8Encoding(false).GetString(XbrlInstanceWriter.Write(instance));

        // The year the fiscal year ends in, which names a report of a year that is not a calendar year.
        var name = string.Create(CultureInfo.InvariantCulture, $"aastaaruanne-{registryCode}-{input.FiscalYear.End.Year:D4}.{Portal.Extension}");
        return new AnnualReportFormatResult(AnnualReportFile.Of(name, Portal.MediaType, content), []);
    }

    /// <summary>Every reason not to write the file (spec section 6, "EE checks").</summary>
    private List<TypedError> Check(AnnualReportFormatInput input)
    {
        var errors = new List<TypedError>();
        if (string.IsNullOrWhiteSpace(input.Filer.RegistrationNumber))
        {
            errors.Add(new TypedError(
                EstonianAnnualReportErrors.RegistryCodeRequired,
                "The annual report file names the company by its registry code, and the company details have none.",
                "registrationNumber",
                "registry-code-required",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(SetCompanyDetails))!, "Set the registration number in the company details.")));
        }
        else if (!EstonianPartyNumbers.IsRegistryCode(input.Filer.RegistrationNumber))
        {
            errors.Add(new TypedError(
                EstonianAnnualReportErrors.RegistryCodeInvalid,
                "The annual report file names the company by its registry code, and the registration number in the company details is not 8 digits.",
                "registrationNumber",
                "registry-code-valid",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(SetCompanyDetails))!, "Correct the registration number in the company details.")));
        }

        // An empty or blank value counts as missing, so a half-confirmed set never reaches a file.
        var missing = new[]
        {
            ("entity-scheme", Portal?.EntityScheme),
            ("media-type", Portal?.MediaType),
            ("extension", Portal?.Extension),
        }.Where(v => string.IsNullOrWhiteSpace(v.Item2)).Select(v => v.Item1).ToArray();
        if (missing.Length > 0)
        {
            errors.Add(new TypedError(
                EstonianAnnualReportErrors.FormatUnconfirmed,
                "What the e-Business Register's portal expects of the file is not confirmed yet, so no file is written.",
                "definition",
                "format-confirmed",
                args: ErrorArgs.Of(("missing", string.Join(", ", missing)))));
        }

        if (input.FiscalYear.Start < EstonianAnnualReport.FirstPeriodStart)
        {
            var (start, first) = (ErrorArgs.Date(input.FiscalYear.Start), ErrorArgs.Date(EstonianAnnualReport.FirstPeriodStart));
            errors.Add(new TypedError(
                EstonianAnnualReportErrors.YearBeforeTaxonomy,
                $"The fiscal year starts on {start}; the 2026 taxonomy applies to years that start on {first} or later.",
                "fiscalYearStart",
                "taxonomy-period",
                args: ErrorArgs.Of(("start", start), ("first", first))));
        }

        return errors;
    }
}

/// <summary>Error codes of the Estonian annual report file (docs/specs/annual-report.md section 6, "EE checks").</summary>
public static class EstonianAnnualReportErrors
{
    /// <summary>The company has no registration number (field <c>registrationNumber</c>, rule <c>registry-code-required</c>).</summary>
    [Text("en", "The company needs a registry code for the annual report file.")]
    [Text("et", "Majandusaasta aruande faili jaoks peab ettevõttel olema registrikood.")]
    [NextStep("en", "Set the registration number in the company details.")]
    [NextStep("et", "Lisa registrikood ettevõtte andmetesse.")]
    public const string RegistryCodeRequired = "localization.ee.annual-report-registry-code-required";

    /// <summary>The company's registration number is not 8 digits (field <c>registrationNumber</c>, rule <c>registry-code-valid</c>).</summary>
    [Text("en", "The company's registration number is not an Estonian registry code of 8 digits.")]
    [Text("et", "Ettevõtte registrikood ei ole 8-kohaline Eesti registrikood.")]
    [NextStep("en", "Correct the registration number in the company details.")]
    [NextStep("et", "Paranda registrikood ettevõtte andmetes.")]
    public const string RegistryCodeInvalid = "localization.ee.annual-report-registry-code-invalid";

    /// <summary>
    /// The values the portal expects of the file are not confirmed (E6): field <c>definition</c>, rule
    /// <c>format-confirmed</c>, args <c>missing</c>: those of <c>entity-scheme</c>, <c>media-type</c> and
    /// <c>extension</c> that are absent or blank.
    /// </summary>
    [Text("en", "New Day cannot write the annual report file yet: what the e-Business Register's portal expects of it is not confirmed.")]
    [Text("et", "New Day ei saa veel majandusaasta aruande faili koostada: e-äriregistri portaali nõuded failile on kinnitamata.")]
    [NextStep("en", "Enter the figures shown here by hand in the portal's forms.")]
    [NextStep("et", "Sisesta siin näidatud arvud käsitsi portaali vormidele.")]
    public const string FormatUnconfirmed = "localization.ee.annual-report-format-unconfirmed";

    /// <summary>
    /// The fiscal year starts before the first day the taxonomy applies to (E8): field <c>fiscalYearStart</c>, rule
    /// <c>taxonomy-period</c>, args <c>start</c>, <c>first</c>.
    /// </summary>
    [Text("en", "The file can be written for fiscal years that start on {first:date} or later; this one starts on {start:date}.")]
    [Text("et", "Faili saab koostada majandusaasta kohta, mis algab {first:date} või hiljem; see algab {start:date}.")]
    [NextStep("en", "File this year's annual report in the e-Business Register's portal.")]
    [NextStep("et", "Esita selle aasta aruanne e-äriregistri portaalis.")]
    public const string YearBeforeTaxonomy = "localization.ee.annual-report-year-before-taxonomy";
}

/// <summary>The Estonian providers of the annual report slots: the definition for a company in Estonia, and its format.</summary>
internal static class EstonianAnnualReportProviders
{
    /// <summary>The format as shipped: without the portal's values, which are not known (E6), so it refuses every file (EE12).</summary>
    private static readonly EstonianAnnualReportFormat Format = new(portal: null);

    public static void Register(IModuleBuilder builder) => builder
        .Provide(AnnualReportSlots.Definitions, new Definitions())
        .Provide(AnnualReportSlots.Format, new Formats());

    /// <summary>Offers the definition by the company's country, as KMD, whether or not the pack is applied.</summary>
    private sealed class Definitions : IChainedProvider<AnnualReportDefinitionRequest, IReadOnlyList<AnnualReportDefinition>>
    {
        public IReadOnlyList<AnnualReportDefinition> Provide(AnnualReportDefinitionRequest request, IReadOnlyList<AnnualReportDefinition> previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(previous);
            return string.Equals(request.Country, EstonianLocalizationModule.PackCode, StringComparison.OrdinalIgnoreCase)
                ? [.. previous, EstonianAnnualReport.Version2026]
                : previous;
        }
    }

    private sealed class Formats : IChainedProvider<AnnualReportFormatRequest, IAnnualReportFormat?>
    {
        public IAnnualReportFormat? Provide(AnnualReportFormatRequest request, IAnnualReportFormat? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.Code == EstonianAnnualReportFormat.FormatCode ? Format : previous;
        }
    }
}
