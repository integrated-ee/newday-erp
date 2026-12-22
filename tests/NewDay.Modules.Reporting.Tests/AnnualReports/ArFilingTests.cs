using System.Globalization;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArFilingData;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>What the tests of <c>annual-report.record-filing</c> share (docs/specs/annual-report.md section 7).</summary>
public static class ArFilingData
{
    /// <summary>A hash no file has.</summary>
    public const string OtherHash = "sha256:0000000000000000000000000000000000000000000000000000000000000000";

    public const string RecordId = "T-AR:2026-01-01";

    public static readonly DateOnly End2026 = new(2026, 12, 31);

    public static StreamId YearStream(DateOnly? start = null) => AnnualReportStreams.Year(Company, Definition, start ?? Y2026);

    public static RecordAnnualReportFiling FilingOf(string hash, DateOnly? on = null, Guid? id = null, DateOnly? year = null, string definition = ArTestData.Definition) =>
        new(id ?? Id(), definition, year ?? Y2026, on ?? On, hash);

    /// <summary>The hash of the preview a person reads now.</summary>
    public static async Task<AnnualReportFile> CurrentFileAsync(InMemoryKernel kernel, DateOnly? on = null) =>
        (await Ar1(kernel, on)).File ?? throw new Xunit.Sdk.XunitException("The givens must give a file.");

    /// <summary>A December posting that changes the 2026 report (4100 +50.00 / 1000 −50.00).</summary>
    public static PostTestEntry LatePosting(string documentNo = "GJ-LATE") =>
        Entry(Id(), End2026, documentNo, new(Salaries, 50.00m, Dept: "ADMIN"), new(Bank, -50.00m));

    /// <summary>
    /// K3 for the filing: the simulation writes nothing and returns the same events (whole content), streams and errors as
    /// the execution. Returns the executed result.
    /// </summary>
    public static ExecutionResult SimulateThenFile(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        context ??= TestContexts.Default;
        var logged = kernel.Log.Count;
        var simulated = kernel.Simulate(context, CommandPlan.Of(command));
        Assert.Equal(logged, kernel.Log.Count);
        Assert.False(simulated.Committed);
        var executed = kernel.Execute(context, CommandPlan.Of(command));
        Assert.Equal(Json(simulated.Events.Select(e => new { Stream = e.Stream.ToString(), Event = Json((object)e.Event) })), Json(executed.Events.Select(e => new { Stream = e.Stream.ToString(), Event = Json((object)e.Event) })));
        Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
        return executed;
    }

    /// <summary>The filing event of a committed result; fails unless it is the only event.</summary>
    public static AnnualReportFiledByHand Filed(ExecutionResult result)
    {
        Assert.True(result.Committed && result.Succeeded, "The filing must commit; got " + Json(result.Errors));
        return Assert.IsType<AnnualReportFiledByHand>(Assert.Single(result.Events).Event);
    }

    /// <summary>The single error of a refused filing that wrote nothing.</summary>
    public static TypedError Refused(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var logged = kernel.Log.Count;
        var result = SimulateThenFile(kernel, command, context);
        Assert.False(result.Committed);
        Assert.Equal(logged, kernel.Log.Count);
        Assert.Null(kernel.State<AnnualReportYearState>(YearStream()));
        return Assert.Single(result.Errors);
    }
}

/// <summary>
/// docs/specs/annual-report.md section 7, AR65–AR71 (#89, increment C) and decision 17, in memory: the filing command, its
/// event with the exact file, its typed refusals, and what the reads show of it. Every scenario also proves K3.
/// </summary>
public sealed class ArFilingTests
{
    // ---- AR65: the filing ------------------------------------------------------------------------------------------

    [Fact]
    public async Task AR65_recording_the_filing_keeps_exactly_the_file_the_person_downloaded()
    {
        // [SCENARIO] AR65: the preview's on and hash; the handler computes the same file (decision 8).
        var kernel = Givens();
        var file = await CurrentFileAsync(kernel);

        var result = SimulateThenFile(kernel, FilingOf(file.Sha256));

        var filed = Filed(result);
        Assert.Equal(YearStream(), result.Events[0].Stream);
        Assert.Equal("annual-report.year/" + Company.Value.ToString("D", CultureInfo.InvariantCulture) + ":T-AR:2026-01-01", result.Events[0].Stream.ToString());
        Assert.Equal(new AnnualReportFiledByHand("T-AR", new DateOnly(2020, 1, 1), Y2026, End2026, On, 1, "t-TEST-0001-2026.xbrl", "application/xml", file.Content, file.Sha256), filed);
        Assert.Equal(filed.Sha256, AnnualReportFile.Of(filed.FileName, filed.MediaType, filed.Content).Sha256);
        Assert.Contains("<t:Cash contextRef=\"CY_END\" unitRef=\"EUR\" decimals=\"2\">2940.00</t:Cash>", filed.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AR65_the_filing_uses_the_version_in_force_on_the_filing_date()
    {
        // Decision 11 with AR65: version 2027-01-01 (no RETAINED line) applies on 15 Mar 2027; the event names it.
        var kernel = Givens(new ArSetup(new ArModuleOptions { WithVersion2027 = true }));
        var preview = await Ar1(kernel);
        Assert.Equal(new DateOnly(2027, 1, 1), preview.Version);

        var filed = Filed(SimulateThenFile(kernel, FilingOf(preview.File!.Sha256)));

        Assert.Equal((new DateOnly(2027, 1, 1), preview.File.Content), (filed.Version, filed.Content));
    }

    [Fact]
    public async Task AR65_the_file_filed_counts_the_company_mapping_the_entered_comparatives_and_leaves_the_year_end_close_out()
    {
        // Decision 8: the handler's four legs over IReadContext.LedgerBalances with everything that shapes the file at once.
        var kernel = Givens();
        Run(kernel,
            new SetAnnualReportMapping(Id(), Definition, [new(Retained, "CAPITAL")]),
            new SetAnnualReportComparatives(Id(), Definition, Y2026, Y2025,
            [
                new("CASH", 900.00m), new("PAYABLES", 200.00m), new("CAPITAL", 600.00m), new("RESULT", 100.00m), new("REVENUE", 1000.00m), new("MATERIALS", -900.00m),
            ]),
            new CloseFiscalYear(Id(), Y2026));
        var file = await CurrentFileAsync(kernel);
        Assert.Contains("contextRef=\"PY_END\"", file.Content, StringComparison.Ordinal);

        var filed = Filed(SimulateThenFile(kernel, FilingOf(file.Sha256)));

        Assert.Equal((file.Content, file.Sha256), (filed.Content, filed.Sha256));
    }

    [Fact]
    public async Task AR65_the_comparatives_from_the_books_are_in_the_file_filed()
    {
        // Decision 8's prior legs: 2025 in the books and closed.
        var kernel = Givens(new ArSetup(FiscalYear2025: true, Close2025: true));
        var file = await CurrentFileAsync(kernel);
        Assert.Contains("contextRef=\"PY\"", file.Content, StringComparison.Ordinal);

        Assert.Equal(file.Content, Filed(SimulateThenFile(kernel, FilingOf(file.Sha256))).Content);
    }

    [Fact]
    public async Task AR65_the_day_after_the_years_last_day_is_early_enough()
    {
        // The boundary of AR67: on 2027-01-01 is after 2026-12-31.
        var kernel = Givens();
        var on = new DateOnly(2027, 1, 1);
        var file = await CurrentFileAsync(kernel, on);

        Assert.Equal(on, Filed(SimulateThenFile(kernel, FilingOf(file.Sha256, on))).On);
    }

    [Fact]
    public async Task A_retry_with_the_same_command_id_records_one_filing()
    {
        // Idempotent retry: the same commandId answers the first commit, also after the books changed.
        var kernel = Givens();
        var command = FilingOf((await CurrentFileAsync(kernel)).Sha256);
        var first = Filed(kernel.Execute(TestContexts.Default, CommandPlan.Of(command)));
        Run(kernel, LatePosting());

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(retry.Duplicate);
        Assert.Equal(first, Filed(retry));
        Assert.Single(kernel.Log, e => e.Event is AnnualReportFiledByHand);
        Assert.Single(kernel.State<AnnualReportYearState>(YearStream())!.Filings);
    }

    // ---- AR66–AR69: the refusals -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.System)]
    [InlineData(ActorKind.Plugin)]
    public async Task AR66_only_a_person_records_a_filing(ActorKind kind)
    {
        // [SCENARIO] AR66: an agent acting for a person is refused, and so are the system and a plugin; the person can.
        var kernel = Givens();
        var file = await CurrentFileAsync(kernel);
        var context = kind == ActorKind.Agent ? TestContexts.AgentForUser : TestContexts.Default with { Actor = new Actor("test-" + kind, kind) };

        var error = Refused(kernel, FilingOf(file.Sha256), context);

        AssertError(error, AnnualReportErrors.PersonRequired, null, "file-by-person");
        Assert.True(error.Args is null or { Count: 0 }, "person-required has no args: " + Json(error));
        Assert.Null(error.Suggestion);
        Assert.Equal(1, Filed(SimulateThenFile(kernel, FilingOf(file.Sha256))).FilingNo);
    }

    [Fact]
    public async Task AR67_a_year_that_has_not_ended_on_the_filing_date_is_refused()
    {
        // [SCENARIO] AR67: the hash is right for that date, so only the date refuses.
        var kernel = Givens();
        var file = await CurrentFileAsync(kernel, End2026);

        var error = Refused(kernel, FilingOf(file.Sha256, End2026));

        AssertError(error, AnnualReportErrors.YearNotEnded, "on", "year-ended", ("end", "2026-12-31"), ("on", "2026-12-31"));
        Assert.Null(error.Suggestion);
    }

    [Fact]
    public async Task AR68_a_posting_after_the_preview_refuses_the_old_hash()
    {
        // [SCENARIO] AR68: expected is what the person read, actual is what the books give now.
        var kernel = Givens();
        var read = await CurrentFileAsync(kernel);
        Run(kernel, LatePosting());
        var now = await CurrentFileAsync(kernel);
        Assert.NotEqual(read.Sha256, now.Sha256);

        var error = Refused(kernel, FilingOf(read.Sha256));

        AssertError(error, AnnualReportErrors.FileChanged, "expectedHash", "file-unchanged", ("expected", read.Sha256), ("actual", now.Sha256));
        Assert.Null(error.Suggestion);
        Assert.Equal(now.Content, Filed(SimulateThenFile(kernel, FilingOf(now.Sha256))).Content);
    }

    [Fact]
    public async Task AR68_a_mapping_changed_after_the_preview_refuses_the_old_hash_too()
    {
        // Decision 15: the mapping shapes the file, so a mapping change is a changed file.
        var kernel = Givens();
        var read = await CurrentFileAsync(kernel);
        Run(kernel, new SetAnnualReportMapping(Id(), Definition, [new(OtherIncome, "REVENUE"), new(Vat, "CAPITAL")]));

        Assert.Equal(AnnualReportErrors.FileChanged, Refused(kernel, FilingOf(read.Sha256)).Code);
    }

    [Fact]
    public async Task AR69_a_report_with_errors_is_refused_with_the_reads_errors()
    {
        // [SCENARIO] AR69: AR30's givens (1700 Equipment unmapped with 100.00).
        var kernel = Givens();
        Run(kernel, Account("1700", "Equipment", AccountCategory.Asset), Entry(Id(), End2026, "EQ-1", new("1700", 100.00m), new(Bank, -100.00m)));
        var preview = await Ar1(kernel);

        var error = Refused(kernel, FilingOf(OtherHash));

        AssertError(error, AnnualReportErrors.AccountUnmapped, "mapping", "account-mapped", ("account", "1700"), ("name", "Equipment"), ("amount", "100.00"), ("column", "current"));
        Assert.Equal("annual-report.set-mapping", error.Suggestion?.Command);
        Assert.Equal(Json(preview.Errors), Json(new[] { error }));
    }

    [Fact]
    public async Task AR69_every_error_of_the_report_is_answered_the_formats_too()
    {
        // The report computed now has errors, else those errors: two unmapped accounts, and a format that refuses (AR35).
        var kernel = Givens();
        Run(kernel,
            Account("1700", "Equipment", AccountCategory.Asset), Account("1800", "Software", AccountCategory.Asset),
            Entry(Id(), End2026, "EQ-1", new("1700", 100.00m), new("1800", 40.00m), new(Bank, -140.00m)));
        var refusing = Givens(new ArSetup(new ArModuleOptions { RefuseFormat = true }));

        foreach (var (books, count) in new[] { (kernel, 2), (refusing, 1) })
        {
            var preview = await Ar1(books);
            var result = SimulateThenFile(books, FilingOf(OtherHash));

            Assert.False(result.Committed);
            Assert.Equal(count, result.Errors.Count);
            Assert.Equal(Json(preview.Errors), Json(result.Errors));
        }
    }

    [Fact]
    public void An_unknown_definition_or_fiscal_year_is_refused()
    {
        // Commands: the definition is offered and the fiscal year starts on fiscalYearStart (a day inside the year does not).
        var kernel = Givens();

        AssertError(Refused(kernel, FilingOf(OtherHash, definition: "NOPE")), AnnualReportErrors.DefinitionUnknown, "definition", "definition-offered", ("definition", "NOPE"));
        var year = Refused(kernel, FilingOf(OtherHash, year: new DateOnly(2026, 2, 1)));
        AssertError(year, AnnualReportErrors.FiscalYearNotFound, "fiscalYearStart", "fiscal-year-exists", ("start", "2026-02-01"));
        Assert.Equal("company.open-fiscal-year", year.Suggestion?.Command);
    }

    [Fact]
    public void A_filing_date_before_the_first_version_is_refused()
    {
        // Errors table: annual-report.no-version applies to the filing. 2025 has ended on 30 Jun 2026, the only version starts in 2027.
        var kernel = Givens(new ArSetup(new ArModuleOptions { OnlyVersion2027 = true }, FiscalYear2025: true));

        var error = Refused(kernel, FilingOf(OtherHash, new DateOnly(2026, 6, 30), year: Y2025));

        AssertError(error, AnnualReportErrors.NoVersion, "on", "version-in-force", ("definition", "T-AR"), ("on", "2026-06-30"), ("first", "2027-01-01"));
    }

    [Fact]
    public async Task A_filing_of_one_company_is_not_in_another()
    {
        var kernel = Givens();
        var other = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")) };
        Filed(SimulateThenFile(kernel, FilingOf((await CurrentFileAsync(kernel)).Sha256)));

        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == AnnualReportReadNames.Year);

        Assert.NotNull(await record.Read(ArScope(kernel), RecordId, Ct));
        Assert.Null(await record.Read(ArScope(kernel, other), RecordId, Ct));
    }

    // ---- AR70: again ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task AR70_filing_again_gets_the_next_number_and_keeps_the_first_file()
    {
        // [SCENARIO] AR70: filed again unchanged (2), and again after the books changed (3); the first file stays as filed.
        var kernel = Givens();
        var first = await CurrentFileAsync(kernel);
        Filed(SimulateThenFile(kernel, FilingOf(first.Sha256)));

        var second = Filed(SimulateThenFile(kernel, FilingOf(first.Sha256, new DateOnly(2027, 3, 20))));
        Run(kernel, LatePosting());
        var changed = await CurrentFileAsync(kernel);
        var third = Filed(SimulateThenFile(kernel, FilingOf(changed.Sha256)));

        Assert.Equal((2, new DateOnly(2027, 3, 20), first.Sha256), (second.FilingNo, second.On, second.Sha256));
        Assert.Equal((3, changed.Content), (third.FilingNo, third.Content));
        var state = kernel.State<AnnualReportYearState>(YearStream())!;
        Assert.Equal([(1, first.Content), (2, first.Content), (3, changed.Content)], state.Filings.Select(f => (f.FilingNo, f.File.Content)));
    }

    [Fact]
    public async Task AR70_each_fiscal_year_numbers_its_own_filings()
    {
        // filingNo is 1, 2, … per year.
        var kernel = Givens(new ArSetup(FiscalYear2025: true, Close2025: true));
        var file2025 = (await Reader(kernel).GetAsync(Definition, Y2025, On, null, Ct)).File!;
        Filed(SimulateThenFile(kernel, FilingOf((await CurrentFileAsync(kernel)).Sha256)));

        var filed2025 = Filed(SimulateThenFile(kernel, FilingOf(file2025.Sha256, year: Y2025)));

        Assert.Equal((1, Y2025, new DateOnly(2025, 12, 31)), (filed2025.FilingNo, filed2025.FiscalYearStart, filed2025.FiscalYearEnd));
    }

    // ---- AR71: the reads ------------------------------------------------------------------------------------------

    [Fact]
    public async Task AR71_the_list_shows_the_years_filings_and_the_latest_hash()
    {
        // [SCENARIO] AR71: before, one and two filings; 2027 has none.
        var kernel = Givens();
        var file = await CurrentFileAsync(kernel);
        var before = (await Reader(kernel).ListAsync(Ct)).FiscalYears.Single(y => y.Start == Y2026);
        Assert.Empty(before.Filings);
        Assert.Null(before.LatestHash);

        Filed(SimulateThenFile(kernel, FilingOf(file.Sha256)));
        var once = (await Reader(kernel).ListAsync(Ct)).FiscalYears;
        Run(kernel, LatePosting());
        var changed = await CurrentFileAsync(kernel);
        Filed(SimulateThenFile(kernel, FilingOf(changed.Sha256, new DateOnly(2027, 4, 1))));
        var twice = (await Reader(kernel).ListAsync(Ct)).FiscalYears.Single(y => y.Start == Y2026);

        var year = once.Single(y => y.Start == Y2026);
        Assert.Equal([new AnnualReportFilingSummary("T-AR", 1, On, file.Sha256)], year.Filings);
        Assert.Equal(file.Sha256, year.LatestHash);
        Assert.Empty(once.Single(y => y.Start == new DateOnly(2027, 1, 1)).Filings);
        Assert.Equal([new AnnualReportFilingSummary("T-AR", 1, On, file.Sha256), new AnnualReportFilingSummary("T-AR", 2, new DateOnly(2027, 4, 1), changed.Sha256)], twice.Filings);
        Assert.Equal(changed.Sha256, twice.LatestHash);
    }

    [Fact]
    public async Task AR71_the_latest_filing_is_the_one_with_the_highest_number_whatever_its_date()
    {
        // Filing 1 is dated 1 April, filing 2 (another file) 20 March: a corrected upload recorded with its own date.
        var kernel = Givens();
        var april = new DateOnly(2027, 4, 1);
        var march = new DateOnly(2027, 3, 20);
        var first = await CurrentFileAsync(kernel, april);
        Filed(SimulateThenFile(kernel, FilingOf(first.Sha256, april)));
        Run(kernel, LatePosting());
        var second = await CurrentFileAsync(kernel, march);

        Filed(SimulateThenFile(kernel, FilingOf(second.Sha256, march)));

        var year = (await Reader(kernel).ListAsync(Ct)).FiscalYears.Single(y => y.Start == Y2026);
        Assert.NotEqual(first.Sha256, second.Sha256);
        Assert.Equal(second.Sha256, year.LatestHash);
        Assert.Equal([new AnnualReportFilingSummary("T-AR", 1, april, first.Sha256), new AnnualReportFilingSummary("T-AR", 2, march, second.Sha256)], year.Filings);
    }

    [Fact]
    public async Task AR71_the_filings_of_two_definitions_do_not_mix()
    {
        // Decision of 22 Dec 2026 (#89): the filing summary names its definition; each definition numbers its own filings.
        const string other = TestAnnualReportModule.OtherCode;
        var kernel = Givens(new ArSetup(new ArModuleOptions { WithOtherDefinition = true }));
        var file = await CurrentFileAsync(kernel);
        var otherFile = (await Reader(kernel).GetAsync(other, Y2026, On, null, Ct)).File!;
        Assert.NotEqual(file.Sha256, otherFile.Sha256);

        var first = Filed(SimulateThenFile(kernel, FilingOf(file.Sha256)));
        var otherFirst = Filed(SimulateThenFile(kernel, FilingOf(otherFile.Sha256, definition: other)));
        var second = Filed(SimulateThenFile(kernel, FilingOf(file.Sha256)));

        Assert.Equal([("T-AR", 1), (other, 1), ("T-AR", 2)], new[] { first, otherFirst, second }.Select(f => (f.Definition, f.FilingNo)));
        Assert.Equal(otherFile.Content, otherFirst.Content);
        var year = (await Reader(kernel).ListAsync(Ct)).FiscalYears.Single(y => y.Start == Y2026);
        Assert.Equal(
            [new AnnualReportFilingSummary("T-AR", 1, On, file.Sha256), new AnnualReportFilingSummary("T-AR", 2, On, file.Sha256)],
            year.Filings.Where(f => f.Definition == "T-AR"));
        Assert.Equal([new AnnualReportFilingSummary(other, 1, On, otherFile.Sha256)], year.Filings.Where(f => f.Definition == other));
        Assert.Equal(3, year.Filings.Count);
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == AnnualReportReadNames.Year);
        var view = Assert.IsType<AnnualReportYearView>((await record.Read(ArScope(kernel), other + ":2026-01-01", Ct))!.Values);
        Assert.Equal([otherFile], view.Filings.Select(f => f.File));
    }

    [Fact]
    public async Task AR71_the_year_record_carries_each_file_as_filed()
    {
        // [SCENARIO] AR71: the file filed stays downloadable byte for byte after the books changed.
        var kernel = Givens();
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == AnnualReportReadNames.Year);
        Assert.Equal((AnnualReportStreams.YearCategory, typeof(AnnualReportYearView)), (record.Category, record.ViewType));
        Assert.Null(await record.Read(ArScope(kernel), RecordId, Ct));
        var file = await CurrentFileAsync(kernel);
        Filed(SimulateThenFile(kernel, FilingOf(file.Sha256)));
        Run(kernel, LatePosting());
        var changed = await CurrentFileAsync(kernel);
        Filed(SimulateThenFile(kernel, FilingOf(changed.Sha256)));

        var snapshot = await record.Read(ArScope(kernel), RecordId, Ct);

        Assert.Equal(YearStream(), snapshot!.Stream);
        var view = Assert.IsType<AnnualReportYearView>(snapshot.Values);
        Assert.Equal(
            Json(new AnnualReportYearView(RecordId, "T-AR", Y2026, End2026,
            [
                new AnnualReportFilingView(1, On, new DateOnly(2020, 1, 1), file),
                new AnnualReportFilingView(2, On, new DateOnly(2020, 1, 1), changed),
            ])),
            Json(view));
        Assert.Equal(Bytes(file), Bytes(view.Filings[0].File));
    }

    // ---- Decision 17: it locks nothing, and replay ----------------------------------------------------------------

    [Fact]
    public async Task Decision17_a_filing_locks_nothing_and_posts_nothing()
    {
        // The books, the mapping, the comparatives and the year stay as changeable as before the filing.
        var kernel = Givens();
        var entries = kernel.Journal.Count;
        var before = await Ar1(kernel);
        Filed(SimulateThenFile(kernel, FilingOf(before.File!.Sha256)));
        Assert.Equal(entries, kernel.Journal.Count);
        Assert.Equal(before.File.Sha256, (await CurrentFileAsync(kernel)).Sha256);

        Run(kernel,
            LatePosting(),
            new SetAnnualReportMapping(Id(), Definition, [new(OtherIncome, "REVENUE")]),
            new SetAnnualReportComparatives(Id(), Definition, Y2026, Y2025, [new("CASH", 100.00m), new("CAPITAL", 100.00m)]),
            new CloseFiscalYear(Id(), Y2026),
            new ReopenFiscalYear(Id(), Y2026, "Late supplier invoice"));

        var after = await Ar1(kernel);
        Assert.Equal((-850.00m, 100.00m), (Current(after, "STAFF"), Prior(after, "CASH")));
        Assert.NotEqual(before.File.Sha256, after.File!.Sha256);
        Assert.Equal(before.File, Assert.Single(kernel.State<AnnualReportYearState>(YearStream())!.Filings).File);
    }

    [Fact]
    public async Task Replaying_the_events_rebuilds_the_years_filings()
    {
        // [INVARIANT] Replay equals state, and the next filing after the replay gets the next number.
        var kernel = Givens();
        var file = await CurrentFileAsync(kernel);
        Filed(SimulateThenFile(kernel, FilingOf(file.Sha256)));
        Filed(SimulateThenFile(kernel, FilingOf(file.Sha256, new DateOnly(2027, 3, 20))));
        var state = kernel.State<AnnualReportYearState>(YearStream());
        Assert.Equal(
            Json(new AnnualReportYearState("T-AR", Y2026, End2026,
            [
                new AnnualReportFiling(1, new DateOnly(2020, 1, 1), On, file), new AnnualReportFiling(2, new DateOnly(2020, 1, 1), new DateOnly(2027, 3, 20), file),
            ])),
            Json(state));

        var replayed = kernel.Replay();

        Assert.Equal(Json(state), Json(replayed.State<AnnualReportYearState>(YearStream())));
        Assert.Equal(3, Filed(replayed.Execute(TestContexts.Default, CommandPlan.Of(FilingOf(file.Sha256)))).FilingNo);
    }

    // ---- The scope and the texts ----------------------------------------------------------------------------------

    [Fact]
    public void The_filing_has_its_own_scope()
    {
        // Commands: new scope annual-report.file; reporting.admin does not cover it.
        Assert.Equal("annual-report.file", ScopeCatalog.Default.ScopeFor("annual-report.record-filing"));
        var scope = Assert.Single(ScopeCatalog.Default.Scopes, s => s.Name == "annual-report.file");
        Assert.Equal(["annual-report.record-filing"], scope.Commands);
        var labels = ScopeCatalog.Default.Labels["annual-report.file"];
        Assert.Equal(("Annual reports", "Majandusaasta aruanded"), (labels["en"], labels["et"]));
        Assert.Equal(NewDayScopes.ReportingAdmin, ScopeCatalog.Default.ScopeFor("annual-report.set-mapping"));
    }

    [Theory]
    [InlineData(AnnualReportErrors.PersonRequired)]
    [InlineData(AnnualReportErrors.FileChanged)]
    [InlineData(AnnualReportErrors.YearNotEnded)]
    public void AR73_the_filing_errors_have_a_text_and_a_next_step_in_english_and_estonian(string code)
    {
        // [SCENARIO] AR73, for the codes of record-filing (the label tests cover the metadata once it is registered).
        var field = Assert.Single(typeof(AnnualReportErrors).GetFields(), f => f.IsLiteral && (string?)f.GetRawConstantValue() == code);
        var texts = field.GetCustomAttributes(typeof(TextAttribute), false).Cast<TextAttribute>().ToDictionary(t => t.Language, t => t.Text);
        var steps = field.GetCustomAttributes(typeof(NextStepAttribute), false).Cast<NextStepAttribute>().ToDictionary(t => t.Language, t => t.Text);

        Assert.Equal(["en", "et"], texts.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["en", "et"], steps.Keys.Order(StringComparer.Ordinal));
        Assert.NotEqual(texts["en"], texts["et"]);
        Assert.NotEqual(steps["en"], steps["et"]);
    }

    // ---- AR64's read fields ---------------------------------------------------------------------------------------

    [Fact]
    public async Task AR64_the_preview_carries_the_formulas_and_checks_the_browser_computes_with()
    {
        // The Comparatives tab computes the totals "from the same formulas": a total has its formula, no other line has one.
        var preview = await Ar1(Givens());

        Assert.Equal(
            [("ASSETS", "CASH + RECEIVABLES"), ("EQUITY", "CAPITAL + RETAINED + RESULT"), ("LIAB_EQ", "PAYABLES + EQUITY"), ("PROFIT", "REVENUE + OTHER_INCOME + MATERIALS + STAFF")],
            Lines(preview).Where(l => l.Formula is not null).Select(l => (l.Code, l.Formula!)));
        Assert.Equal([new AnnualReportCheck("balance-sheet-balances", "ASSETS", "LIAB_EQ"), new AnnualReportCheck("result-matches", "RESULT", "PROFIT")], preview.Checks);
    }
}
