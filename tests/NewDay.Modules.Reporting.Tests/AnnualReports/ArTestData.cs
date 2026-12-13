using System.Globalization;
using System.Text;
using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>How a test builds the givens of docs/specs/annual-report.md (increment A).</summary>
/// <param name="Module">The test module's options; null for the plain T-AR.</param>
/// <param name="FiscalYear2025">Open fiscal year 2025 and post E0 (30 Jun 2025: 1000 +100.00 / 3100 −100.00).</param>
/// <param name="Close2025">Close 2025 with <c>year-end.close</c> (YE2025-12: 3100 +100.00 / 2950 −100.00).</param>
/// <param name="Registration">The company's registration number; null for none (AR34).</param>
/// <param name="Name">The company's name.</param>
/// <param name="E1Date">E1's posting date (AR37); null for 5 Jan 2026.</param>
/// <param name="Entries">False for the chart only (no E1–E5, E7): the property tests post their own books.</param>
/// <param name="ClosePeriods">Close January–November (and 2025's months with <paramref name="FiscalYear2025"/>) and set 2950 as the year-end result account, so the year can be closed.</param>
/// <param name="Extra">More modules (e.g. <see cref="TestLineRuleModule"/>).</param>
/// <param name="Context">The company's context; null for <see cref="TestContexts.Default"/>.</param>
public sealed record ArSetup(
    ArModuleOptions? Module = null,
    bool FiscalYear2025 = false,
    bool Close2025 = false,
    string? Registration = ArTestData.Registration,
    string Name = "Demo",
    DateOnly? E1Date = null,
    bool Entries = true,
    bool ClosePeriods = true,
    IModule[]? Extra = null,
    CommandContext? Context = null);

/// <summary>
/// The givens of docs/specs/annual-report.md increment A: the year-end close givens (company Demo, EUR, registration
/// TEST-0001; the reporting chart plus 2950; fiscal years 2026 and 2027; E1–E5, E7), the ledger module (so the year's
/// ledger state exists and 2026 is open in the ledger), and the test module offering T-AR. The company's today is
/// 15 Mar 2027.
/// </summary>
public static partial class ArTestData
{
    [System.Text.RegularExpressions.GeneratedRegex("^-?[0-9]+(\\.[0-9]+)?$")]
    private static partial System.Text.RegularExpressions.Regex Numeric();

    public const string Registration = "TEST-0001";

    public const string Definition = TestAnnualReportModule.Code;

    public const string Retained = "2950";

    public static readonly DateOnly Y2025 = new(2025, 1, 1);

    public static readonly DateOnly Y2026 = new(2026, 1, 1);

    public static readonly DateOnly On = new(2027, 3, 15);

    public static readonly DateTimeOffset E0At = new(2026, 5, 1, 8, 59, 0, TimeSpan.Zero);

    public static readonly DateTimeOffset E7At = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

    public static readonly DateTimeOffset PeriodsClosedAt = new(2026, 5, 1, 11, 0, 0, TimeSpan.Zero);

    public static readonly DateTimeOffset Close2025At = new(2026, 5, 1, 11, 30, 0, TimeSpan.Zero);

    /// <summary>When a test's own commands commit, unless it moves the clock.</summary>
    public static readonly DateTimeOffset LaterAt = new(2026, 5, 2, 9, 0, 0, TimeSpan.Zero);

    /// <summary>T2 of AR7: the 31 Dec journal commits here, a month after the givens.</summary>
    public static readonly DateTimeOffset T2 = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);

    public static readonly string[] BsCodes = ["CASH", "RECEIVABLES", "ASSETS", "PAYABLES", "CAPITAL", "RETAINED", "RESULT", "EQUITY", "LIAB_EQ"];

    public static readonly string[] IsCodes = ["REVENUE", "OTHER_INCOME", "MATERIALS", "STAFF", "PROFIT"];

    /// <summary>The spec's "2026 from the books (before any close)" table, in statement and line order.</summary>
    public static readonly (string Code, decimal Amount)[] Ar1Current =
    [
        ("CASH", 2940.00m), ("RECEIVABLES", 620.00m), ("ASSETS", 3560.00m), ("PAYABLES", 660.00m), ("CAPITAL", 2500.00m),
        ("RETAINED", 0.00m), ("RESULT", 400.00m), ("EQUITY", 2900.00m), ("LIAB_EQ", 3560.00m),
        ("REVENUE", 1500.00m), ("OTHER_INCOME", 0.00m), ("MATERIALS", -300.00m), ("STAFF", -800.00m), ("PROFIT", 400.00m),
    ];

    public static IModule[] ArModules(ArSetup setup) =>
    [
        new FinanceModule(), new ReportingModule(), new TestJournalModule(), new LedgerModule(),
        new TestAnnualReportModule(setup.Module), .. setup.Extra ?? [],
    ];

    public static CommandContext Ctx(ArSetup? setup = null) => setup?.Context ?? TestContexts.Default;

    /// <summary>E0 of AR6: 30 Jun 2025, 1000 +100.00 / 3100 −100.00.</summary>
    public static PostTestEntry E0() => Entry(Fixed(100), new DateOnly(2025, 6, 30), "E0", new(Bank, 100.00m), new(OtherIncome, -100.00m));

    public static PostTestEntry E7() => Entry(Fixed(207), D(12, 10), "INV-3", new(Receivables, 620.00m, Party: C), new(Revenue, -500.00m, Dept: "SALES"), new(Vat, -120.00m));

    /// <summary>The setup commands of the company of <paramref name="context"/>.</summary>
    public static Command[] SetupCommands(ArSetup setup, CommandContext context)
    {
        var chart = Setup(setup.FiscalYear2025).Skip(1);
        Command[] company =
        [
            new CreateCompany(Fixed(1), context.Company.Value, setup.Name, setup.Registration, "EUR", "EE", Y2026),
            .. setup.Registration is null ? [] : new Command[] { new SetCompanyDetails(Fixed(3), setup.Name, setup.Registration) },
        ];
        return [.. company, .. chart, Account(Retained, "Retained earnings", AccountCategory.Equity, Fixed(19)), new OpenFiscalYear(Fixed(26), new DateOnly(2027, 1, 1))];
    }

    /// <summary>The givens on a fresh in-memory kernel; commands commit at their spec times on <paramref name="clock"/>.</summary>
    public static InMemoryKernel Givens(ArSetup? setup = null, TestClock? clock = null)
    {
        setup ??= new ArSetup();
        clock ??= new TestClock(SetupAt);
        var context = Ctx(setup);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(ArModules(setup)), clock);
        clock.Now = SetupAt;
        Run(kernel, context, SetupCommands(setup, context));
        if (setup.FiscalYear2025 && setup.Entries)
        {
            clock.Now = E0At;
            Run(kernel, context, E0());
        }

        if (setup.Entries)
        {
            var entries = Entries();
            if (setup.E1Date is { } e1)
            {
                entries[0] = entries[0] with { PostingDate = e1 };
            }

            for (var i = 0; i < entries.Length; i++)
            {
                clock.Now = CommitOf(i + 1);
                Run(kernel, context, entries[i]);
            }

            clock.Now = E7At;
            Run(kernel, context, E7());
        }

        if (setup.ClosePeriods)
        {
            ClosePeriods(kernel, context, clock, setup.FiscalYear2025);
        }

        if (setup.Close2025)
        {
            clock.Now = Close2025At;
            Run(kernel, context, new CloseFiscalYear(Fixed(250), Y2025));
        }

        clock.Now = LaterAt;
        return kernel;
    }

    /// <summary>Closes January–November 2026 (and 2025's with <paramref name="with2025"/>) and sets 2950 as the result account.</summary>
    public static void ClosePeriods(InMemoryKernel kernel, CommandContext context, TestClock clock, bool with2025)
    {
        clock.Now = PeriodsClosedAt;
        Run(kernel, context, [.. with2025 ? YearEndLedgerData.CloseMonths(11, 2025) : [], .. YearEndLedgerData.CloseMonths(11), new SetLedgerSetup(Id(), YearEndResultAccount: Retained)]);
    }

    /// <summary>Executes each command as its own plan in <paramref name="context"/>; fails the test unless each commits.</summary>
    public static void Run(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }
    }

    public static void Run(InMemoryKernel kernel, params Command[] commands) => Run(kernel, TestContexts.Default, commands);

    /// <summary>
    /// K3 for a command scenario: simulates, checks the simulation wrote nothing, executes, and checks both returned the
    /// same errors and the same record versions. Returns the executed result.
    /// </summary>
    public static ExecutionResult SimulateThenExecute(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        context ??= TestContexts.Default;
        var versionsBefore = Json(kernel.RecordVersions);
        var simulated = kernel.Simulate(context, CommandPlan.Of(command));
        Assert.Equal(versionsBefore, Json(kernel.RecordVersions));
        var executed = kernel.Execute(context, CommandPlan.Of(command));
        Assert.Equal(Json(simulated.Errors.Select(e => (e.Code, e.Field))), Json(executed.Errors.Select(e => (e.Code, e.Field))));
        Assert.Equal(Json(simulated.Records.Select(r => (r.Record.ToString(), r.Version, Json(r.State)))), Json(executed.Records.Select(r => (r.Record.ToString(), r.Version, Json(r.State)))));
        return executed;
    }

    // ---- Reads ----------------------------------------------------------------------------------------------------

    /// <summary>A read scope of the company with committed reads and a read-side rule session, today 15 Mar 2027.</summary>
    public static ReadScope ArScope(InMemoryKernel kernel, CommandContext? context = null)
    {
        context ??= TestContexts.Default;
        return new ReadScope(context.Tenant, context.Company, kernel, kernel, kernel.Explainer())
        {
            Committed = kernel,
            Rules = ReadSideRules.For(kernel.Catalog, kernel, context),
            Today = On,
        };
    }

    public static AnnualReportReader Reader(InMemoryKernel kernel, CommandContext? context = null) => new(ArScope(kernel, context));

    /// <summary>AR1: <c>get_annual_report</c> T-AR 2026-01-01, <c>on</c> 2027-03-15 (or as given).</summary>
    public static Task<AnnualReportPreview> Ar1(InMemoryKernel kernel, DateOnly? on = null, DateTimeOffset? knownAt = null, CommandContext? context = null) =>
        Reader(kernel, context).GetAsync(Definition, Y2026, on ?? On, knownAt, Ct);

    public static Task<AnnualReportMappingView> Mapping(InMemoryKernel kernel, DateOnly? fiscalYearStart = null) =>
        Reader(kernel).GetMappingAsync(Definition, fiscalYearStart ?? Y2026, Ct);

    /// <summary>The errors a refused read carries.</summary>
    public static async Task<IReadOnlyList<TypedError>> RefusedAsync(Func<Task> read)
    {
        var refused = await Assert.ThrowsAnyAsync<Exception>(read);
        return refused switch
        {
            AnnualReportReadException e => e.Errors,
            RuleRefusedException e => [e.Error],
            _ => throw new Xunit.Sdk.XunitException($"The read must be refused with typed errors; it threw {refused.GetType().Name}: {refused.Message}"),
        };
    }

    /// <summary>Explains a leg the way <c>explain_report_cell</c> does.</summary>
    public static Task<CellExplanation> ExplainAsync(InMemoryKernel kernel, CellQuery leg, CommandContext? context = null) =>
        new ReportService(ArScope(kernel, context)).ExplainCellAsync(leg, 200, Ct);

    // ---- Preview helpers -----------------------------------------------------------------------------------------

    public static IEnumerable<AnnualReportLineView> Lines(AnnualReportPreview preview) => preview.Statements.SelectMany(s => s.Lines);

    public static AnnualReportLineView Line(AnnualReportPreview preview, string code) => Assert.Single(Lines(preview), l => l.Code == code);

    public static decimal? Current(AnnualReportPreview preview, string code) => Line(preview, code).Current?.Value;

    public static decimal? Prior(AnnualReportPreview preview, string code) => Line(preview, code).Prior?.Value;

    /// <summary>Every line's current amount as <c>CODE=amount</c> in statement and line order (headings left out).</summary>
    public static string CurrentText(AnnualReportPreview preview) =>
        string.Join(", ", Lines(preview).Where(l => l.Kind != AnnualReportLineKind.Heading).Select(l => $"{l.Code}={Amount(l.Current?.Value)}"));

    public static string PriorText(AnnualReportPreview preview) =>
        string.Join(", ", Lines(preview).Where(l => l.Kind != AnnualReportLineKind.Heading).Select(l => $"{l.Code}={Amount(l.Prior?.Value)}"));

    public static string Expected(params (string Code, decimal Amount)[] lines) => string.Join(", ", lines.Select(l => $"{l.Code}={Amount(l.Amount)}"));

    /// <summary>The statements without the legs (whose known-at is the read instant): code, current and prior per line.</summary>
    public static string Values(AnnualReportPreview preview) =>
        string.Join("; ", preview.Statements.Select(s => s.Code + ": " + string.Join(", ", s.Lines.Select(l => $"{l.Code}={Amount(l.Current?.Value)}/{Amount(l.Prior?.Value)}"))));

    public static string Amount(decimal? value) => value is { } v ? v.ToString("0.00", CultureInfo.InvariantCulture) : "null";

    public static string[] Codes(IEnumerable<TypedError> errors) => [.. errors.Select(e => e.Code)];

    public static string[] SortedCodes(IEnumerable<TypedError> errors) => [.. errors.Select(e => e.Code).Order(StringComparer.Ordinal)];

    public static string? Arg(TypedError error, string name) => error.Args is { } args && args.TryGetValue(name, out var value) ? value : null;

    public static decimal DecimalArg(TypedError error, string name) =>
        decimal.Parse(Arg(error, name) ?? throw new Xunit.Sdk.XunitException($"{error.Code} has no arg {name}: {Json(error)}"), NumberStyles.Number, CultureInfo.InvariantCulture);

    /// <summary>Asserts the error's code, field, rule (when given) and args (amounts compared as numbers, text case-insensitively).</summary>
    public static void AssertError(TypedError error, string code, string? field, string? rule = null, params (string Name, string Value)[] args)
    {
        Assert.Equal(code, error.Code);
        Assert.Equal(field, error.Field);
        if (rule is not null)
        {
            Assert.Equal(rule, error.Rule);
        }

        foreach (var (name, value) in args)
        {
            var actual = Arg(error, name);
            Assert.True(actual is not null, $"{code} must carry arg {name}; got {Json(error.Args)}");
            if (Numeric().IsMatch(value) && Numeric().IsMatch(actual!))
            {
                Assert.True(decimal.Parse(value, CultureInfo.InvariantCulture) == decimal.Parse(actual!, CultureInfo.InvariantCulture), $"{code} arg {name}: expected {value}, got {actual}");
            }
            else
            {
                Assert.True(string.Equals(value, actual, StringComparison.OrdinalIgnoreCase), $"{code} arg {name}: expected {value}, got {actual}");
            }
        }
    }

    // ---- File helpers --------------------------------------------------------------------------------------------

    public static byte[] Bytes(AnnualReportFile file) => new UTF8Encoding(false).GetBytes(file.Content);

    public static XNamespace Xbrli => "http://www.xbrl.org/2003/instance";

    public static XNamespace Link => "http://www.xbrl.org/2003/linkbase";

    public static XNamespace Xbrldi => "http://xbrl.org/2006/xbrldi";

    /// <summary>The facts of an instance in document order: (prefixed element, contextRef, value as written).</summary>
    public static (string Element, string Context, string Value)[] Facts(string xml)
    {
        var root = XDocument.Parse(xml).Root!;
        return
        [
            .. root.Elements()
                .Where(e => e.Name.Namespace != Xbrli && e.Name.Namespace != Link)
                .Select(e => (root.GetPrefixOfNamespace(e.Name.Namespace) + ":" + e.Name.LocalName, (string?)e.Attribute("contextRef") ?? "", e.Value)),
        ];
    }

    /// <summary>The contexts in document order: id, period text (instant or start..end) and members (dimension=member;…).</summary>
    public static (string Id, string Period, string Members)[] Contexts(string xml)
    {
        var root = XDocument.Parse(xml).Root!;
        return
        [
            .. root.Elements(Xbrli + "context").Select(c =>
            {
                var period = c.Element(Xbrli + "period")!;
                var text = period.Element(Xbrli + "instant") is { } instant
                    ? instant.Value
                    : period.Element(Xbrli + "startDate")!.Value + ".." + period.Element(Xbrli + "endDate")!.Value;
                var members = string.Join(";", c.Descendants(Xbrldi + "explicitMember").Select(m => (string?)m.Attribute("dimension") + "=" + m.Value));
                return ((string)c.Attribute("id")!, text, members);
            }),
        ];
    }

    /// <summary>The facts as a set of lines, for "differs only in these facts".</summary>
    public static HashSet<string> FactSet(string xml) => [.. Facts(xml).Select(f => $"{f.Element}@{f.Context}={f.Value}")];
}
