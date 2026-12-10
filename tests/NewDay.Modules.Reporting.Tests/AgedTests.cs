using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;
using static NewDay.Modules.Reporting.Tests.AgedTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// Spec docs/specs/slice-4/reporting.md section 6 (R70–R78): aged receivables and payables from the open items at an
/// as-of date, with buckets, and the reconciliation of each control account to the ledger.
/// </summary>
public sealed class AgedTests
{
    private static readonly string[] DefaultBuckets = ["not-due", "1-30", "31-60", "61-90", "over-90"];

    [Fact]
    public async Task R70_aged_receivables_at_30_November()
    {
        var report = await AgedReceivables(NewKernel(), Nov(30));

        Assert.Equal((AgedKind.Receivables, Nov(30), "EUR"), (report.Kind, report.AsOf, report.Currency));
        Assert.Equal(DefaultBuckets, report.Buckets.Select(b => b.Code));
        Assert.Equal(
            [(null, null), (1, 30), (31, 60), (61, 90), (91, (int?)null)],
            report.Buckets.Select(b => (b.FromDays, b.ToDays)));
        Assert.Equal(["Acme OÜ", "Beta AS"], report.Parties.Select(p => p.Name));

        var acme = report.Parties[0];
        Assert.Equal(C, acme.Party);
        Assert.Equal([124.00m, 234.00m, 0m, 0m, 0m], acme.Amounts);
        Assert.Equal(358.00m, acme.Total);
        Assert.Equal(
            [
                new AgedItem("SI-1", OpenItemKinds.SalesInvoice, Receivables, Nov(5), Nov(19), 11, 1, "EUR", 234.00m, 234.00m),
                new AgedItem("SI-3", OpenItemKinds.SalesInvoice, Receivables, Nov(25), new DateOnly(2026, 12, 9), 0, 0, "EUR", 124.00m, 124.00m),
            ],
            acme.Items);

        var beta = report.Parties[1];
        Assert.Equal([0m, 0m, 0m, 124.00m, 0m], beta.Amounts);
        Assert.Equal((76, 3), (Assert.Single(beta.Items).DaysOverdue, beta.Items[0].Bucket));

        Assert.Equal([124.00m, 234.00m, 0m, 124.00m, 0m], report.Totals);
        Assert.Equal(482.00m, report.Total);
        Assert.Equal([new ControlAccountCheck(Receivables, 482.00m, 482.00m, 0m)], report.ControlAccounts);
    }

    [Fact]
    public async Task R71_an_earlier_as_of_date_leaves_out_later_items_and_settlements()
    {
        var kernel = NewKernel();
        var report = await AgedReceivables(kernel, Nov(9));

        var acme = Party(report, "Acme OÜ");
        Assert.Equal([("SI-1", 434.00m, 0)], acme.Items.Select(i => (i.DocumentNo, i.RemainingAccounting, i.Bucket)));
        var si2 = Item(report, "SI-2");
        Assert.Equal((55, 2), (si2.DaysOverdue, si2.Bucket));
        Assert.Equal(558.00m, report.Total);
        Assert.Equal(AgedTestData.Ledger(kernel, Receivables, Nov(9)), report.Total);
        Assert.Equal(0m, Assert.Single(report.ControlAccounts).Difference);
    }

    [Theory]
    [InlineData(2026, 11, 19, "SI-1", 0, 0)]
    [InlineData(2026, 11, 20, "SI-1", 1, 1)]
    [InlineData(2026, 10, 15, "SI-2", 30, 1)]
    [InlineData(2026, 10, 16, "SI-2", 31, 2)]
    [InlineData(2026, 12, 14, "SI-2", 90, 3)]
    [InlineData(2026, 12, 15, "SI-2", 91, 4)]
    [InlineData(2026, 9, 15, "SI-2", 0, 0)]
    public async Task R72_bucket_boundaries(int year, int month, int day, string documentNo, int days, int bucket)
    {
        var report = await AgedReceivables(NewKernel(), new DateOnly(year, month, day));

        var item = Item(report, documentNo);
        Assert.Equal((days, bucket), (item.DaysOverdue, item.Bucket));
    }

    [Fact]
    public async Task R73_a_settlement_unapplied_later_still_counts_before_its_unapplication()
    {
        var kernel = NewKernel(new UnapplySettlement(Id(), Pr1Id, Nov(20)));

        var before = await AgedReceivables(kernel, Nov(15));
        Assert.Equal(234.00m, Item(before, "SI-1").RemainingAccounting);
        Assert.DoesNotContain(before.Parties.SelectMany(p => p.Items), i => i.DocumentNo == "PR-1");

        var after = await AgedReceivables(kernel, Nov(25));
        Assert.Equal(434.00m, Item(after, "SI-1").RemainingAccounting);
        var pr1 = Item(after, "PR-1");
        Assert.Equal((OpenItemKinds.Payment, Nov(10), 15, 1, -200.00m), (pr1.Kind, pr1.DueDate, pr1.DaysOverdue, pr1.Bucket, pr1.RemainingAccounting));
        Assert.Equal(234.00m, Party(after, "Acme OÜ").Amounts[1]);
        Assert.Equal(AgedTestData.Ledger(kernel, Receivables, Nov(25)), after.Total);
        Assert.Equal(0m, Assert.Single(after.ControlAccounts).Difference);
    }

    [Fact]
    public async Task R74_aged_payables_show_what_is_owed_as_positive()
    {
        var kernel = NewKernel();
        var report = await AgedPayables(kernel, Nov(30));

        var tarnija = Assert.Single(report.Parties);
        Assert.Equal(("Tarnija AS", V), (tarnija.Name, tarnija.Party));
        Assert.Equal([0m, 600.00m, 0m, 0m, 0m], tarnija.Amounts);
        var pi1 = Assert.Single(tarnija.Items);
        Assert.Equal(("PI-1", OpenItemKinds.PurchaseInvoice, Payables, Nov(19), 11, 600.00m, 600.00m), (pi1.DocumentNo, pi1.Kind, pi1.Account, pi1.DueDate, pi1.DaysOverdue, pi1.Remaining, pi1.RemainingAccounting));
        Assert.Equal(-600.00m, AgedTestData.Ledger(kernel, Payables, Nov(30)));
        Assert.Equal([new ControlAccountCheck(Payables, 600.00m, 600.00m, 0m)], report.ControlAccounts);

        // Customers' items are not payables, vendors' are not receivables.
        Assert.DoesNotContain((await AgedReceivables(kernel, Nov(30))).Parties, p => p.Party == V);
    }

    [Fact]
    public async Task R75_a_foreign_currency_item_shows_both_amounts_and_the_ledger_still_reconciles()
    {
        var kernel = NewKernel(
            new CreateCurrency(Id(), "USD", "US dollar", 2),
            new SetExchangeRate(Id(), "USD", Nov(1), 0.92m),
            new SetExchangeRate(Id(), "USD", Nov(20), 0.95m),
            new PostSalesInvoice(Id(), CustomerD, Nov(5), [Line(1m, 100.00m)], Currency: "USD"),                                       // SI-4 124.00 USD = 114.08
            new RecordReceivedPayment(Id(), CustomerD, Nov(20), Bank, 62.00m, "USD", null, [new PaymentApplication("SI-4", null)]));    // PR-2

        var report = await AgedReceivables(kernel, Nov(30));

        var si4 = Item(report, "SI-4");
        Assert.Equal(("USD", 62.00m, 57.04m, 1), (si4.Currency, si4.Remaining, si4.RemainingAccounting, si4.Bucket));
        Assert.Equal(124.00m + 57.04m, Party(report, "Beta AS").Total);
        var control = Assert.Single(report.ControlAccounts);
        Assert.Equal((482.00m + 57.04m, 0m), (control.Ledger, control.Difference));
    }

    [Fact]
    public async Task R76_custom_buckets()
    {
        var report = await AgedReceivables(NewKernel(), Nov(30), [15, 45]);

        Assert.Equal(["not-due", "1-15", "16-45", "over-45"], report.Buckets.Select(b => b.Code));
        Assert.Equal(["Not due", "1–15", "16–45", "Over 45"], report.Buckets.Select(b => b.Label));
        Assert.Equal(1, Item(report, "SI-1").Bucket);
        Assert.Equal(3, Item(report, "SI-2").Bucket);
        Assert.Equal([124.00m, 234.00m, 0m, 124.00m], report.Totals);
    }

    [Theory]
    [InlineData(new int[0])]
    [InlineData(new[] { 30, 30 })]
    [InlineData(new[] { 60, 30 })]
    [InlineData(new[] { 0, 30 })]
    [InlineData(new[] { -5 })]
    [InlineData(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 })]
    public async Task R76_invalid_buckets_are_refused(int[] buckets)
    {
        var refused = await Assert.ThrowsAsync<ReportException>(() => AgedReceivables(NewKernel(), Nov(30), buckets));
        Assert.Equal("buckets", ReportingTestData.SingleError(refused, ReportingErrors.BucketsInvalid).Field);
    }

    [Fact]
    public async Task R77_a_ledger_line_without_an_open_item_shows_as_a_difference()
    {
        var kernel = NewKernel(ReportingTestData.Entry(Id(), Nov(28), "ODD-1", new(Receivables, 50.00m), new(EstonianRevenue, -50.00m)));

        var report = await AgedReceivables(kernel, Nov(30));

        Assert.Equal([new ControlAccountCheck(Receivables, 532.00m, 482.00m, 50.00m)], report.ControlAccounts);
        Assert.Equal(482.00m, report.Total);
    }

    [Fact]
    public async Task R78_a_reversed_payment_is_listed_until_its_reversal()
    {
        var kernel = NewKernel(
            new RecordReceivedPayment(Id(), CustomerC, Nov(12), Bank, 100.00m),   // PR-2
            new ReversePayment(Id(), "PR-2", Nov(14)));

        var before = await AgedReceivables(kernel, Nov(13));
        var pr2 = Item(before, "PR-2");
        Assert.Equal((-100.00m, 1), (pr2.RemainingAccounting, pr2.Bucket));
        Assert.Equal(0m, Assert.Single(before.ControlAccounts).Difference);

        var after = await AgedReceivables(kernel, Nov(15));
        Assert.DoesNotContain(after.Parties.SelectMany(p => p.Items), i => i.DocumentNo == "PR-2");
        Assert.Equal(0m, Assert.Single(after.ControlAccounts).Difference);
    }

    [Fact]
    public async Task R70_a_closed_item_is_not_listed_and_a_party_with_nothing_open_is_left_out()
    {
        var kernel = NewKernel(new RecordReceivedPayment(Id(), CustomerD, Nov(29), Bank, 124.00m, null, null, [new PaymentApplication("SI-2", null)]));

        var report = await AgedReceivables(kernel, Nov(30));

        Assert.Equal(["Acme OÜ"], report.Parties.Select(p => p.Name));
        Assert.Equal(358.00m, report.Total);
        Assert.Equal(0m, Assert.Single(report.ControlAccounts).Difference);
    }

    private const string EstonianRevenue = Localization.EE.EstonianAccounts.Revenue;
}
