using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.AsPostedTestData;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// docs/specs/invoice-line-person-names.md §4 (IL13c, IL21): the PDF model's line text is the <b>display text</b>,
/// <c>PersonText.Text</c> unless null or the erasure placeholder, else <c>Description</c>. The builder is pure, so the
/// posted events are those the worker reads: person texts already opened (a name, or <c>[erased]</c> after an erasure).
/// </summary>
public sealed class DocumentLinePersonTextTests
{
    private static readonly Guid R1 = new("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid R2 = new("00000000-0000-0000-0000-0000000000a2");
    private const string Name = "Consulting by Mari Maasikas";

    /// <summary>V1's two lines: line 1 under name for R1; line 2 with <paramref name="second"/>.</summary>
    private static IReadOnlyList<PostedSalesLine> WithPersons(IReadOnlyList<PostedSalesLine> lines, LinePersonText? second) =>
        [lines[0] with { PersonText = new LinePersonText("resource", R1, Name) }, lines[1] with { PersonText = second }];

    private static string[] Texts(IEnumerable<DocumentLine> lines) => [.. lines.Select(l => l.Description)];

    [Fact]
    public void IL13c_the_invoice_model_prints_the_person_text_and_the_description_where_there_is_none()
    {
        var kernel = NewKernel(null, V1Invoice());
        var posted = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;
        posted = posted with { Lines = WithPersons(posted.Lines, null) };
        var company = kernel.State<CompanyState>(FinanceStreams.Company(Company))!;
        var taxes = new Dictionary<string, TaxCategoryState>(StringComparer.Ordinal)
        {
            [EstonianTaxCategories.Standard] = kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, EstonianTaxCategories.Standard))!,
        };

        var legacy = SalesDocumentModels.Invoice(posted, company, LegacyProfile(), null, taxes);
        var asIssued = SalesDocumentModels.Invoice(posted, IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1"), company, null);

        Assert.Equal([Name, "Travel"], Texts(legacy.Lines));
        Assert.Equal([Name, "Travel"], Texts(asIssued.Lines));
        Assert.Equal(posted.Lines.Select(l => l.Amount), legacy.Lines.Select(l => l.Amount));
    }

    [Fact]
    public void IL21_after_an_erasure_the_invoice_model_falls_back_from_the_placeholder_to_the_description()
    {
        var kernel = NewKernel(null, V1Invoice());
        var posted = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;
        posted = posted with
        {
            Lines =
            [
                posted.Lines[0] with { PersonText = new LinePersonText("resource", R1, ErasedPersonalData.Placeholder) },
                posted.Lines[1] with { PersonText = new LinePersonText("resource", R2, "Travel of Jaan Tamm") },
            ],
        };
        var company = kernel.State<CompanyState>(FinanceStreams.Company(Company))!;

        var model = SalesDocumentModels.Invoice(posted, IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1"), company, null);

        Assert.Equal(["Consulting", "Travel of Jaan Tamm"], Texts(model.Lines));
        Assert.DoesNotContain(model.Lines, l => l.Description.Contains(ErasedPersonalData.Placeholder, StringComparison.Ordinal));
    }

    [Fact]
    public void IL22_the_credit_memo_model_prints_the_display_text_too()
    {
        var kernel = NewKernel(null, V1Invoice(), CreditMemo("SI-1", Nov6));
        var memo = kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, "SC-1"))!.CreditMemo;
        var invoice = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;
        memo = memo with { Lines = WithPersons(memo.Lines, new LinePersonText("resource", R2, ErasedPersonalData.Placeholder)) };

        var model = SalesDocumentModels.CreditMemo(memo, invoice, IssuedOf(kernel, DocumentTypes.SalesCreditMemo, "SC-1"), kernel.State<CompanyState>(FinanceStreams.Company(Company))!);

        Assert.Equal([Name, "Travel"], Texts(model.Lines));
    }
}
