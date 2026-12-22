using System.Collections.Concurrent;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArFilingData;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>
/// Stands in front of T-AR's format <c>t-xbrl</c>, notes every input the core gives it (docs/specs/annual-report.md E14) and
/// adds <see cref="Warnings"/> to every answer (E18). Only the test reads the notes; the answers depend on the input alone,
/// as a format's must.
/// </summary>
public sealed class ProbeFormatModule : IModule
{
    private readonly ConcurrentQueue<AnnualReportFormatInput> _inputs = new();

    public string Name => "test-annual-report-probe";

    /// <summary>What the format warns about in every answer; nothing unless a test says so.</summary>
    public IReadOnlyList<TypedError> Warnings { get; init; } = [];

    /// <summary>The inputs noted since the last call, oldest first; fails when the format was not asked at all.</summary>
    public AnnualReportFormatInput[] TakeInputs()
    {
        var taken = _inputs.ToArray();
        _inputs.Clear();
        Assert.NotEmpty(taken);
        return taken;
    }

    public void Register(IModuleBuilder builder) => builder.Provide(AnnualReportSlots.Format, new Formats(this));

    private sealed class Formats(ProbeFormatModule probe) : IChainedProvider<AnnualReportFormatRequest, IAnnualReportFormat?>
    {
        public IAnnualReportFormat? Provide(AnnualReportFormatRequest request, IAnnualReportFormat? previous, IReadContext reads) =>
            previous is null ? null : new Probe(probe, previous);
    }

    private sealed class Probe(ProbeFormatModule probe, IAnnualReportFormat format) : IAnnualReportFormat
    {
        public string Code => format.Code;

        public AnnualReportFormatResult Write(AnnualReportFormatInput input)
        {
            probe._inputs.Enqueue(input);
            return format.Write(input) with { Warnings = probe.Warnings };
        }
    }
}

/// <summary>
/// What the core gives a report file format and does with its answer (docs/specs/annual-report.md, errata of 22 Dec 2026,
/// #822), with the test definition T-AR: AR80, the company's base currency; AR82, the format's warnings.
/// </summary>
public sealed class ArFormatContractTests
{
    /// <summary>T-AR's company with another base currency and one general journal: 2500.00 of share capital paid in.</summary>
    private static InMemoryKernel CompanyIn(string currency, ProbeFormatModule probe)
    {
        var setup = new ArSetup(Extra: [probe]);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(ArModules(setup)), new TestClock(LaterAt));
        Run(kernel, [.. SetupCommands(setup, DefaultContext).Select(c => c is CreateCompany create ? create with { BaseCurrency = currency } : c)]);
        Run(
            kernel,
            new DefineNumberSeries(Id(), LedgerNumberSeries.Journal, "GJ-", 0),
            new PostJournal(Id(), D(1, 5), "Share capital", [new JournalLineInput(Bank, 2500.00m), new JournalLineInput(Capital, -2500.00m)]));
        return kernel;
    }

    [Theory]
    [InlineData("EUR")]
    [InlineData("SEK")]
    [InlineData("USD")]
    public async Task AR80_the_format_gets_the_companys_base_currency_and_the_core_does_not_judge_it(string currency)
    {
        // [SCENARIO] AR80: the read, the simulated filing and the executed one each ask the format, with the same currency.
        var probe = new ProbeFormatModule();
        var kernel = CompanyIn(currency, probe);

        var preview = await Ar1(kernel);

        Assert.All(probe.TakeInputs(), input => Assert.Equal(currency, input.Currency));
        Assert.Empty(Codes(preview.Errors));
        Assert.Equal([AnnualReportErrors.NoComparatives, AnnualReportErrors.YearNotClosed], SortedCodes(preview.Warnings));
        Assert.Equal(2500.00m, Current(preview, "CASH"));
        Assert.NotNull(preview.File);

        var filing = CommandPlan.Of(FilingOf(preview.File.Sha256));
        var simulated = kernel.Simulate(DefaultContext, filing);
        Assert.All(probe.TakeInputs(), input => Assert.Equal(currency, input.Currency));
        var executed = kernel.Execute(DefaultContext, filing);
        Assert.All(probe.TakeInputs(), input => Assert.Equal(currency, input.Currency));

        Assert.Empty(Codes(simulated.Errors));
        Assert.Equal(preview.File.Content, Filed(executed).Content);
    }

    /// <summary>AR82's two warnings. The codes are not in alphabetical order, so a sorted list is not the format's order.</summary>
    private static readonly TypedError[] Cautions =
    [
        new("t.second-look", "Look at the file twice.", field: "definition", rule: "second-look"),
        new("t.first-look", "Look at the file.", field: "definition", rule: "first-look", args: new Dictionary<string, string> { ["what"] = "cash" }),
    ];

    private static ArSetup Setup(bool warn, bool refuse = false) =>
        new(new ArModuleOptions { RefuseFormat = refuse }, Extra: warn ? [new ProbeFormatModule { Warnings = Cautions }] : []);

    [Fact]
    public async Task AR82_the_formats_warnings_come_after_the_reads_own_and_change_neither_the_file_nor_the_filing()
    {
        // [SCENARIO] AR82, with a file: the same books with and without the two warnings.
        var quiet = Givens(Setup(warn: false));
        var kernel = Givens(Setup(warn: true));

        var without = await Ar1(quiet);
        var preview = await Ar1(kernel);

        Assert.Equal([AnnualReportErrors.NoComparatives, AnnualReportErrors.YearNotClosed], SortedCodes(without.Warnings));
        Assert.Equal(Json(without.Warnings.Concat(Cautions)), Json(preview.Warnings));
        Assert.Empty(Codes(preview.Errors));
        Assert.NotNull(preview.File);
        Assert.Equal(without.File, preview.File);
        Assert.Equal(
            Filed(SimulateThenFile(quiet, FilingOf(preview.File.Sha256))),
            Filed(SimulateThenFile(kernel, FilingOf(preview.File.Sha256))));
    }

    [Theory]
    [InlineData(true, TestXbrlFormat.Refused)]
    [InlineData(false, AnnualReportErrors.AccountUnmapped)]
    public async Task AR82_the_formats_warnings_come_also_when_there_is_no_file(bool refuse, string code)
    {
        // [SCENARIO] AR82: the format refuses (AR35); the report has an error of its own (AR30).
        var without = await Ar1(Books(warn: false));
        var preview = await Ar1(Books(warn: true));

        Assert.Equal([code], Codes(preview.Errors));
        Assert.Null(preview.File);
        Assert.NotEmpty(without.Warnings);
        Assert.Equal(Json(without.Warnings.Concat(Cautions)), Json(preview.Warnings));

        InMemoryKernel Books(bool warn)
        {
            var kernel = Givens(Setup(warn, refuse));
            if (!refuse)
            {
                Run(kernel, Account("1700", "Equipment", AccountCategory.Asset), Entry(Id(), End2026, "EQ-1", new("1700", 100.00m), new(Bank, -100.00m)));
            }

            return kernel;
        }
    }
}
