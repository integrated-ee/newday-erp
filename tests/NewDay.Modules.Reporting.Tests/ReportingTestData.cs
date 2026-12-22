using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>A clock the test moves: each command commits at <see cref="Now"/> (only <see cref="RecordedEvent.CommittedAt"/> and the audit see it).</summary>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
}

/// <summary>
/// The framework chart of docs/specs/slice-4/reporting.md (no country pack): company Demo, EUR, fiscal year 2026,
/// accounts 1000 … 4100, dimension DEPT (global 1) and PROJ (not global), and the entries E1–E5, each its own
/// command, committed 1 May 2026 at 09:01 … 09:05 UTC.
/// </summary>
public static class ReportingTestData
{
    public static readonly CompanyId Company = TestContexts.Default.Company;
    public static readonly TenantId Tenant = TestContexts.Default.Tenant;

    public const string Bank = "1000";
    public const string Receivables = "1200";
    public const string Payables = "2100";
    public const string Vat = "2410";
    public const string Capital = "2900";
    public const string Revenue = "3000";
    public const string OtherIncome = "3100";
    public const string Purchases = "4000";
    public const string Salaries = "4100";

    public static readonly PartyRef C = new("customer", "C");

    public static readonly DateTimeOffset SetupAt = new(2026, 4, 30, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The context commands run in unless a test says otherwise: the person of <see cref="TestContexts.Default"/> signed in
    /// a day before <see cref="SetupAt"/>. A known sign-in, as reopening a fiscal year and recording an annual report
    /// filing run only for a person signed in now (#813); never a recent one.
    /// </summary>
    public static CommandContext DefaultContext { get; } = TestContexts.SignedIn(SetupAt.AddDays(-1));

    /// <summary>When E<paramref name="n"/> (1–5) commits: 1 May 2026 09:0n UTC.</summary>
    public static DateTimeOffset CommitOf(int n) => new(2026, 5, 1, 9, n, 0, TimeSpan.Zero);

    public static readonly DateTimeOffset ReversalAt = new(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset CorrectionAt = new(2026, 5, 10, 12, 1, 0, TimeSpan.Zero);

    public static DateOnly D(int month, int day, int year = 2026) => new(year, month, day);

    public static IModule[] AllModules() => [new FinanceModule(), new ReportingModule(), new TestJournalModule()];

    public static Guid Id() => Guid.NewGuid();

    /// <summary>A fixed id per name, so two kernels can run exactly the same commands.</summary>
    public static Guid Fixed(int n) => new($"4e900000-0000-4000-8000-{n:D12}");

    public static CreateAccount Account(string no, string name, AccountCategory category, Guid? id = null) => new(id ?? Id(), no, name, category);

    /// <summary>Company, chart, dimensions (DEPT global 1 with SALES and ADMIN; PROJ with P1, not global).</summary>
    public static Command[] Setup(bool withFiscalYear2025 = false) =>
    [
        new CreateCompany(Fixed(1), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
        .. withFiscalYear2025 ? new Command[] { new OpenFiscalYear(Fixed(2), new DateOnly(2025, 1, 1)) } : [],
        Account(Bank, "Bank", AccountCategory.Asset, Fixed(10)),
        Account(Receivables, "Receivables", AccountCategory.Asset, Fixed(11)),
        Account(Payables, "Payables", AccountCategory.Liability, Fixed(12)),
        Account(Vat, "VAT payable", AccountCategory.Liability, Fixed(13)),
        Account(Capital, "Share capital", AccountCategory.Equity, Fixed(14)),
        Account(Revenue, "Revenue", AccountCategory.Income, Fixed(15)),
        Account(OtherIncome, "Other income", AccountCategory.Income, Fixed(16)),
        Account(Purchases, "Purchases", AccountCategory.Expense, Fixed(17)),
        Account(Salaries, "Salaries", AccountCategory.Expense, Fixed(18)),
        new CreateDimension(Fixed(20), "DEPT", "Department"),
        new CreateDimensionValue(Fixed(21), "DEPT", "SALES", "Sales"),
        new CreateDimensionValue(Fixed(22), "DEPT", "ADMIN", "Administration"),
        new CreateDimension(Fixed(23), "PROJ", "Project"),
        new CreateDimensionValue(Fixed(24), "PROJ", "P1", "Project 1"),
        new SetGlobalDimensions(Fixed(25), "DEPT", null, null, null),
    ];

    public static PostTestEntry Entry(Guid id, DateOnly date, string documentNo, params TestLine[] lines) => new(id, date, documentNo, lines);

    public static PostTestEntry E1() => Entry(Fixed(101), D(1, 5), "CAP-1", new(Bank, 2500.00m), new(Capital, -2500.00m));

    public static PostTestEntry E2() => Entry(Fixed(102), D(3, 10), "INV-1", new(Receivables, 1240.00m, Party: C), new(Revenue, -1000.00m, Dept: "SALES"), new(Vat, -240.00m));

    public static PostTestEntry E3() => Entry(Fixed(103), D(3, 20), "BILL-1", new(Purchases, 300.00m, Dept: "ADMIN"), new(Payables, -300.00m));

    public static PostTestEntry E4() => Entry(Fixed(104), D(4, 2), "PAY-1", new(Bank, 1240.00m), new(Receivables, -1240.00m, Party: C));

    public static PostTestEntry E5() => Entry(Fixed(105), D(4, 15), "SAL-1", new(Salaries, 800.00m, Dept: "ADMIN"), new(Bank, -800.00m));

    /// <summary>The reversal of E2 (section 3): every line negated, same date and document.</summary>
    public static PostTestEntry E2Reversal() => Entry(Fixed(106), D(3, 10), "INV-1", new(Receivables, -1240.00m, Party: C), new(Revenue, 1000.00m, Dept: "SALES"), new(Vat, 240.00m));

    /// <summary>The corrected E2 (section 3).</summary>
    public static PostTestEntry E2b() => Entry(Fixed(107), D(3, 10), "INV-1", new(Receivables, 1116.00m, Party: C), new(Revenue, -900.00m, Dept: "SALES"), new(Vat, -216.00m));

    public static PostTestEntry[] Entries() => [E1(), E2(), E3(), E4(), E5()];

    /// <summary>A kernel with the framework chart and E1–E5 committed at 09:01–09:05 on 1 May.</summary>
    public static InMemoryKernel WithEntries(TestClock? clock = null, bool withFiscalYear2025 = false)
    {
        clock ??= new TestClock(SetupAt);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        clock.Now = SetupAt;
        Given(kernel, Setup(withFiscalYear2025));
        var entries = Entries();
        for (var i = 0; i < entries.Length; i++)
        {
            clock.Now = CommitOf(i + 1);
            Given(kernel, entries[i]);
        }

        return kernel;
    }

    /// <summary>Section 3: E1–E5, then the reversal of E2 at 10 May 12:00 and E2b at 12:01.</summary>
    public static InMemoryKernel WithCorrection(TestClock? clock = null)
    {
        clock ??= new TestClock(SetupAt);
        var kernel = WithEntries(clock);
        clock.Now = ReversalAt;
        Given(kernel, E2Reversal());
        clock.Now = CorrectionAt;
        Given(kernel, E2b());
        return kernel;
    }

    /// <summary>A kernel with only the framework chart.</summary>
    public static InMemoryKernel WithChart()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), new TestClock(SetupAt));
        Given(kernel, Setup());
        return kernel;
    }

    /// <summary>Executes each command as its own plan in <see cref="DefaultContext"/>; fails the test unless each commits.</summary>
    public static void Given(InMemoryKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(DefaultContext, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }
    }

    public static ReadScope Scope(InMemoryKernel kernel) => new(Tenant, Company, kernel, kernel, kernel.Explainer());

    public static ReportService Reports(InMemoryKernel kernel) => new(Scope(kernel));

    public static ReportParameters Period(DateOnly? from, DateOnly to, DateTimeOffset? knownAt = null, params DimensionFilter[] dimensions) =>
        new(from, to, knownAt, dimensions.Length == 0 ? null : dimensions);

    public static ReportParameters March(DateTimeOffset? knownAt = null, params DimensionFilter[] dimensions) => Period(D(3, 1), D(3, 31), knownAt, dimensions);

    public static ReportParameters April() => Period(D(4, 1), D(4, 30));

    public static Task<ReportResult> Run(InMemoryKernel kernel, string code, ReportParameters parameters) => Reports(kernel).RunAsync(code, parameters, Ct);

    // ---- Definitions -------------------------------------------------------------------------------------------

    public static ReportRowDefinition AccountsRow(string code, string selector, bool flip = false, bool expand = false, bool hideZero = false, DimensionFilter? dimension = null) =>
        new(code, code, ReportRowType.Accounts, Accounts: selector, FlipSign: flip, ExpandByAccount: expand, HideZero: hideZero, Dimension: dimension);

    public static ReportRowDefinition FormulaRow(string code, string formula, ReportRowType type = ReportRowType.Formula) =>
        new(code, code, type, Formula: formula);

    public static ReportRowDefinition Heading(string code) => new(code, code, ReportRowType.Heading);

    public static ReportColumnDefinition Column(string code, ReportColumnType type = ReportColumnType.NetChange, ReportPeriod period = ReportPeriod.Current, DimensionFilter? dimension = null) =>
        new(code, code, type, period, Dimension: dimension);

    public static ReportColumnDefinition FormulaColumn(string code, string formula) => new(code, code, ReportColumnType.Formula, Formula: formula);

    public static DefineReport Define(string code, ReportRowDefinition[] rows, ReportColumnDefinition[] columns, ReportCoverage coverage = ReportCoverage.None, string? balanceCheck = null, string? name = null, Guid? id = null) =>
        new(id ?? Id(), code, name ?? "Report " + code, rows, columns, coverage, balanceCheck);

    /// <summary>R1's definition: REV 3* flipped, EXP 4*, NET = REV − EXP; one NetChange column P.</summary>
    public static DefineReport Pl(Guid? id = null, string name = "P and L", string expenses = "4*") =>
        Define("PL", [AccountsRow("REV", "3*", flip: true), AccountsRow("EXP", expenses), FormulaRow("NET", "REV - EXP")], [Column("P")], name: name, id: id);

    // ---- Result helpers ----------------------------------------------------------------------------------------

    /// <summary>The rows as (code, amounts) in result order.</summary>
    public static (string Code, decimal?[] Amounts)[] Rows(ReportResult result) =>
        [.. result.Rows.Select(r => (r.Code, r.Cells.Select(c => c.Amount).ToArray()))];

    /// <summary>Asserts the result has exactly these rows, in this order, with these amounts.</summary>
    public static void AssertRows(ReportResult result, params (string Code, decimal?[] Amounts)[] expected) =>
        Assert.Equal(Text(expected), Text(Rows(result)));

    public static ReportResultRow Row(ReportResult result, string code) =>
        Assert.Single(result.Rows, r => r.Code == code);

    public static ReportCell Cell(ReportResult result, string row, string column) =>
        Assert.Single(Row(result, row).Cells, c => c.Column == column);

    public static decimal? Amount(ReportResult result, string row, string column) => Cell(result, row, column).Amount;

    public static string Text((string Code, decimal?[] Amounts)[] rows) =>
        string.Join(
            Environment.NewLine,
            rows.Select(r => r.Code + ": " + string.Join(", ", r.Amounts.Select(a => a is { } v ? Plain(v) : "empty"))));

    /// <summary>The amount without trailing zeros (1240.00 and 1240 read the same; 8.325 stays 8.325, so missing rounding shows).</summary>
    public static string Plain(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);

    /// <summary>Expected amounts of a row; null is an empty cell.</summary>
    public static decimal?[] A(params decimal?[] values) => values;

    public static TypedError SingleError(ReportException exception, string code) => Assert.Single(exception.Errors, e => e.Code == code);

    public static string Json(object? value) => KernelJson.Canonical(value);

    public static long SequenceOf(InMemoryKernel kernel, Guid commandId) => Assert.Single(kernel.Journal, e => e.CommandId == commandId).Sequence;

    public static CancellationToken Ct => TestContext.Current.CancellationToken;
}
