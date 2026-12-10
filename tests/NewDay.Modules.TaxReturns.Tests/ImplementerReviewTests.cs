using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// Implementer's tests (code review of #161, not the test author's): a late purchase invoice's credit memo, the mixed
/// code of a document with lines in another period, and the submission's idempotency key.
/// </summary>
public sealed class ImplementerReviewTests
{
    [Fact]
    public void A_late_purchase_invoice_keeps_its_tax_point_so_its_credit_memo_dated_after_it_posts()
    {
        // K27's invoice is reported on 10 Nov (October filed) but its tax point stays 25 Oct; a credit memo dated
        // 30 Oct is after the tax point, so it posts, keeps its own date (K29) and raises October's amendment.
        var kernel = NewKernel(TaxReturnTestData.Modules());
        Run(kernel, File(Kmd, October));
        var invoice = OneEvent<PurchaseInvoicePosted>(Run(kernel, Purchase(VendorV, "A-1007", Oct(25), Nov(10), Bought(1m, 1200.00m))));
        Assert.Equal((Nov(10), (DateOnly?)Oct(25)), (invoice.Lines[0].TaxDate, invoice.Lines[0].TaxPoint));

        var early = Try(kernel, PurchaseCredit("PI-1", Nov(12), Oct(20), "CR-1"));
        var credit = Run(kernel, PurchaseCredit("PI-1", Nov(12), Oct(30), "CR-1"));

        Assert.Contains(early.Errors, e => e.Code == PurchaseErrors.CreditMemoBeforeInvoice);
        Assert.All(OneEvent<PurchaseCreditMemoPosted>(credit).TaxLines, t => Assert.Equal(Oct(30), t.TaxDate));
        Assert.Equal(
            Json(new TaxReturnAmendmentDue(Kmd, October, new TaxDocumentRef(TaxDocumentKinds.PurchaseCreditMemo, "PC-1"))),
            Json(Assert.Single(credit.Events, e => e.Event is TaxReturnAmendmentDue).Event));
    }

    [Fact]
    public void An_invoice_on_time_records_no_separate_tax_point()
    {
        var kernel = NewKernel(TaxReturnTestData.Modules());

        var invoice = OneEvent<PurchaseInvoicePosted>(Run(kernel, Purchase(VendorV, "A-1", Oct(25), Nov(10), Bought(1m, 100.00m))));

        Assert.Equal((Oct(25), (DateOnly?)null), (invoice.Lines[0].TaxDate, invoice.Lines[0].TaxPoint));
    }

    [Fact]
    public void K3_an_annex_row_of_a_document_with_lines_in_another_period_gets_the_mixed_code()
    {
        // Supplied 20 Oct, invoiced 20 Nov: the 24% line falls in October (supply date), the EU-GOODS line in November
        // (15th of the following month). October's return reads only October's rows, yet its row is mixed.
        var kernel = CoreKernel(new PostSalesInvoice(
            Id(), CustomerC, Nov(21), [Services(1m, 1200.00m, EstonianTaxCategories.Standard), Goods(1m, 500.00m, EstonianTaxCategories.EuGoods)],
            DocumentDate: Nov(20), SupplyDate: Oct(20)));

        var october = Filed(Run(kernel, File(Test, October))).Return;

        var row = Assert.Single(Annex(october, "TEST-A").Rows);
        Assert.Equal((24m, 1200.00m, 1700.00m), (row.Rate, row.Base, row.DocumentNet));
        Assert.Equal(["M"], row.Codes);
    }

    [Fact]
    public void The_calculator_marks_a_document_with_tax_dates_outside_the_period_as_mixed()
    {
        var party = new TaxReturnParty("customer", "c1", "Acme OÜ", "10000001", null, PartyVatTreatment.Domestic);
        var definition = new TaxReturnDefinition(
            "T", new Dictionary<string, string> { ["en"] = "T" }, 1, new DateOnly(2026, 1, 1), "f", [],
            [new TaxReturnAnnexDefinition("A", new Dictionary<string, string> { ["en"] = "A" }, TaxDirection.Sales, [new(TaxDirection.Sales, TaxReturnMeasure.Base, [TaxTreatment.Normal])], 1000m, null, true, "M")]);
        TaxReturnLine Line(IReadOnlyList<DateOnly>? dates) =>
            new(TaxDocumentKinds.SalesInvoice, "SI-1", Nov(5), null, TaxDirection.Sales, Nov(5), "STANDARD", TaxTreatment.Normal, 24m, 1200m, 288m, 1500m, 1788m, party, dates);

        var elsewhere = TaxReturnCalculator.Calculate(definition, November, [Line([Oct(30), Nov(5)])], _ => null);
        var inside = TaxReturnCalculator.Calculate(definition, November, [Line([Nov(1), Nov(5)])], _ => null);

        Assert.Equal(["M"], Assert.Single(elsewhere.Annexes[0].Rows).Codes);
        Assert.Empty(Assert.Single(inside.Annexes[0].Rows).Codes);
    }

    [Fact]
    public void The_submission_id_is_derived_per_tenant_and_filing()
    {
        var file = TaxReturnFile.Of("x.json", "application/json", "{}");
        var filer = new TaxReturnFiler("Demo OÜ", "12345678", "EE", "EUR");
        var tenant = TestContexts.Default.Tenant;
        TaxFilingSubmission Submission(TenantId t, int no) => new(t, Company, Test, November, no, TaxFilingKind.Original, filer, file);

        Assert.Equal(Submission(tenant, 1).SubmissionId, Submission(tenant, 1).SubmissionId);
        Assert.True(DerivedIds.IsReserved(Submission(tenant, 1).SubmissionId));
        Assert.NotEqual(Submission(tenant, 1).SubmissionId, Submission(tenant, 2).SubmissionId);
        Assert.NotEqual(Submission(tenant, 1).SubmissionId, Submission(new TenantId(Guid.NewGuid()), 1).SubmissionId);
    }
}

/// <summary>
/// Implementer's test (code review of #161): a database whose documents were posted before the tax returns module was
/// installed gets its tax-line rows folded from the log on the kernel's first start (#271's sync_projection, ADR 0018),
/// so the first filing is complete. Needs Docker.
/// </summary>
public sealed class TaxReturnUpgradeTests(TaxReturnsPostgres postgres) : IClassFixture<TaxReturnsPostgres>
{
    private static async Task<ExecutionResult> ExecAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    [Fact]
    public async Task Postings_from_before_the_module_are_in_the_first_filing()
    {
        var database = await postgres.CreateDatabaseAsync();
        IModule[] withoutTaxReturns = [new FinanceModule(), new SalesModule(), new PurchasingModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];
        await using (var before = await PostgresKernel.CreateAsync(database, withoutTaxReturns, new PostgresKernelOptions(), Ct))
        {
            foreach (var command in new Command[] { NewCompany(), ApplyPack() }.Concat(Parties()).Concat(NovemberDocuments()))
            {
                await ExecAsync(before, command);
            }
        }

        await using var after = await PostgresKernel.CreateAsync(database, CoreModules(), new PostgresKernelOptions(), Ct);
        var filed = Filed(await ExecAsync(after, File(Test, November)));

        Assert.Equal((2500.00m, 1300.00m), (Box(filed.Return, "S-STD"), Box(filed.Return, "P-RC")));
        Assert.Equal(Json(Filed(Run(NovemberKernel(), File(Test, November))).Return), Json(filed.Return));
    }
}
