using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArFilingData;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>
/// docs/specs/annual-report.md AR65, AR68, AR70 and AR71 on the PostgreSQL kernel (Testcontainers; needs Docker): the
/// handler's hash equals the preview's, a retry and a race never lose or repeat a filing number, and a rebuild gives the
/// same state.
/// </summary>
public sealed class ArFilingPostgresTests(ReportingPostgres postgres) : IClassFixture<ReportingPostgres>
{
    private static async Task GivenAsync(PostgresKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await FileAsync(kernel, command);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        }
    }

    private static Task<ExecutionResult> FileAsync(PostgresKernel kernel, Command command) =>
        kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);

    private static ReadScope ScopeOf(PostgresKernel kernel) =>
        new(Tenant, Company, kernel, kernel.ReadModels, new ExplainService(kernel.Catalog, kernel))
        {
            Committed = kernel,
            Rules = ReadSideRules.For(kernel.Catalog, kernel, TestContexts.Default),
            Today = On,
        };

    private static async Task<AnnualReportFile> CurrentAsync(PostgresKernel kernel) =>
        (await new AnnualReportReader(ScopeOf(kernel)).GetAsync(Definition, Y2026, On, null, Ct)).File
        ?? throw new Xunit.Sdk.XunitException("The givens must give a file.");

    private static async Task<AnnualReportFiledByHand[]> FilingsAsync(PostgresKernel kernel) =>
        [.. (await kernel.ReadStreamAsync(Tenant, YearStream(), Ct)).Select(e => Assert.IsType<AnnualReportFiledByHand>(e.Event))];

    /// <summary>The spec's givens on a database of their own.</summary>
    private async Task<PostgresKernel> SeededAsync()
    {
        var clock = new TestClock(SetupAt);
        var setup = new ArSetup();
        var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), ArModules(setup), new PostgresKernelOptions { Time = clock }, Ct);
        await GivenAsync(kernel, SetupCommands(setup, TestContexts.Default));
        clock.Now = E7At;
        await GivenAsync(kernel, [.. Entries(), E7(), .. YearEndLedgerData.CloseMonths(11), new SetLedgerSetup(Id(), YearEndResultAccount: Retained)]);
        clock.Now = LaterAt;
        return kernel;
    }

    [Fact]
    public async Task AR65_AR68_AR70_AR71_on_postgres_the_filing_keeps_the_previews_file_and_a_retry_adds_nothing()
    {
        // [SCENARIO] AR65, AR68, AR70, AR71 on PostgreSQL.
        await using var kernel = await SeededAsync();
        var file = await CurrentAsync(kernel);
        var command = FilingOf(file.Sha256);
        var simulated = await kernel.SimulateAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.Empty(await FilingsAsync(kernel));

        var first = Filed(await FileAsync(kernel, command));
        var retry = await FileAsync(kernel, command);
        await GivenAsync(kernel, LatePosting());
        var stale = await FileAsync(kernel, FilingOf(file.Sha256));
        var changed = await CurrentAsync(kernel);
        var second = Filed(await FileAsync(kernel, FilingOf(changed.Sha256)));

        Assert.Equal(new AnnualReportFiledByHand("T-AR", new DateOnly(2020, 1, 1), Y2026, End2026, On, 1, "t-TEST-0001-2026.xbrl", "application/xml", file.Content, file.Sha256), first);
        Assert.Equal(first, Assert.IsType<AnnualReportFiledByHand>(Assert.Single(simulated.Events).Event));
        Assert.True(retry.Duplicate);
        AssertError(Assert.Single(stale.Errors), AnnualReportErrors.FileChanged, "expectedHash", "file-unchanged", ("expected", file.Sha256), ("actual", changed.Sha256));
        Assert.Equal((2, changed.Content), (second.FilingNo, second.Content));
        Assert.Equal([first, second], await FilingsAsync(kernel));

        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == AnnualReportReadNames.Year);
        var view = Assert.IsType<AnnualReportYearView>((await record.Read(ScopeOf(kernel), RecordId, Ct))!.Values);
        Assert.Equal([file, changed], view.Filings.Select(f => f.File));
        var year = (await new AnnualReportReader(ScopeOf(kernel)).ListAsync(Ct)).FiscalYears.Single(y => y.Start == Y2026);
        Assert.Equal([(1, file.Sha256), (2, changed.Sha256)], year.Filings.Select(f => (f.FilingNo, f.Sha256)));
        Assert.Equal(changed.Sha256, year.LatestHash);
    }

    [Fact]
    public async Task Racing_filings_get_different_numbers_without_a_gap_and_a_racing_retry_files_once()
    {
        // [INVARIANT] Filing numbers are 1, 2, … per year under concurrency and retries: two filings and a double click of a third.
        await using var kernel = await SeededAsync();
        var hash = (await CurrentAsync(kernel)).Sha256;
        var twice = FilingOf(hash);
        Command[] racers = [FilingOf(hash), FilingOf(hash), twice, twice];
        using var barrier = new Barrier(racers.Length);

        var results = await Task.WhenAll(racers.Select(c => Task.Run(
            () =>
            {
                barrier.SignalAndWait(Ct);
                return FileAsync(kernel, c);
            },
            Ct)));

        Assert.All(results, r => Assert.True(r.Succeeded, Json(r.Errors)));
        Assert.Equal([1, 2, 3], (await FilingsAsync(kernel)).Select(f => f.FilingNo));
        Assert.Equal(Filed(results[2]).FilingNo, Filed(results[3]).FilingNo);
        Assert.Equal(3, results.Select(r => Filed(r).FilingNo).Distinct().Count());
    }

    [Fact]
    public async Task Rebuilding_the_projections_gives_the_same_year()
    {
        // [INVARIANT] Replay equals state on PostgreSQL, files included.
        await using var kernel = await SeededAsync();
        var file = await CurrentAsync(kernel);
        await GivenAsync(kernel, FilingOf(file.Sha256), FilingOf(file.Sha256));
        var before = await kernel.StateAsync<AnnualReportYearState>(YearStream(), Ct);
        Assert.Equal([(1, file), (2, file)], before!.Filings.Select(f => (f.FilingNo, f.File)));

        await kernel.RebuildProjectionsAsync(Ct);

        Assert.Equal(Json(before), Json(await kernel.StateAsync<AnnualReportYearState>(YearStream(), Ct)));
    }
}
