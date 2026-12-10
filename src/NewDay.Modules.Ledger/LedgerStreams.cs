using NewDay.Kernel;

namespace NewDay.Modules.Ledger;

/// <summary>
/// The records and streams of the ledger module. Every key starts with the company id; numbers and codes are
/// escaped as URI data strings.
/// </summary>
public static class LedgerStreams
{
    /// <summary>Category of general journal streams.</summary>
    public const string JournalCategory = "ledger.journal";

    /// <summary>Record category of recurring journal templates.</summary>
    public const string RecurringJournalCategory = "ledger.recurring-journal";

    /// <summary>Category of revaluation streams.</summary>
    public const string RevaluationCategory = "ledger.revaluation";

    /// <summary>Record category of the company's ledger setup.</summary>
    public const string SetupCategory = "ledger.setup";

    /// <summary>Category of the year-end state of fiscal years (spec year-end-close decision 9).</summary>
    public const string YearEndCategory = "ledger.year-end";

    /// <summary>A general journal's stream, keyed by its number.</summary>
    /// <param name="company">The company.</param>
    /// <param name="no">The journal's number, e.g. <c>GJ-1</c>.</param>
    public static StreamId Journal(CompanyId company, string no) => StreamId.For(JournalCategory, Key(company, Uri.EscapeDataString(no)));

    /// <summary>A recurring journal template's record, keyed by its code.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The template's code, e.g. <c>RENT</c>.</param>
    public static StreamId RecurringJournal(CompanyId company, string code) => StreamId.For(RecurringJournalCategory, Key(company, Uri.EscapeDataString(code)));

    /// <summary>A revaluation's stream, keyed by its number.</summary>
    /// <param name="company">The company.</param>
    /// <param name="no">The revaluation's number, e.g. <c>RV-1</c>.</param>
    public static StreamId Revaluation(CompanyId company, string no) => StreamId.For(RevaluationCategory, Key(company, Uri.EscapeDataString(no)));

    /// <summary>The company's ledger setup record.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Setup(CompanyId company) => StreamId.For(SetupCategory, company.Value);

    /// <summary>The year-end state of the fiscal year starting on <paramref name="start"/>: <c>ledger.year-end/{company}:{start yyyy-MM-dd}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="start">The fiscal year's first day.</param>
    public static StreamId YearEnd(CompanyId company, DateOnly start) =>
        StreamId.For(YearEndCategory, Key(company, start.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));

    private static string Key(CompanyId company, string part) => company.Value.ToString("D") + ":" + part;
}
