using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.NeutralBooks;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationReturnsModule;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Reconciliation;

/// <summary>
/// The rules of the VAT reconciliation over a range (docs/specs/standard-reports.md section 5, "Read", and decision 9) that
/// its scenarios SR60–SR68 do not reach, on a company without a country pack: which periods are in the range, what a filing's
/// status does to <c>filed</c>, the ledger window kept per period, what is a settlement entry, and the scan's cap. The
/// spec's own books and figures are in <c>Estonia/Reconciliation</c>.
/// </summary>
public sealed class RangeReconciliationTests
{
    private static readonly DateOnly March = Day(3, 1);

    private static readonly DateOnly April = Day(4, 1);

    private static readonly DateOnly May = Day(5, 1);

    private static DateOnly Date(string date) => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A check without any figure in a period without a counting filing.</summary>
    private static string Nothing(string check, decimal? filed = null) => Rendered.Check(check, 0m, filed, 0m, 0m, 0m, 0m, 0m, true);

    private static string Open(DateOnly start) => Rendered.Period(start, start.AddMonths(1).AddDays(-1), TaxPeriodStatus.Open, TaxReturnNextStep.File);

    private static string OutRow(decimal opening, decimal? movement, decimal? settlements, decimal closing, decimal? ledger, decimal? taxDateDifference) =>
        Rendered.Accounts(Out, OutAccounts, -1m, opening, movement, settlements, closing, ledger, taxDateDifference);

    private static string InRow(decimal opening, decimal? movement, decimal? settlements, decimal closing, decimal? ledger, decimal? taxDateDifference) =>
        Rendered.Accounts(In, InputTax, 1m, opening, movement, settlements, closing, ledger, taxDateDifference);

    // ---- The range -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("2026-03-01", "2026-05-31", "2026-03-01 2026-04-01 2026-05-01")]
    [InlineData("2026-03-02", "2026-05-01", "2026-04-01 2026-05-01")] // March starts before the range; May starts on its last day
    [InlineData("2026-04-01", "2026-04-01", "2026-04-01")]
    [InlineData("2025-06-15", "2026-04-15", "2026-03-01 2026-04-01")] // the definition's first period is March 2026
    [InlineData("1900-01-01", "2026-03-01", "2026-03-01")] // the earliest date allowed; the periods before March are not in the range, so it is not too long
    public async Task The_range_holds_the_periods_whose_first_day_is_in_it_from_the_definitions_first_period(string from, string to, string starts)
    {
        var report = await ReadAsync(await KernelAsync(), Monthly, Date(from), Date(to));

        Assert.Equal(starts.Split(' ').Select(Date), Starts(report));
        Assert.All(report.Periods, p => Assert.Equal([Open(p.Start), Nothing(Out), Nothing(In)], Rendered.Of(p)));
        Assert.True(report.Reconciles);
    }

    [Fact]
    public async Task A_quarterly_return_counts_quarters_and_its_accounts_run_from_the_first_quarters_start_to_the_last_quarters_end()
    {
        // 1 Feb – 1 Jul holds the first days of Q2 and Q3. Q1's sale is in the opening balance; Q3's sale of 15 Aug is after
        // `to` but inside the last period, so it is declared, moved and in the closing balance; Q4's is not.
        var kernel = await KernelAsync(
            Sold(Day(2, 10), 100m), Sold(Day(4, 20), 200m), BoughtFrom(Day(6, 2), 50m, "P-1"), Sold(Day(8, 15), 400m), Sold(Day(10, 5), 800m));

        var report = await ReadAsync(kernel, Quarterly, Day(2, 1), Day(7, 1));

        Assert.Equal(
            [
                Rendered.Period(April, Day(6, 30), TaxPeriodStatus.Open, TaxReturnNextStep.File),
                Rendered.Check(Out, 48m, null, 48m, 48m, 0m, 0m, 0.01m, true),
                Rendered.Check(In, 12m, null, 12m, 12m, 0m, 0m, 0.01m, true),
                Rendered.Period(Day(7, 1), Day(9, 30), TaxPeriodStatus.Open, TaxReturnNextStep.File),
                Rendered.Check(Out, 96m, null, 96m, 96m, 0m, 0m, 0.01m, true),
                Nothing(In),
                Rendered.Total(Out, 144m, 0m, 144m, 144m),
                Rendered.Total(In, 12m, 0m, 12m, 12m),
                OutRow(24m, 144m, 0m, 168m, 144m, 0m),
                InRow(0m, 12m, 0m, 12m, 12m, 0m),
                Rendered.Reconciles(true),
            ],
            Rendered.Of(report));
    }

    [Theory]
    [InlineData(Monthly, "2026-03-01", "2028-02-29", "2028-02-01")]
    [InlineData(Quarterly, "2026-01-01", "2031-12-31", "2031-10-01")] // six years: the limit counts periods, not months
    public async Task Twenty_four_periods_are_read_and_one_more_is_refused(string returnCode, string from, string to, string last)
    {
        var kernel = await KernelAsync();

        var report = await ReadAsync(kernel, returnCode, Date(from), Date(to));
        var refused = await RefusedAsync(() => ReadAsync(kernel, returnCode, Date(from), Date(to).AddDays(1)));

        Assert.Equal((24, Date(last)), (report.Periods.Count, report.Periods[^1].Start));
        AssertTooLong(refused);
    }

    [Fact]
    public async Task A_range_to_the_end_of_the_calendar_is_too_long_not_a_failure() =>
        AssertTooLong(await RefusedAsync(async () => await ReadAsync(await KernelAsync(), Monthly, March, DateOnly.MaxValue)));

    private static void AssertTooLong(TypedError error)
    {
        Assert.Equal(("vat.reconciliation-range-too-long", "to", "reconciliation-at-most-24-periods"), (error.Code, error.Field, error.Rule));
        Assert.Equal("24", error.Args?.GetValueOrDefault("max"));
    }

    [Theory]
    [InlineData("2026-04-01", "2026-03-31")]
    [InlineData("1899-12-31", "2026-04-30")]
    [InlineData("0001-01-01", "2026-04-30")]
    public async Task A_range_that_ends_before_it_starts_or_starts_before_1900_is_refused(string from, string to)
    {
        var error = await RefusedAsync(async () => await ReadAsync(await KernelAsync(), Monthly, Date(from), Date(to)));

        Assert.Equal(("vat.reconciliation-range-invalid", "from", "reconciliation-range"), (error.Code, error.Field, error.Rule));
    }

    [Fact]
    public async Task A_return_the_company_is_not_offered_is_refused()
    {
        var error = await RefusedAsync(async () => await ReadAsync(await KernelAsync(), "NOPE", March, April));

        Assert.Equal(("vat.return-unknown", "returnCode", "return-offered"), (error.Code, error.Field, error.Rule));
    }

    [Theory]
    [InlineData("2026-03-02", "2026-03-31")] // March starts before it and April after it
    [InlineData("2025-01-01", "2026-02-28")] // before the definition's first period
    public async Task A_range_in_which_no_period_starts_has_no_periods_and_is_not_refused(string from, string to)
    {
        // SRE3 as SRE9 changed it: nothing was compared, so the report does not say that it reconciles.
        var report = await ReadAsync(await KernelAsync(Sold(Day(3, 10), 1000m)), Monthly, Date(from), Date(to));

        Assert.Equal([Rendered.Reconciles(false), Rendered.NoPeriod], Rendered.Of(report));
    }

    [Fact]
    public async Task A_return_without_a_settlement_setup_has_its_periods_and_nothing_to_check()
    {
        // vat-returns-web §4: its period page has no checks. SRE9: so nothing was compared here either.
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), OutputEntry(Day(3, 20), 5m));

        var report = await ReadAsync(kernel, Unchecked, March, April);

        Assert.Equal([Open(March), Open(April), Rendered.Reconciles(false), Rendered.NoChecks], Rendered.Of(report));
    }

    [Fact]
    public async Task The_result_names_the_return_its_range_and_each_check_in_both_languages()
    {
        var report = await ReadAsync(await KernelAsync(), Monthly, March, Day(3, 31));

        Assert.Equal((Monthly, March, Day(3, 31)), (report.ReturnCode, report.From, report.To));
        Assert.Equal(("Test return TMON", "Testdeklaratsioon TMON"), (report.ReturnLabels["en"], report.ReturnLabels["et"]));
        var checks = Assert.Single(report.Periods).Checks;
        Assert.Equal(["Output tax", "Input tax"], checks.Select(c => c.Labels["en"]));
        Assert.Equal(["Väljundmaks", "Sisendmaks"], checks.Select(c => c.Labels["et"]));
    }

    // ---- Declared, filed and the two differences ------------------------------------------------------------------------

    [Fact]
    public async Task Each_period_is_declared_by_the_definition_version_in_force_in_it()
    {
        // The return declares 25 % sales only from July: June's sale is booked but in no box.
        var kernel = await KernelAsync(Sold(Day(6, 10), 100m, category: High), Sold(Day(7, 10), 200m, category: High));

        var report = await ReadAsync(kernel, Versioned, Day(6, 1), Day(7, 31));

        Assert.Equal(Rendered.Check(Out, 0m, null, 25m, 25m, -25m, 0m, 0.01m, false), Rendered.Of(Row(report, Day(6, 1), Out)));
        Assert.Equal(Rendered.Check(Out, 50m, null, 50m, 50m, 0m, 0m, 0.01m, true), Rendered.Of(Row(report, Day(7, 1), Out)));
        Assert.Equal(Rendered.Total(Out, 50m, 0m, 75m, 75m), Rendered.Of(TotalOf(report, Out)));
        Assert.False(report.Reconciles);
        Assert.Empty(report.Warnings);
    }

    [Fact]
    public async Task A_box_difference_is_declared_minus_booked_and_reconciles_within_the_allowance()
    {
        // The box is rounded once over the period, each document's tax on its own: 24 % of 0.30 is 0.07 but 3 × 0.02 was
        // booked; 24 % of 0.09 is 0.02 but 3 × 0.01 was booked. The allowance is a cent a document line.
        var kernel = await KernelAsync(
            Sold(Day(3, 5), 0.10m), Sold(Day(3, 6), 0.10m), Sold(Day(3, 7), 0.10m), Sold(Day(4, 5), 0.03m), Sold(Day(4, 6), 0.03m), Sold(Day(4, 7), 0.03m));

        var report = await ReadAsync(kernel, Monthly, March, Day(4, 30));

        Assert.Equal(Rendered.Check(Out, 0.07m, null, 0.06m, 0.06m, 0.01m, 0m, 0.03m, true), Rendered.Of(Row(report, March, Out)));
        Assert.Equal(Rendered.Check(Out, 0.02m, null, 0.03m, 0.03m, -0.01m, 0m, 0.03m, true), Rendered.Of(Row(report, April, Out)));
        Assert.True(report.Reconciles);
    }

    [Fact]
    public async Task The_ledger_must_equal_booked_exactly_the_allowance_is_for_the_boxes_only()
    {
        var kernel = await KernelAsync(Sold(Day(3, 10), 100m), OutputEntry(Day(3, 20), 0.01m));

        var report = await ReadAsync(kernel, Monthly, March, Day(3, 31));

        Assert.Equal(Rendered.Check(Out, 24m, null, 24m, 24.01m, 0m, 0.01m, 0.01m, false), Rendered.Of(Row(report, March, Out)));
        Assert.False(report.Reconciles);
        Assert.Empty(report.Warnings);
    }

    [Fact]
    public async Task Differences_that_cancel_over_the_range_still_do_not_reconcile()
    {
        // The report reconciles when every check of every period does: March's ledger is 5.00 over booked and April's 5.00
        // under it, so the totals agree and neither month does.
        var kernel = await KernelAsync(Sold(Day(3, 10), 100m), OutputEntry(Day(3, 20), 5m), Sold(Day(4, 10), 100m), OutputEntry(Day(4, 20), -5m));

        var report = await ReadAsync(kernel, Monthly, March, Day(4, 30));

        Assert.Equal(Rendered.Check(Out, 24m, null, 24m, 29m, 0m, 5m, 0.01m, false), Rendered.Of(Row(report, March, Out)));
        Assert.Equal(Rendered.Check(Out, 24m, null, 24m, 19m, 0m, -5m, 0.01m, false), Rendered.Of(Row(report, April, Out)));
        Assert.Equal(Rendered.Total(Out, 48m, 0m, 48m, 48m), Rendered.Of(TotalOf(report, Out)));
        Assert.False(report.Reconciles);
        Assert.Empty(report.Warnings);
    }

    [Fact]
    public async Task A_document_posted_after_the_filing_is_declared_and_booked_but_not_filed_until_the_amendment()
    {
        // The late sale is dated 28 March and posted on 8 April: March's tax by tax date, April's movement by posting date.
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), File(Monthly, March), Sold(Day(4, 8), 1000m, Day(3, 28)));

        var late = await ReadAsync(kernel, Monthly, March, Day(4, 30));
        var marchOnly = await ReadAsync(kernel, Monthly, March, Day(3, 31));
        await GivenAsync(kernel, Company, Amend(Monthly, March));
        var amended = await ReadAsync(kernel, Monthly, March, Day(4, 30));

        Assert.Equal(
            [
                Rendered.Period(March, Day(3, 31), TaxPeriodStatus.Filed, TaxReturnNextStep.Amend),
                Rendered.Check(Out, 480m, 240m, 480m, 480m, 0m, 0m, 0.02m, true),
                Nothing(In, filed: 0m),
                Open(April), Nothing(Out), Nothing(In),
                Rendered.Total(Out, 480m, 240m, 480m, 480m),
                Rendered.Total(In, 0m, 0m, 0m, 0m),
                OutRow(0m, 480m, -240m, 240m, 480m, 0m),
                InRow(0m, 0m, 0m, 0m, 0m, 0m),
                Rendered.Reconciles(false), // SRE9: every check does, but what was filed is no longer what the books declare
                Rendered.AmendmentPending(0),
            ],
            Rendered.Of(late));
        Assert.Equal(OutRow(0m, 240m, -240m, 0m, 480m, -240m), Rendered.Of(AccountsOf(marchOnly, Out)));
        Assert.Equal(
            [Rendered.Period(March, Day(3, 31), TaxPeriodStatus.Amended, TaxReturnNextStep.None), Rendered.Check(Out, 480m, 480m, 480m, 480m, 0m, 0m, 0.02m, true), Nothing(In, filed: 0m)],
            Rendered.Of(amended.Periods[0]));
        Assert.Equal(OutRow(0m, 480m, -480m, 0m, 480m, 0m), Rendered.Of(AccountsOf(amended, Out)));
        Assert.Equal(480m, TotalOf(amended, Out).Filed);
        Assert.True(amended.Reconciles, "The amendment covers the late sale.");
        Assert.Empty(amended.Warnings);
    }

    [Fact]
    public async Task A_filing_waiting_for_its_answer_counts_as_filed_and_a_rejected_one_leaves_nothing_filed_or_settled()
    {
        // slice-3 K35, K37: a pending electronic filing counts. Its rejection reverses the settlement, and both entries are
        // settlement entries, so they cancel there and never show as movement.
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), File(Monthly, March, Wire));

        var pending = await ReadAsync(kernel, Monthly, March, Day(3, 31));
        await GivenAsync(kernel, Company, new RecordTaxFilingResult(Id(), Monthly, March, 1, TaxFilingOutcome.Rejected, null, ["refused"]));
        var rejected = await ReadAsync(kernel, Monthly, March, Day(3, 31));

        Assert.Equal(
            [
                Rendered.Period(March, Day(3, 31), TaxPeriodStatus.Filed, TaxReturnNextStep.None),
                Rendered.Check(Out, 240m, 240m, 240m, 240m, 0m, 0m, 0.01m, true),
                Nothing(In, filed: 0m),
                Rendered.Total(Out, 240m, 240m, 240m, 240m),
                Rendered.Total(In, 0m, 0m, 0m, 0m),
                OutRow(0m, 240m, -240m, 0m, 240m, 0m),
                InRow(0m, 0m, 0m, 0m, 0m, 0m),
                Rendered.Reconciles(true),
            ],
            Rendered.Of(pending));
        Assert.Equal(
            [
                Open(March),
                Rendered.Check(Out, 240m, null, 240m, 240m, 0m, 0m, 0.01m, true),
                Nothing(In),
                Rendered.Total(Out, 240m, 0m, 240m, 240m),
                Rendered.Total(In, 0m, 0m, 0m, 0m),
                OutRow(0m, 240m, 0m, 240m, 240m, 0m),
                InRow(0m, 0m, 0m, 0m, 0m, 0m),
                Rendered.Reconciles(true),
            ],
            Rendered.Of(rejected));
    }

    [Fact]
    public async Task A_rejected_amendment_leaves_the_original_as_what_was_filed()
    {
        // slice-3 K35, K37: the counting filing is the last one that is not rejected. While the amendment waits for its
        // answer it counts; once it is refused, the original does again, and its own settlement stays.
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), File(Monthly, March), Sold(Day(3, 28), 500m), Amend(Monthly, March, Wire));

        var pending = await ReadAsync(kernel, Monthly, March, Day(3, 31));
        await GivenAsync(kernel, Company, new RecordTaxFilingResult(Id(), Monthly, March, 2, TaxFilingOutcome.Rejected, null, ["refused"]));
        var rejected = await ReadAsync(kernel, Monthly, March, Day(3, 31));

        Assert.Equal(Rendered.Check(Out, 360m, 360m, 360m, 360m, 0m, 0m, 0.02m, true), Rendered.Of(Row(pending, March, Out)));
        Assert.Equal(OutRow(0m, 360m, -360m, 0m, 360m, 0m), Rendered.Of(AccountsOf(pending, Out)));
        Assert.Equal(
            [Rendered.Period(March, Day(3, 31), TaxPeriodStatus.Filed, TaxReturnNextStep.Amend), Rendered.Check(Out, 360m, 240m, 360m, 360m, 0m, 0m, 0.02m, true), Nothing(In, filed: 0m)],
            Rendered.Of(Assert.Single(rejected.Periods)));
        Assert.Equal(OutRow(0m, 360m, -240m, 120m, 360m, 0m), Rendered.Of(AccountsOf(rejected, Out)));

        // SRE9: the waiting amendment covers the late sale; once it is refused, the period needs one again.
        Assert.Equal((true, 0), (pending.Reconciles, pending.Warnings.Count));
        Assert.Equal((false, Rendered.AmendmentPending(0)), (rejected.Reconciles, Rendered.Of(Assert.Single(rejected.Warnings))));
        Assert.Equal(Rendered.LateDocuments(Monthly, March, 1), Rendered.Details(rejected.Warnings[0]));
    }

    [Fact]
    public async Task Every_figure_is_in_the_accounting_currency()
    {
        // 1000.00 USD at 0.92: base 920.00, tax 240.00 USD = 220.80 in the company's currency. The allowance of a document
        // in another currency is 0.02 (vat-returns-web §4).
        var kernel = await KernelAsync(
            new CreateCurrency(Id(), "USD", "US dollar", 2), new SetExchangeRate(Id(), "USD", March, 0.92m), Sold(Day(3, 10), 1000m) with { Currency = "USD" });

        var report = await ReadAsync(kernel, Monthly, March, Day(3, 31));

        Assert.Equal(Rendered.Check(Out, 220.80m, null, 220.80m, 220.80m, 0m, 0m, 0.02m, true), Rendered.Of(Row(report, March, Out)));
        Assert.Equal(OutRow(0m, 220.80m, 0m, 220.80m, 220.80m, 0m), Rendered.Of(AccountsOf(report, Out)));
    }

    // ---- What is a settlement entry -------------------------------------------------------------------------------------

    [Fact]
    public async Task The_settlement_of_a_period_before_the_range_that_posted_inside_it_is_a_settlement()
    {
        // March's accounting period is closed, so its settlement posts on 1 April, with March's tax date.
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), new ClosePeriod(Id(), March), File(Monthly, March));

        var april = await ReadAsync(kernel, Monthly, April, Day(4, 30));
        var march = await ReadAsync(kernel, Monthly, March, Day(3, 31));

        Assert.Equal([Open(April), Nothing(Out), Nothing(In)], Rendered.Of(Assert.Single(april.Periods)));
        Assert.Equal(OutRow(240m, 0m, -240m, 0m, 0m, 0m), Rendered.Of(AccountsOf(april, Out)));
        Assert.Equal(OutRow(0m, 240m, 0m, 240m, 240m, 0m), Rendered.Of(AccountsOf(march, Out)));
        Assert.Equal((240m, true), (Row(march, March, Out).Filed, march.Reconciles));
    }

    [Fact]
    public async Task The_reversal_of_a_rejected_filings_settlement_is_a_settlement_in_the_month_it_posts_in()
    {
        // The refusal arrives after March's accounting period is closed, so the reversal posts on 1 April: each month shows
        // its own half under settlements, and neither under movement or in a period's ledger side.
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), File(Monthly, March, Wire), new ClosePeriod(Id(), March));
        await GivenAsync(kernel, Company, new RecordTaxFilingResult(Id(), Monthly, March, 1, TaxFilingOutcome.Rejected, null, ["refused"]));

        var march = await ReadAsync(kernel, Monthly, March, Day(3, 31));
        var april = await ReadAsync(kernel, Monthly, April, Day(4, 30));

        Assert.Equal([Open(March), Rendered.Check(Out, 240m, null, 240m, 240m, 0m, 0m, 0.01m, true), Nothing(In)], Rendered.Of(Assert.Single(march.Periods)));
        Assert.Equal(OutRow(0m, 240m, -240m, 0m, 240m, 0m), Rendered.Of(AccountsOf(march, Out)));
        Assert.Equal([Open(April), Nothing(Out), Nothing(In)], Rendered.Of(Assert.Single(april.Periods)));
        Assert.Equal(OutRow(0m, 0m, 240m, 240m, 0m, 0m), Rendered.Of(AccountsOf(april, Out)));
    }

    [Fact]
    public async Task The_settlement_of_another_returns_period_is_a_settlement_too()
    {
        // The quarterly return settles the first quarter on the same tax accounts; the monthly one is not filed.
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), File(Quarterly, Day(1, 1)));

        var report = await ReadAsync(kernel, Monthly, March, Day(3, 31));

        Assert.Equal([Open(March), Rendered.Check(Out, 240m, null, 240m, 240m, 0m, 0m, 0.01m, true), Nothing(In)], Rendered.Of(Assert.Single(report.Periods)));
        Assert.Equal(OutRow(0m, 240m, -240m, 0m, 240m, 0m), Rendered.Of(AccountsOf(report, Out)));
    }

    [Fact]
    public async Task An_entry_with_only_the_number_or_only_the_text_of_a_settlement_is_movement()
    {
        // March's settlement is TMON-2026-03-1, "TMON 2026-03". April has none, so an entry that looks like one is not.
        var kernel = await KernelAsync(
            Sold(Day(3, 10), 1000m),
            File(Monthly, March),
            OutputEntry(Day(3, 20), 5m, documentNo: "TMON-2026-03-1", text: "Correction"),
            OutputEntry(Day(3, 21), 7m, documentNo: "X-2", text: "TMON 2026-03"),
            OutputEntry(Day(4, 20), 11m, documentNo: "TMON-2026-04-1", text: "TMON 2026-04"));

        var report = await ReadAsync(kernel, Monthly, March, Day(4, 30));

        Assert.Equal(OutRow(0m, 263m, -240m, 23m, 263m, 0m), Rendered.Of(AccountsOf(report, Out)));
        Assert.Equal((252m, 12m), (Row(report, March, Out).Ledger, Row(report, March, Out).LedgerDifference));
        Assert.Equal((11m, 11m), (Row(report, April, Out).Ledger, Row(report, April, Out).LedgerDifference));
    }

    // ---- The ledger side: by tax date, within a year -----------------------------------------------------------------------

    [Fact]
    public async Task Each_period_counts_by_tax_date_the_lines_posted_from_a_year_before_its_own_start()
    {
        // Decision 9. The range's scan starts at 1 March 2025, a year before its first period, but April and May keep their
        // own lower bounds. Each entry has its own power of two, so a sum names the entries in it.
        var kernel = await KernelAsync(
            OutputEntry(Day(2, 28, 2025), 1m, Day(3, 15)), // a day too early for March: in no period
            OutputEntry(Day(3, 1, 2025), 2m, Day(3, 15)), // March's first day less a year: in March
            OutputEntry(Day(3, 31, 2025), 4m, Day(4, 10)), // scanned for March, but a day too early for April: in no period
            OutputEntry(Day(4, 1, 2025), 8m, Day(4, 10)), // in April
            OutputEntry(Day(7, 10), 16m, Day(5, 20)), // posted after the range: in May (the scan has no upper bound)
            OutputEntry(Day(4, 20), 32m, Day(9, 1))); // moved in April, but dated after the range: in no period

        var report = await ReadAsync(kernel, Monthly, March, Day(5, 31));

        Assert.Equal([2m, 8m, 16m], report.Periods.Select(p => p.Checks[0].Ledger));
        Assert.Equal(Rendered.Total(Out, 0m, 0m, 0m, 26m), Rendered.Of(TotalOf(report, Out)));
        Assert.Equal(OutRow(15m, 32m, 0m, 47m, 26m, 6m), Rendered.Of(AccountsOf(report, Out)));
        Assert.Equal(await PagesAsync(Reader(kernel), report), report.Periods.SelectMany(Rendered.Of));
    }

    [Fact]
    public async Task A_scan_longer_than_a_page_counts_every_line_once()
    {
        // 1,203 lines of a cent in one entry, then two more entries: pages end inside an entry.
        var kernel = await KernelAsync(
            new PostLedgerEntry(Id(), Day(3, 5), "X-1", "Cents", [.. Enumerable.Range(0, 1203).Select(_ => new LedgerLine(OutputTax, -0.01m)), new LedgerLine(Bank, 12.03m)]),
            OutputEntry(Day(3, 6), 100m),
            OutputEntry(Day(4, 6), 1000m));

        var report = await ReadAsync(kernel, Monthly, March, Day(4, 30));

        Assert.Equal((112.03m, 1000m), (Row(report, March, Out).Ledger, Row(report, April, Out).Ledger));
        Assert.Equal(OutRow(0m, 1112.03m, 0m, 1112.03m, 1112.03m, 0m), Rendered.Of(AccountsOf(report, Out)));
    }

    // ---- The cap ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_cap_counts_the_lines_from_a_year_before_the_first_period_with_no_upper_bound()
    {
        // On the checks' accounts: one line before the scan, then three in it, the last of them after the range.
        var kernel = await KernelAsync(OutputEntry(Day(2, 28, 2025), 1m), OutputEntry(Day(3, 1, 2025), 2m), OutputEntry(Day(3, 10), 4m), OutputEntry(Day(12, 1), 8m));
        Task<VatReconciliationReport> Read(int cap, DateOnly from) => Reader(kernel, new TaxReturnReadOptions { MaxLedgerLines = cap }).ReconciliationAsync(Monthly, from, Day(5, 31), Ct);

        var atTheCap = await Read(3, March);
        var overTheCap = await Read(2, March);
        var laterRange = await Read(2, April);

        Assert.Equal(100_000, new TaxReturnReadOptions().MaxLedgerLines);
        Assert.Empty(atTheCap.Warnings);
        Assert.Equal((4m, false), (Row(atTheCap, March, Out).Ledger, atTheCap.Reconciles));
        Assert.Equal(OutRow(3m, 4m, 0m, 7m, 4m, 0m), Rendered.Of(AccountsOf(atTheCap, Out)));

        // Over it, only what comes from the balances and the documents is left, and the checks compare that. The report
        // does not reconcile: nobody looked at the ledger (SRE9).
        Assert.Equal(
            [
                Open(March), Rendered.Check(Out, 0m, null, 0m, null, 0m, null, 0m, true), Rendered.Check(In, 0m, null, 0m, null, 0m, null, 0m, true),
                Open(April), Rendered.Check(Out, 0m, null, 0m, null, 0m, null, 0m, true), Rendered.Check(In, 0m, null, 0m, null, 0m, null, 0m, true),
                Open(May), Rendered.Check(Out, 0m, null, 0m, null, 0m, null, 0m, true), Rendered.Check(In, 0m, null, 0m, null, 0m, null, 0m, true),
                Rendered.Total(Out, 0m, 0m, 0m, null),
                Rendered.Total(In, 0m, 0m, 0m, null),
                OutRow(3m, null, null, 7m, null, null),
                InRow(0m, null, null, 0m, null, null),
                Rendered.Reconciles(false),
                Rendered.Unavailable,
            ],
            Rendered.Of(overTheCap));

        // A range from April scans two lines: the same cap reads it. So does May's own page, which keeps the ledger figures
        // the range from March lost.
        Assert.Empty(laterRange.Warnings);
        Assert.Equal(OutRow(7m, 0m, 0m, 7m, 0m, 0m), Rendered.Of(AccountsOf(laterRange, Out)));
        var may = await Reader(kernel, new TaxReturnReadOptions { MaxLedgerLines = 2 }).PeriodAsync(Monthly, May, Ct);
        Assert.Equal([true, true], may.Preview.Reconciliation.Select(c => c.LedgerKnown));
    }

    [Fact]
    public async Task Over_the_cap_a_check_still_compares_declared_and_booked()
    {
        // The report does not reconcile over the cap whatever its checks say (SRE9), so the rows show what they compared.
        var kernel = await KernelAsync(Sold(Day(6, 10), 100m, category: High), Sold(Day(7, 10), 200m, category: High));

        var report = await Reader(kernel, new TaxReturnReadOptions { MaxLedgerLines = 1 }).ReconciliationAsync(Versioned, Day(6, 1), Day(7, 31), Ct);

        Assert.Equal(Rendered.Check(Out, 0m, null, 25m, null, -25m, null, 0.01m, false), Rendered.Of(Row(report, Day(6, 1), Out)));
        Assert.Equal(Rendered.Check(Out, 50m, null, 50m, null, 0m, null, 0.01m, true), Rendered.Of(Row(report, Day(7, 1), Out)));
        Assert.False(report.Reconciles);
        Assert.Equal(Rendered.Unavailable, Rendered.Of(Assert.Single(report.Warnings)));
    }
}
