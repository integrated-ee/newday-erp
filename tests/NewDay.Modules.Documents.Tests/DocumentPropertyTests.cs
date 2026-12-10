using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// The invariants of the documents spec over random invoices (CsCheck): deterministic HTML, the model equals the
/// posting, rendering the same posted invoice again gives the same content hash whatever happened to the customer,
/// replay rebuilds identical document and attachment state, and the worker renders each document once.
/// </summary>
public sealed class DocumentPropertyTests
{
    private static readonly string[] Categories = [EstonianTaxCategories.Standard, EstonianTaxCategories.Accommodation, EstonianTaxCategories.Zero, EstonianTaxCategories.EuServices];

    private static readonly Gen<string> Descriptions = Gen.OneOf(
        Gen.Const("Consulting"),
        Gen.Const("Õhtune töö, šokolaad ja žürii"),
        Gen.Const("<b>bold</b> & \"quoted\""),
        Gen.String[Gen.Char.AlphaNumeric, 1, 40]);

    private static readonly Gen<SalesLine> LineGen =
        Gen.Select(Gen.Int[1, 100_000], Gen.Int[1, 10_000_000], Gen.OneOf(Categories), Descriptions, (q, p, category, description) =>
            new SalesLine(description, q / 1000m, p / 10000m, EstonianPostingGroups.Services, category));

    /// <summary>1 to 60 lines (the design doc's long edge case).</summary>
    private static readonly Gen<SalesLine[]> Lines = LineGen.Array[1, 60];

    private static (SalesInvoiceDocument Model, SalesInvoicePosted Posted) Build(SalesLine[] lines)
    {
        var kernel = NewKernel(null, new PostSalesInvoice(Id(), CustomerC, Nov5, lines));
        var posted = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;
        var taxes = posted.Lines.Select(l => l.TaxCategory).Distinct(StringComparer.Ordinal)
            .ToDictionary(c => c, c => kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, c))!, StringComparer.Ordinal);
        var model = SalesDocumentModels.Invoice(
            posted,
            kernel.State<CompanyState>(FinanceStreams.Company(Company))!,
            LegacyProfile(), // #282: the snapshot-less overload prints a legacy profile
            PaymentReferenceOf(kernel, "SI-1"),
            taxes);
        return (model, posted);
    }

    [Fact]
    public void Property_the_model_equals_the_posting() =>
        Lines.Sample(lines =>
        {
            var (model, posted) = Build(lines);
            Assert.Equal((posted.Net, posted.Tax, posted.Total, posted.TotalAccounting), (model.Totals.Net, model.Totals.Tax, model.Totals.Total, model.Totals.TotalBaseCurrency));
            Assert.Equal(posted.Tax, model.TaxLines.Sum(t => t.Amount));
            Assert.Equal(posted.TaxLines.Sum(t => t.AmountAccounting), model.Totals.TaxBaseCurrency);
            Assert.Equal(model.Totals.Net, model.Lines.Sum(l => l.Amount));
            Assert.Equal(
                posted.Lines.Select(l => (l.LineNo, l.Description, l.Quantity, l.UnitPrice, l.Amount, l.TaxAmount)).ToArray(),
                model.Lines.Select(l => (l.LineNo, l.Description, l.Quantity, l.UnitPrice, l.Amount, l.TaxAmount)).ToArray());
        }, iter: 40);

    [Fact]
    public void Property_rendering_is_deterministic_and_encodes_every_description() =>
        Lines.Sample(lines =>
        {
            var (model, _) = Build(lines);
            foreach (var template in TemplateSelector.SystemTemplatesOf(AllModules()).Where(t => t.DocumentType == DocumentTypes.SalesInvoice))
            {
                var settings = new RenderSettings(template.Language, RenderTime);
                var a = RenderOk(template.Content, model, settings);
                var b = RenderOk(template.Content, model, settings);
                Assert.Equal(a.Html, b.Html);
                Assert.DoesNotContain("<b>bold</b>", a.Html, StringComparison.Ordinal);
                var text = Text(a.Html);
                foreach (var line in model.Lines)
                {
                    Assert.Contains(line.Description.Trim(), text, StringComparison.Ordinal);
                }

                Assert.Contains(DocumentFormatting.Money(model.Totals.Total, template.Language).Replace(" ", " ", StringComparison.Ordinal), text, StringComparison.Ordinal);
            }
        }, iter: 25);

    [Fact]
    public async Task Property_replay_rebuilds_identical_documents_and_attachments()
    {
        var kernel = NewKernel(null, V1Invoice(), V1Invoice(), CreditMemo("SI-1", Nov6), Template("inv-plain", PlainBody), new ActivateTemplateVersion(Id(), "inv-plain", 1));
        var rig = new WorkerRig(kernel);
        await rig.DeliverAllAsync();
        Given(kernel, new AddAttachment(Id(), InvoiceRecord("SI-2"), new string('b', 64), 10, "note.txt", "text/csv"));

        Given(kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Copy"));
        await rig.DeliverAllAsync();

        ReplayAssert.RebuildsIdenticalState(kernel);
        Assert.Equal(4, kernel.Log.Count(e => e.Event is DocumentRendered));
        Assert.Equal(2, kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!.Versions.Count);
    }

    /// <summary>What may happen to customer C between two renders of the same posted invoice.</summary>
    private static readonly Gen<UpdateCustomer[]> Moves = Gen.Select(Gen.String[Gen.Char.AlphaNumeric, 1, 30], Gen.String[Gen.Char.AlphaNumeric, 1, 30], (name, address) =>
        new UpdateCustomer(Id(), CustomerC, Name: "Moved " + name, VatNumber: Optional.Of("EE199999999"), Address: Optional.Of("Moved " + address))).Array[0, 3];

    [Fact]
    public async Task Property_rendering_the_same_posted_invoice_twice_gives_the_same_content_hash() =>
        await Gen.Select(Lines, Moves).SampleAsync(async t =>
        {
            var (lines, moves) = t;
            var kernel = NewKernel(null, new PostSalesInvoice(Id(), CustomerC, Nov5, lines));
            var rig = new WorkerRig(kernel);
            await rig.DeliverAllAsync();
            Given(kernel, [.. moves, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Copy")]);
            await rig.DeliverAllAsync();

            var versions = kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!.Versions;
            Assert.Equal(2, versions.Count);
            Assert.Equal(2, rig.Pdf.Calls.Count);
            Assert.Equal(HtmlHash(rig.Pdf.Calls[0]), versions[0].HtmlSha256);
            Assert.Equal(HtmlHash(rig.Pdf.Calls[1]), versions[1].HtmlSha256);
            Assert.Equal(versions[0].HtmlSha256, versions[1].HtmlSha256);
            Assert.Equal(rig.Pdf.Calls[0].Html, rig.Pdf.Calls[1].Html);
            Assert.DoesNotContain("Moved ", rig.Pdf.Calls[1].Html, StringComparison.Ordinal);
        }, iter: 15);

    [Fact]
    public void Property_the_content_hash_is_the_sha256_of_page_header_and_footer() =>
        Gen.Select(Gen.String[0, 200], Gen.String[0, 50].Null(), Gen.String[0, 50].Null()).Sample(t =>
        {
            var html = new RenderedHtml(t.Item1, t.Item2, t.Item3, []);
            Assert.Equal(HtmlHash(html), html.ContentSha256);
            Assert.NotEqual(html.ContentSha256, (html with { Html = html.Html + "x" }).ContentSha256);
            Assert.NotEqual(html.ContentSha256, (html with { FooterHtml = (html.FooterHtml ?? "") + "x" }).ContentSha256);
        }, iter: 200);

    [Fact]
    public async Task Property_each_document_is_rendered_exactly_once_however_often_events_are_redelivered()
    {
        await Gen.Int[1, 4].Array[1, 6].SampleAsync(async redeliveries =>
        {
            var commands = redeliveries.Select(_ => (Command)V1Invoice()).ToArray();
            var kernel = NewKernel(null, commands);
            var rig = new WorkerRig(kernel);
            var postings = kernel.Log.Where(e => e.Event is SalesInvoicePosted).ToArray();

            for (var round = 0; round < redeliveries.Max(); round++)
            {
                for (var i = 0; i < postings.Length; i++)
                {
                    if (round < redeliveries[i])
                    {
                        await rig.Worker.HandleAsync(postings[i], Ct);
                    }
                }
            }

            Assert.Equal(postings.Length, kernel.Log.Count(e => e.Event is DocumentRendered));
            Assert.Equal(postings.Length, kernel.Log.Count(e => e.Event is AttachmentAdded));
            Assert.Equal(
                Enumerable.Range(1, postings.Length).Select(n => string.Create(CultureInfo.InvariantCulture, $"SI-{n}.pdf")).ToArray(),
                kernel.Log.Select(e => e.Event).OfType<DocumentRendered>().Select(r => r.FileName).Order(StringComparer.Ordinal).ToArray());
        }, iter: 15);
    }
}
