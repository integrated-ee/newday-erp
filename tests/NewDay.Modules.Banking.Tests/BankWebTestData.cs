using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// The givens of docs/specs/bank-web.md (#370) on top of <see cref="BankTestData"/>: statement S9 of LHV with the card
/// purchase M1, the salary M2, the tax prepayment M3, the interest M4 and the reverse-charged card purchase M5, the
/// accounts the scenarios post to, and builders for <c>bank-entry.post-to-account</c> and its reversal.
/// </summary>
public static class BankWebTestData
{
    public const string S9Id = "LHV-2026-11-009";

    public const string TaxPrepayment = EstonianAccounts.TaxAuthority; // 1350
    public const string EmployeePayables = "2200";
    public const string FinancialIncome = "3500";
    public const string OperatingExpenses = "4100";
    public const string FinancialCosts = "4500";
    public const string VatDeductible = EstonianAccounts.VatDeductible; // 1310
    public const string VatPayable = EstonianAccounts.VatPayable; // 2410
    public const string VatSelfAssessed = EstonianAccounts.ReverseChargeVatPayable; // 2411
    public const string Standard = EstonianTaxCategories.Standard;
    public const string ReverseCharge = EstonianTaxCategories.ReverseChargePurchase;

    public const string EmployeeName = "Mari Maasikas";
    public const string EmployeeIban = IbanB; // EE471000001020145685

    public static readonly DateOnly Nov15 = new(2026, 11, 15);
    public static readonly DateOnly Nov25 = new(2026, 11, 25);
    public static readonly DateOnly Nov28 = new(2026, 11, 28);

    public static BankStatementLine M1 => new(Nov15, -12.40m, Nov15, "C1", null, "Bolt Food", null, null, "Kaardimakse 4417****1234");

    public static BankStatementLine M2 => new(Nov25, -1500.00m, Nov25, "C2", null, EmployeeName, EmployeeIban, null, "Palk november");

    public static BankStatementLine M3 => new(Nov28, -700.00m, Nov28, "C3", null, "Maksu- ja Tolliamet", null, null, "Ettemaks");

    public static BankStatementLine M4 => new(Nov30, 0.35m, Nov30, "C4", null, null, null, null, "Intress");

    public static BankStatementLine M5 => new(Nov20, -25.00m, Nov20, "C5", null, "Antares Cloud Inc", null, null, "Kaardimakse 4417****1234");

    /// <summary>S9: 1–30 Nov, opening 5000.00, M1–M5, closing 2762.95.</summary>
    public static ImportBankStatement S9() => new(Id(), Lhv, LhvIban, S9Id, Nov1, Nov30, Eur, 5000.00m, 2762.95m, [M1, M2, M3, M4, M5]);

    public static Guid EM1 => EntryId(S9Id, 1);
    public static Guid EM2 => EntryId(S9Id, 2);
    public static Guid EM3 => EntryId(S9Id, 3);
    public static Guid EM4 => EntryId(S9Id, 4);
    public static Guid EM5 => EntryId(S9Id, 5);

    /// <summary>Company, pack, LHV, C, D, V and S9 imported.</summary>
    public static InMemoryKernel WithS9()
    {
        var kernel = WithParties();
        Given(kernel, P, S9());
        return kernel;
    }

    public static BankEntryPostingLine To(string account, decimal? amount = null, string? description = null, string? tax = null, params DimensionValueRef[] dimensions) =>
        new(account, amount, description, tax, dimensions.Length == 0 ? null : dimensions);

    public static PostBankEntryToAccount Post(Guid entryId, params BankEntryPostingLine[] lines) => new(Id(), entryId, lines);

    public static ReverseBankEntryPosting Reverse(Guid entryId, DateOnly date) => new(Id(), entryId, date);

    /// <summary>The journal lines of a result as (account, amount, text), in order, over all its entries.</summary>
    public static (string Account, decimal Amount, string? Text)[] Lines(ExecutionResult result) =>
        [.. result.JournalEntries.SelectMany(e => e.Lines).Select(l => (l.Account, l.Amount.Amount, l.Description))];

    /// <summary>The ledger balance of every account the journal touches, by account.</summary>
    public static SortedDictionary<string, decimal> Balances(InMemoryKernel kernel) =>
        new(kernel.Journal.SelectMany(e => e.Entry.Lines).GroupBy(l => l.Account, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount.Amount), StringComparer.Ordinal), StringComparer.Ordinal);

    public static ReadScope Scope(InMemoryKernel kernel, IStateStore? store = null, CompanyId? company = null) =>
        new(TestContexts.Default.Tenant, company ?? Company, store ?? kernel, kernel, kernel.Explainer());
}
