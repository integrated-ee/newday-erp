using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>docs/specs/annual-report.md section 3, "Checks" (#89, increment A): AR30–AR39 and AR33c.</summary>
public sealed class ArCheckTests
{
    private const string Equipment = "1700";

    private static void AddEquipment(InMemoryKernel kernel, AccountCategory category = AccountCategory.Asset, string no = Equipment, string name = "Equipment") =>
        Run(kernel, Account(no, name, category));

    private static void PostEquipment(InMemoryKernel kernel, string no = Equipment) =>
        Run(kernel, Entry(Id(), D(12, 31), "EQ-1", new(no, 100.00m), new(Bank, -100.00m)));

    [Fact]
    public async Task AR30_an_unmapped_account_with_an_amount_is_one_error_and_the_checks_are_not_evaluated()
    {
        // [SCENARIO] AR30.
        var kernel = Givens();
        AddEquipment(kernel);
        PostEquipment(kernel);

        var preview = await Ar1(kernel);

        Assert.Null(preview.File);
        var error = Assert.Single(preview.Errors);
        AssertError(error, AnnualReportErrors.AccountUnmapped, "mapping", "account-mapped",
            ("account", Equipment), ("name", "Equipment"), ("amount", "100.00"), ("column", "current"));
        Assert.Equal("annual-report.set-mapping", error.Suggestion?.Command);
        Assert.Equal((2840.00m, 3460.00m), (Current(preview, "CASH"), Current(preview, "ASSETS")));
        Assert.DoesNotContain(preview.Errors, e => e.Code == AnnualReportErrors.CheckFailed);
    }

    [Fact]
    public async Task AR31_an_earlier_year_not_closed_is_an_error_until_it_is_closed()
    {
        // [SCENARIO] AR31: 2025 with E0, not closed: 3100 holds −100.00 on 1 Jan 2026.
        var clock = new TestClock(SetupAt);
        var kernel = Givens(new ArSetup(FiscalYear2025: true), clock);

        var preview = await Ar1(kernel);

        Assert.Null(preview.File);
        var error = Assert.Single(preview.Errors);
        AssertError(error, AnnualReportErrors.EarlierResultNotClosed, "fiscalYearStart", "earlier-years-closed",
            ("amount", "-100.00"), ("asOf", "2026-01-01"), ("column", "current"));
        Assert.Equal("year-end.close", error.Suggestion?.Command);
        // The prior column (2025, from the books) passes its checks.
        Assert.Equal(AnnualReportComparativesSource.Books, preview.PriorYear.Source);
        Assert.Equal((Prior(preview, "ASSETS"), Prior(preview, "RESULT")), (Prior(preview, "LIAB_EQ"), Prior(preview, "PROFIT")));

        clock.Now = Close2025At.AddDays(5);
        Run(kernel, new CloseFiscalYear(Id(), Y2025));
        var closed = await Ar1(kernel);

        Assert.Empty(closed.Errors);
        Assert.Equal(Values(await Ar1(Givens(new ArSetup(FiscalYear2025: true, Close2025: true)))), Values(closed));
    }

    [Fact]
    public async Task AR32_an_account_without_amounts_needs_no_mapping()
    {
        // [SCENARIO] AR32.
        var kernel = Givens();
        AddEquipment(kernel);

        var preview = await Ar1(kernel);

        Assert.Empty(preview.Errors);
        Assert.NotNull(preview.File);
    }

    [Fact]
    public async Task AR33a_a_company_row_that_no_longer_fits_the_category_is_a_read_error_not_a_rule_refusal()
    {
        // [SCENARIO] AR33(a): 1700 Equipment (asset) mapped to CASH, then changed to expense while it has no lines, then posted.
        var kernel = Givens();
        AddEquipment(kernel);
        Run(kernel, new SetAnnualReportMapping(Id(), Definition, [new AnnualReportMappingRowInput(Equipment, "CASH")]));
        Run(kernel, new UpdateAccount(Id(), Equipment, Category: AccountCategory.Expense));
        PostEquipment(kernel);

        var preview = await Ar1(kernel);

        Assert.Null(preview.File);
        var error = Assert.Single(preview.Errors);
        AssertError(error, AnnualReportErrors.MappingWrongStatement, "mapping", "mapping-fits-statement",
            ("account", Equipment), ("category", "expense"), ("line", "CASH"), ("statement", "BS"));
        Assert.Equal("annual-report.set-mapping", error.Suggestion?.Command);
    }

    [Fact]
    public async Task AR33a_a_wrong_row_on_an_account_without_amounts_is_listed_but_is_not_an_error()
    {
        // [SCENARIO] AR33, last sentence.
        var kernel = Givens();
        AddEquipment(kernel);
        Run(kernel, new SetAnnualReportMapping(Id(), Definition, [new AnnualReportMappingRowInput(Equipment, "CASH")]));
        Run(kernel, new UpdateAccount(Id(), Equipment, Category: AccountCategory.Expense));

        var preview = await Ar1(kernel);
        var view = await Mapping(kernel);

        Assert.Empty(preview.Errors);
        Assert.NotNull(preview.File);
        var row = Assert.Single(view.Accounts, a => a.Account == Equipment);
        Assert.Equal(("CASH", AccountCategory.Expense), (row.CompanyLine, row.Category));
    }

    [Fact]
    public async Task AR33b_a_company_row_naming_a_line_the_newer_version_lacks_is_mapping_line_retired()
    {
        // [SCENARIO] AR33(b): AR6's givens; 2950 → RETAINED saved under 2020-01-01; then the module also offers 2027-01-01.
        var options = new ArModuleOptions();
        var kernel = Givens(new ArSetup(Module: options, FiscalYear2025: true, Close2025: true));
        Run(kernel, new SetAnnualReportMapping(Id(), Definition, [new AnnualReportMappingRowInput(Retained, "RETAINED")]));
        options.WithVersion2027 = true;

        var preview = await Ar1(kernel);

        Assert.Equal(TestAnnualReportModule.V2027, preview.Version);
        Assert.Null(preview.File);
        var error = Assert.Single(preview.Errors);
        AssertError(error, AnnualReportErrors.MappingLineRetired, "mapping", "line-mappable", ("account", Retained), ("line", "RETAINED"), ("version", "2027-01-01"));
        Assert.Equal("annual-report.set-mapping", error.Suggestion?.Command);
        Assert.DoesNotContain(Lines(preview), l => l.Code == "RETAINED");
    }

    [Fact]
    public async Task AR33c_a_provider_passing_on_the_built_in_company_row_is_reported_by_the_computation()
    {
        // [SCENARIO] AR33c: t.by-name passes previous on for every account but 1000; the slot's check lets the company row through.
        var kernel = Givens(new ArSetup(Extra: [new TestLineRuleModule()]));
        Run(kernel, new SetRuleBinding(Id(), "reporting.annual-report-line", TestLineRuleModule.Provider));
        AddEquipment(kernel);
        Run(kernel, new SetAnnualReportMapping(Id(), Definition, [new AnnualReportMappingRowInput(Equipment, "CASH")]));
        Run(kernel, new UpdateAccount(Id(), Equipment, Category: AccountCategory.Expense));
        PostEquipment(kernel);

        var preview = await Ar1(kernel);

        var error = Assert.Single(preview.Errors);
        AssertError(error, AnnualReportErrors.MappingWrongStatement, "mapping", "mapping-fits-statement", ("account", Equipment), ("line", "CASH"));
        Assert.Null(preview.File);
    }

    [Fact]
    public async Task AR34_without_a_registration_number_the_format_refuses_and_the_core_adds_nothing()
    {
        // [SCENARIO] AR34.
        var preview = await Ar1(Givens(new ArSetup(Registration: null)));

        var error = Assert.Single(preview.Errors);
        AssertError(error, TestXbrlFormat.RegistrationRequired, "registrationNumber");
        Assert.Equal("company.set-details", error.Suggestion?.Command);
        Assert.Equal(Expected(Ar1Current), CurrentText(preview));
        Assert.Null(preview.File);
    }

    [Fact]
    public async Task AR35_the_formats_own_error_is_returned_and_there_is_no_file()
    {
        // [SCENARIO] AR35.
        var preview = await Ar1(Givens(new ArSetup(Module: new ArModuleOptions { RefuseFormat = true })));

        Assert.Equal([TestXbrlFormat.Refused], Codes(preview.Errors));
        Assert.Null(preview.File);
    }

    [Fact]
    public async Task AR36_before_the_year_ends_the_preview_warns_and_still_writes_the_file()
    {
        // [SCENARIO] AR36: on 2026-12-20.
        var preview = await Ar1(Givens(), on: D(12, 20));

        Assert.Equal(
            new[] { AnnualReportErrors.NoComparatives, AnnualReportErrors.YearNotClosed, AnnualReportErrors.YearNotEnded }.Order(StringComparer.Ordinal),
            SortedCodes(preview.Warnings));
        AssertError(Assert.Single(preview.Warnings, w => w.Code == AnnualReportErrors.YearNotEnded), AnnualReportErrors.YearNotEnded, "on", "year-ended", ("end", "2026-12-31"), ("on", "2026-12-20"));
        Assert.Empty(preview.Errors);
        Assert.NotNull(preview.File);
    }

    [Fact]
    public async Task AR36_on_the_last_day_the_year_has_not_ended_and_the_day_after_it_has()
    {
        // Decision 12: warns while on is on or before the last day.
        Assert.Contains(AnnualReportErrors.YearNotEnded, Codes((await Ar1(Givens(), on: D(12, 31))).Warnings));
        Assert.DoesNotContain(AnnualReportErrors.YearNotEnded, Codes((await Ar1(Givens(), on: new DateOnly(2027, 1, 1))).Warnings));
    }

    [Fact]
    public async Task AR37_a_first_month_without_lines_warns_with_the_first_entry()
    {
        // [SCENARIO] AR37: E1 on 5 Feb 2026 (January has no line); with E1 on 31 Jan no such warning.
        var february = await Ar1(Givens(new ArSetup(E1Date: D(2, 5))));
        var january = await Ar1(Givens(new ArSetup(E1Date: D(1, 31))));

        Assert.Equal(
            new[] { AnnualReportErrors.NoComparatives, AnnualReportErrors.YearNotClosed, AnnualReportErrors.YearPartlyBooked }.Order(StringComparer.Ordinal),
            SortedCodes(february.Warnings));
        AssertError(Assert.Single(february.Warnings, w => w.Code == AnnualReportErrors.YearPartlyBooked), AnnualReportErrors.YearPartlyBooked, "fiscalYearStart", "year-booked", ("firstEntry", "2026-02-05"));
        Assert.NotNull(february.File);
        Assert.DoesNotContain(AnnualReportErrors.YearPartlyBooked, Codes(january.Warnings));
    }

    [Fact]
    public async Task AR37_only_the_current_year_is_checked()
    {
        // AR6's 2025 has only E0 on 30 Jun (its January is empty): the prior column does not warn.
        var preview = await Ar1(Givens(new ArSetup(FiscalYear2025: true, Close2025: true)));

        Assert.DoesNotContain(AnnualReportErrors.YearPartlyBooked, Codes(preview.Warnings));
    }

    [Fact]
    public async Task AR38_a_date_that_starts_no_fiscal_year_is_refused()
    {
        // [SCENARIO] AR38 (the REST status 404 is in ArSurfaceTests).
        var kernel = Givens();

        var errors = await RefusedAsync(() => Reader(kernel).GetAsync(Definition, D(2, 1), On, null, Ct));

        AssertError(Assert.Single(errors), AnnualReportErrors.FiscalYearNotFound, "fiscalYearStart", "fiscal-year-exists", ("start", "2026-02-01"));
    }

    [Fact]
    public async Task AR39_an_unknown_definition_and_an_on_before_every_version_are_refused()
    {
        // [SCENARIO] AR39 (statuses 404 and 400 in ArSurfaceTests).
        var kernel = Givens();

        var unknown = await RefusedAsync(() => Reader(kernel).GetAsync("NOPE", Y2026, On, null, Ct));
        var early = await RefusedAsync(() => Ar1(kernel, on: new DateOnly(2019, 12, 31)));

        AssertError(Assert.Single(unknown), AnnualReportErrors.DefinitionUnknown, "definition", "definition-offered", ("definition", "NOPE"));
        AssertError(Assert.Single(early), AnnualReportErrors.NoVersion, "on", "version-in-force", ("definition", Definition), ("on", "2019-12-31"), ("first", "2020-01-01"));
    }

    [Fact]
    public async Task AR39_a_known_at_after_the_read_instant_is_refused()
    {
        // Errors of the reads: report.known-at-too-recent.
        var errors = await RefusedAsync(() => Ar1(Givens(), knownAt: DateTimeOffset.UtcNow.AddDays(30)));

        Assert.Equal(["report.known-at-too-recent"], Codes(errors));
    }

    [Fact]
    public async Task Decision13_a_failed_check_on_the_current_column_carries_check_left_right_difference_and_column()
    {
        // Decision 13: with every account mapped, a book that breaks result-matches (an income account mapped to a balance
        // sheet line is refused, so the test maps an asset to RESULT, which the balance sheet takes as a mapped year result).
        var kernel = Givens();
        Run(kernel, new SetAnnualReportMapping(Id(), Definition, [new AnnualReportMappingRowInput(Receivables, "RESULT")]));

        var preview = await Ar1(kernel);

        // RESULT = 400.00 + 620.00 (1200, sign Credit: −620.00) = −220.00; PROFIT = 400.00.
        Assert.Equal(-220.00m, Current(preview, "RESULT"));
        var failed = Assert.Single(preview.Errors);
        AssertError(failed, AnnualReportErrors.CheckFailed, "statements", "result-matches",
            ("check", "result-matches"), ("left", "-220.00"), ("right", "400.00"), ("difference", "-620.00"), ("column", "current"));
        Assert.Null(preview.File);
    }
}
