using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>DD40–DD44 for the small run (docs/specs/demo-data.md 3.4, 3.6, 7, 9.5), counted from the kernel.</summary>
[Collection(SmallRunGroup.Name)]
public sealed class StoryAndVolumeTests(SmallRunFixture fixture)
{
    private static readonly DateOnly DisputeDay = new(2026, 11, 16);

    private RecordedRun Run => fixture.Run.AssertComplete();

    [Fact]
    public void DD40_resources_customers_and_vendors_are_6_15_and_10()
    {
        SmallScale.Resources(Run);
        SmallScale.Customers(Run);
        SmallScale.Vendors(Run);
        Assert.Equal(5, Run.Plans.Where(p => p.Stage == DemoStage.Setup).SelectMany(p => p.Plan.Commands).Count(c => Demo.ContractName(c) == "resource.create"));
    }

    [Fact]
    public void DD40_time_entries_are_500_to_900_with_1_to_3_entries_a_person_a_working_day()
    {
        SmallScale.TimeEntries(Run);
        var time = Run.Events("project-entry.time-recorded");
        foreach (var day in time.GroupBy(e => (Resource: e.Id("resourceId"), Date: e.Date("date"))))
        {
            Assert.True(Demo.IsWorkingDay(day.Key.Date), $"Time on {day.Key.Date}, not a working day.");
            Assert.InRange(day.Count(), 1, 3);
            Assert.InRange(day.Sum(e => e.Dec("hours")), 8m, 10m);
        }

        // 8 h a day, 9–10 h on about 5 % of days.
        var days = time.GroupBy(e => (e.Id("resourceId"), e.Date("date"))).Select(g => g.Sum(e => e.Dec("hours"))).ToArray();
        Assert.InRange(days.Count(h => h > 8m) * 100 / days.Length, 1, 15);
    }

    [Fact]
    public void DD40_opportunities_and_quotes()
    {
        SmallScale.Opportunities(Run);
        SmallScale.Quotes(Run);
    }

    [Fact]
    public void DD40_sales_invoices_and_the_one_credit_memo()
    {
        SmallScale.SalesInvoices(Run);
        SmallScale.CreditMemos(Run);
    }

    [Fact]
    public void DD40_purchase_invoices() => SmallScale.PurchaseInvoices(Run);

    [Fact]
    public void DD40_one_bank_statement_per_working_day_up_to_the_day_before_Today() => SmallScale.BankStatements(Run);

    [Fact]
    public void DD40_payroll_depreciation_VAT_returns_and_closed_months()
    {
        SmallScale.Payroll(Run);
        SmallScale.Depreciation(Run);
        SmallScale.VatReturns(Run);
        SmallScale.ClosedMonths(Run);
    }

    [Fact]
    public void DD41_the_small_run_s_financial_shape_holds()
    {
        // 3.4: result −10 % to +20 % of revenue; at most one month with a loss; personnel ÷ all costs 55–80 %; some open
        // receivables overdue at Today.
        var category = Run.Events("account.created").GroupBy(e => e.Str("no")).ToDictionary(g => g.Key, g => g.Last().Str("category").ToUpperInvariant());
        var lines = Run.Kernel.Journal
            .SelectMany(p => p.Entry.Lines.Where(l => l.Ledger is null).Select(l => (p.CommandId, Month: Demo.MonthStart(p.Entry.PostingDate), Line: l)))
            .ToArray();
        decimal Income(IEnumerable<(Guid CommandId, DateOnly Month, JournalLine Line)> ls) => -ls.Where(x => category.GetValueOrDefault(x.Line.Account) == "INCOME").Sum(x => x.Line.Amount.Amount);
        decimal Expense(IEnumerable<(Guid CommandId, DateOnly Month, JournalLine Line)> ls) => ls.Where(x => category.GetValueOrDefault(x.Line.Account) == "EXPENSE").Sum(x => x.Line.Amount.Amount);

        var revenue = Income(lines);
        var costs = Expense(lines);
        Assert.True(revenue > 0, "No revenue.");
        Assert.InRange((revenue - costs) / revenue, -0.10m, 0.20m);

        var lossMonths = lines.GroupBy(x => x.Month).Count(g => Income(g) - Expense(g) < 0);
        Assert.True(lossMonths <= 1, $"{lossMonths} months with a loss.");

        var payroll = Run.Audit.Where(a => a.CommandName == "journal.reverse"
                || (a.CommandName == "journal.post" && Demo.Json(a.Command).StrOrNull("description")?.StartsWith("Payroll", StringComparison.Ordinal) == true))
            .Select(a => a.CommandId)
            .ToHashSet();
        var personnel = Expense(lines.Where(x => payroll.Contains(x.CommandId)));
        Assert.InRange(personnel / costs, 0.55m, 0.80m);

        Assert.Contains(OpenSalesInvoices(), i => i.DueDate < Demo.Today);
    }

    [Fact]
    public void DD42_the_disputed_invoice_is_credited_in_full_its_disputed_entries_reversed_and_the_rest_invoiced_again()
    {
        // [SCENARIO] DD42, credit memo story: D is the largest T&M invoice posted with date 31 Oct 2026 (sent Mon 2 Nov).
        var tm = Run.EventsWithLog("project.invoiced")
            .Where(e => e.Json.Date("postingDate") == new DateOnly(2026, 10, 31) && e.Json.Arr("planLineCodes").Count == 0 && e.Json.Arr("entryIds").Count > 0)
            .ToArray();
        Assert.NotEmpty(tm);
        var largest = tm.Max(e => e.Json.Dec("net"));
        var d = Assert.Single(tm, e => e.Json.Dec("net") == largest);
        var dNo = d.Json.Str("invoiceNo");
        var dInvoice = Assert.Single(Run.Events("sales.invoice-posted"), e => e.Str("no") == dNo);
        Assert.Equal(new DateOnly(2026, 11, 2), Demo.TallinnDate(Run.Kernel.Audit.First(a => a.CommandId == d.Recorded.CommandId).CommittedAt));

        // On Mon 16 Nov: one credit memo whose total equals D's (net and VAT), applied to D, so D's open amount is 0.
        var memo = Assert.Single(Run.Events("sales.credit-memo-posted"));
        Assert.Equal(dNo, memo.Str("invoiceNo"));
        Assert.Equal(DisputeDay, memo.Date("postingDate"));
        Assert.Equal(dInvoice.Dec("net"), Math.Abs(memo.Dec("net")));
        Assert.Equal(dInvoice.Dec("tax"), Math.Abs(memo.Dec("tax")));
        Assert.Equal(dInvoice.Dec("total"), Math.Abs(memo.Dec("total")));
        // Applied to D by the kernel at posting (Payments Y2/Y3; spec 3.6 erratum): no settlement.apply-credit-memo is sent,
        // and the credit memo's open item is closed against D, the same day.
        Assert.Empty(Run.CommandsNamed("settlement.apply-credit-memo"));
        var memoSettled = Run.Events("payments.item-settled").Where(e => e.Str("documentNo") == memo.Str("no")).ToArray();
        Assert.NotEmpty(memoSettled);
        Assert.All(memoSettled, e =>
        {
            Assert.Equal(DisputeDay, e.Date("postingDate"));
            Assert.Contains(dNo, e.Strs("counterDocuments"));
        });
        Assert.Equal(Math.Abs(memo.Dec("total")), Math.Abs(memoSettled.Sum(e => e.Dec("amount"))));
        Assert.DoesNotContain(OpenSalesInvoices(), i => i.No == dNo);

        // The disputed entries: D's entries of its lowest-priced resource dated 26–31 Oct, each reversed; no other entry of D.
        var dEntries = d.Json.Ids("entryIds").ToHashSet();
        var time = Run.Events("project-entry.time-recorded").Where(e => dEntries.Contains(e.Id("entryId"))).ToArray();
        var cheapest = time.GroupBy(e => e.Id("resourceId")).OrderBy(g => g.Max(e => e.Dec("unitPrice"))).First().Key;
        var disputed = time.Where(e => e.Id("resourceId") == cheapest && e.Date("date") >= new DateOnly(2026, 10, 26) && e.Date("date") <= new DateOnly(2026, 10, 31)).ToArray();
        Assert.NotEmpty(disputed);
        var reversed = Run.Events("project-entry.reversed").Select(e => e.Id("entryId")).Where(dEntries.Contains).ToHashSet();
        Assert.Equal(disputed.Select(e => e.Id("entryId")).Order(), reversed.Order());

        // One new invoice dated 16 Nov whose entries are exactly D's less the disputed ones, net D's net less their value.
        var again = Assert.Single(Run.Events("project.invoiced"), e => e.Date("postingDate") == DisputeDay && e.Arr("planLineCodes").Count == 0);
        Assert.Equal(d.Json.Str("projectCode"), again.Str("projectCode"));
        Assert.Equal(dEntries.Except(reversed).Order(), again.Ids("entryIds").Order());
        Assert.Equal(d.Json.Dec("net") - disputed.Sum(e => e.Dec("value")), again.Dec("net"));

        // The customer withheld payment of D: nothing but the credit memo settled it.
        Assert.DoesNotContain(Run.CommandsNamed("payment.record-received"), p => p.GetRawText().Contains($"\"{dNo}\"", StringComparison.Ordinal));
    }

    [Fact]
    public void DD42_the_other_stories_overdue_partly_paid_and_the_pipeline()
    {
        var open = OpenSalesInvoices();
        Assert.Contains(open, i => i.DueDate < Demo.Today);
        Assert.Contains(open, i => i.Settled > 0 && i.Settled < i.Total);
        SmallScale.Opportunities(Run);
        SmallScale.Quotes(Run);
        Assert.Single(Run.Events("period.reopened"));
    }

    [Fact]
    public void DD42_USD_every_month_has_USD_invoices_a_month_end_revaluation_and_realized_differences()
    {
        var revaluations = Run.CommandsNamed("revaluation.post").Select(c => c.Date("postingDate")).ToArray();
        Assert.Equal([new DateOnly(2026, 9, 30), new DateOnly(2026, 10, 31), new DateOnly(2026, 11, 30)], revaluations.Order().ToArray());
        Assert.Contains(Run.Events("payments.settlement-applied"), e => e.Has("realizedGainLoss") && e.Dec("realizedGainLoss") != 0);

        // A synthetic USD rate every Monday and every month's last day, never the ECB.
        var rates = Run.CommandsNamed("currency.set-exchange-rate").Where(c => c.Str("currency") == "USD").Select(c => c.Date("validFrom")).ToHashSet();
        for (var day = Demo.Start; day <= Demo.Today; day = day.AddDays(1))
        {
            if (day.DayOfWeek == DayOfWeek.Monday || day.AddDays(1).Day == 1)
            {
                Assert.Contains(day, rates);
            }
        }

        Assert.Empty(Run.CommandsNamed("currency.import-rates"));
    }

    [Fact]
    public void DD43_the_home_key_figures_have_every_section_non_zero()
    {
        var check = Assert.Single(fixture.Verify.Checks, c => c.Id == "key-figures");
        Assert.True(check.Passed, string.Join("; ", check.Findings));
    }

    [Fact]
    public void DD44_the_smoke_list_returns_rows_and_the_run_has_what_each_list_shows()
    {
        var check = Assert.Single(fixture.Verify.Checks, c => c.Id == "smoke");
        Assert.True(check.Passed, string.Join("; ", check.Findings));

        foreach (var command in new[]
        {
            "customer.create", "vendor.create", "contact.create", "resource.create", "project.create", "project-entry.record-time",
            "project-entry.record-expense", "contract.create", "crm.create-opportunity", "crm.log-interaction", "sales.create-quote",
            "purchase.post-invoice", "bank-statement.import", "journal.post", "journal.post-recurring", "journal.reverse",
            "journal.create-recurring", "currency.create", "vat.file-return", "vat.amend-return",
        })
        {
            Assert.True(Run.CommandsNamed(command).Count > 0, $"The run sent no {command}.");
        }

        Assert.Contains(Run.Audit, a => a.Actor.Kind == ActorKind.Person);
        Assert.Contains(Run.Audit, a => a.Actor.Kind == ActorKind.Agent);
        Assert.NotEmpty(Run.Report.RecentBankEntries);
        Assert.Contains(Run.Events("bank.entry-posted-to-account"), _ => true);
    }

    private sealed record OpenInvoice(string No, DateOnly DueDate, decimal Total, decimal Settled);

    /// <summary>Sales invoices with an open amount at Today: total less every settlement of the invoice (payments and credit memos).</summary>
    private IReadOnlyList<OpenInvoice> OpenSalesInvoices()
    {
        var settled = Run.Events("payments.item-settled").GroupBy(e => e.Str("documentNo")).ToDictionary(g => g.Key, g => g.Sum(e => Math.Abs(e.Dec("amount"))));
        return Run.Events("sales.invoice-posted")
            .Select(e => new OpenInvoice(e.Str("no"), e.Date("dueDate"), e.Dec("total"), settled.GetValueOrDefault(e.Str("no"))))
            .Where(i => i.Settled < i.Total)
            .ToArray();
    }
}
