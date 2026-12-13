using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>docs/specs/annual-report.md section 4, "Comparatives" (#89, increment A): AR40–AR46.</summary>
public sealed class ArComparativesTests
{
    private static StreamId Record => AnnualReportStreams.Comparatives(Company, Definition, Y2026);

    private static StoredRecordVersion[] Versions(InMemoryKernel kernel) => [.. kernel.RecordVersions.Where(v => v.Record == Record).OrderBy(v => v.Version)];

    private static AnnualReportComparativeAmount[] Ar40Amounts(decimal retained = -1900.00m) =>
    [
        new("CASH", 900.00m), new("PAYABLES", 200.00m), new("CAPITAL", 2500.00m), new("RETAINED", retained),
        new("RESULT", 100.00m), new("REVENUE", 1000.00m), new("MATERIALS", -900.00m),
    ];

    private static SetAnnualReportComparatives Ar40(decimal retained = -1900.00m, DateOnly? priorStart = null) =>
        new(Id(), Definition, Y2026, priorStart ?? Y2025, Ar40Amounts(retained));

    [Fact]
    public void AR40_set_comparatives_saves_version_1_with_the_prior_years_dates()
    {
        // [SCENARIO] AR40.
        var kernel = Givens();

        var result = SimulateThenExecute(kernel, Ar40());

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        var version = Assert.Single(Versions(kernel));
        Assert.Equal(1L, version.Version);
        Assert.Equal(Json(new AnnualReportComparativesState(Y2025, new DateOnly(2025, 12, 31), Ar40Amounts())), Json(version.State));
    }

    [Fact]
    public async Task AR41_the_entered_prior_column_totals_by_the_formulas_and_has_no_legs()
    {
        // [SCENARIO] AR41.
        var kernel = Givens();
        Run(kernel, Ar40());

        var preview = await Ar1(kernel);

        Assert.Equal(new AnnualReportPriorYear(Y2025, new DateOnly(2025, 12, 31), AnnualReportComparativesSource.Entered), preview.PriorYear);
        Assert.Equal(
            Expected(
                ("CASH", 900.00m), ("RECEIVABLES", 0.00m), ("ASSETS", 900.00m), ("PAYABLES", 200.00m), ("CAPITAL", 2500.00m),
                ("RETAINED", -1900.00m), ("RESULT", 100.00m), ("EQUITY", 700.00m), ("LIAB_EQ", 900.00m),
                ("REVENUE", 1000.00m), ("OTHER_INCOME", 0.00m), ("MATERIALS", -900.00m), ("STAFF", 0.00m), ("PROFIT", 100.00m)),
            PriorText(preview));
        Assert.All(Lines(preview).Where(l => l.Prior is not null), l => Assert.Empty(l.Prior!.Legs));
        Assert.DoesNotContain(AnnualReportErrors.NoComparatives, Codes(preview.Warnings));
        Assert.Empty(preview.Errors);
        Assert.Equal(["CY_END", "CY", "PY_END", "PY"], Contexts(preview.File!.Content).Select(c => c.Id));
    }

    [Fact]
    public async Task AR42_an_entered_column_that_does_not_balance_fails_its_check()
    {
        // [SCENARIO] AR42: RETAINED −2000.00 instead of −1900.00.
        var kernel = Givens();
        Run(kernel, Ar40(retained: -2000.00m));

        var preview = await Ar1(kernel);

        var error = Assert.Single(preview.Errors);
        AssertError(error, AnnualReportErrors.CheckFailed, "statements", "balance-sheet-balances",
            ("check", "balance-sheet-balances"), ("column", "prior"), ("left", "900.00"), ("right", "800.00"), ("difference", "100.00"));
        Assert.Null(preview.File);
    }

    [Fact]
    public async Task AR43_a_record_wins_over_the_books_and_warns()
    {
        // [SCENARIO] AR43: AR6's books (2025 in the books) and AR40's record.
        var kernel = Givens(new ArSetup(FiscalYear2025: true, Close2025: true));
        Run(kernel, Ar40());

        var preview = await Ar1(kernel);

        Assert.Equal(AnnualReportComparativesSource.Entered, preview.PriorYear.Source);
        Assert.Equal(900.00m, Prior(preview, "CASH"));
        AssertError(Assert.Single(preview.Warnings, w => w.Code == AnnualReportErrors.ComparativesEntered), AnnualReportErrors.ComparativesEntered, "fiscalYearStart", "comparatives", ("priorStart", "2025-01-01"));
    }

    [Fact]
    public async Task AR44_an_empty_amounts_list_saves_version_2_and_the_report_is_back_to_none()
    {
        // [SCENARIO] AR44.
        var kernel = Givens();
        Run(kernel, Ar40());

        var result = SimulateThenExecute(kernel, new SetAnnualReportComparatives(Id(), Definition, Y2026, Y2025, []));

        Assert.True(result.Committed, Json(result.Errors));
        var versions = Versions(kernel);
        Assert.Equal([1L, 2L], versions.Select(v => v.Version));
        Assert.Empty(Assert.IsType<AnnualReportComparativesState>(versions[1].State).Amounts);
        var preview = await Ar1(kernel);
        Assert.Equal(AnnualReportComparativesSource.None, preview.PriorYear.Source);
        Assert.Contains(AnnualReportErrors.NoComparatives, Codes(preview.Warnings));
    }

    [Fact]
    public async Task AR44_under_AR6s_givens_an_emptied_record_is_back_to_the_books()
    {
        var kernel = Givens(new ArSetup(FiscalYear2025: true, Close2025: true));
        Run(kernel, Ar40());
        Run(kernel, new SetAnnualReportComparatives(Id(), Definition, Y2026, Y2025, []));

        var preview = await Ar1(kernel);

        Assert.Equal(AnnualReportComparativesSource.Books, preview.PriorYear.Source);
        Assert.Equal(100.00m, Prior(preview, "CASH"));
        Assert.DoesNotContain(AnnualReportErrors.ComparativesEntered, Codes(preview.Warnings));
    }

    public static TheoryData<string, DateOnly, DateOnly, string[], decimal[], string, string> Ar45Cases() => new()
    {
        { "prior start not before the year", Y2026, Y2026, ["CASH"], [1.00m], AnnualReportErrors.ComparativesPeriodInvalid, "priorStart" },
        { "19 months", Y2026, new DateOnly(2024, 6, 1), ["CASH"], [1.00m], AnnualReportErrors.ComparativesPeriodInvalid, "priorStart" },
        { "no fiscal year starts on the date", D(2, 1), Y2025, ["CASH"], [1.00m], AnnualReportErrors.FiscalYearNotFound, "fiscalYearStart" },
        { "a total", Y2026, Y2025, ["ASSETS"], [1.00m], AnnualReportErrors.LineUnknown, "amounts[0].line" },
        { "a line twice", Y2026, Y2025, ["CASH", "CASH"], [1.00m, 2.00m], AnnualReportErrors.ComparativesDuplicateLine, "amounts[1].line" },
        { "three decimals", Y2026, Y2025, ["CASH"], [10.005m], AnnualReportErrors.AmountPrecision, "amounts[0].amount" },
    };

    [Theory]
    [MemberData(nameof(Ar45Cases))]
    public void AR45_set_comparatives_refuses_each_invalid_input(string why, DateOnly fiscalYearStart, DateOnly priorStart, string[] lines, decimal[] amounts, string code, string field)
    {
        // [SCENARIO] AR45.
        var kernel = Givens();
        var command = new SetAnnualReportComparatives(Id(), Definition, fiscalYearStart, priorStart, [.. lines.Zip(amounts, (l, a) => new AnnualReportComparativeAmount(l, a))]);

        var result = SimulateThenExecute(kernel, command);

        Assert.False(result.Committed, why);
        var error = Assert.Single(result.Errors);
        Assert.Equal((code, field), (error.Code, error.Field));
        Assert.DoesNotContain(kernel.RecordVersions, v => v.Record.Category == AnnualReportStreams.ComparativesCategory);
    }

    [Fact]
    public void AR45_eighteen_months_is_allowed()
    {
        // The prior period may be at most 18 months: 2024-07-01 to 2025-12-31.
        var kernel = Givens();

        var result = SimulateThenExecute(kernel, Ar40(priorStart: new DateOnly(2024, 7, 1)));

        Assert.True(result.Committed, Json(result.Errors));
    }

    [Fact]
    public async Task AR46_an_irregular_prior_year_gives_its_own_dates_and_contexts()
    {
        // [SCENARIO] AR46: priorStart 2025-07-01.
        var kernel = Givens();
        Run(kernel, Ar40(priorStart: new DateOnly(2025, 7, 1)));

        var preview = await Ar1(kernel);

        Assert.Equal(new AnnualReportPriorYear(new DateOnly(2025, 7, 1), new DateOnly(2025, 12, 31), AnnualReportComparativesSource.Entered), preview.PriorYear);
        var contexts = Contexts(preview.File!.Content);
        Assert.Equal("2025-12-31", Assert.Single(contexts, c => c.Id == "PY_END").Period);
        Assert.Equal("2025-07-01..2025-12-31", Assert.Single(contexts, c => c.Id == "PY").Period);
    }
}
