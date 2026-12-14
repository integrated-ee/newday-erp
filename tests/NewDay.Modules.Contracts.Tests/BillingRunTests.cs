using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>Spec contracts §2, C6–C18: billing runs post one sales invoice per due period through <c>sales.post-invoice</c>.</summary>
public sealed class BillingRunTests
{
    private const string Standard = EstonianTaxCategories.Standard;
    private const string Services = EstonianPostingGroups.Services;

    /// <summary>The invoice line text of a contract line for a period (spec model: en dash U+2013 between the dates).</summary>
    private static string Text(string description, DateOnly start, DateOnly end) =>
        $"{description} ({start:yyyy-MM-dd} – {end:yyyy-MM-dd})";

    /// <summary>The sum per account of every journal line of a result.</summary>
    private static Dictionary<string, decimal> ByAccount(ExecutionResult result) =>
        result.JournalEntries.SelectMany(e => e.Lines).GroupBy(l => l.Account).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount.Amount));

    [Fact]
    public void C6_a_run_on_1_november_posts_si_1_for_november_through_sales_post_invoice()
    {
        // [SCENARIO] C6: November has not ended on 1 Nov, so the step gives no supply date and the EE pack's tax point
        // (earliest of supply and payment, supply defaulting to the document date) makes the VAT date 1 Nov.
        var result = WithCustomers().GivenExecuted(Ct1Contract()).When(Run(Nov(1)));
        var executed = result.Executed;
        var kernel = result.Kernel;

        Assert.True(executed.Committed, Json(executed.Errors));
        Assert.Equal(["contract.run-billing", "sales.post-invoice"], StepNames(executed));
        Assert.Equal(["SI-1"], executed.Numbers.Select(n => n.Value).ToArray());

        var step = Assert.Single(InvoiceSteps(executed));
        Assert.Equal((CustomerC, Nov(1), (DateOnly?)null, "CT-1"), (step.CustomerId, step.PostingDate, step.SupplyDate, step.Reference));
        Assert.Null(step.QuoteId);
        JsonEqual(
            new[]
            {
                new SalesLine(Text("Hosting", Nov(1), Nov(30)), 1m, 49.90m, Services, Standard),
                new SalesLine(Text("Support hours", Nov(1), Nov(30)), 5m, 60.00m, Services, Standard),
            },
            step.Lines);

        var invoice = Invoice(kernel, "SI-1");
        Assert.Equal(
            (CustomerC, Nov(1), Nov(1), Nov(1), Nov(15), Eur, 349.90m, 83.98m, 433.88m, "CT-1"),
            (invoice.CustomerId, invoice.PostingDate, invoice.DocumentDate, invoice.VatDate, invoice.DueDate, invoice.Currency, invoice.Net, invoice.Tax, invoice.Total, invoice.Reference));
        Assert.All(invoice.Lines, l => Assert.Equal(Nov(1), l.TaxDate));
        Assert.Equal([Text("Hosting", Nov(1), Nov(30)), Text("Support hours", Nov(1), Nov(30))], invoice.Lines.Select(l => l.Description).ToArray());

        var accounts = ByAccount(executed);
        Assert.Equal(433.88m, accounts["1200"]);
        Assert.Equal(-349.90m, accounts["3000"]);
        Assert.Equal(-83.98m, accounts["2410"]);
        Assert.Equal(3, accounts.Count);
        var receivable = Assert.Single(executed.JournalEntries.SelectMany(e => e.Lines), l => l.Account == "1200");
        Assert.Equal(SalesStreams.Party(CustomerC), receivable.Party);
        Assert.Equal("SI-1", Assert.Single(executed.JournalEntries).DocumentNo);

        result.ThenEventsIn(ContractStreams.Billing(Company, Ct1), new ContractPeriodInvoiced(Ct1, Nov(1), Nov(30), "SI-1", 349.90m, Eur));
        result.ThenEventsIn(ContractStreams.Run(Company, Nov(1)), new ContractBillingRunCompleted(Nov(1), null, 1, 0));
        JsonEqual(new ContractBillingState(Ct1, [new ContractBilledPeriod(Nov(1), Nov(30), "SI-1", 349.90m)]), Billing(kernel, Ct1));
        result.ThenLedgerBalances();
    }

    [Fact]
    public void C7_simulating_the_run_previews_si_1_writes_nothing_and_equals_the_commit()
    {
        // [SCENARIO] C7, issue #77 done-when "billing run simulate equals commit".
        var kernel = NewKernel(Ct1Contract());
        var run = Run(Nov(1));
        var before = Snapshot(kernel);

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(run));

        Assert.Equal(before, Snapshot(kernel));
        Assert.Null(Billing(kernel, Ct1));
        Assert.Equal(0L, LastInvoiceNo(kernel));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.False(simulated.Committed);
        Assert.Equal(["SI-1"], simulated.Numbers.Select(n => n.Value).ToArray());
        Assert.Contains(simulated.Events, e => e.Event is SalesInvoicePosted { No: "SI-1", Net: 349.90m });
        Assert.Single(EventsOf<ContractPeriodInvoiced>(simulated));

        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(run));

        Assert.Equal(Describe(simulated), Describe(executed));
        Assert.Equal(1L, LastInvoiceNo(kernel));
    }

    [Fact]
    public void C8_nothing_due_is_accepted_with_no_event_and_no_number()
    {
        // [SCENARIO] C8: CT-1 starts 1 Nov (in advance), so 31 Oct has nothing due; CT-2's Q4 is due on 31 Dec (in arrears).
        WithCustomers().GivenExecuted(Ct1Contract(), Ct2Contract()).When(Run(Oct(31))).ThenNoEvents().ThenNumbers().ThenJournal();
        WithCustomers().GivenExecuted(Ct1Contract(), Ct2Contract()).When(Run(Dec(30), Ct2)).ThenNoEvents().ThenNumbers();
    }

    [Fact]
    public void C8_an_in_arrears_quarter_is_billed_on_its_last_day_with_that_day_as_tax_point()
    {
        var result = WithCustomers().GivenExecuted(Ct2Contract()).When(Run(Dec(31)));

        result.ThenNumbers("SI-1")
            .ThenEventsIn(ContractStreams.Billing(Company, Ct2), new ContractPeriodInvoiced(Ct2, Oct(1), Dec(31), "SI-1", 900.00m, Eur));
        var invoice = Invoice(result.Kernel, "SI-1");
        Assert.Equal((CustomerD, Dec(31), Dec(31), 900.00m, 216.00m, 1116.00m), (invoice.CustomerId, invoice.PostingDate, invoice.VatDate, invoice.Net, invoice.Tax, invoice.Total));
        // The quarter has ended by the billing date (31 Dec ≤ 31 Dec), so its end is the supply date.
        Assert.Equal(Dec(31), Assert.Single(InvoiceSteps(result.Executed)).SupplyDate);
        var line = Assert.Single(invoice.Lines);
        Assert.Equal((Text("Maintenance", Oct(1), Dec(31)), 1m, 900.00m), (line.Description, line.Quantity, line.UnitPrice));
        Assert.Equal("CT-2", invoice.Reference);
    }

    [Fact]
    public void C9_a_second_run_bills_nothing_already_invoiced_and_the_next_month_only_its_own_period()
    {
        // [SCENARIO] C9
        var kernel = NewKernel(Ct1Contract(), Run(Nov(1)));

        var again = Try(kernel, Run(Nov(1)));
        Assert.True(again.Committed, Json(again.Errors));
        Assert.Empty(again.Events);
        Assert.Empty(again.Numbers);
        Assert.Equal(1L, LastInvoiceNo(kernel));

        var december = Try(kernel, Run(Dec(1)));
        Assert.Equal(["SI-2"], december.Numbers.Select(n => n.Value).ToArray());
        var invoice = Invoice(kernel, "SI-2");
        Assert.Equal((Dec(1), Dec(1)), (invoice.PostingDate, invoice.VatDate));
        Assert.Null(Assert.Single(InvoiceSteps(december)).SupplyDate);
        Assert.All(invoice.Lines, l => Assert.EndsWith("(2026-12-01 – 2026-12-31)", l.Description, StringComparison.Ordinal));
        JsonEqual(new ContractPeriodInvoiced(Ct1, Dec(1), Dec(31), "SI-2", 349.90m, Eur), Assert.Single(EventsOf<ContractPeriodInvoiced>(december)));
        Assert.Equal(["SI-1", "SI-2"], Billing(kernel, Ct1)!.Periods.Select(p => p.InvoiceNo).ToArray());
    }

    [Fact]
    public void C10_a_late_first_run_catches_up_every_due_period_in_order_each_with_its_own_tax_point()
    {
        // [SCENARIO] C10: CT-3 from 1 Sep, never billed; the run on 1 Nov bills September, October and November. Ended
        // periods give their end as supply date (VAT date in the EE pack); November has not ended, so its VAT date is 1 Nov.
        var result = WithCustomers().GivenExecuted(Ct3Contract()).When(Run(Nov(1))).ThenNumbers("SI-1", "SI-2", "SI-3");
        var kernel = result.Kernel;

        var expected = new[] { ("SI-1", Sep(1), Sep(30), Sep(30)), ("SI-2", Oct(1), Oct(31), Oct(31)), ("SI-3", Nov(1), Nov(30), Nov(1)) };
        foreach (var (no, start, end, vatDate) in expected)
        {
            var invoice = Invoice(kernel, no);
            Assert.Equal((Nov(1), vatDate, 11.10m), (invoice.PostingDate, invoice.VatDate, invoice.Net));
            Assert.Equal(Text("Licence", start, end), Assert.Single(invoice.Lines).Description);
        }

        Assert.Equal([Sep(30), Oct(31), (DateOnly?)null], InvoiceSteps(result.Executed).Select(s => s.SupplyDate).ToArray());

        Assert.Equal(expected.Select(e => (e.Item1, e.Item2)).ToArray(), EventsOf<ContractPeriodInvoiced>(result.Executed).Select(e => (e.InvoiceNo, e.PeriodStart)).ToArray());
        result.ThenEventsIn(ContractStreams.Run(Company, Nov(1)), new ContractBillingRunCompleted(Nov(1), null, 3, 0));
    }

    [Fact]
    public void C11_periods_are_billed_by_due_date_then_contract_code()
    {
        // [SCENARIO] C11: CT-1 November (due 1 Nov), CT-1 December (due 1 Dec), CT-2 Q4 (due 31 Dec).
        var result = WithCustomers().GivenExecuted(Ct2Contract(), Ct1Contract()).When(Run(Dec(31))).ThenNumbers("SI-1", "SI-2", "SI-3");

        Assert.Equal(
            [(Ct1, Nov(1), "SI-1"), (Ct1, Dec(1), "SI-2"), (Ct2, Oct(1), "SI-3")],
            EventsOf<ContractPeriodInvoiced>(result.Executed).Select(e => (e.Code, e.PeriodStart, e.InvoiceNo)).ToArray());
        Assert.Equal([CustomerC, CustomerC, CustomerD], InvoiceSteps(result.Executed).Select(s => s.CustomerId).ToArray());
    }

    [Fact]
    public void C11_two_contracts_due_the_same_day_are_billed_in_code_order()
    {
        var result = WithCustomers()
            .GivenExecuted(MonthlyContract("CT-B", Nov(1), Line("B", 1m, 2m)), MonthlyContract("CT-A", Nov(1), Line("A", 1m, 1m)))
            .When(Run(Nov(1)));

        Assert.Equal([("CT-A", "SI-1"), ("CT-B", "SI-2")], EventsOf<ContractPeriodInvoiced>(result.Executed).Select(e => (e.Code, e.InvoiceNo)).ToArray());
    }

    [Fact]
    public void C12_a_run_for_one_contract_bills_only_that_contract()
    {
        // [SCENARIO] C12
        var result = WithCustomers().GivenExecuted(Ct1Contract(), Ct2Contract()).When(Run(Dec(31), Ct2)).ThenNumbers("SI-1");

        Assert.Equal(Ct2, Assert.Single(EventsOf<ContractPeriodInvoiced>(result.Executed)).Code);
        Assert.Null(Billing(result.Kernel, Ct1));
        result.ThenEventsIn(ContractStreams.Run(Company, Dec(31)), new ContractBillingRunCompleted(Dec(31), Ct2, 1, 0));
    }

    [Fact]
    public void C12_a_run_for_an_unknown_contract_is_refused() =>
        WithCustomers().GivenExecuted(Ct1Contract()).When(Run(Dec(31), "CT-9")).ThenRefused(ContractErrors.NotFound, "contractCode");

    [Fact]
    public void C13_no_period_after_the_end_date_and_none_before_the_start_is_billed()
    {
        // [SCENARIO] C13: CT-1 ends 30 Nov; CT-4 starts 1 Dec.
        var kernel = NewKernel(Ct1Contract(endDate: Nov(30)), MonthlyContract("CT-4", Dec(1), Line("Backup", 1m, 15.00m)));

        var november = Try(kernel, Run(Nov(30)));
        Assert.Equal([(Ct1, Nov(1))], EventsOf<ContractPeriodInvoiced>(november).Select(e => (e.Code, e.PeriodStart)).ToArray());

        var december = Try(kernel, Run(Dec(1)));
        Assert.Equal([("CT-4", Dec(1))], EventsOf<ContractPeriodInvoiced>(december).Select(e => (e.Code, e.PeriodStart)).ToArray());

        Assert.Empty(Try(kernel, Run(Dec(31))).Events);
        Assert.Equal(2L, LastInvoiceNo(kernel));
    }

    [Fact]
    public void C14_a_run_bills_at_most_50_periods_and_the_next_run_continues()
    {
        // [SCENARIO] C14, open question 4: the kernel caps a plan at 100 steps, so one run invoices at most 50 periods.
        var contracts = Enumerable.Range(1, 51).Select(n => (Command)MonthlyContract(FormattableString.Invariant($"CT-{n:D2}"), Nov(1), Line("Seat", 1m, 10.00m))).ToArray();
        var kernel = NewKernel(contracts);

        var first = kernel.Execute(TestContexts.Default, CommandPlan.Of(Run(Nov(1))));

        Assert.True(first.Committed, Json(first.Errors));
        Assert.Equal(50, ContractsModule.MaxPeriodsPerRun);
        Assert.Equal(Enumerable.Range(1, 50).Select(n => FormattableString.Invariant($"SI-{n}")).ToArray(), first.Numbers.Select(n => n.Value).ToArray());
        Assert.Equal(Enumerable.Range(1, 50).Select(n => FormattableString.Invariant($"CT-{n:D2}")).ToArray(), EventsOf<ContractPeriodInvoiced>(first).Select(e => e.Code).ToArray());
        JsonEqual(new ContractBillingRunCompleted(Nov(1), null, 50, 1), Assert.Single(EventsOf<ContractBillingRunCompleted>(first)));
        Assert.Null(Billing(kernel, "CT-51"));

        var second = kernel.Execute(TestContexts.Default, CommandPlan.Of(Run(Nov(1))));

        Assert.Equal(["SI-51"], second.Numbers.Select(n => n.Value).ToArray());
        Assert.Equal("CT-51", Assert.Single(EventsOf<ContractPeriodInvoiced>(second)).Code);
        JsonEqual(new ContractBillingRunCompleted(Nov(1), null, 1, 0), Assert.Single(EventsOf<ContractBillingRunCompleted>(second)));
        Assert.Equal(2, kernel.Log.Count(e => e.Stream == ContractStreams.Run(Company, Nov(1)) && e.Event is ContractBillingRunCompleted));
    }

    [Fact]
    public void C15_a_run_into_a_closed_period_is_refused_and_marks_nothing()
    {
        // [SCENARIO] C15. Amended by §9.6 (#304): the refusal comes from the run's own period check, on billingDate, before
        // any sales.post-invoice step.
        var result = WithCustomers()
            .GivenExecuted(Ct1Contract(), new ClosePeriod(Id(), Nov(1)))
            .When(Run(Nov(1)))
            .ThenRefused(PeriodErrorCodes.Closed, "billingDate");

        Assert.DoesNotContain(result.Executed.Steps, s => s.Command is PostSalesInvoice);
        Assert.Equal(0L, LastInvoiceNo(result.Kernel));
        Assert.Null(Billing(result.Kernel, Ct1));
        Assert.Empty(LoggedEvents<ContractBillingRunCompleted>(result.Kernel));
    }

    [Fact]
    public void C15_one_refused_invoice_refuses_the_whole_run()
    {
        // Open question 3: one run is one atomic plan. CT-1 and CT-3 are both due; the closed November refuses the whole
        // run, so neither contract is marked and nothing posts. Amended by §9.6 (#304): the run's own check refuses it on
        // billingDate (once, not per contract), before any invoice step.
        var result = WithCustomers()
            .GivenExecuted(Ct1Contract(), Ct3Contract(), new ClosePeriod(Id(), Nov(1)))
            .When(Run(Nov(1)))
            .ThenRefused(PeriodErrorCodes.Closed, "billingDate");

        Assert.DoesNotContain(result.Executed.Steps, s => s.Command is PostSalesInvoice);
        Assert.Null(Billing(result.Kernel, Ct1));
        Assert.Null(Billing(result.Kernel, Ct3));
        Assert.Empty(result.Kernel.Journal);
    }

    [Fact]
    public void C16_a_contract_in_a_foreign_currency_bills_in_that_currency_at_the_rate_of_the_billing_date()
    {
        // [SCENARIO] C16
        var result = WithCustomers()
            .GivenExecuted(new CreateCurrency(Id(), Usd, "US dollar", 2), new SetExchangeRate(Id(), Usd, Nov(1), 0.9m))
            .GivenExecuted(MonthlyContract("CT-5", Nov(1), Line("Hosting", 1m, 100.00m), currency: Usd))
            .When(Run(Nov(1)));

        var invoice = Invoice(result.Kernel, "SI-1");
        Assert.Equal((Usd, 100.00m, 124.00m, 0.9m, 111.60m), (invoice.Currency, invoice.Net, invoice.Total, invoice.ExchangeRate, invoice.TotalAccounting));
        JsonEqual(new ContractPeriodInvoiced("CT-5", Nov(1), Nov(30), "SI-1", 100.00m, Usd), Assert.Single(EventsOf<ContractPeriodInvoiced>(result.Executed)));
        Assert.Equal(Usd, Contract(result.Kernel, "CT-5")!.Currency);
    }

    [Fact]
    public void C17_a_contract_line_without_a_tax_category_gets_the_sales_default()
    {
        // [SCENARIO] C17: DOMESTIC × SERVICES defaults to STANDARD (spec vat-from-item).
        var result = WithCustomers().GivenExecuted(MonthlyContract("CT-6", Nov(1), Line("Hosting", 1m, 10.00m, taxCategory: null))).When(Run(Nov(1)));

        var line = Assert.Single(Invoice(result.Kernel, "SI-1").Lines);
        Assert.Equal((Standard, 24m, 2.40m), (line.TaxCategory, line.TaxRate, line.TaxAmount));
        Assert.Null(Contract(result.Kernel, "CT-6")!.Lines[0].TaxCategory);
    }

    [Fact]
    public void C18_the_contract_reference_is_the_invoice_reference_else_the_contract_code()
    {
        // [SCENARIO] C18, open question 10.
        var result = WithCustomers()
            .GivenExecuted(MonthlyContract("CT-7", Nov(1), Line("Hosting", 1m, 10.00m), reference: "PO-4711"), MonthlyContract("CT-8", Nov(1), Line("Hosting", 1m, 10.00m)))
            .When(Run(Nov(1)));

        Assert.Equal("PO-4711", Invoice(result.Kernel, "SI-1").Reference);
        Assert.Equal("CT-8", Invoice(result.Kernel, "SI-2").Reference);
    }

    [Fact]
    public void A_contract_with_several_lines_bills_them_in_order_with_their_quantities()
    {
        var result = WithCustomers()
            .GivenExecuted(Ct1Contract() with { Lines = [Line("C", 3m, 1.00m), Line("A", 1m, 2.00m), Line("B", 0.5m, 4.00m)] })
            .When(Run(Nov(1)));

        var lines = Invoice(result.Kernel, "SI-1").Lines;
        Assert.Equal([("C", 3m, 3.00m), ("A", 1m, 2.00m), ("B", 0.5m, 2.00m)], lines.Select(l => (l.Description[..1], l.Quantity, l.Amount)).ToArray());
        Assert.Equal([1, 2, 3], lines.Select(l => l.LineNo).ToArray());
    }

    [Fact]
    public async Task Contract_invoices_are_ordinary_sales_invoices_on_the_customers_balance()
    {
        var kernel = NewKernel(Ct1Contract(), Run(Dec(1)));

        // Two periods (November catch-up and December), both on C's receivables.
        var balances = await kernel.SummarizePartyBalancesAsync(Tenant, Company, [SalesStreams.Party(CustomerC)], Ct);
        Assert.Equal(867.76m, balances[SalesStreams.Party(CustomerC)]);
    }
}
