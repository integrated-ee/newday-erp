using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Reporting;
using NewDay.Modules.TaxReturns.Tests.Reconciliation;
using static NewDay.Modules.TaxReturns.Tests.Estonia.Reconciliation.VatData;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.Reconciliation;

/// <summary>
/// SR60–SR65, SR67 and SR68 of docs/specs/standard-reports.md (#95): the VAT reconciliation of KMD over a range of months,
/// with the spec's books and exact figures, in memory. SR66 and the HTTP statuses are in the host tests, SR68 on PostgreSQL in
/// <see cref="VatReconciliationPostgresTests"/>, and the rules these books do not reach in <see cref="RangeReconciliationTests"/>.
/// </summary>
public sealed class VatReconciliationReadTests
{
    private static DateOnly Date(string date) => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task The_books_hold_the_entries_of_the_specs_table()
    {
        // The givens themselves: every figure below rests on these lines and tax dates.
        var kernel = await BooksAsync(Pi12());

        Assert.Equal(
            [
                "2026-11-10 SI-11: 1200 1240.00, 2410 -240.00, 3000 -1000.00",
                "2026-11-12 PI-11: 1310 120.00, 2100 -620.00, 4000 500.00",
                "2026-11-30 GJ-1: 2410 -10.00, 4100 10.00",
                "2026-11-30 KMD-2026-11-1: 1310 -120.00, 1350 -120.00, 2410 240.00",
                "2026-12-05 SI-12: 1200 2480.00, 2410 -480.00, 3000 -2000.00",
                "2027-01-04 PI-12: 1310 24.00 (tax date 2026-12-28), 2100 -124.00, 4000 100.00",
            ],
            kernel.Journal.Select(e => FormattableString.Invariant($"{e.Entry.PostingDate:yyyy-MM-dd} {e.Entry.DocumentNo}: ") + string.Join(", ", e.Entry.Lines
                .OrderBy(l => l.Account, StringComparer.Ordinal)
                .Select(l => FormattableString.Invariant($"{l.Account} {l.Amount.Amount:0.00}") + (l.TaxDate is { } t && t != e.Entry.PostingDate ? FormattableString.Invariant($" (tax date {t:yyyy-MM-dd})") : "")))));
        Assert.Equal("KMD 2026-11", Assert.Single(kernel.Journal, e => e.Entry.DocumentNo == "KMD-2026-11-1").Entry.Description);
    }

    [Fact]
    public async Task SR60_two_months_with_their_checks_totals_and_the_accounts_movement()
    {
        // [SCENARIO] SR60.
        var kernel = await BooksAsync();

        var report = await Sr60Async(Reader(kernel));

        Assert.Equal(Sr60Lines(), Rendered.Of(report));
        Assert.Equal((Kmd, November, Dec31), (report.ReturnCode, report.From, report.To));
        var page = await Reader(kernel).PeriodAsync(Kmd, November, Ct);
        Assert.Equal(Json(page.ReturnLabels), Json(report.ReturnLabels));
        Assert.All(report.Periods, p => Assert.Equal(Json(page.Preview.Reconciliation.Select(c => c.Labels)), Json(p.Checks.Select(c => c.Labels))));
    }

    [Fact]
    public async Task SR61_the_period_pages_show_the_same_checks()
    {
        // [SCENARIO] SR61: get_tax_period of both months shows SR60's figures, and the range shows each page's.
        var kernel = await BooksAsync();

        var november = Rendered.Of(await Reader(kernel).PeriodAsync(Kmd, November, Ct));
        var december = Rendered.Of(await Reader(kernel).PeriodAsync(Kmd, December, Ct));
        var report = await Sr60Async(Reader(kernel));

        Assert.Equal(NovemberLines(), november);
        Assert.Equal(DecemberLines(), december);
        Assert.Equal([.. november, .. december], report.Periods.SelectMany(Rendered.Of));
    }

    [Fact]
    public async Task SR62_a_purchase_posted_after_the_range_counts_by_its_tax_date_and_shows_as_a_tax_date_difference()
    {
        // [SCENARIO] SR62: PI-12 is posted on 4 Jan 2027, its VAT dated 28 Dec 2026.
        var report = await Sr60Async(Reader(await BooksAsync(Pi12())));

        Assert.Equal(
            [
                .. NovemberLines(),
                .. DecemberLines()[..2],
                Rendered.Check(Input, 24.00m, null, 24.00m, 24.00m, 0.00m, 0.00m, 0.01m, true),
                Rendered.Total(Output, 720.00m, 240.00m, 720.00m, 730.00m),
                Rendered.Total(Input, 144.00m, 120.00m, 144.00m, 144.00m),
                Rendered.Accounts(Output, OutputAccounts, -1m, 0.00m, 730.00m, -240.00m, 490.00m, 730.00m, 0.00m),
                Rendered.Accounts(Input, InputAccounts, 1m, 0.00m, 120.00m, -120.00m, 0.00m, 144.00m, -24.00m),
                Rendered.Reconciles(false),
            ],
            Rendered.Of(report));
    }

    [Fact]
    public async Task SR63_a_range_from_the_middle_of_a_month_starts_with_the_next_one()
    {
        // [SCENARIO] SR63: 15 Nov – 31 Dec holds December only. Its opening balance is GJ-1's 10.00, which November's
        // settlement left on 2410. November does not reconcile, but it is not in the range.
        var report = await Reader(await BooksAsync()).ReconciliationAsync(Kmd, Nov(15), Dec31, Ct);

        Assert.Equal(
            [
                .. DecemberLines(),
                Rendered.Total(Output, 480.00m, 0.00m, 480.00m, 480.00m),
                Rendered.Total(Input, 0.00m, 0.00m, 0.00m, 0.00m),
                Rendered.Accounts(Output, OutputAccounts, -1m, 10.00m, 480.00m, 0.00m, 490.00m, 480.00m, 0.00m),
                Rendered.Accounts(Input, InputAccounts, 1m, 0.00m, 0.00m, 0.00m, 0.00m, 0.00m, 0.00m),
                Rendered.Reconciles(true),
            ],
            Rendered.Of(report));
    }

    [Fact]
    public async Task SR64_over_the_cap_the_ledger_figures_are_unknown_and_the_rest_stays()
    {
        // [SCENARIO] SR64: the cap set to 1 line. Unknown is null, never 0; November's checks now reconcile, the report does
        // not (SRE9).
        var kernel = await BooksAsync();

        Assert.Equal(WithoutLedger(), Rendered.Of(await Sr60Async(Capped(kernel, 1))));
    }

    [Fact]
    public async Task SR64_the_scan_has_six_lines_so_a_cap_of_six_reads_it_and_a_cap_of_five_does_not()
    {
        // The settlement's two lines count too: "exceeds" is more lines than the cap, not as many.
        var kernel = await BooksAsync();

        Assert.Equal(Sr60Lines(), Rendered.Of(await Sr60Async(Capped(kernel, 6))));
        Assert.Equal(WithoutLedger(), Rendered.Of(await Sr60Async(Capped(kernel, 5))));
    }

    private static string[] WithoutLedger() =>
    [
        Rendered.Period(November, Nov(30), TaxPeriodStatus.Filed, TaxReturnNextStep.None),
        Rendered.Check(Output, 240.00m, 240.00m, 240.00m, null, 0.00m, null, 0.01m, true),
        Rendered.Check(Input, 120.00m, 120.00m, 120.00m, null, 0.00m, null, 0.01m, true),
        Rendered.Period(December, Dec31, TaxPeriodStatus.Open, TaxReturnNextStep.File),
        Rendered.Check(Output, 480.00m, null, 480.00m, null, 0.00m, null, 0.01m, true),
        Rendered.Check(Input, 0.00m, null, 0.00m, null, 0.00m, null, 0.00m, true),
        Rendered.Total(Output, 720.00m, 240.00m, 720.00m, null),
        Rendered.Total(Input, 120.00m, 120.00m, 120.00m, null),
        Rendered.Accounts(Output, OutputAccounts, -1m, 0.00m, null, null, 490.00m, null, null),
        Rendered.Accounts(Input, InputAccounts, 1m, 0.00m, null, null, 0.00m, null, null),
        Rendered.Reconciles(false),
        Rendered.Unavailable,
    ];

    [Theory]
    [InlineData("KMDX", "2026-11-01", "2026-12-31", "vat.return-unknown", "returnCode", "return-offered", null)]
    [InlineData("KMD", "2026-12-31", "2026-11-01", "vat.reconciliation-range-invalid", "from", "reconciliation-range", null)]
    [InlineData("KMD", "1899-12-31", "2026-12-31", "vat.reconciliation-range-invalid", "from", "reconciliation-range", null)]
    [InlineData("KMD", "2026-11-01", "2028-11-30", "vat.reconciliation-range-too-long", "to", "reconciliation-at-most-24-periods", "24")]
    public async Task SR65_an_unknown_return_and_a_range_that_is_not_valid_or_too_long_are_refused(
        string returnCode, string from, string to, string code, string field, string rule, string? max)
    {
        // [SCENARIO] SR65. The 25 months are November 2026 to November 2028. The HTTP statuses are in the host tests.
        var reader = Reader(await BooksAsync());

        var error = await RefusedAsync(() => reader.ReconciliationAsync(returnCode, Date(from), Date(to), Ct));

        Assert.Equal((code, field, rule), (error.Code, error.Field, error.Rule));
        Assert.Equal(max, error.Args?.GetValueOrDefault("max"));
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public async Task SR67_the_general_ledger_detail_of_a_checks_accounts_has_its_opening_and_closing_balance()
    {
        // [SCENARIO] SR67: get_gl_detail of the same dates, summed over a check's accounts and times its sign.
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. VatData.Modules(), new ReportingModule()]));
        await GivenNaidisAsync(kernel);
        await GivenAsync(kernel, Company, Pi12());
        var ledger = new ReportService(Scope(kernel, Today));

        var report = await Sr60Async(Reader(kernel));

        Assert.Equal([(Output, 0.00m, 490.00m), (Input, 0.00m, 0.00m)], report.Accounts.Select(a => (a.Code, a.Opening, a.Closing)));
        foreach (var check in report.Accounts)
        {
            var detail = await ledger.GlDetailAsync(new GlDetailRequest(November, Dec31, string.Join(",", check.Accounts)), Ct);

            Assert.NotEmpty(detail.Accounts);
            Assert.Equal((check.Opening, check.Closing), (check.Sign * detail.Accounts.Sum(a => a.Opening), check.Sign * detail.Accounts.Sum(a => a.Closing)));

            // Movement and settlements together are what the detail lists between the two balances.
            Assert.Equal(check.Movement + check.Settlements, check.Sign * detail.Accounts.Sum(a => a.Debit - a.Credit));
        }
    }

    [Fact]
    public async Task SR68_two_companies_of_a_tenant_with_the_same_chart_customer_and_document_number_never_mix()
    {
        // [SCENARIO] SR68, in memory.
        var kernel = await BooksAsync();
        await GivenNaidisKaksAsync(kernel);

        Assert.Equal(Sr60Lines(), Rendered.Of(await Sr60Async(Reader(kernel))));
        Assert.Equal(NaidisKaksLines(), Rendered.Of(await Sr60Async(Reader(kernel, SecondCompany))));
    }

    [Fact]
    public async Task SR68_another_companys_settlement_is_not_this_companys()
    {
        // Näidis Kaks has not filed November: an entry of its own with the number and text of Näidis OÜ's settlement is no
        // settlement there.
        var kernel = await BooksAsync();
        await GivenNaidisKaksAsync(kernel);
        await GivenAsync(kernel, SecondCompany, new PostLedgerEntry(Id(), Nov(30), "KMD-2026-11-1", "KMD 2026-11", [new LedgerLine("4100", 30.00m), new LedgerLine(EstonianAccounts.VatPayable, -30.00m)]));

        var second = await Sr60Async(Reader(kernel, SecondCompany));

        Assert.Equal(Rendered.Accounts(Output, OutputAccounts, -1m, 0.00m, 1230.00m, 0.00m, 1230.00m, 1230.00m, 0.00m), Rendered.Of(second.Accounts[0]));
        Assert.Equal((1230.00m, 30.00m, false), (second.Periods[0].Checks[0].Ledger, second.Periods[0].Checks[0].LedgerDifference, second.Periods[0].Checks[0].Reconciles));
        Assert.Equal(Sr60Lines(), Rendered.Of(await Sr60Async(Reader(kernel))));
    }
}
