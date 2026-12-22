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
/// Stands in front of T-AR's format <c>t-xbrl</c> and notes every input the core gives it (docs/specs/annual-report.md E14).
/// Only the test reads the notes; the answers depend on the input alone, as a format's must.
/// </summary>
public sealed class ProbeFormatModule : IModule
{
    private readonly ConcurrentQueue<AnnualReportFormatInput> _inputs = new();

    public string Name => "test-annual-report-probe";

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
            return format.Write(input);
        }
    }
}

/// <summary>
/// What the core gives a report file format and does with its answer (docs/specs/annual-report.md, errata of 22 Dec 2026,
/// #822), with the test definition T-AR: AR80, the company's base currency.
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
}
