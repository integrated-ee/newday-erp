using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Spec D39 for the neutral system templates: rendering the fixed fixture at a fixed time equals the approved golden
/// HTML (Golden/*.html). The golden files are written once by the implementer with NEWDAY_ACCEPT_GOLDEN=1, reviewed,
/// and renamed from *.received.html; CI never writes them.
/// </summary>
public sealed class GoldenTests
{
    [Theory]
    [InlineData(DocumentTypes.SalesInvoice, "system.sales-invoice.en.html")]
    [InlineData(DocumentTypes.SalesCreditMemo, "system.sales-credit-memo.en.html")]
    public void D39_the_neutral_template_renders_the_golden_html(string documentType, string golden)
    {
        IDocumentModel model = documentType == DocumentTypes.SalesInvoice ? V1Model() : V1CreditMemoModel();
        var template = Neutral(documentType);

        var html = RenderOk(template.Content, model, new RenderSettings(DocumentLanguages.En, RenderTime, false, new TemplateRef(TemplateSource.System, template.Code, template.Version, template.Language)));

        Golden.AssertMatches(golden, html.Html, Golden.SourceFolder());
    }
}
