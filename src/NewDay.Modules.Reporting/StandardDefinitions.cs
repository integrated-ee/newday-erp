namespace NewDay.Modules.Reporting;

/// <summary>
/// The built-in definitions of <see cref="StandardReports"/> (spec "Standard reports"): by account category, so every
/// company has them without a country pack.
/// </summary>
internal static class StandardDefinitions
{
    private static readonly ReportDefinitionState TrialBalance = new(
        StandardReports.TrialBalance,
        "Trial balance",
        [new("ACCOUNTS", "Total", ReportRowType.Accounts, Accounts: "*", ExpandByAccount: true, Translations: Et("Kokku"))],
        [
            new("OPENING", "Opening balance", ReportColumnType.OpeningBalance, Translations: Et("Algsaldo")),
            new("DEBIT", "Debit", ReportColumnType.Debit, Translations: Et("Deebet")),
            new("CREDIT", "Credit", ReportColumnType.Credit, Translations: Et("Kreedit")),
            new("NET", "Net change", ReportColumnType.NetChange, Translations: Et("Muutus")),
            new("CLOSING", "Closing balance", ReportColumnType.Balance, Translations: Et("Lõppsaldo")),
        ],
        ReportCoverage.None,
        null,
        Et("Proovibilanss"));

    private static readonly ReportDefinitionState IncomeStatement = new(
        StandardReports.IncomeStatement,
        "Income statement",
        [
            new("INCOME", "Income", ReportRowType.Accounts, Accounts: "category:Income", FlipSign: true, ExpandByAccount: true, Translations: Et("Tulud")),
            new("EXPENSES", "Expenses", ReportRowType.Accounts, Accounts: "category:Expense", ExpandByAccount: true, Translations: Et("Kulud")),
            new("RESULT", "Result for the period", ReportRowType.Total, Formula: "INCOME - EXPENSES", Translations: Et("Perioodi tulem")),
        ],
        [
            new("PERIOD", "Period", ReportColumnType.NetChange, Translations: Et("Periood"), ClosingEntries: ClosingEntriesColumn.Exclude),
            new("YTD", "Year to date", ReportColumnType.NetChange, ReportPeriod.YearToDate, Translations: Et("Aasta algusest"), ClosingEntries: ClosingEntriesColumn.Exclude),
        ],
        ReportCoverage.None,
        null,
        Et("Kasumiaruanne"));

    private static readonly ReportDefinitionState BalanceSheet = new(
        StandardReports.BalanceSheet,
        "Balance sheet",
        [
            new("ASSETS", "Assets", ReportRowType.Accounts, Accounts: "category:Asset", ExpandByAccount: true, Translations: Et("Varad")),
            new("LIABILITIES", "Liabilities", ReportRowType.Accounts, Accounts: "category:Liability", FlipSign: true, ExpandByAccount: true, Translations: Et("Kohustused")),
            new("EQUITY", "Equity", ReportRowType.Accounts, Accounts: "category:Equity", FlipSign: true, ExpandByAccount: true, Translations: Et("Omakapital")),
            new("RESULT", "Result", ReportRowType.Accounts, Accounts: "category:Income,category:Expense", FlipSign: true, Translations: Et("Tulem")),
            new("LIAB_EQUITY", "Liabilities and equity", ReportRowType.Total, Formula: "LIABILITIES + EQUITY + RESULT", Translations: Et("Kohustused ja omakapital")),
        ],
        [
            new("BALANCE", "Balance", ReportColumnType.Balance, Translations: Et("Saldo")),
            new("PRIOR", "Prior year", ReportColumnType.Balance, ReportPeriod.PriorYear, Translations: Et("Eelmine aasta")),
        ],
        ReportCoverage.BalanceSheet,
        "ASSETS - LIAB_EQUITY",
        Et("Bilanss"));

    /// <summary>The built-in definition of a standard report's code, or null.</summary>
    /// <param name="code">The code.</param>
    public static ReportDefinitionState? Of(string code) => code switch
    {
        StandardReports.TrialBalance => TrialBalance,
        StandardReports.IncomeStatement => IncomeStatement,
        StandardReports.BalanceSheet => BalanceSheet,
        _ => null,
    };

    private static ReportText[] Et(string text) => [new("et", text)];
}
