using NewDay.Modules.Reporting;

namespace NewDay.Localization.EE.Tests.AnnualReports;

/// <summary>A row of the table of docs/specs/annual-report.md section 6.</summary>
/// <param name="Statement"><c>BS</c> or <c>IS</c>.</param>
/// <param name="Code">The line's code.</param>
/// <param name="Kind">Mapped, total or year result.</param>
/// <param name="Sign">The sign of a mapped or year result line; null for a total (the table gives none).</param>
/// <param name="Required">True when the line is written to the file even when zero.</param>
/// <param name="Element">The local name in the namespace <c>et-gaap</c>.</param>
/// <param name="Et">The Estonian label.</param>
/// <param name="En">The English label.</param>
/// <param name="Operands">A total's operands, each added once.</param>
/// <param name="Selectors">A mapped line's default account selectors.</param>
public sealed record EeRow(
    string Statement,
    string Code,
    AnnualReportLineKind Kind,
    AnnualReportSign? Sign,
    bool Required,
    string Element,
    string Et,
    string En,
    IReadOnlyList<string> Operands,
    IReadOnlyList<string> Selectors);

/// <summary>
/// The 60 rows of the et-gaap 2026 statements as the approved spec gives them (docs/specs/annual-report.md section 6; the
/// "sum of the above" cells written out). Written out from the spec: the tests' own expectation, never read from the product.
/// </summary>
public static class EeAnnualReportTable
{
    // Statement | line | kind | sign | required | element | Estonian label | English label | operands or default mapping
    private const string Text = """
        BS | CASH | Mapped | Debit | - | CashAndCashEquivalents | Raha | Cash | 1000..1099
        BS | ST_INVESTMENTS | Mapped | Debit | - | ShortTermFinancialInvestments | Finantsinvesteeringud (lühiajalised) | Financial investments (current) | -
        BS | ST_RECEIVABLES | Mapped | Debit | - | ShortTermReceivablesAndPrepayments | Nõuded ja ettemaksed (lühiajalised) | Receivables and prepayments (current) | 1200..1499
        BS | INVENTORIES | Mapped | Debit | - | Inventories | Varud | Inventories | 1500..1599
        BS | ST_BIOLOGICAL | Mapped | Debit | - | ShortTermBiologicalAssets | Bioloogilised varad (lühiajalised) | Biological assets (current) | -
        BS | CURRENT_ASSETS | Total | - | - | CurrentAssets | Kokku käibevarad | Total current assets | CASH + ST_INVESTMENTS + ST_RECEIVABLES + INVENTORIES + ST_BIOLOGICAL
        BS | SUBS_AND_ASSOCIATES | Mapped | Debit | - | InvestmentsInSubsidiariesAndAssociates | Investeeringud tütar- ja sidusettevõtjatesse | Investments in subsidiaries and associates | -
        BS | LT_INVESTMENTS | Mapped | Debit | - | LongTermFinancialInvestments | Finantsinvesteeringud (pikaajalised) | Financial investments (non-current) | 1600..1649
        BS | LT_RECEIVABLES | Mapped | Debit | - | LongTermReceivablesAndPrepayments | Nõuded ja ettemaksed (pikaajalised) | Receivables and prepayments (non-current) | 1650..1699
        BS | INVESTMENT_PROPERTY | Mapped | Debit | - | InvestmentProperty | Kinnisvarainvesteeringud | Investment property | -
        BS | PPE | Mapped | Debit | - | PropertyPlantAndEquipment | Materiaalsed põhivarad | Property, plant and equipment | 1700..1799
        BS | LT_BIOLOGICAL | Mapped | Debit | - | LongTermBiologicalAssets | Bioloogilised varad (pikaajalised) | Biological assets (non-current) | -
        BS | INTANGIBLES | Mapped | Debit | - | IntangibleAssets | Immateriaalsed põhivarad | Intangible assets | 1800..1899
        BS | NONCURRENT_ASSETS | Total | - | - | NonCurrentAssets | Kokku põhivarad | Total non-current assets | SUBS_AND_ASSOCIATES + LT_INVESTMENTS + LT_RECEIVABLES + INVESTMENT_PROPERTY + PPE + LT_BIOLOGICAL + INTANGIBLES
        BS | ASSETS | Total | - | required | Assets | Kokku varad | Total assets | CURRENT_ASSETS + NONCURRENT_ASSETS
        BS | ST_LOANS | Mapped | Credit | - | ShortTermLoanLiabilities | Laenukohustised (lühiajalised) | Borrowings (current) | 2000..2099
        BS | ST_PAYABLES | Mapped | Credit | - | ShortTermPayablesAndPrepayments | Võlad ja ettemaksed (lühiajalised) | Payables and advances received (current) | 2100..2499
        BS | ST_PROVISIONS | Mapped | Credit | - | ShortTermProvisions | Eraldised (lühiajalised) | Provisions (current) | -
        BS | ST_GRANTS | Mapped | Credit | - | ShortTermGovernmentGrants | Sihtfinantseerimine (lühiajaline) | Government grants (current) | -
        BS | CURRENT_LIABILITIES | Total | - | - | CurrentLiabilities | Kokku lühiajalised kohustised | Total current liabilities | ST_LOANS + ST_PAYABLES + ST_PROVISIONS + ST_GRANTS
        BS | LT_LOANS | Mapped | Credit | - | LongTermLoanLiabilities | Laenukohustised (pikaajalised) | Borrowings (non-current) | 2500..2599
        BS | LT_PAYABLES | Mapped | Credit | - | LongTermPayablesAndPrepayments | Võlad ja ettemaksed (pikaajalised) | Payables and advances received (non-current) | 2600..2699
        BS | LT_PROVISIONS | Mapped | Credit | - | LongTermProvisions | Eraldised (pikaajalised) | Provisions (non-current) | 2700..2799
        BS | LT_GRANTS | Mapped | Credit | - | LongTermGovernmentGrants | Sihtfinantseerimine (pikaajaline) | Government grants (non-current) | -
        BS | LT_LIABILITIES | Total | - | - | NonCurrentLiabilities | Kokku pikaajalised kohustised | Total non-current liabilities | LT_LOANS + LT_PAYABLES + LT_PROVISIONS + LT_GRANTS
        BS | LIABILITIES | Total | - | - | Liabilities | Kokku kohustised | Total liabilities | CURRENT_LIABILITIES + LT_LIABILITIES
        BS | ISSUED_CAPITAL | Mapped | Credit | - | IssuedCapital | Osakapital nimiväärtuses | Share capital at nominal value | 2800..2849
        BS | UNREGISTERED_CAPITAL | Mapped | Credit | - | UnregisteredEquity | Registreerimata osakapital | Share capital not yet registered | -
        BS | UNPAID_CAPITAL | Mapped | Credit | - | UnpaidCapital | Sissemaksmata osakapital | Unpaid share capital | -
        BS | SHARE_PREMIUM | Mapped | Credit | - | SharePremium | Ülekurss | Share premium | -
        BS | TREASURY_SHARES | Mapped | Credit | - | TreasuryShares | Oma osad | Own shares | -
        BS | STATUTORY_RESERVE | Mapped | Credit | - | StatutoryReserveCapital | Kohustuslik reservkapital | Statutory reserve | 2850..2899
        BS | OTHER_RESERVES | Mapped | Credit | - | OtherReserves | Muud reservid | Other reserves | -
        BS | OTHER_EQUITY | Mapped | Credit | - | OtherEquity | Muu omakapital | Other equity | -
        BS | RETAINED | Mapped | Credit | - | RetainedEarningsLoss | Eelmiste perioodide jaotamata kasum (kahjum) | Retained earnings (loss) | 2900..2999
        BS | YEAR_RESULT | YearResult | Credit | - | AnnualPeriodProfitLoss | Aruandeaasta kasum (kahjum) | Profit (loss) for the year | -
        BS | EQUITY | Total | - | - | Equity | Kokku omakapital | Total equity | ISSUED_CAPITAL + UNREGISTERED_CAPITAL + UNPAID_CAPITAL + SHARE_PREMIUM + TREASURY_SHARES + STATUTORY_RESERVE + OTHER_RESERVES + OTHER_EQUITY + RETAINED + YEAR_RESULT
        BS | LIAB_EQUITY | Total | - | required | LiabilitiesAndEquity | Kokku kohustised ja omakapital | Total liabilities and equity | LIABILITIES + EQUITY
        IS | REVENUE | Mapped | Credit | - | Revenue | Müügitulu | Revenue | 3000..3099
        IS | OTHER_INCOME | Mapped | Credit | - | OtherIncome | Muud äritulud | Other income | 3510, 3520, 3100..3499
        IS | AGRI_STOCK_CHANGE | Mapped | Credit | - | ChangesInInventoriesOfAgriculturalProduction | Põllumajandusliku toodangu varude jääkide muutus | Change in inventories of agricultural produce | -
        IS | BIOLOGICAL_RESULT | Mapped | Credit | - | ProfitLossFromBiologicalAssets | Kasum (kahjum) bioloogilistelt varadelt | Gains (losses) on biological assets | -
        IS | INVENTORY_CHANGE | Mapped | Credit | - | ChangesInInventoriesOfFinishedGoodsAndWorkInProgress | Valmis- ja lõpetamata toodangu varude jääkide muutus | Change in inventories of finished goods and work in progress | 4400
        IS | CAPITALISED_WORK | Mapped | Credit | - | WorkPerformedByEntityAndCapitalised | Kapitaliseeritud väljaminekud oma tarbeks põhivarade valmistamisel | Own work capitalised | -
        IS | MATERIALS | Mapped | Credit | - | RawMaterialsAndConsumablesUsed | Kaubad, toore, materjal ja teenused | Goods, raw materials and services | 4000..4099
        IS | OTHER_OPEX | Mapped | Credit | - | OtherOperatingExpense | Mitmesugused tegevuskulud | Miscellaneous operating expenses | 4100..4199
        IS | STAFF | Mapped | Credit | - | EmployeeExpense | Tööjõukulud | Staff costs | 4200..4299
        IS | DEPRECIATION | Mapped | Credit | - | DepreciationAndImpairmentLossReversal | Põhivarade kulum ja väärtuse langus | Depreciation and impairment of non-current assets | 4300..4399
        IS | CURRENT_IMPAIRMENT | Mapped | Credit | - | SignificantImpairmentOfCurrentAssets | Olulised käibevara allahindlused | Significant write-downs of current assets | -
        IS | OTHER_EXPENSES | Mapped | Credit | - | OtherExpense | Muud ärikulud | Other expenses | 4510, 4520, 4600..4799, 4900..4999
        IS | OPERATING_PROFIT | Total | - | - | TotalProfitLoss | Kokku ärikasum (-kahjum) | Operating profit (loss) | REVENUE + OTHER_INCOME + AGRI_STOCK_CHANGE + BIOLOGICAL_RESULT + INVENTORY_CHANGE + CAPITALISED_WORK + MATERIALS + OTHER_OPEX + STAFF + DEPRECIATION + CURRENT_IMPAIRMENT + OTHER_EXPENSES
        IS | SUBSIDIARIES_RESULT | Mapped | Credit | - | ProfitLossFromSubsidiaries | Kasum (kahjum) tütarettevõtjatelt | Profit (loss) from subsidiaries | -
        IS | ASSOCIATES_RESULT | Mapped | Credit | - | ProfitLossFromAssociates | Kasum (kahjum) sidusettevõtjatelt | Profit (loss) from associates | -
        IS | INVESTMENTS_RESULT | Mapped | Credit | - | GainLossFromFinancialInvestments | Kasum (kahjum) finantsinvesteeringutelt | Gains (losses) on financial investments | -
        IS | INTEREST_INCOME | Mapped | Credit | - | InterestIncome | Intressitulud | Interest income | -
        IS | INTEREST_EXPENSE | Mapped | Credit | - | InterestExpenses | Intressikulud | Interest expense | -
        IS | OTHER_FINANCE | Mapped | Credit | - | OtherFinancialIncomeAndExpense | Muud finantstulud ja -kulud | Other finance income and costs | 3500..3999, 4500..4599
        IS | PROFIT_BEFORE_TAX | Total | - | - | TotalProfitLossBeforeTax | Kasum (kahjum) enne tulumaksustamist | Profit (loss) before tax | OPERATING_PROFIT + SUBSIDIARIES_RESULT + ASSOCIATES_RESULT + INVESTMENTS_RESULT + INTEREST_INCOME + INTEREST_EXPENSE + OTHER_FINANCE
        IS | INCOME_TAX | Mapped | Credit | - | IncomeTaxExpense | Tulumaks | Income tax | 4800..4899
        IS | PROFIT | Total | - | required | TotalAnnualPeriodProfitLoss | Aruandeaasta kasum (kahjum) | Profit (loss) for the year | PROFIT_BEFORE_TAX + INCOME_TAX
        """;

    /// <summary>The rows, in the table's order.</summary>
    public static IReadOnlyList<EeRow> Rows { get; } = [.. Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Parse)];

    /// <summary>The lines accounts feed by mapping (without the year's result).</summary>
    public static IReadOnlyList<EeRow> Mapped { get; } = [.. Rows.Where(r => r.Kind == AnnualReportLineKind.Mapped)];

    /// <summary>The row of a line.</summary>
    public static EeRow Row(string code) => Rows.Single(r => r.Code == code);

    /// <summary>
    /// Every line's amount from the amounts of the mapped lines (zero when left out): the year's result is the sum of the
    /// income statement's mapped lines, and a total is the sum of its operands.
    /// </summary>
    public static IReadOnlyDictionary<string, decimal> Amounts(IReadOnlyDictionary<string, decimal> mapped)
    {
        Assert.All(mapped.Keys, code => Assert.Equal(AnnualReportLineKind.Mapped, Row(code).Kind));
        var result = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var row in Rows)
        {
            result[row.Code] = row.Kind switch
            {
                AnnualReportLineKind.Mapped => mapped.GetValueOrDefault(row.Code),
                AnnualReportLineKind.YearResult => Mapped.Where(r => r.Statement == "IS").Sum(r => mapped.GetValueOrDefault(r.Code)),
                _ => row.Operands.Sum(o => result[o]),
            };
        }

        return result;
    }

    /// <summary>
    /// The file's amounts by the rule of E17, from a column's exact amounts of every line: the two balance sheet totals to
    /// the nearest euro, then from the top down each total's euros shared out over its operands; the income statement starts
    /// from the year's result. The tests' own calculation, written from the spec.
    /// </summary>
    public static IReadOnlyDictionary<string, decimal> WholeEuros(IReadOnlyDictionary<string, decimal> exact)
    {
        var whole = new Dictionary<string, decimal>(StringComparer.Ordinal);
        Share("ASSETS", Math.Round(exact["ASSETS"], 0, MidpointRounding.AwayFromZero));
        Share("LIAB_EQUITY", Math.Round(exact["LIAB_EQUITY"], 0, MidpointRounding.AwayFromZero));
        Share("PROFIT", whole["YEAR_RESULT"]);
        Assert.Equal(Rows.Count, whole.Count);
        return whole;

        void Share(string line, decimal euros)
        {
            whole.Add(line, euros);
            var operands = Row(line).Operands;
            var missing = euros - operands.Sum(o => Math.Floor(exact[o]));
            // OrderByDescending is stable, so the earlier line comes first when two lost the same.
            var raised = operands.OrderByDescending(o => exact[o] - Math.Floor(exact[o])).Take((int)missing).ToHashSet(StringComparer.Ordinal);
            foreach (var operand in operands)
            {
                Share(operand, Math.Floor(exact[operand]) + (raised.Contains(operand) ? 1 : 0));
            }
        }
    }

    /// <summary>The line an account feeds by default: the single accounts come before the ranges (E12); null for none.</summary>
    public static string? DefaultLine(int account)
    {
        var text = account.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
        return Mapped.FirstOrDefault(r => r.Selectors.Contains(text))?.Code
            ?? Mapped.FirstOrDefault(r => r.Selectors.Any(s => InRange(s, account)))?.Code;
    }

    private static bool InRange(string selector, int account) =>
        selector.Split("..") is [var from, var to]
        && account >= int.Parse(from, System.Globalization.CultureInfo.InvariantCulture)
        && account <= int.Parse(to, System.Globalization.CultureInfo.InvariantCulture);

    private static EeRow Parse(string line)
    {
        var cells = line.Split('|', StringSplitOptions.TrimEntries);
        Assert.Equal(9, cells.Length);
        var kind = Enum.Parse<AnnualReportLineKind>(cells[2]);
        string[] last = cells[8] == "-" ? [] : cells[8].Split(kind == AnnualReportLineKind.Total ? '+' : ',', StringSplitOptions.TrimEntries);
        return new EeRow(
            cells[0],
            cells[1],
            kind,
            cells[3] == "-" ? null : Enum.Parse<AnnualReportSign>(cells[3]),
            cells[4] == "required",
            cells[5],
            cells[6],
            cells[7],
            kind == AnnualReportLineKind.Total ? last : [],
            kind == AnnualReportLineKind.Total ? [] : last);
    }
}
