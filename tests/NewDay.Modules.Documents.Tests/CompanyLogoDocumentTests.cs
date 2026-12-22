using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Platform;
using static NewDay.Modules.Documents.Tests.AsPostedTestData;
using static NewDay.Modules.Documents.Tests.CompanyLogoKit;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> increment B (#503), "On documents": the issue snapshot names the
/// logo, the worker loads its bytes, the templates print it. That a page without a logo is byte-identical to the page from
/// before this change (CL25) is pinned by the golden files of this project and of NewDay.Localization.EE.Tests, which must
/// not change; here a page with a logo must be that page and one image tag.
/// </summary>
public sealed class CompanyLogoDocumentTests
{
    private const string LogoUnavailable = "document.logo-unavailable";

    private static SystemTemplate[] Shipped() => [.. TemplateSelector.SystemTemplatesOf(AllModules())];

    public static TheoryData<string> Templates => [.. Shipped().Select(t => t.Code)];

    private static IDocumentModel Model(string documentType, string? logo, string seller = CompanyName)
    {
        var company = V1Model().Company with { Name = seller, Logo = logo };
        return documentType == DocumentTypes.SalesInvoice ? V1Model() with { Company = company } : V1CreditMemoModel() with { Company = company };
    }

    private static string Html(SystemTemplate template, IDocumentModel model) =>
        RenderOk(template.Content, model, new RenderSettings(template.Language, RenderTime, false, new TemplateRef(TemplateSource.System, template.Code, template.Version, template.Language))).Html;

    private static async Task<string> RenderAsync(WorkerRig rig, string documentType, string documentNo)
    {
        var posted = Assert.Single(rig.Kernel.Log, e => (documentType, documentNo) == e.Event switch
        {
            SalesInvoicePosted i => (DocumentTypes.SalesInvoice, i.No),
            SalesCreditMemoPosted m => (DocumentTypes.SalesCreditMemo, m.No),
            _ => ("", ""),
        });
        return HtmlOf(rig, await rig.Worker.HandleAsync(posted, Ct));
    }

    private static async Task<string> RenderAgainAsync(WorkerRig rig, string documentType, string documentNo)
    {
        var request = new RequestDocumentRender(Id(), documentType, documentNo, "Copy");
        Given(rig.Kernel, request);
        return HtmlOf(rig, await rig.Worker.HandleAsync(Assert.Single(rig.Kernel.Log, e => e.CommandId == request.CommandId && e.Event is DocumentRenderRequested), Ct));
    }

    private static async Task<PreviewResult> PreviewAsync(WorkerRig rig, PreviewRequest request) => await rig.Worker.PreviewAsync(Company, DocumentTypes.SalesInvoice, "SI-1", request, Ct);

    private static string PageOf(PreviewResult preview)
    {
        Assert.Empty(preview.Errors);
        return Encoding.UTF8.GetString(preview.Content!);
    }

    // --- CL21, CL28: the snapshot ---------------------------------------------------------------------------------------------------

    [Fact]
    public void CL21_the_issue_snapshot_names_the_logo_and_simulate_shows_the_same()
    {
        // [SCENARIO] CL21, for an invoice and a credit memo.
        var invoice = WithCompany().GivenExecuted(Set(Logo1)).When(V1Invoice());
        Assert.Equal(Issued(Logo1), IssuedIn(invoice.Executed, DocumentTypes.SalesInvoice, "SI-1").Issued.Logo);
        Assert.Equal(Issued(Logo1), IssuedIn(invoice.Simulated, DocumentTypes.SalesInvoice, "SI-1").Issued.Logo);

        var memo = WithCompany().GivenExecuted(Set(LogoJ), V1Invoice()).When(CreditMemo("SI-1", Nov6));
        Assert.Equal(Issued(LogoJ), IssuedIn(memo.Executed, DocumentTypes.SalesCreditMemo, "SC-1").Issued.Logo);
        Assert.Equal(Issued(LogoJ), IssuedIn(memo.Simulated, DocumentTypes.SalesCreditMemo, "SC-1").Issued.Logo);
    }

    [Fact]
    public void CL21_the_posting_records_that_it_read_the_logo_with_and_without_one()
    {
        // Decision 8: read in the posting's own plan. The recorded read is what reruns a posting that raced with a new logo.
        foreach (var given in new Command[][] { [], [Set(Logo1)] })
        {
            var result = WithCompany().GivenExecuted(given).When(V1Invoice());

            Assert.Contains(result.Executed.Steps[0].Reads, r => r.Stream == LogoRecord);
        }
    }

    [Fact]
    public void CL28_a_change_of_the_logo_earlier_in_the_same_plan_counts()
    {
        // [SCENARIO] CL28
        var cleared = WithCompany().GivenExecuted(Set(Logo1)).When(Clear(), V1Invoice());
        Assert.Null(IssuedIn(cleared.Executed, DocumentTypes.SalesInvoice, "SI-1").Issued.Logo);
        Assert.Equal([Logo1, null], Versions(cleared.Kernel));

        var changed = WithCompany().GivenExecuted(Set(Logo1)).When(Set(Logo2), V1Invoice());
        Assert.Equal(Issued(Logo2), IssuedIn(changed.Executed, DocumentTypes.SalesInvoice, "SI-1").Issued.Logo);
    }

    [Fact]
    public void CL25_without_a_logo_the_snapshot_has_none_and_a_snapshot_stored_before_this_change_reads_so()
    {
        // [SCENARIO] CL25, CL26: the stored event has no member "logo" at all.
        var kernel = NewKernel(null, V1Invoice());
        var issued = IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1");
        Assert.Null(issued.Logo);
        var stored = JsonNode.Parse(KernelJson.Serialize(issued))!.AsObject();
        stored.Remove("logo");

        var read = JsonSerializer.Deserialize<DocumentIssued>(stored.ToJsonString(), KernelJson.Options)!;

        Assert.Equal(Json(issued), Json(read));
    }

    // --- CL22: the shipped templates ----------------------------------------------------------------------------------------------------

    [Fact]
    public void CL22_the_models_carry_the_uri_they_are_given()
    {
        var kernel = NewKernel(null, V1Invoice(), CreditMemo("SI-1", Nov6));
        var company = kernel.State<CompanyState>(FinanceStreams.Company(Company))!;
        var invoice = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;
        var memo = kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, "SC-1"))!.CreditMemo;
        var (si1, sc1) = (IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1"), IssuedOf(kernel, DocumentTypes.SalesCreditMemo, "SC-1"));

        Assert.Equal("data:x", SalesDocumentModels.Invoice(invoice, si1, company, null, logo: "data:x").Company.Logo);
        Assert.Null(SalesDocumentModels.Invoice(invoice, si1, company, null).Company.Logo);
        Assert.Equal("data:x", SalesDocumentModels.CreditMemo(memo, invoice, sc1, company, logo: "data:x").Company.Logo);
        Assert.Null(SalesDocumentModels.CreditMemo(memo, invoice, sc1, company).Company.Logo);
    }

    [Fact]
    public void CL22_there_are_six_shipped_templates_to_check() =>
        Assert.Equal((3, 3), (Shipped().Count(t => t.DocumentType == DocumentTypes.SalesInvoice), Shipped().Count(t => t.DocumentType == DocumentTypes.SalesCreditMemo)));

    [Theory]
    [MemberData(nameof(Templates))]
    public void CL22_each_shipped_template_prints_one_image_above_the_sellers_name_and_changes_nothing_else(string code)
    {
        // [SCENARIO] CL22, CL25; decision 10.
        var template = Shipped().Single(t => t.Code == code);
        var without = Html(template, Model(template.DocumentType, null));

        var html = Html(template, Model(template.DocumentType, Uri(LogoFiles.P1)));

        AssertShows(null, without);
        AssertShows(LogoFiles.P1, html);
        Assert.Equal(without, WithoutImages(html));
        var tag = Assert.Single(Images(html));
        Assert.Equal(CompanyName, Attribute(tag, "alt"));
        var (cell, image, name) = (html.IndexOf("<td class=\"seller\">", StringComparison.Ordinal), html.IndexOf(tag, StringComparison.Ordinal), html.IndexOf("<div class=\"seller-name\">", StringComparison.Ordinal));
        Assert.True(cell >= 0 && cell < image && image < name, $"seller cell at {cell}, image at {image}, seller's name at {name}");
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void CL22_the_image_is_at_most_48_points_high_and_180_wide_and_never_enlarged_or_stretched(string code)
    {
        // Decision 10: limits only. A fixed width or height would enlarge a small logo or bend its proportions.
        var template = Shipped().Single(t => t.Code == code);

        var style = Attribute(Assert.Single(Images(Html(template, Model(template.DocumentType, Uri(LogoFiles.P1))))), "style") ?? "";

        var rules = style.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant()).ToArray();
        Assert.Contains("max-height:48pt", rules);
        Assert.Contains("max-width:180pt", rules);
        Assert.DoesNotContain(rules, r => (r.StartsWith("width:", StringComparison.Ordinal) || r.StartsWith("height:", StringComparison.Ordinal)) && !r.EndsWith(":auto", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void A_sellers_name_cannot_break_out_of_the_images_alt_text(string code)
    {
        const string Name = "A\" onerror=\"x\" <script>&amp; 'B' OÜ";
        var template = Shipped().Single(t => t.Code == code);

        var html = Html(template, Model(template.DocumentType, Uri(LogoFiles.P1), Name));

        var tag = Assert.Single(Images(html));
        Assert.Equal(Name, Attribute(tag, "alt"));
        Assert.Null(Attribute(tag, "onerror"));
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void The_largest_logo_with_the_longest_encoding_stays_inside_the_engines_output_limit(string code)
    {
        // "Not verified" in the spec: every character of this file's base64 is a '+', which the engine writes as six.
        var file = Enumerable.Range(0, 262_144).Select(i => (byte)((byte[])[0xFB, 0xEF, 0xBE])[i % 3]).ToArray();
        Assert.StartsWith("++++++++", Convert.ToBase64String(file), StringComparison.Ordinal);
        var template = Shipped().Single(t => t.Code == code);

        AssertShows(file, Html(template, Model(template.DocumentType, Uri(file))));
    }

    [Fact]
    public async Task CL22_the_worker_prints_the_stored_png_or_jpeg()
    {
        // [SCENARIO] CL21 then CL22, through the worker, with each media type.
        var png = await RigAsync(NewKernel(null, Set(Logo1), V1Invoice(), CreditMemo("SI-1", Nov6)));
        AssertShows(LogoFiles.P1, await RenderAsync(png, DocumentTypes.SalesInvoice, "SI-1"));
        AssertShows(LogoFiles.P1, await RenderAsync(png, DocumentTypes.SalesCreditMemo, "SC-1"));

        var jpeg = await RigAsync(NewKernel(null, Set(LogoJ), V1Invoice()));
        AssertShows(LogoFiles.J1, await RenderAsync(jpeg, DocumentTypes.SalesInvoice, "SI-1"), "image/jpeg");
    }

    // --- CL23 to CL27: which logo ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CL23_a_document_keeps_the_logo_of_its_own_posting()
    {
        // [SCENARIO] CL23: the credit memo takes the logo of its own posting, like the seller. SI-1 is first rendered after the change.
        var rig = await RigAsync(NewKernel(null, Set(Logo1), V1Invoice(), Set(Logo2), V1Invoice(), CreditMemo("SI-1", Nov6)));

        var first = await RenderAsync(rig, DocumentTypes.SalesInvoice, "SI-1");
        AssertShows(LogoFiles.P1, first);
        AssertShows(LogoFiles.P2, await RenderAsync(rig, DocumentTypes.SalesInvoice, "SI-2"));
        AssertShows(LogoFiles.P2, await RenderAsync(rig, DocumentTypes.SalesCreditMemo, "SC-1"));
        Assert.Equal(first, await RenderAgainAsync(rig, DocumentTypes.SalesInvoice, "SI-1"));
    }

    [Fact]
    public async Task CL24_clearing_the_logo_leaves_it_on_the_documents_issued_with_it()
    {
        // [SCENARIO] CL24
        var rig = await RigAsync(NewKernel(null, Set(Logo1), V1Invoice()));
        var before = await RenderAsync(rig, DocumentTypes.SalesInvoice, "SI-1");
        Given(rig.Kernel, Clear(), V1Invoice());

        Assert.Equal(before, await RenderAgainAsync(rig, DocumentTypes.SalesInvoice, "SI-1"));
        AssertShows(LogoFiles.P1, before);
        AssertShows(null, await RenderAsync(rig, DocumentTypes.SalesInvoice, "SI-2"));
        Assert.Equal(2, rig.Kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!.Versions.Select(v => v.HtmlSha256).Count());
        Assert.Single(rig.Kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!.Versions.Select(v => v.HtmlSha256).Distinct());
    }

    [Fact]
    public async Task CL26_a_document_issued_before_a_logo_was_set_never_gets_one()
    {
        // [SCENARIO] CL26
        var rig = await RigAsync(NewKernel(null, V1Invoice()));
        var before = await RenderAsync(rig, DocumentTypes.SalesInvoice, "SI-1");
        Given(rig.Kernel, Set(Logo1));
        Assert.Equal(Logo1, Current(rig.Kernel));

        AssertShows(null, before);
        Assert.Equal(before, await RenderAgainAsync(rig, DocumentTypes.SalesInvoice, "SI-1"));
        AssertShows(null, PageOf(await PreviewAsync(rig, new PreviewRequest(PreviewFormat.Html))));
    }

    [Fact]
    public async Task CL27_an_invoice_without_an_issue_snapshot_prints_no_logo()
    {
        // [SCENARIO] CL27: posted before #262; its seller is read when it renders (DP29), a logo is not.
        var posted = NewKernel(null, V1Invoice()).State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;
        var kernel = NewKernel(null, Set(Logo1));
        Assert.Equal(Logo1, Current(kernel));
        kernel.Seed(SalesStreams.Invoice(Company, "SI-1"), posted);

        AssertShows(null, await RenderAsync(await RigAsync(kernel), DocumentTypes.SalesInvoice, "SI-1"));
    }

    // --- CL29, CL30: the bytes cannot be read ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("removed")]
    [InlineData("changed")]
    [InlineData("another whole picture in its place")]
    public async Task CL29_missing_or_damaged_bytes_fail_the_render_and_the_preview_until_they_are_back(string what)
    {
        // [SCENARIO] CL29: a document is never made silently without its logo.
        var kernel = NewKernel(null, Set(Logo1), V1Invoice());
        var rig = await RigAsync(kernel);
        await rig.Blobs.DeleteAsync(KeyOf(Logo1), Ct);
        if (what != "removed")
        {
            rig.Blobs.Tamper(KeyOf(Logo1), what == "changed" ? [.. LogoFiles.P1[..^1], 0] : LogoFiles.P2);
        }

        var outcome = await rig.Worker.HandleAsync(LoggedEvent<SalesInvoicePosted>(kernel), Ct);
        var html = await PreviewAsync(rig, new PreviewRequest(PreviewFormat.Html));
        var pdf = await PreviewAsync(rig, new PreviewRequest());

        Assert.Equal(RenderOutcomeKind.Failed, outcome.Kind);
        var failure = (DocumentRenderFailed)LoggedEvent<DocumentRenderFailed>(kernel).Event;
        Assert.Equal((DocumentTypes.SalesInvoice, "SI-1", LogoUnavailable), (failure.DocumentType, failure.DocumentNo, failure.Code));
        Assert.Equal(LogoUnavailable, kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!.LastFailure!.Code);
        Assert.Equal((LogoUnavailable, null), (Assert.Single(html.Errors).Code, html.Content));
        Assert.Equal((LogoUnavailable, null), (Assert.Single(pdf.Errors).Code, pdf.Content));
        Assert.Empty(rig.Pdf.Calls);
        Assert.DoesNotContain(kernel.Log, e => e.Event is DocumentRendered or AttachmentAdded);

        // The bytes are back: "Render again" (no version yet, so no reason is needed) makes the document with P1.
        rig.Blobs.Tamper(KeyOf(Logo1), LogoFiles.P1);
        Given(kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1"));
        AssertShows(LogoFiles.P1, HtmlOf(rig, await rig.Worker.HandleAsync(LoggedEvent<DocumentRenderRequested>(kernel), Ct)));
    }

    [Fact]
    public async Task CL18_the_bytes_of_another_company_or_tenant_are_never_printed()
    {
        // [SCENARIO] CL18, the store: both have P1, this company does not.
        var kernel = NewKernel(null, Set(Logo1), V1Invoice());
        var rig = new WorkerRig(kernel);
        await rig.Content.PutAsync(Tenant, new CompanyId(Guid.NewGuid()), LogoFiles.P1, Ct);
        await rig.Content.PutAsync(new TenantId(Guid.NewGuid()), Company, LogoFiles.P1, Ct);

        var outcome = await rig.Worker.HandleAsync(LoggedEvent<SalesInvoicePosted>(kernel), Ct);

        Assert.Equal((RenderOutcomeKind.Failed, LogoUnavailable), (outcome.Kind, outcome.Failure?.Code));
        Assert.Empty(rig.Pdf.Calls);
    }

    /// <summary>A store whose disk or network fails while <see cref="Broken"/>.</summary>
    private sealed class FailingStore(MemoryBlobStore inner) : IBlobStore
    {
        public bool Broken { get; set; } = true;

        public int Reads { get; private set; }

        public Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default) => inner.PutAsync(key, content, cancellationToken);

        public Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default)
        {
            Reads++;
            return Broken ? throw new IOException("The disk does not answer.") : inner.OpenReadAsync(key, cancellationToken);
        }

        public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.ExistsAsync(key, cancellationToken);

        public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.DeleteAsync(key, cancellationToken);
    }

    private static (DocumentRenderWorker Worker, FailingStore Store) Failing(WorkerRig rig)
    {
        var store = new FailingStore(rig.Blobs);
        return (new DocumentRenderWorker(rig.Kernel, rig.Kernel, rig.Pdf, new ContentStore(store), TemplateSelector.SystemTemplatesOf(AllModules()), Tenant), store);
    }

    [Fact]
    public async Task CL30_any_other_storage_failure_goes_up_records_nothing_and_the_next_delivery_renders()
    {
        // [SCENARIO] CL30
        var kernel = NewKernel(null, Set(Logo1), V1Invoice());
        var rig = await RigAsync(kernel);
        var (worker, store) = Failing(rig);
        var posted = LoggedEvent<SalesInvoicePosted>(kernel);
        var log = kernel.Log.Count;

        await Assert.ThrowsAsync<IOException>(() => worker.HandleAsync(posted, Ct));

        Assert.Equal(log, kernel.Log.Count);
        Assert.Empty(rig.Pdf.Calls);
        store.Broken = false;
        AssertShows(LogoFiles.P1, HtmlOf(rig, await worker.HandleAsync(posted, Ct)));
    }

    // --- CL31, CL33a: company templates and an agent's preview ---------------------------------------------------------------------------------

    [Fact]
    public async Task CL31_a_company_template_shows_the_logo_only_when_it_prints_it()
    {
        // [SCENARIO] CL31
        var with = Template("inv-logo", "{% if document.company.logo %}<img src=\"{{ document.company.logo }}\">{% endif %}" + PlainBody);
        var kernel = NewKernel(null, Set(Logo1), V1Invoice(), with, Template("inv-plain", PlainBody));
        var rig = await RigAsync(kernel);

        AssertShows(LogoFiles.P1, PageOf(await PreviewAsync(rig, new PreviewRequest(PreviewFormat.Html, "inv-logo"))));
        AssertShows(null, PageOf(await PreviewAsync(rig, new PreviewRequest(PreviewFormat.Html, "inv-plain"))));
    }

    [Fact]
    public async Task CL33a_a_preview_without_the_logo_is_the_same_page_but_for_the_image_and_does_not_read_the_store()
    {
        // [SCENARIO] CL33a, the worker: the route passes IncludeLogo false for an agent's HTML preview.
        var rig = await RigAsync(NewKernel(null, Set(Logo1), V1Invoice()));
        var (worker, store) = Failing(rig);

        var person = PageOf(await PreviewAsync(rig, new PreviewRequest(PreviewFormat.Html)));
        var agent = PageOf(await worker.PreviewAsync(Company, DocumentTypes.SalesInvoice, "SI-1", new PreviewRequest(PreviewFormat.Html, IncludeLogo: false), Ct));

        AssertShows(LogoFiles.P1, person);
        AssertShows(null, agent);
        Assert.Equal(WithoutImages(person), agent);
        Assert.Equal(0, store.Reads);
    }

    [Fact]
    public async Task CL33a_a_pdf_preview_has_the_logo()
    {
        var rig = await RigAsync(NewKernel(null, Set(Logo1), V1Invoice()));

        Assert.Empty((await PreviewAsync(rig, new PreviewRequest())).Errors);

        AssertShows(LogoFiles.P1, Assert.Single(rig.Pdf.Calls).Html);
    }

    // --- Properties ---------------------------------------------------------------------------------------------------------------------------------

    private enum Act
    {
        SetP1,
        SetP2,
        SetJ1,
        Clear,
        Post,
        Credit,
    }

    [Fact]
    public async Task Property_a_document_shows_the_logo_that_was_set_when_it_was_posted_however_often_it_is_rendered()
    {
        // [INVARIANT] First and last of B: any sequence of set, clear and post; each document is rendered after the whole
        // sequence and again after one more change; replay rebuilds the logo record and the snapshots.
        await Gen.Enum<Act>().Array[2, 10].SampleAsync(
            async acts =>
            {
                var kernel = NewKernel();
                byte[]? current = null;
                var documents = new List<(string Type, string No, byte[]? Logo)>();
                var uncredited = new Queue<string>();
                foreach (var act in acts.Append(Act.Post))
                {
                    switch (act)
                    {
                        case Act.Post:
                            Given(kernel, V1Invoice());
                            uncredited.Enqueue($"SI-{documents.Count(d => d.Type == DocumentTypes.SalesInvoice) + 1}");
                            documents.Add((DocumentTypes.SalesInvoice, uncredited.Last(), current));
                            break;
                        case Act.Credit when uncredited.Count > 0:
                            Given(kernel, CreditMemo(uncredited.Dequeue(), Nov6));
                            documents.Add((DocumentTypes.SalesCreditMemo, $"SC-{documents.Count(d => d.Type == DocumentTypes.SalesCreditMemo) + 1}", current));
                            break;
                        case Act.Credit:
                            break;
                        case Act.Clear:
                            Given(kernel, Clear());
                            current = null;
                            break;
                        default:
                            var (logo, file) = act switch { Act.SetP1 => (Logo1, LogoFiles.P1), Act.SetP2 => (Logo2, LogoFiles.P2), _ => (LogoJ, LogoFiles.J1) };
                            Given(kernel, Set(logo));
                            current = file;
                            break;
                    }
                }

                var rig = await RigAsync(kernel);
                var pages = new List<string>();
                foreach (var (type, no, logo) in documents)
                {
                    var html = await RenderAsync(rig, type, no);
                    AssertShows(logo, html, ReferenceEquals(logo, LogoFiles.J1) ? "image/jpeg" : "image/png");
                    pages.Add(html);
                }

                Given(kernel, Set(ReferenceEquals(current, LogoFiles.P2) ? Logo1 : Logo2));
                for (var i = 0; i < documents.Count; i++)
                {
                    Assert.Equal(pages[i], await RenderAgainAsync(rig, documents[i].Type, documents[i].No));
                }

                ReplayAssert.RebuildsIdenticalState(kernel);
            },
            iter: 10,
            threads: 1);
    }
}
