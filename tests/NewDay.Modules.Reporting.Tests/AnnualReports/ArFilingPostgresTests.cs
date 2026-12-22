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

    /// <summary>The spec's givens on a database of their own; <paramref name="with2025"/>: AR6's, 2025 with E0 and closed.</summary>
    private async Task<PostgresKernel> SeededAsync(bool with2025 = false)
    {
        var clock = new TestClock(SetupAt);
        var setup = new ArSetup(FiscalYear2025: with2025, Close2025: with2025);
        var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), ArModules(setup), new PostgresKernelOptions { Time = clock }, Ct);
        await GivenAsync(kernel, SetupCommands(setup, TestContexts.Default));
        clock.Now = E7At;
        await GivenAsync(kernel, [.. with2025 ? [E0()] : Array.Empty<Command>(), .. Entries(), E7(), .. YearEndLedgerData.CloseMonths(11), new SetLedgerSetup(Id(), YearEndResultAccount: Retained)]);
        if (with2025)
        {
            await GivenAsync(kernel, [.. YearEndLedgerData.CloseMonths(11, 2025), new CloseFiscalYear(Id(), Y2025)]);
        }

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

    [Fact]
    public async Task AR65_with_the_prior_year_from_the_books_the_filing_keeps_the_previews_bytes_on_postgres()
    {
        // [SCENARIO] AR65 over AR6's books on PostgreSQL: 2025 booked and closed. The read sums the journal, the handler
        // reads LedgerBalances; both columns must come out the same, to the byte (decision 8).
        await using var kernel = await SeededAsync(with2025: true);
        var file = await CurrentAsync(kernel);

        var filed = Filed(await FileAsync(kernel, FilingOf(file.Sha256)));

        Assert.Equal(Bytes(file), Bytes(new AnnualReportFile(filed.FileName, filed.MediaType, filed.Content, filed.Sha256)));
        Assert.Equal(file.Sha256, filed.Sha256);
        var facts = FactSet(filed.Content);
        Assert.Superset(
            new HashSet<string>(StringComparer.Ordinal)
            {
                "t:Cash@PY_END=100.00", "t:Assets@PY_END=100.00", "t:YearResult@PY_END=100.00", "t:LiabilitiesAndEquity@PY_END=100.00", "t:OtherIncome@PY=100.00", "t:Profit@PY=100.00",
                "t:Cash@CY_END=3040.00", "t:Retained@CY_END=100.00", "t:Profit@CY=400.00",
            },
            facts);
    }

    [Fact]
    public async Task AR68_a_filing_racing_a_posting_never_keeps_a_file_that_misses_a_posting_committed_before_it()
    {
        // [INVARIANT] AR68 under concurrency, as YE31 does it: record-filing 2026 with the preview's hash and a journal of
        // 31 Dec 2026 (4100 +50.00 / 1000 -50.00) at once. Either the filing came first, with the old file, or the journal
        // did and the filing is refused. The two write different streams, so only the ledger read can keep them apart.
        const int rounds = 8;
        for (var round = 0; round < rounds; round++)
        {
            await using var kernel = await SeededAsync();
            await GivenAsync(kernel, new DefineNumberSeries(Id(), LedgerNumberSeries.Journal, "GJ-", 0));
            var old = await CurrentAsync(kernel);
            var filing = FilingOf(old.Sha256);
            var journal = new PostJournal(Id(), End2026, "Late salary", [new JournalLineInput(Salaries, 50.00m), new JournalLineInput(Bank, -50.00m)]);
            using var barrier = new Barrier(2);
            Task<ExecutionResult> Racer(Command command, int delay) => Task.Run(
                async () =>
                {
                    barrier.SignalAndWait(Ct);
                    await Task.Delay(delay, Ct);
                    return await FileAsync(kernel, command);
                },
                Ct);

            // Even rounds give the filing a head start, odd rounds the journal, so both orders come up.
            var filingTask = Racer(filing, round % 2 == 0 ? 0 : 2 * round);
            var journalTask = Racer(journal, round % 2 == 0 ? 2 * round : 0);
            var both = Task.WhenAll(filingTask, journalTask);
            Assert.True(await Task.WhenAny(both, Task.Delay(TimeSpan.FromSeconds(60), Ct)) == both, $"Round {round}: the plans did not finish (deadlock?).");

            var filed = await filingTask;
            var posted = await journalTask;
            Assert.True(posted.Committed && posted.Succeeded, $"Round {round}: a filing locks nothing, so the journal must commit: {Json(posted.Errors)}");
            TestContext.Current.TestOutputHelper?.WriteLine($"Round {round}: {(filed.Committed ? "filed first" : "posted first")}");
            var now = await CurrentAsync(kernel);
            Assert.NotEqual(old.Sha256, now.Sha256);
            if (filed.Committed)
            {
                var kept = Assert.Single(await FilingsAsync(kernel));
                Assert.Equal((old.Content, old.Sha256), (kept.Content, kept.Sha256));
                var filedAt = await PositionAsync(kernel, filed, filing);
                var postedAt = await PositionAsync(kernel, posted, journal);
                Assert.True(filedAt < postedAt, $"Round {round}: filed at {filedAt} with a file that misses the journal committed at {postedAt}.");
            }
            else
            {
                AssertError(Assert.Single(filed.Errors), AnnualReportErrors.FileChanged, "expectedHash", "file-unchanged", ("expected", old.Sha256), ("actual", now.Sha256));
                Assert.Empty(await FilingsAsync(kernel));
            }
        }
    }

    /// <summary>
    /// Where the command's first event is in the log. The posting waits on the calendar lock the filing's commit holds
    /// (and the other way round), so the positions of the two are in commit order.
    /// </summary>
    private static async Task<long> PositionAsync(PostgresKernel kernel, ExecutionResult result, Command command) =>
        (await kernel.ReadStreamAsync(Tenant, result.Events[0].Stream, Ct)).Where(e => e.CommandId == command.CommandId).Min(e => e.Position);
}
