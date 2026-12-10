using System.Globalization;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.History;

/// <summary>
/// The givens of docs/specs/vat-returns-history.md (#495): Demo OÜ created after the change (its <c>company.create</c>
/// records each return's first period), Old OÜ created before it (its log has no <c>vat.first-period-set</c>: the test
/// appends the events a pre-change <c>company.create</c> committed), fiscal years from 2023 or 2024 to 2027, document
/// numbers as the spec names them, and the readers of the first-period surface.
/// </summary>
public static partial class HistoryTestData
{
    public const string Testv = TestVersionedReturnModule.Code;

    public const string Vd = VdReturn.Code;

    /// <summary>The spec's "today" for the first-period scenarios (section 9).</summary>
    public static readonly DateOnly Dec4 = new(2026, 12, 4);

    public static DateOnly D(int year, int month, int day) => new(year, month, day);

    public static DateOnly M(int year, int month) => new(year, month, 1);

    /// <summary>The month starts from <paramref name="from"/> to <paramref name="to"/>, oldest first.</summary>
    public static DateOnly[] Months(DateOnly from, DateOnly to)
    {
        var months = new List<DateOnly>();
        for (var m = from; m <= to; m = m.AddMonths(1))
        {
            months.Add(m);
        }

        return [.. months];
    }

    /// <summary>The Estonian modules plus the TESTV module (and TEST when <paramref name="withTest"/>).</summary>
    public static IModule[] VersionModules(bool v2First = true, bool withTest = false, bool legacy = true) =>
        withTest
            ? TaxReturnTestData.Modules(new TestReturnModule(), new TestVersionedReturnModule(v2First, legacy))
            : TaxReturnTestData.Modules(new TestVersionedReturnModule(v2First, legacy));

    /// <summary>
    /// A company created after this change by <c>company.create</c> with its first fiscal year from
    /// <paramref name="fiscalYearStart"/>, every later fiscal year up to 2027 opened, the pack, the parties and
    /// <paramref name="more"/>.
    /// </summary>
    public static InMemoryKernel NewCompanyKernel(IModule[] modules, DateOnly fiscalYearStart, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules));
        Run(kernel, NewCompany() with { FiscalYearStart = fiscalYearStart });
        foreach (var year in Enumerable.Range(fiscalYearStart.Year + 1, Math.Max(0, 2027 - fiscalYearStart.Year)))
        {
            Run(kernel, new OpenFiscalYear(Id(), new DateOnly(year, fiscalYearStart.Month, 1)));
        }

        foreach (var command in new Command[] { ApplyPack() }.Concat(Parties()).Concat(more))
        {
            Run(kernel, command);
        }

        return kernel;
    }

    /// <summary>Demo OÜ (spec "Test data"): created after this change, fiscal years from 2024 (2023 for VH50) to 2027.</summary>
    public static InMemoryKernel DemoKernel(params Command[] more) => NewCompanyKernel(TaxReturnTestData.Modules(), D(2024, 1, 1), more);

    /// <summary>
    /// Old OÜ (spec "Test data"): created before this change. Its log has the <c>company.created</c> a pre-change
    /// <c>company.create</c> committed and no <c>vat.first-period-set</c>; then fiscal years 2024–2027, the pack, the
    /// parties and <paramref name="more"/>.
    /// </summary>
    public static InMemoryKernel OldKernel(IModule[] modules, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules));
        kernel.Seed(FinanceStreams.Company(Company), new CompanyCreated(Company.Value, "Old OÜ", "12345679", "EUR", 2, "EE", D(2024, 1, 1)));
        foreach (var year in Enumerable.Range(2024, 4))
        {
            Run(kernel, new OpenFiscalYear(Id(), D(year, 1, 1)));
        }

        foreach (var command in new Command[] { ApplyPack() }.Concat(Parties()).Concat(more))
        {
            Run(kernel, command);
        }

        return kernel;
    }

    /// <summary>Old OÜ with the Estonian modules only.</summary>
    public static InMemoryKernel OldKernel(params Command[] more) => OldKernel(TaxReturnTestData.Modules(), more);

    /// <summary>
    /// Section 9's Old OÜ: a sale to C (100.00 SERVICES) and an EU service sale to N (100.00) on the 10th of every month
    /// from January 2024 to November 2026, and KMD and VD filed by hand for July 2025 – October 2026.
    /// </summary>
    public static InMemoryKernel OldWithHistory(IModule[]? modules = null)
    {
        var kernel = OldKernel(modules ?? TaxReturnTestData.Modules());
        foreach (var month in Months(M(2024, 1), M(2026, 11)))
        {
            Run(kernel, Sale(CustomerC, month.AddDays(9), Services(1m, 100.00m)));
            Run(kernel, Sale(CustomerN, month.AddDays(9), Services(1m, 100.00m)));
        }

        foreach (var month in Months(M(2025, 7), M(2026, 10)))
        {
            Run(kernel, File(Kmd, month));
            Run(kernel, File(Vd, month));
        }

        return kernel;
    }

    /// <summary>Makes the next number of <paramref name="series"/> (prefix <paramref name="prefix"/>) <paramref name="next"/>, so documents carry the spec's numbers.</summary>
    public static void NextNumber(InMemoryKernel kernel, string series, string prefix, long next) =>
        kernel.DefineNumberSeries(new NumberSeriesDefinition(series, prefix, 0), lastSequence: next - 1, company: Company);

    /// <summary>Posts a sales invoice numbered <c>SI-{no}</c>.</summary>
    public static ExecutionResult PostSi(InMemoryKernel kernel, int no, Command sale)
    {
        NextNumber(kernel, EstonianNumberSeries.SalesInvoice, "SI-", no);
        return Run(kernel, sale);
    }

    /// <summary>Posts a sales credit memo numbered <c>SC-{no}</c>.</summary>
    public static ExecutionResult PostSc(InMemoryKernel kernel, int no, Command credit)
    {
        NextNumber(kernel, EstonianNumberSeries.SalesCreditMemo, "SC-", no);
        return Run(kernel, credit);
    }

    /// <summary>The tax period reader of the default company at <paramref name="today"/>.</summary>
    public static TaxReturnReader ReaderAt(InMemoryKernel kernel, DateOnly today) =>
        new(kernel.Catalog, new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer()) { Today = today });

    public static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    public static IReadOnlyList<TaxPeriodSummary> Periods(InMemoryKernel kernel, DateOnly today) => Wait(ReaderAt(kernel, today).PeriodsAsync(Ct));

    public static TaxPeriodDetail Detail(InMemoryKernel kernel, string code, DateOnly start, DateOnly? today = null) =>
        Wait(ReaderAt(kernel, today ?? Dec4).PeriodAsync(code, start, Ct));

    /// <summary>A list row as JSON (code, start, end, due, status, overdue, ended, required).</summary>
    public static string RowJson(TaxPeriodSummary r) =>
        Json(new { r.ReturnCode, r.Start, r.End, r.DueDate, Status = r.Status.ToString(), r.Overdue, r.Ended, r.Required });

    /// <summary>The rows of <paramref name="codes"/> as JSON, in the reader's order.</summary>
    public static string[] RowsOf(IEnumerable<TaxPeriodSummary> rows, params string[] codes) =>
        [.. rows.Where(r => codes.Contains(r.ReturnCode)).Select(RowJson)];

    /// <summary>The (code, start) of each row of <paramref name="codes"/>, in the reader's order.</summary>
    public static (string Code, DateOnly Start)[] Keys(IEnumerable<TaxPeriodSummary> rows, params string[] codes) =>
        [.. rows.Where(r => codes.Contains(r.ReturnCode)).Select(r => (r.ReturnCode, r.Start))];

    /// <summary>The expected monthly row of a period due one month after its end on the 20th.</summary>
    public static string MonthRow(string code, DateOnly start, TaxPeriodStatus status, bool overdue, bool ended, bool required = true) =>
        Json(new
        {
            ReturnCode = code,
            Start = start,
            End = start.AddMonths(1).AddDays(-1),
            DueDate = (DateOnly?)Due(start),
            Status = status.ToString(),
            Overdue = overdue,
            Ended = ended,
            Required = required,
        });

    /// <summary>The due date of a monthly period: the 20th of the month after it.</summary>
    public static DateOnly Due(DateOnly start) => new DateOnly(start.Year, start.Month, 20).AddMonths(1);

    /// <summary>Closes the accounting period starting <paramref name="start"/> (simulated first: both must agree) and returns its warnings.</summary>
    public static IReadOnlyList<TypedError> Close(InMemoryKernel kernel, DateOnly start)
    {
        var close = new ClosePeriod(Id(), start);
        var preview = Simulate(kernel, close);
        var executed = Run(kernel, close);
        Assert.Equal(Json(preview.Events.Select(e => e.Event)), Json(executed.Events.Select(e => e.Event)));
        return Assert.Single(executed.Events.Select(e => e.Event).OfType<PeriodClosed>()).Warnings ?? [];
    }

    /// <summary>The <c>vat.period-not-filed</c> warnings as (return code, period start).</summary>
    public static (string Code, string Start)[] NotFiled(IEnumerable<TypedError> warnings) =>
        [.. warnings.Where(w => w.Code == TaxReturnErrors.PeriodNotFiled).Select(w => (w.Args!["returnCode"], w.Args["periodStart"]))];

    /// <summary>The stream of a return's first period for a company, <c>tax-return-start/{company}:{returnCode}</c> (decision 13).</summary>
    public static StreamId StartStream(CompanyId company, string returnCode) =>
        new(TaxReturnStreams.StartCategory, string.Create(CultureInfo.InvariantCulture, $"{company.Value:D}:{returnCode}"));

    /// <summary>The stream of a company's posting month in the late-lines index (decision 16).</summary>
    public static StreamId LateLinesStream(CompanyId company, DateOnly month) =>
        new(TaxReturnStreams.LateLinesCategory, TaxReturnStreams.MonthKey(company, month));

    /// <summary>The late-lines row of the default company's posting month (null when nothing is late in it).</summary>
    public static TaxLateLinesRow? LateLines(InMemoryKernel kernel, DateOnly month) => kernel.State<TaxLateLinesRow>(LateLinesStream(Company, month));

    /// <summary>The <c>vat.first-period-set</c> events of a result with their streams.</summary>
    public static (StreamId Stream, TaxFirstPeriodSet Event)[] FirstPeriodSets(ExecutionResult result) =>
        [.. result.Events.Where(e => e.Event is TaxFirstPeriodSet).Select(e => (e.Stream, (TaxFirstPeriodSet)e.Event))];

    public static SetTaxFirstPeriod SetFirst(string returnCode, DateOnly firstPeriod) => new(Id(), returnCode, firstPeriod);

    /// <summary>The record read <c>tax-return-start</c> of <paramref name="returnCode"/> for the default company.</summary>
    public static TaxReturnStartView? StartRecord(InMemoryKernel kernel, string returnCode, CompanyId? company = null)
    {
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == TaxReturnReadNames.Start);
        var scope = new ReadScope(TestContexts.Default.Tenant, company ?? Company, kernel, kernel, kernel.Explainer());
        var snapshot = Wait(record.Read(scope, returnCode, Ct));
        return snapshot is null ? null : Assert.IsType<TaxReturnStartView>(snapshot.Values);
    }

    /// <summary>The dates (yyyy-MM-dd) named in an argument, in the order written.</summary>
    public static DateOnly[] DatesIn(string? text) =>
        [.. DateRegex().Matches(text ?? "").Select(m => DateOnly.ParseExact(m.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture))];

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}")]
    private static partial Regex DateRegex();

    /// <summary>The one warning of <paramref name="code"/> among <paramref name="warnings"/>.</summary>
    public static TypedError OneWarning(IEnumerable<TypedError> warnings, string code) => Assert.Single(warnings, w => w.Code == code);

    /// <summary>The <c>vat.before-first-period</c> warnings of <paramref name="returnCode"/>.</summary>
    public static TypedError[] BeforeFirst(IEnumerable<TypedError> warnings, string returnCode) =>
        [.. warnings.Where(w => w.Code == TaxReturnErrors.BeforeFirstPeriod && w.Args?.GetValueOrDefault("returnCode") == returnCode)];

    /// <summary>The args of a <c>vat.before-first-period</c> warning as the spec lists them.</summary>
    public static string BeforeFirstArgs(string returnCode, string documentNo, DateOnly taxDate, DateOnly firstPeriod, string? reverses = null)
    {
        var args = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["documentNo"] = documentNo,
            ["firstPeriod"] = ErrorArgs.Date(firstPeriod),
            ["returnCode"] = returnCode,
            ["taxDate"] = ErrorArgs.Date(taxDate),
        };
        if (reverses is not null)
        {
            args["reverses"] = reverses;
        }

        return Json(args);
    }

    /// <summary>A warning's args as canonical JSON with sorted keys (compare with <see cref="BeforeFirstArgs"/>).</summary>
    public static string SortedArgs(TypedError warning) =>
        Json(new SortedDictionary<string, string>(warning.Args!.ToDictionary(), StringComparer.Ordinal));

    /// <summary>The log length and every stream's state, to prove a command or read wrote nothing.</summary>
    public static (int Log, string States) Snapshot(InMemoryKernel kernel) => (kernel.Log.Count, StatesJson(kernel));
}

/// <summary>
/// A state store that records every stream and list the reader asks for, over another store: the read set of a preview
/// (decision 16, VH77c: month M's preview reads month M's late-lines stream and no other month's).
/// </summary>
public sealed class RecordingStateStore(IStateStore inner) : IStateStore
{
    private readonly Lock _gate = new();
    private readonly List<StreamId> _streams = [];
    private readonly List<(string Category, string Prefix)> _lists = [];

    public IReadOnlyList<StreamId> Streams
    {
        get
        {
            lock (_gate)
            {
                return [.. _streams];
            }
        }
    }

    public IReadOnlyList<(string Category, string Prefix)> Lists
    {
        get
        {
            lock (_gate)
            {
                return [.. _lists];
            }
        }
    }

    public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _streams.Add(stream);
        }

        return inner.GetStateAsync(tenant, stream, cancellationToken);
    }

    public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _lists.Add((category, keyPrefix));
        }

        return inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);
    }

    public Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default) =>
        inner.ListIndexAsync(tenant, read, cancellationToken);

    public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) =>
        inner.LastNumberAsync(tenant, company, series, cancellationToken);
}
