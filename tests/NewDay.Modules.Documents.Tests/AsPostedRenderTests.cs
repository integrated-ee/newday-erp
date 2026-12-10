using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.AsPostedTestData;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Spec <c>docs/specs/documents-as-posted.md</c> DP20–DP29 (#262): whenever the worker renders a posted invoice or
/// credit memo (first time, again with a reason, or as a preview), it prints the seller and the tax texts the
/// document was issued with. A document posted after a change prints the new data. Template selection stays current.
/// </summary>
public sealed class AsPostedRenderTests
{
    private static StreamId InvoiceDocument(string number) => DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, number);

    // --- DP20: the first render happens after the changes ----------------------------------------------------

    [Fact]
    public async Task DP20_an_invoice_rendered_after_the_company_moved_and_standard_was_renamed_prints_them_as_posted()
    {
        // [SCENARIO] DP20: the worker runs late (a queue, a renderer outage): the PDF still shows the seller at issue.
        var kernel = NewKernel(null, V1Invoice(), CompanyMoves(), RenameStandard());
        var rig = new WorkerRig(kernel);

        var outcomes = await rig.DeliverAllAsync();

        var text = TextOf(rig, outcomes, DocumentTypes.SalesInvoice, "SI-1");
        AssertPrintsTheSellerAsPosted(text);
        Assert.Contains(Website, text, StringComparison.Ordinal);
    }

    // --- DP21: the issue's case: a new version after the changes --------------------------------------------

    [Fact]
    public async Task DP21_rendering_again_with_a_reason_after_the_changes_gives_the_same_html_and_content_hash()
    {
        // [SCENARIO] DP21: version 1 rendered at posting; the company moves and STANDARD is renamed; "Customer asked for a
        // copy" makes version 2, which is the same document: same HTML, same htmlSha256 (the #260 review's finding).
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);
        await rig.DeliverAllAsync();
        Given(kernel, CompanyMoves(), RenameStandard());
        var delivered = kernel.Log.Count;

        Given(kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Customer asked for a copy"));
        var outcome = Assert.Single(await rig.DeliverFromAsync(delivered), o => o.Kind == RenderOutcomeKind.Rendered);

        var versions = kernel.State<DocumentRenderState>(InvoiceDocument("SI-1"))!.Versions;
        Assert.Equal(2, versions.Count);
        Assert.Equal(2, outcome.Rendered!.Version);
        Assert.Equal(versions[0].HtmlSha256, versions[1].HtmlSha256);
        Assert.Equal(rig.Pdf.Calls[0].Html, rig.Pdf.Calls[^1].Html);
        AssertPrintsTheSellerAsPosted(Text(rig.Pdf.Calls[^1].Html));
    }

    // --- DP22: a document posted after the changes ------------------------------------------------------------

    [Fact]
    public async Task DP22_an_invoice_posted_after_the_changes_prints_the_new_seller_and_name()
    {
        // [SCENARIO] DP22: SI-2 is issued after the move: it prints the moved company; SI-1 still the old one.
        var kernel = NewKernel(null, V1Invoice(), CompanyMoves(), RenameStandard(), V1Invoice());
        var rig = new WorkerRig(kernel);

        var outcomes = await rig.DeliverAllAsync();

        AssertPrintsTheMovedSeller(TextOf(rig, outcomes, DocumentTypes.SalesInvoice, "SI-2"));
        Assert.Contains(MovedWebsite, TextOf(rig, outcomes, DocumentTypes.SalesInvoice, "SI-2"), StringComparison.Ordinal);
        AssertPrintsTheSellerAsPosted(TextOf(rig, outcomes, DocumentTypes.SalesInvoice, "SI-1"));
    }

    // --- DP23, DP24: credit memos ---------------------------------------------------------------------------------

    [Fact]
    public async Task DP23_a_credit_memo_posted_before_the_changes_prints_the_seller_it_was_issued_with()
    {
        // [SCENARIO] DP23: SC-1 posted on 6 Nov; the company moves and STANDARD is renamed; then the worker renders it.
        var kernel = NewKernel(null, V1Invoice(), CreditMemo("SI-1", Nov6), CompanyMoves(), RenameStandard());
        var rig = new WorkerRig(kernel);

        var outcomes = await rig.DeliverAllAsync();

        AssertCreditMemoPrintsTheSellerAsPosted(TextOf(rig, outcomes, DocumentTypes.SalesCreditMemo, "SC-1"));
    }

    [Fact]
    public async Task DP23_a_credit_memo_rendered_again_after_the_changes_gives_the_same_content_hash()
    {
        var kernel = NewKernel(null, V1Invoice(), CreditMemo("SI-1", Nov6));
        var rig = new WorkerRig(kernel);
        await rig.DeliverAllAsync();
        Given(kernel, CompanyMoves(), RenameStandard());
        var delivered = kernel.Log.Count;

        Given(kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesCreditMemo, "SC-1", "Copy"));
        await rig.DeliverFromAsync(delivered);

        var versions = kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesCreditMemo, "SC-1"))!.Versions;
        Assert.Equal(2, versions.Count);
        Assert.Equal(versions[0].HtmlSha256, versions[1].HtmlSha256);
        AssertCreditMemoPrintsTheSellerAsPosted(Text(rig.Pdf.Calls[^1].Html));
    }

    [Fact]
    public async Task DP24_a_credit_memo_posted_after_the_changes_prints_the_new_seller_and_the_invoices_buyer()
    {
        // [SCENARIO] DP24: SI-1 posted before the changes, SC-1 after: the credit memo is issued now (Decision 5), so it
        // prints the moved company and the new name; its buyer stays SI-1's snapshot although C moved too.
        var kernel = NewKernel(null, V1Invoice(), CompanyMoves(), RenameStandard(), CustomerMoves(), CreditMemo("SI-1", Nov6));
        var rig = new WorkerRig(kernel);

        var outcomes = await rig.DeliverAllAsync();

        var text = TextOf(rig, outcomes, DocumentTypes.SalesCreditMemo, "SC-1");
        AssertCreditMemoPrintsTheMovedSeller(text);
        Assert.Contains(CustomerName, text, StringComparison.Ordinal);
        Assert.Contains(CustomerAddress, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Acme Group", text, StringComparison.Ordinal);
        AssertPrintsTheSellerAsPosted(TextOf(rig, outcomes, DocumentTypes.SalesInvoice, "SI-1"));
    }

    // --- DP25: an invoice note ---------------------------------------------------------------------------------------

    [Fact]
    public async Task DP25_a_changed_invoice_note_is_not_printed_on_an_invoice_issued_before_the_change()
    {
        // [SCENARIO] DP25: the reverse-charge wording is a legal text of the category at issue.
        var lines = new[] { Line(1m, 10m, "Hosting", EstonianTaxCategories.EuServices), Line(1m, 20m, "Support") };
        var kernel = NewKernel(null, new PostSalesInvoice(Id(), CustomerC, Nov5, lines), ChangeEuServicesNote(), new PostSalesInvoice(Id(), CustomerC, Nov5, lines));
        var rig = new WorkerRig(kernel);

        var outcomes = await rig.DeliverAllAsync();

        var first = TextOf(rig, outcomes, DocumentTypes.SalesInvoice, "SI-1");
        Assert.Contains(EuServicesNote, first, StringComparison.Ordinal);
        Assert.DoesNotContain(MovedEuServicesNote, first, StringComparison.Ordinal);
        Assert.Contains(MovedEuServicesNote, TextOf(rig, outcomes, DocumentTypes.SalesInvoice, "SI-2"), StringComparison.Ordinal);
    }

    // --- DP26: preview ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task DP26_a_preview_of_a_posted_invoice_prints_the_seller_as_posted()
    {
        // [SCENARIO] DP26: the preview is the same document with the draft mark, never today's company.
        var kernel = NewKernel(null, V1Invoice(), CompanyMoves(), RenameStandard());
        var rig = new WorkerRig(kernel);

        var preview = await rig.Worker.PreviewAsync(Company, DocumentTypes.SalesInvoice, "SI-1", new PreviewRequest(PreviewFormat.Html), Ct);

        Assert.Empty(preview.Errors);
        var text = Text(Encoding.UTF8.GetString(preview.Content!));
        Assert.Contains("MUSTAND", text, StringComparison.Ordinal);
        AssertPrintsTheSellerAsPosted(text);
    }

    // --- DP27: selection stays current ------------------------------------------------------------------------------------

    [Fact]
    public async Task DP27_a_new_version_uses_the_current_language_and_template_but_the_seller_as_posted()
    {
        // [SCENARIO] DP27: the company moves and switches its default language to English. Version 2 is selected as
        // D24a says (the selection at the time of the request: ee.sales-invoice.en) and prints the seller at issue.
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);
        await rig.DeliverAllAsync();
        Given(kernel, CompanyMoves(), Profile(DocumentLanguages.En));
        var delivered = kernel.Log.Count;

        Given(kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "English copy"));
        var outcome = Assert.Single(await rig.DeliverFromAsync(delivered), o => o.Kind == RenderOutcomeKind.Rendered);

        Assert.Equal(new TemplateRef(TemplateSource.System, EstonianDocumentTemplates.SalesInvoiceEn, 1, DocumentLanguages.En), outcome.Rendered!.Template);
        var text = Text(HtmlOf(rig, outcome));
        Assert.Contains("Invoice", text, StringComparison.Ordinal);
        Assert.Contains(CompanyAddress, text, StringComparison.Ordinal);
        Assert.Contains(CompanyVatNo, text, StringComparison.Ordinal);
        Assert.Contains(Iban, text, StringComparison.Ordinal);
        AssertPrintsNothingOfTheMove(text);
    }

    // --- DP28: no profile at posting ------------------------------------------------------------------------------------------

    [Fact]
    public async Task DP28_an_invoice_posted_before_any_profile_prints_the_company_name_and_registry_code_only()
    {
        // [SCENARIO] DP28: the invoice was issued without an address, VAT number or bank account; a profile set
        // afterwards does not add them to it.
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, [NewCompany(), ApplyPack(), NewCustomer(), V1Invoice(), .. SellerSetup()]);
        var rig = new WorkerRig(kernel);

        var outcomes = await rig.DeliverAllAsync();

        var text = TextOf(rig, outcomes, DocumentTypes.SalesInvoice, "SI-1");
        Assert.Contains(CompanyName, text, StringComparison.Ordinal);
        Assert.Contains(CompanyRegNo, text, StringComparison.Ordinal);
        Assert.DoesNotContain(CompanyAddress, text, StringComparison.Ordinal);
        Assert.DoesNotContain(CompanyVatNo, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Iban, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Email, text, StringComparison.Ordinal);
    }

    // --- DP29: documents posted before this change ----------------------------------------------------------------------------

    [Fact]
    public async Task DP29_an_invoice_stored_without_a_snapshot_still_renders_with_the_profile_at_render_time()
    {
        // [SCENARIO] DP29 (Decision 7): an invoice posted before #262 has no issue snapshot. It renders as #260 did, with
        // the profile and categories as they are; it never fails for the missing snapshot and is never rewritten.
        var source = NewKernel(null, V1Invoice());
        var posted = source.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;
        var kernel = NewKernel(null, CompanyMoves());
        kernel.Seed(SalesStreams.Invoice(Company, "SI-1"), posted);
        var rig = new WorkerRig(kernel);
        var seeded = LoggedEvent<SalesInvoicePosted>(kernel);

        var outcome = await rig.Worker.HandleAsync(seeded, Ct);

        var text = Text(HtmlOf(rig, outcome));
        Assert.Contains(MovedAddress, text, StringComparison.Ordinal);
        Assert.Contains(MovedVatNo, text, StringComparison.Ordinal);
        Assert.Contains(CustomerName, text, StringComparison.Ordinal);
        Assert.DoesNotContain(kernel.Log, e => e.Event is DocumentIssued);
    }
}
