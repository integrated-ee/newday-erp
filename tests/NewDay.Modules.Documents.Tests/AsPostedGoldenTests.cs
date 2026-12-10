using System.Text;
using static NewDay.Modules.Documents.Tests.AsPostedTestData;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Spec <c>docs/specs/documents-as-posted.md</c> DP30 (#262): SI-1 and SC-1, rendered by the worker after the company
/// moved, STANDARD was renamed and the customer moved, are still exactly the approved documents: the golden HTML of
/// D39 (<c>Golden/system.sales-invoice.en.html</c>, <c>Golden/system.sales-credit-memo.en.html</c>), unchanged. The
/// customer is pinned to company templates whose content is the neutral English system templates', so the worker
/// renders the same template the golden files were approved for. The golden files are only read here, never written.
/// </summary>
public sealed class AsPostedGoldenTests
{
    [Fact]
    public async Task DP30_the_invoice_and_credit_memo_rendered_after_every_change_equal_the_approved_golden_html()
    {
        var invoiceTemplate = Neutral(DocumentTypes.SalesInvoice).Content;
        var memoTemplate = Neutral(DocumentTypes.SalesCreditMemo).Content;
        var kernel = NewKernel(
            null,
            new DefineDocumentTemplate(Id(), "inv-neutral", DocumentTypes.SalesInvoice, DocumentLanguages.En, "Neutral invoice", invoiceTemplate.Body, invoiceTemplate.Header, invoiceTemplate.Footer, invoiceTemplate.Css),
            new DefineDocumentTemplate(Id(), "cm-neutral", DocumentTypes.SalesCreditMemo, DocumentLanguages.En, "Neutral credit memo", memoTemplate.Body, memoTemplate.Header, memoTemplate.Footer, memoTemplate.Css),
            new SetTemplateForParty(Id(), CustomerC, DocumentTypes.SalesInvoice, DocumentLanguages.En, "inv-neutral"),
            new SetTemplateForParty(Id(), CustomerC, DocumentTypes.SalesCreditMemo, DocumentLanguages.En, "cm-neutral"),
            V1Invoice(),
            CreditMemo("SI-1", Nov6),
            CompanyMoves(),
            RenameStandard(),
            CustomerMoves());
        var rig = new WorkerRig(kernel);

        var outcomes = await rig.DeliverAllAsync();

        var invoice = outcomes.Single(o => o.DocumentType == DocumentTypes.SalesInvoice && o.Kind == RenderOutcomeKind.Rendered);
        var memo = outcomes.Single(o => o.DocumentType == DocumentTypes.SalesCreditMemo && o.Kind == RenderOutcomeKind.Rendered);
        Assert.Equal(new TemplateRef(TemplateSource.Party, "inv-neutral", 1, DocumentLanguages.En), invoice.Rendered!.Template);
        Assert.Equal(new TemplateRef(TemplateSource.Party, "cm-neutral", 1, DocumentLanguages.En), memo.Rendered!.Template);
        Assert.Equal(Approved("system.sales-invoice.en.html"), HtmlOf(rig, invoice));
        Assert.Equal(Approved("system.sales-credit-memo.en.html"), HtmlOf(rig, memo));
    }

    private static string Approved(string name) => File.ReadAllText(Path.Combine(Golden.SourceFolder(), "Golden", name), Encoding.UTF8);
}
