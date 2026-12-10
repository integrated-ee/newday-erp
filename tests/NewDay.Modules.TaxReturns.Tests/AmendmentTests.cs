using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// Spec slice-3/tax-returns §3 (K20–K26, K31), core rules with the test definition: a posting into a filed period is
/// never refused for it but raises <c>vat.amendment-due</c>; <c>vat.amend-return</c> files the whole new return with its
/// difference, never edits a filing, and amending again by the same difference changes nothing.
/// </summary>
public sealed class AmendmentTests
{
    private static TaxReturnAmendmentDue Due(TaxDocumentRef document, DateOnly? period = null) => new(Test, period ?? November, document);

    private static IReadOnlyList<EmittedEvent> DueEvents(ExecutionResult result) => [.. result.Events.Where(e => e.Event is TaxReturnAmendmentDue)];

    [Fact]
    public void K20_a_sale_dated_into_a_filed_period_posts_and_raises_an_amendment()
    {
        // [SCENARIO] K20: posted 10 Dec, invoice dated 28 Nov (tax date 28 Nov) after November was filed.
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November));

        var posting = Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));

        var document = Posted(posting);
        Assert.Equal(new TaxDocumentRef(TaxDocumentKinds.SalesInvoice, "SI-7"), document);
        var due = Assert.Single(DueEvents(posting));
        Assert.Equal(TaxReturnStreams.Period(Company, Test, November), due.Stream);
        Assert.Equal(Json(Due(document)), Json(due.Event));
        Assert.Equal([document], Period(kernel, Test, November)!.LateDocuments);
        Assert.Equal(TaxPeriodStatus.Filed, Period(kernel, Test, November)!.Status);
    }

    [Fact]
    public void K20_the_simulation_of_the_late_posting_shows_the_amendment_too()
    {
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November));

        var simulated = Simulate(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));

        Assert.Single(simulated.Events, e => e.Event is TaxReturnAmendmentDue);
    }

    [Fact]
    public void K21_in_the_core_a_late_purchase_keeps_its_tax_date_and_raises_an_amendment()
    {
        // [SCENARIO] K21: the core has no late-purchase rule (only Localization.EE moves KMD purchases); the TEST period's
        // filing does not move anything.
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November));

        var posting = Run(kernel, Purchase(VendorV, "A-3001", Nov(20), Dec(3), Bought(1m, 100.00m)));

        Assert.All(OneEvent<PurchaseInvoicePosted>(posting).TaxLines, t => Assert.Equal(Nov(20), t.TaxDate));
        Assert.Equal(Json(Due(Posted(posting))), Json(Assert.Single(DueEvents(posting)).Event));
    }

    [Fact]
    public void K22_postings_into_open_periods_raise_nothing()
    {
        // [SCENARIO] K22: nothing filed yet: no posting of the November data raises an amendment.
        var kernel = CoreKernel();

        foreach (var command in NovemberDocuments())
        {
            Assert.Empty(DueEvents(Run(kernel, command)));
        }

        Assert.Null(Period(kernel, Test, November));
    }

    [Fact]
    public void K22_a_posting_into_a_filed_month_of_another_return_raises_only_that_returns_amendment()
    {
        // TEST November filed, KMD November not: a late sale raises the TEST amendment only.
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November));

        var due = Assert.Single(DueEvents(Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)))));

        Assert.Equal(TaxReturnStreams.Period(Company, Test, November), due.Stream);
    }

    [Fact]
    public void K23_the_amendment_files_the_whole_new_return_with_its_difference_and_keeps_the_original()
    {
        // [SCENARIO] K23: SI-7 (500.00 at 24%, tax date 28 Nov) after November was filed.
        var kernel = NovemberKernel();
        var original = Filed(Run(kernel, File(Test, November)));
        var late = Posted(Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m))));
        var before = Period(kernel, Test, November)!.Filings.Single();

        var result = Run(kernel, Amend(Test, November));

        var emitted = Assert.Single(result.Events);
        Assert.Equal(TaxReturnStreams.Period(Company, Test, November), emitted.Stream);
        var amended = Assert.IsType<TaxReturnAmended>(emitted.Event);
        Assert.Equal((2, 1, TaxFilingChannels.Manual, TaxFilingStatus.FiledByHand), (amended.FilingNo, amended.AmendsFilingNo, amended.Channel, amended.Status));
        Assert.Equal([late], amended.CoveredLateDocuments);
        Assert.Equal(
            new[]
            {
                new TaxReturnBoxChange("S-STD", 2500.00m, 3000.00m, 500.00m),
                new TaxReturnBoxChange("S-TAX", 585.00m, 705.00m, 120.00m),
                new TaxReturnBoxChange("CHECK", 600.00m, 720.00m, 120.00m),
                new TaxReturnBoxChange("CHECK9", 225.00m, 270.00m, 45.00m),
                new TaxReturnBoxChange("PAYABLE", 0.00m, 95.40m, 95.40m),
                new TaxReturnBoxChange("REFUND", 24.60m, 0.00m, -24.60m),
            },
            amended.Difference.Boxes);
        var annex = Assert.Single(amended.Difference.Annexes);
        Assert.Equal(("TEST-A", "SI-7", 500.00m), (annex.Code, Assert.Single(annex.Added).DocumentNo, annex.Added[0].Base));
        Assert.Empty(annex.Removed);

        // The amendment is the whole new declaration: every box, the late line among the sources, a file of its own.
        Assert.Equal(3000.00m, Box(amended.Return, "S-STD"));
        Assert.Contains(new TaxReturnSource(TaxDocumentKinds.SalesInvoice, "SI-7", 500.00m), BoxValue(amended.Return, "S-STD").Sources);
        Assert.Equal(TestJsonFormat.Content(new TaxReturnFormatInput(TestReturnModule.Definition, amended.Return, amended.Filer)), amended.File.Content);
        Assert.NotEqual(original.File.Hash, amended.File.Hash);

        // Nothing filed is edited: filing 1 is exactly as it was; the period is amended and has no late documents.
        var period = Period(kernel, Test, November)!;
        Assert.Equal(Json(before), Json(period.Filings[0]));
        Assert.Equal((TaxPeriodStatus.Amended, 2, TaxFilingKind.Amendment), (period.Status, period.Filings.Count, period.Filings[1].Kind));
        Assert.Empty(period.LateDocuments);
    }

    [Fact]
    public void K24_amending_twice_by_the_same_difference_changes_nothing()
    {
        // [SCENARIO] K24: a second vat.amend-return (new id) emits nothing; the same id again is a duplicate.
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November));
        Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));
        var command = Amend(Test, November);
        var first = Run(kernel, command);
        var state = StatesJson(kernel);
        var log = kernel.Log.Count;

        var again = Run(kernel, Amend(Test, November));
        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.Empty(again.Events);
        Assert.True(retry.Duplicate);
        Assert.Equal(Json(first.Events), Json(retry.Events));
        Assert.Equal((state, log), (StatesJson(kernel), kernel.Log.Count));
    }

    [Fact]
    public void K25_late_documents_that_net_to_nothing_need_no_amendment()
    {
        // [SCENARIO] K25 (changed by #194 item 84, 82a): an invoice and its full credit memo, both dated in November and
        // posted in December, to D, who stays below the TEST-A threshold (900.00 + 400.00 − 400.00): no box and no annex
        // row changes, so nothing is filed.
        var kernel = NovemberKernel();
        var original = Filed(Run(kernel, File(Test, November)));
        var invoice = Posted(Run(kernel, SaleDated(CustomerD, Dec(3), Nov(27), Services(1m, 400.00m))));
        var credit = Posted(Run(kernel, SalesCredit(invoice.No, Dec(3), Nov(28))));
        Assert.Equal([invoice, credit], Period(kernel, Test, November)!.LateDocuments);

        var result = Run(kernel, Amend(Test, November));

        var notNeeded = Assert.IsType<TaxReturnAmendmentNotNeeded>(Assert.Single(result.Events).Event);
        Assert.Equal(Json(new TaxReturnAmendmentNotNeeded(Test, November, [invoice, credit])), Json(notNeeded));
        var period = Period(kernel, Test, November)!;
        Assert.Equal((TaxPeriodStatus.Filed, 1), (period.Status, period.Filings.Count));
        Assert.DoesNotContain(Annex(period.Filings[0].Return, "TEST-A").Rows, r => r.PartyRegistrationNumber == "10000003");
        Assert.Equal(Json(original.Return), Json(period.Filings[0].Return));
        Assert.Empty(period.LateDocuments);
        Assert.Empty(Run(kernel, Amend(Test, November)).Events);
    }

    [Fact]
    public void K25a_late_documents_that_change_only_annex_rows_are_filed_as_an_amendment()
    {
        // [SCENARIO] K25a (#194 item 84, 82a; KMS §27(1²): the annex is part of the return): the same invoice and full
        // credit memo to C, who is listed in TEST-A anyway (1600.00). No box changes, but two annex rows are added, so
        // the period is amended: the whole new return is filed with a difference of annex rows only.
        var kernel = NovemberKernel();
        var original = Filed(Run(kernel, File(Test, November)));
        var before = Period(kernel, Test, November)!.Filings.Single();
        var invoice = Posted(Run(kernel, SaleDated(CustomerC, Dec(3), Nov(27), Services(1m, 400.00m))));
        var credit = Posted(Run(kernel, SalesCredit(invoice.No, Dec(3), Nov(28))));
        Assert.Equal([invoice, credit], Period(kernel, Test, November)!.LateDocuments);

        var result = Run(kernel, Amend(Test, November));

        var emitted = Assert.Single(result.Events);
        Assert.Equal(TaxReturnStreams.Period(Company, Test, November), emitted.Stream);
        var amended = Assert.IsType<TaxReturnAmended>(emitted.Event);
        Assert.Equal((2, 1, TaxFilingChannels.Manual, TaxFilingStatus.FiledByHand), (amended.FilingNo, amended.AmendsFilingNo, amended.Channel, amended.Status));
        Assert.Equal([invoice, credit], amended.CoveredLateDocuments);

        // The difference: no box, only TEST-A's two new rows (in annex order: date, then number).
        Assert.Empty(amended.Difference.Boxes);
        var annex = Assert.Single(amended.Difference.Annexes);
        Assert.Equal("TEST-A", annex.Code);
        Assert.Equal(
            new[] { (TaxDocumentKinds.SalesInvoice, invoice.No, (decimal?)24m, 400.00m), (TaxDocumentKinds.SalesCreditMemo, credit.No, (decimal?)24m, -400.00m) },
            annex.Added.Select(r => (r.DocumentKind, r.DocumentNo, r.Rate, r.Base)));
        Assert.Empty(annex.Removed);

        // The whole new return: every box as filed before, TEST-A with the original rows and the two new ones.
        Assert.Equal(
            Json(original.Return.Boxes.Select(b => (b.Code, b.Amount))),
            Json(amended.Return.Boxes.Select(b => (b.Code, b.Amount))));
        var rows = Annex(amended.Return, "TEST-A").Rows;
        Assert.Equal(Annex(original.Return, "TEST-A").Rows.Count + 2, rows.Count);
        Assert.Contains(rows, r => r.DocumentNo == invoice.No && r.Base == 400.00m);
        Assert.Contains(rows, r => r.DocumentNo == credit.No && r.Base == -400.00m);
        Assert.Equal(TestJsonFormat.Content(new TaxReturnFormatInput(TestReturnModule.Definition, amended.Return, amended.Filer)), amended.File.Content);
        Assert.NotEqual(original.File.Hash, amended.File.Hash);

        // Filing 1 is kept as it was; the period is amended with no late documents; amending again changes nothing.
        var period = Period(kernel, Test, November)!;
        Assert.Equal(Json(before), Json(period.Filings[0]));
        Assert.Equal((TaxPeriodStatus.Amended, 2, TaxFilingKind.Amendment), (period.Status, period.Filings.Count, period.Filings[1].Kind));
        Assert.Empty(period.LateDocuments);
        Assert.Empty(Run(kernel, Amend(Test, November)).Events);
    }

    [Fact]
    public void K25a_the_simulation_of_an_annex_only_amendment_is_the_amendment()
    {
        // Simulate equals commit for the annex-only case: the preview shows the amendment the execute writes.
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November));
        var invoice = Posted(Run(kernel, SaleDated(CustomerC, Dec(3), Nov(27), Services(1m, 400.00m))));
        Run(kernel, SalesCredit(invoice.No, Dec(3), Nov(28)));
        var command = Amend(Test, November);

        var simulated = Simulate(kernel, command);
        var executed = Run(kernel, command);

        Assert.IsType<TaxReturnAmended>(Assert.Single(simulated.Events).Event);
        Assert.Equal(Json(simulated.Events), Json(executed.Events));
    }

    [Fact]
    public void K26_an_unfiled_period_cannot_be_amended()
    {
        // [SCENARIO] K26.
        var kernel = NovemberKernel();

        var refused = Try(kernel, Amend(Test, November));

        var error = Assert.Single(refused.Errors);
        Assert.Equal((TaxReturnErrors.NotFiled, "periodStart", "vat.file-return"), (error.Code, error.Field, error.Suggestion?.Command));
        Assert.False(refused.Committed);
    }

    [Fact]
    public void K31_a_closed_accounting_period_refuses_postings_whatever_the_tax_period()
    {
        // [SCENARIO] K31: October is closed in the books; the TEST October period is open. The kernel refuses.
        var kernel = CoreKernel(new ClosePeriod(Id(), October));

        var refused = Try(kernel, Sale(CustomerC, Oct(20), Services(1m, 100.00m)));

        Assert.Contains(refused.Errors, e => e.Code == PeriodErrorCodes.Closed);
        Assert.DoesNotContain(kernel.Log, e => e.Event is SalesInvoicePosted);
    }

    [Fact]
    public void Amending_with_another_channel_than_the_original_is_allowed()
    {
        // The channel is chosen per filing: filed by hand, amended through the electronic channel (pending).
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November));
        Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));

        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Test, November, TestReturnModule.FakeChannel)));

        Assert.Equal((TestReturnModule.FakeChannel, TaxFilingStatus.Pending), (amended.Channel, amended.Status));
        Assert.Equal(TaxPeriodStatus.Amended, Period(kernel, Test, November)!.Status);
    }
}
