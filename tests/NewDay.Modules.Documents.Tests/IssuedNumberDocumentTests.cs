using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md IN14 (#409, decisions 5 and 6): the PDF of a document issued elsewhere
/// prints the number the customer received; a credit memo prints the credited invoice's issued number as the invoice it
/// corrects, and its own issued number when it has one, else SC-n.
/// </summary>
public sealed class IssuedNumberDocumentTests
{
    private static (CompanyState Company, Dictionary<string, TaxCategoryState> Taxes) StateOf(InMemoryKernel kernel) =>
        (kernel.State<CompanyState>(FinanceStreams.Company(Company))!,
         new Dictionary<string, TaxCategoryState>(StringComparer.Ordinal)
         {
             [EstonianTaxCategories.Standard] = kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, EstonianTaxCategories.Standard))!,
         });

    private static SalesInvoicePosted Posted(InMemoryKernel kernel, string number) =>
        kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, number))!.Invoice;

    private static SalesCreditMemoPosted PostedMemo(InMemoryKernel kernel, string number) =>
        kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, number))!.CreditMemo;

    private static PostSalesInvoice IssuedV1(string issuedNo) => V1Invoice() with { IssuedNo = issuedNo };

    [Fact]
    public void IN14_the_invoice_model_prints_the_issued_number_and_is_otherwise_V1()
    {
        // [SCENARIO] IN14.
        var kernel = NewKernel(null, IssuedV1("MA2600040"));
        var (company, taxes) = StateOf(kernel);

        var model = SalesDocumentModels.Invoice(Posted(kernel, "SI-1"), company, LegacyProfile(), PaymentReferenceOf(kernel, "SI-1"), taxes);

        Assert.Equal("MA2600040", model.Number);
        Assert.Equal(Json(V1Model() with { Number = "MA2600040" }), Json(model));
    }

    [Fact]
    public void IN14_a_credit_memo_without_an_issued_number_is_SC_1_and_corrects_the_invoices_issued_number()
    {
        // [SCENARIO] IN14.
        var kernel = NewKernel(null, IssuedV1("MA2600040"), CreditMemo("SI-1", Nov6));
        var (company, taxes) = StateOf(kernel);

        var model = SalesDocumentModels.CreditMemo(PostedMemo(kernel, "SC-1"), Posted(kernel, "SI-1"), company, LegacyProfile(), taxes);

        Assert.Equal(("SC-1", "MA2600040"), (model.Number, model.CreditedInvoiceNumber));
        Assert.Equal(Json(V1CreditMemoModel() with { CreditedInvoiceNumber = "MA2600040" }), Json(model));
    }

    [Fact]
    public void IN14_a_credit_memo_with_its_own_issued_number_prints_it()
    {
        // Decision 6: the credit memo's own issued number is its printed number.
        var kernel = NewKernel(null, IssuedV1("MA2600040"), CreditMemo("SI-1", Nov6) with { IssuedNo = "MA2600050" });
        var (company, taxes) = StateOf(kernel);

        var model = SalesDocumentModels.CreditMemo(PostedMemo(kernel, "SC-1"), Posted(kernel, "SI-1"), company, LegacyProfile(), taxes);

        Assert.Equal(("MA2600050", "MA2600040"), (model.Number, model.CreditedInvoiceNumber));
    }

    [Fact]
    public void IN14_without_issued_numbers_the_models_keep_SI_1_and_SC_1()
    {
        var kernel = NewKernel(null, V1Invoice(), CreditMemo("SI-1", Nov6));
        var (company, taxes) = StateOf(kernel);

        var memo = SalesDocumentModels.CreditMemo(PostedMemo(kernel, "SC-1"), Posted(kernel, "SI-1"), company, LegacyProfile(), taxes);

        Assert.Equal(("SC-1", "SI-1"), (memo.Number, memo.CreditedInvoiceNumber));
    }
}
