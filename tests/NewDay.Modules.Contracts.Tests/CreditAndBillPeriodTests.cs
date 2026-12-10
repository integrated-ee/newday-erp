using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>Spec contracts §4, C23–C27: crediting a contract invoice and billing one period (again or early).</summary>
public sealed class CreditAndBillPeriodTests
{
    [Fact]
    public void C23_crediting_a_contract_invoice_marks_its_period_credited_and_runs_do_not_bill_it_again()
    {
        // [SCENARIO] C23
        var kernel = NewKernel(Ct1Contract(), Run(Nov(1)));

        var credit = Try(kernel, Credit("SI-1", Nov(5)));

        Assert.Equal(["SC-1"], credit.Numbers.Select(n => n.Value).ToArray());
        JsonEqual(new ContractPeriodCredited(Ct1, Nov(1), "SI-1", "SC-1"), Assert.Single(EventsOf<ContractPeriodCredited>(credit)));
        Assert.Contains(credit.Events, e => e.Stream == ContractStreams.Billing(Company, Ct1) && e.Event is ContractPeriodCredited);
        JsonEqual(new ContractBillingState(Ct1, [new ContractBilledPeriod(Nov(1), Nov(30), "SI-1", 349.90m, "SC-1")]), Billing(kernel, Ct1));

        var again = Try(kernel, Run(Nov(1)));
        Assert.Empty(again.Events);
        Assert.Empty(again.Numbers);

        var december = Try(kernel, Run(Dec(1)));
        Assert.Equal([(Dec(1), "SI-2")], EventsOf<ContractPeriodInvoiced>(december).Select(e => (e.PeriodStart, e.InvoiceNo)).ToArray());
    }

    [Fact]
    public void C24_bill_period_bills_a_credited_period_again()
    {
        // [SCENARIO] C24
        var kernel = NewKernel(Ct1Contract(), Run(Nov(1)), Credit("SI-1", Nov(5)));

        var result = Try(kernel, BillPeriod(Ct1, Nov(1), Nov(6)));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(["contract.bill-period", "sales.post-invoice"], StepNames(result));
        Assert.Equal(["SI-2"], result.Numbers.Select(n => n.Value).ToArray());
        var invoice = Invoice(kernel, "SI-2");
        Assert.Equal((Nov(6), Nov(6), 349.90m), (invoice.PostingDate, invoice.VatDate, invoice.Net));
        Assert.Null(Assert.Single(InvoiceSteps(result)).SupplyDate);
        JsonEqual(new ContractPeriodInvoiced(Ct1, Nov(1), Nov(30), "SI-2", 349.90m, Eur), Assert.Single(EventsOf<ContractPeriodInvoiced>(result)));
        JsonEqual(
            new ContractBillingState(Ct1, [new ContractBilledPeriod(Nov(1), Nov(30), "SI-1", 349.90m, "SC-1"), new ContractBilledPeriod(Nov(1), Nov(30), "SI-2", 349.90m)]),
            Billing(kernel, Ct1));
        Assert.Empty(EventsOf<ContractBillingRunCompleted>(result));
    }

    [Fact]
    public void C24_a_period_billed_again_can_be_credited_and_billed_a_third_time()
    {
        var kernel = NewKernel(Ct1Contract(), Run(Nov(1)), Credit("SI-1", Nov(5)), BillPeriod(Ct1, Nov(1), Nov(6)));

        Try(kernel, Credit("SI-2", Nov(7)));
        Try(kernel, BillPeriod(Ct1, Nov(1), Nov(8)));

        Assert.Equal(
            [("SI-1", "SC-1"), ("SI-2", "SC-2"), ("SI-3", (string?)null)],
            Billing(kernel, Ct1)!.Periods.Select(p => (p.InvoiceNo, p.CreditMemoNo)).ToArray());
    }

    [Fact]
    public void C25_bill_period_bills_a_period_early_and_the_run_then_skips_it()
    {
        // [SCENARIO] C25
        var kernel = NewKernel(Ct1Contract());

        var early = Try(kernel, BillPeriod(Ct1, Dec(1), Nov(15)));

        Assert.Equal(["SI-1"], early.Numbers.Select(n => n.Value).ToArray());
        var invoice = Invoice(kernel, "SI-1");
        Assert.Equal((Nov(15), Nov(15)), (invoice.PostingDate, invoice.VatDate));
        Assert.All(invoice.Lines, l => Assert.EndsWith("(2026-12-01 – 2026-12-31)", l.Description, StringComparison.Ordinal));

        var run = Try(kernel, Run(Dec(1)));

        Assert.Equal([(Nov(1), "SI-2")], EventsOf<ContractPeriodInvoiced>(run).Select(e => (e.PeriodStart, e.InvoiceNo)).ToArray());
    }

    [Fact]
    public void C26_bill_period_refuses_an_invoiced_period_suggesting_a_credit_memo()
    {
        var kernel = NewKernel(Ct1Contract(), Run(Nov(1)));

        var error = Refused(Try(kernel, BillPeriod(Ct1, Nov(1), Nov(6))), ContractErrors.PeriodAlreadyInvoiced, "periodStart");

        Assert.Equal("sales.post-credit-memo", error.Suggestion?.Command);
        Assert.Equal(1L, LastInvoiceNo(kernel));
    }

    [Fact]
    public void C26_bill_period_refuses_a_date_that_is_not_a_period_start_within_the_contract()
    {
        var kernel = NewKernel(Ct1Contract(endDate: Dec(31)));

        Refused(Try(kernel, BillPeriod(Ct1, Nov(15), Nov(15))), ContractErrors.PeriodNotFound, "periodStart");
        Refused(Try(kernel, BillPeriod(Ct1, D(2027, 1, 1), Dec(1))), ContractErrors.PeriodNotFound, "periodStart");
        Refused(Try(kernel, BillPeriod(Ct1, Oct(1), Nov(1))), ContractErrors.PeriodNotFound, "periodStart");
        Refused(Try(kernel, BillPeriod("CT-9", Nov(1), Nov(1))), ContractErrors.NotFound, "code");
        Assert.Equal(0L, LastInvoiceNo(kernel));
    }

    [Fact]
    public void C27_crediting_an_invoice_that_is_not_from_a_contract_records_no_contract_event()
    {
        var kernel = NewKernel(Ct1Contract());
        Run(kernel, new PostSalesInvoice(Id(), CustomerC, Nov(5), [new SalesLine("Consulting", 1m, 100m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)]));

        var credit = Try(kernel, Credit("SI-1", Nov(6)));

        Assert.True(credit.Committed, Json(credit.Errors));
        Assert.Empty(EventsOf<ContractPeriodCredited>(credit));
        Assert.Null(Billing(kernel, Ct1));
    }

    [Fact]
    public void A_sales_invoice_posted_by_hand_is_not_a_contract_invoice()
    {
        var kernel = NewKernel(Ct1Contract());

        var manual = Try(kernel, new PostSalesInvoice(Id(), CustomerC, Nov(1), [new SalesLine("Hosting", 1m, 49.90m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)], Reference: Ct1));

        Assert.Empty(EventsOf<ContractPeriodInvoiced>(manual));
        // The contract's November is still due.
        Assert.Single(EventsOf<ContractPeriodInvoiced>(Try(kernel, Run(Nov(1)))));
    }

    [Fact]
    public void Billing_a_period_as_an_agent_works_and_is_audited_as_the_agent_for_the_person()
    {
        var kernel = NewKernel(Ct1Contract());

        var result = Try(kernel, BillPeriod(Ct1, Nov(1), Nov(1)), TestContexts.AgentForUser);

        Assert.True(result.Committed, Json(result.Errors));
        var audit = Assert.Single(kernel.Audit, a => a.CommandName == "sales.post-invoice");
        Assert.Equal(TestContexts.AgentForUser.Actor, audit.Actor);
        Assert.Equal(TestContexts.AgentForUser.OnBehalfOf, audit.OnBehalfOf);
    }
}
