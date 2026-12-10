using NewDay.Kernel;
using NewDay.Localization.EE;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;
using static NewDay.Modules.TaxReturns.Tests.VatReturnsWeb.VatReturnsWebTestData;

namespace NewDay.Modules.TaxReturns.Tests.VatReturnsWeb;

/// <summary>
/// Spec docs/specs/vat-returns-web.md §1 (VR1–VR5): the tax periods a company must file, from the first period with a
/// tax line or a filing to the current one, with due dates, overdue, the last filing and late documents; VD only where
/// there is something to list.
/// </summary>
public sealed class TaxPeriodListTests
{
    private static readonly DateOnly Jan31 = new(2027, 1, 31);
    private static readonly DateOnly Due2026Dec20 = new(2026, 12, 20);
    private static readonly DateOnly Due2027Jan20 = new(2027, 1, 20);
    private static readonly DateOnly Due2027Feb20 = new(2027, 2, 20);

    [Fact]
    public async Task VR1_every_period_to_file_newest_first_with_due_dates_status_and_the_last_filing()
    {
        // [SCENARIO] VR1: KMD November filed by hand; VD November not (N's EU sales); nothing to list for VD in
        // December or January, so those VD periods are not required and not listed.
        var kernel = KmdNovember(File(Kmd, November));

        var rows = await PeriodsAsync(kernel);

        Assert.Equal(
            "[" + string.Join(',',
                Row(Kmd, January2027, Jan31, Due2027Feb20, TaxPeriodStatus.Open, overdue: false, ended: false),
                Row(Kmd, December, Dec(31), Due2027Jan20, TaxPeriodStatus.Open, overdue: true, ended: true),
                Row(Kmd, November, Nov(30), Due2026Dec20, TaxPeriodStatus.Filed, overdue: false, ended: true),
                Row(VdReturn.Code, November, Nov(30), Due2026Dec20, TaxPeriodStatus.Open, overdue: true, ended: true)) + "]",
            Rows(rows));
        var filed = rows[2];
        Assert.Equal(Json(new TaxPeriodFilingSummary(1, TaxFilingKind.Original, TaxFilingChannels.Manual, TaxFilingStatus.FiledByHand, null)), Json(filed.LastFiling));
        Assert.Equal((false, 0), (filed.FilingPending, filed.LateDocuments));
        Assert.Null(rows[0].LastFiling);
        Assert.Equal(("VAT return (KMD) with annex INF", "Käibedeklaratsioon (KMD) koos lisaga INF"), (rows[0].ReturnLabels["en"], rows[0].ReturnLabels["et"]));
        Assert.Equal(("EU sales list (VD)", "Ühendusesisese käibe aruanne (VD)"), (rows[3].ReturnLabels["en"], rows[3].ReturnLabels["et"]));
    }

    [Fact]
    public async Task VR2_the_due_date_itself_is_not_overdue_the_day_after_is()
    {
        // [SCENARIO] VR2: nothing filed; KMD December is due on 20 Jan 2027.
        var kernel = KmdNovember();

        var onDueDate = await PeriodsAsync(kernel, new DateOnly(2027, 1, 20));
        var dayAfter = await PeriodsAsync(kernel, new DateOnly(2027, 1, 21));

        static (bool December, bool November) Overdue(IReadOnlyList<TaxPeriodSummary> rows) =>
            (rows.Single(r => r.ReturnCode == Kmd && r.Start == December).Overdue, rows.Single(r => r.ReturnCode == Kmd && r.Start == November).Overdue);

        Assert.Equal((false, true), Overdue(onDueDate));
        Assert.Equal((true, true), Overdue(dayAfter));
    }

    [Fact]
    public async Task VR3_with_nothing_posted_only_the_current_period_is_listed()
    {
        // [SCENARIO] VR3 (first part).
        var kernel = EstonianKernel();

        var rows = await PeriodsAsync(kernel, new DateOnly(2026, 12, 15));

        Assert.Equal("[" + Row(Kmd, December, Dec(31), Due2027Jan20, TaxPeriodStatus.Open, overdue: false, ended: false) + "]", Rows(rows));
    }

    [Fact]
    public async Task VR3_every_period_from_the_first_tax_line_to_today_is_listed_nil_months_included()
    {
        // [SCENARIO] VR3 (second part): one sale dated 5 Oct; November and December have nothing to declare but a nil KMD
        // must be filed; nothing before October (months before go-live are never overdue).
        var kernel = EstonianKernel(Sale(CustomerD, Oct(5), Services(1m, 100.00m)));

        var rows = await PeriodsAsync(kernel, new DateOnly(2027, 1, 5));

        Assert.Equal(
            "[" + string.Join(',',
                Row(Kmd, January2027, Jan31, Due2027Feb20, TaxPeriodStatus.Open, overdue: false, ended: false),
                Row(Kmd, December, Dec(31), Due2027Jan20, TaxPeriodStatus.Open, overdue: false, ended: true),
                Row(Kmd, November, Nov(30), Due2026Dec20, TaxPeriodStatus.Open, overdue: true, ended: true),
                Row(Kmd, October, Oct(31), new DateOnly(2026, 11, 20), TaxPeriodStatus.Open, overdue: true, ended: true)) + "]",
            Rows(rows));
    }

    [Fact]
    public async Task VR4_a_pending_filing_late_documents_and_the_authoritys_rejection_show_in_the_list()
    {
        // [SCENARIO] VR4.
        var kernel = KmdNovember(File(Kmd, November, KmdReturn.ChannelCode));

        var pending = (await PeriodsAsync(kernel)).Single(r => r.ReturnCode == Kmd && r.Start == November);
        Assert.Equal((TaxPeriodStatus.Filed, true, false), (pending.Status, pending.FilingPending, pending.Overdue));
        Assert.Equal(Json(new TaxPeriodFilingSummary(1, TaxFilingKind.Original, KmdReturn.ChannelCode, TaxFilingStatus.Pending, null)), Json(pending.LastFiling));

        Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));
        var late = (await PeriodsAsync(kernel)).Single(r => r.ReturnCode == Kmd && r.Start == November);
        Assert.Equal(1, late.LateDocuments);

        Assert.Equal(TaxFilingOutcome.Rejected, await WorkAsync(kernel, new RejectingEmtaChannel("period-closed")));
        var rejected = (await PeriodsAsync(kernel)).Single(r => r.ReturnCode == Kmd && r.Start == November);
        Assert.Equal((TaxPeriodStatus.Open, false, true, 0), (rejected.Status, rejected.FilingPending, rejected.Overdue, rejected.LateDocuments));
        Assert.Equal(TaxFilingStatus.Rejected, rejected.LastFiling!.Status);
    }

    [Fact]
    public async Task VR5_another_companys_periods_are_never_listed()
    {
        // [SCENARIO] VR5.
        var kernel = KmdNovember(File(Kmd, November));

        var other = await Reader(kernel, company: new CompanyId(Guid.NewGuid())).PeriodsAsync(Ct);

        Assert.Empty(other);
    }
}
