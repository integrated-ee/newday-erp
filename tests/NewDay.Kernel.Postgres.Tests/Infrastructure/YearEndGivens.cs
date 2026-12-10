using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using static NewDay.Kernel.Postgres.Tests.Balances;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// The givens of docs/specs/year-end-close.md (#71) as kernel postings: reporting's E1–E5 plus E7, with DEPT as global
/// dimension 1, and the closing entry YE2026-12 of the spec's table. Every expected number here is the spec's, computed by
/// hand, never the kernel's.
/// </summary>
public static class YearEndGivens
{
    public const string Bank = "1000";
    public const string Receivables = "1200";
    public const string Payables = "2100";
    public const string Vat = "2410";
    public const string Capital = "2900";
    public const string Retained = "2950";
    public const string Revenue = "3000";
    public const string OtherIncome = "3100";
    public const string Purchases = "4000";
    public const string Salaries = "4100";

    public static DateOnly D(int year, int month, int day) => new(year, month, day);

    public static BalanceEntryInput E1 => E(D(2026, 1, 5), "CAP-1", L(Bank, 2500.00m), L(Capital, -2500.00m));

    public static BalanceEntryInput E2 => E(D(2026, 3, 10), "INV-1", L(Receivables, 1240.00m), L(Revenue, -1000.00m, "SALES"), L(Vat, -240.00m));

    public static BalanceEntryInput E3 => E(D(2026, 3, 20), "BILL-1", L(Purchases, 300.00m, "ADMIN"), L(Payables, -300.00m));

    public static BalanceEntryInput E4 => E(D(2026, 4, 2), "PAY-1", L(Bank, 1240.00m), L(Receivables, -1240.00m));

    public static BalanceEntryInput E5 => E(D(2026, 4, 15), "SAL-1", L(Salaries, 800.00m, "ADMIN"), L(Bank, -800.00m));

    public static BalanceEntryInput E7 => E(D(2026, 12, 10), "INV-3", L(Receivables, 620.00m), L(Revenue, -500.00m, "SALES"), L(Vat, -120.00m));

    /// <summary>The closing entry of 2026 (the spec's table): 31 Dec 2026, every line set id 0.</summary>
    public static BalanceEntryInput Ye2026 => E(D(2026, 12, 31), "YE2026-12", L(Revenue, 1500.00m, "SALES"), L(Purchases, -300.00m, "ADMIN"), L(Salaries, -800.00m, "ADMIN"), L(Retained, -400.00m));

    /// <summary>YE94's 2025: E0 (30 Jun 2025: 1000 +100.00 / 3100 −100.00).</summary>
    public static BalanceEntryInput E0 => E(D(2025, 6, 30), "E0", L(Bank, 100.00m), L(OtherIncome, -100.00m));

    /// <summary>YE94's closing entry of 2025 (YE2025-12: 3100 +100.00 / 2950 −100.00).</summary>
    public static BalanceEntryInput Ye2025 => E(D(2025, 12, 31), "YE2025-12", L(OtherIncome, 100.00m), L(Retained, -100.00m));

    /// <summary>Each given entry as its own ordinary posting (balance-test.post), in the spec's order.</summary>
    public static Command[] Entries() => [.. new[] { E1, E2, E3, E4, E5, E7 }.Select(e => (Command)Post(e))];

    public static TestClose Close(params BalanceEntryInput[] entries) => new(Guid.NewGuid(), entries);

    public static LedgerBalanceRow Lb(string account, decimal net, string? g1 = null) => new(account, g1, null, null, null, net);

    /// <summary>YE87: the Givens' 2026 balances, Include, before any close.</summary>
    public static LedgerBalanceRow[] Before2026 =>
    [
        Lb(Bank, 2940.00m), Lb(Receivables, 620.00m), Lb(Payables, -300.00m), Lb(Vat, -360.00m), Lb(Capital, -2500.00m),
        Lb(Revenue, -1500.00m, "SALES"), Lb(Purchases, 300.00m, "ADMIN"), Lb(Salaries, 800.00m, "ADMIN"),
    ];

    /// <summary>YE87 after YE84: the income and expense keys are gone and 2950 −400.00 is there.</summary>
    public static LedgerBalanceRow[] After2026 =>
    [
        Lb(Bank, 2940.00m), Lb(Receivables, 620.00m), Lb(Payables, -300.00m), Lb(Vat, -360.00m), Lb(Capital, -2500.00m), Lb(Retained, -400.00m),
    ];

    /// <summary>YE87 with Only: YE2026-12's lines, in the read's order.</summary>
    public static LedgerBalanceRow[] Only2026 =>
    [
        Lb(Retained, -400.00m), Lb(Revenue, 1500.00m, "SALES"), Lb(Purchases, -300.00m, "ADMIN"), Lb(Salaries, -800.00m, "ADMIN"),
    ];

    /// <summary>
    /// The canonical text of rows, written independently of the kernel from the format SIGNATURES-71A.md pins:
    /// <c>{account}\t{g1}\t{g2}\t{g3}\t{g4}\t{net}\n</c> per row, null as empty, net without trailing zeros.
    /// </summary>
    public static string Canonical(IEnumerable<LedgerBalanceRow> rows) =>
        string.Concat(rows.Select(r => string.Join('\t', r.Account, r.Global1 ?? string.Empty, r.Global2 ?? string.Empty, r.Global3 ?? string.Empty, r.Global4 ?? string.Empty, r.Net.ToString("0.############################", CultureInfo.InvariantCulture)) + "\n"));

    /// <summary>SHA-256 of the canonical text, 64 lowercase hex digits.</summary>
    public static string Sha256(IEnumerable<LedgerBalanceRow> rows) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(rows))));

    /// <summary>The rows as comparable text, so a failure shows both lists.</summary>
    public static string Text(IEnumerable<LedgerBalanceRow> rows) => Canonical(rows);

    /// <summary>The rows a <see cref="TestBalancesRead"/> event of the result carries (the step's only such event).</summary>
    public static IReadOnlyList<LedgerBalanceRow> ReadRows(ExecutionResult result, int step = -1)
    {
        ArgumentNullException.ThrowIfNull(result);
        var events = step < 0 ? result.Events : result.Steps[step].Events;
        return Assert.Single(events.Select(e => e.Event).OfType<TestBalancesRead>()).Rows;
    }
}
