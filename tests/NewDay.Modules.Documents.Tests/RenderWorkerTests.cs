using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>Spec D19–D27: rendering after posting, idempotent redelivery, failures, reprints, preview and the record commands.</summary>
public sealed class RenderWorkerTests
{
    private static readonly DateTimeOffset PostedAt = new(2026, 11, 5, 14, 0, 0, TimeSpan.Zero);

    private static StreamId InvoiceDocument(string number) => DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, number);

    private static StreamId InvoiceAttachments(string number) => DocumentStreams.Attachments(Company, InvoiceRecord(number));

    // --- D19 --------------------------------------------------------------------------------------

    [Fact]
    public void D19_posting_an_invoice_renders_nothing_in_the_posting_transaction()
    {
        var result = WithCompany().When(V1Invoice());

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        // Amended by docs/specs/documents-as-posted.md DP2 (#262): the only documents.* event of a posting is its issue snapshot.
        Assert.DoesNotContain(result.Executed.Events, e => e.Stream.Category.StartsWith("documents.", StringComparison.Ordinal) && e.Event is not DocumentIssued);
        Assert.DoesNotContain(result.Executed.Events, e => e.Event is DocumentRendered or AttachmentAdded);
        Assert.Null(result.Kernel.State<DocumentRenderState>(InvoiceDocument("SI-1")));
    }

    // --- D20 --------------------------------------------------------------------------------------

    [Fact]
    public async Task D20_the_worker_renders_stores_and_records_the_pdf_with_the_posting_commit_time()
    {
        var clock = new TestClock(PostedAt);
        var kernel = NewKernel(clock);
        Given(kernel, V1Invoice());
        var rig = new WorkerRig(kernel);
        var posted = LoggedEvent<SalesInvoicePosted>(kernel);
        clock.Now = PostedAt.AddMinutes(5); // the worker runs later; the render time is still the commit time

        var outcome = await rig.Worker.HandleAsync(posted, Ct);

        Assert.Equal(RenderOutcomeKind.Rendered, outcome.Kind);
        Assert.Equal((DocumentTypes.SalesInvoice, "SI-1"), (outcome.DocumentType, outcome.DocumentNo));
        var call = Assert.Single(rig.Pdf.Calls);
        var pdf = FakePdfRenderer.PdfOf(call.Html);
        var hash = Sha256(pdf);
        var attachmentId = DocumentRenderWorker.RenderingCommandId(posted);
        var expected = new DocumentRendered(
            DocumentTypes.SalesInvoice,
            "SI-1",
            attachmentId,
            new TemplateRef(TemplateSource.System, EstonianDocumentTemplates.SalesInvoiceEt, 1, DocumentLanguages.Et),
            DocumentContract.Version,
            FakePdfRenderer.Version,
            hash,
            pdf.Length,
            "application/pdf",
            "SI-1.pdf",
            posted.CommittedAt,
            1,
            HtmlHash(call),
            null,
            TimeZone: "Europe/Tallinn"); // spec company-time-zone Z41: the zone the version was rendered in
        Assert.Equal(Json(expected), Json(outcome.Rendered));
        Assert.Equal(Json(expected), Json(kernel.State<DocumentRenderState>(InvoiceDocument("SI-1"))!.Rendered));
        Assert.Equal(pdf, await rig.Content.ReadAsync(Tenant, Company, hash, Ct));

        var added = Assert.Single(kernel.Log, e => e.Event is AttachmentAdded).Event;
        Assert.Equal(
            Json(new AttachmentAdded(attachmentId, InvoiceRecord("SI-1"), hash, pdf.Length, "SI-1.pdf", "application/pdf", AttachmentSource.Rendered, RetentionClasses.SourceDocument, DocumentRenderWorker.Actor.Id)),
            Json(added));
        Assert.Equal(
            [new AttachmentInfo(attachmentId, hash, pdf.Length, "SI-1.pdf", "application/pdf", AttachmentSource.Rendered, RetentionClasses.SourceDocument, "documents.render")],
            kernel.State<RecordAttachmentsState>(InvoiceAttachments("SI-1"))!.Attachments);
    }

    [Fact]
    public async Task PV102_the_render_worker_vouches_for_the_posting_it_renders()
    {
        // [SCENARIO] PV102 (#368 re-review M-B): a trusted in-process worker vouches for its sources, so they reach the
        // policy variable `sources` (and lower a consequence class only through this flag); the scheduler does not.
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);

        await rig.DeliverAllAsync();

        var rendering = Assert.Single(kernel.Audit, a => a.CommandName == "documents.record-rendering");
        Assert.True(rendering.Provenance.Vouched, "The render worker vouches for the posting it renders.");
        Assert.Contains(rendering.Provenance.Sources, s => s.Kind == "event");
    }

    [Fact]
    public async Task D20_the_render_runs_as_the_documents_render_system_actor_with_the_posting_as_provenance()
    {
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);

        await rig.DeliverAllAsync();

        Assert.Equal(new Actor("documents.render", ActorKind.System), DocumentRenderWorker.Actor);
        var rendering = Assert.Single(kernel.Audit, a => a.CommandName == "documents.record-rendering");
        Assert.Equal(DocumentRenderWorker.Actor, rendering.Actor);
        Assert.Equal(Company, rendering.Company);
    }

    [Fact]
    public async Task D20_the_html_the_renderer_got_is_the_selected_template_rendered_with_the_commit_time()
    {
        // The company activates its own template, which prints the render time: the renderer must get exactly
        // the engine's output for the built model at the posting's commit time.
        var clock = new TestClock(PostedAt);
        var kernel = NewKernel(clock, Template("inv-time", "<p>{{ document.number }} {{ render.time }} {{ render.template_code }}</p>", DocumentLanguages.Et));
        Given(kernel, new ActivateTemplateVersion(Id(), "inv-time", 1), V1Invoice());
        var rig = new WorkerRig(kernel);
        var posted = LoggedEvent<SalesInvoicePosted>(kernel);

        var outcome = await rig.Worker.HandleAsync(posted, Ct);

        Assert.Equal(new TemplateRef(TemplateSource.Company, "inv-time", 1, DocumentLanguages.Et), outcome.Rendered!.Template);
        var expectedHtml = RenderOk(
            new TemplateContent("<p>{{ document.number }} {{ render.time }} {{ render.template_code }}</p>"),
            await ModelOfAsync(kernel),
            new RenderSettings(DocumentLanguages.Et, posted.CommittedAt, false, outcome.Rendered.Template));
        Assert.Equal(expectedHtml.Html, Assert.Single(rig.Pdf.Calls).Html);
    }

    private static Task<SalesInvoiceDocument> ModelOfAsync(InMemoryKernel kernel)
    {
        var invoice = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;
        var company = kernel.State<NewDay.Modules.Finance.CompanyState>(NewDay.Modules.Finance.FinanceStreams.Company(Company))!;
        var taxes = new Dictionary<string, NewDay.Modules.Finance.TaxCategoryState>
        {
            [EstonianTaxCategories.Standard] = kernel.State<NewDay.Modules.Finance.TaxCategoryState>(NewDay.Modules.Finance.FinanceStreams.TaxCategory(Company, EstonianTaxCategories.Standard))!,
        };
        return Task.FromResult(SalesDocumentModels.Invoice(
            invoice,
            company,
            LegacyProfile(), // #282: the profile record keeps no seller; D1's values as the profile held them
            PaymentReferenceOf(kernel, "SI-1"),
            taxes));
    }

    [Fact]
    public async Task D20_events_that_do_not_concern_documents_are_ignored()
    {
        var kernel = NewKernel();
        var rig = new WorkerRig(kernel);

        var outcomes = await rig.DeliverAllAsync();

        Assert.All(outcomes, o => Assert.Equal(RenderOutcomeKind.Ignored, o.Kind));
        Assert.Empty(rig.Pdf.Calls);
        Assert.Empty(rig.Blobs.Blobs);
    }

    [Fact]
    public async Task D20a_the_pdf_prints_the_posted_snapshot_and_the_payment_reference_even_when_the_customer_moved_before_the_worker_ran()
    {
        var kernel = NewKernel(null, V1Invoice(), CustomerMoves());
        var rig = new WorkerRig(kernel);

        await rig.DeliverAllAsync();

        var text = Text(Assert.Single(rig.Pdf.Calls).Html);
        Assert.Contains(CustomerName, text, StringComparison.Ordinal);
        Assert.Contains(CustomerAddress, text, StringComparison.Ordinal);
        Assert.Contains(CustomerVatNo, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Acme Group", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Narva mnt 5, Tartu", text, StringComparison.Ordinal);
        Assert.DoesNotContain("EE199999999", text, StringComparison.Ordinal);
        Assert.Matches(@"Viitenumber:? 13(\s|$)", text);
    }

    // --- D21 --------------------------------------------------------------------------------------

    [Fact]
    public async Task D21_a_redelivered_posting_renders_nothing_new()
    {
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);
        var posted = LoggedEvent<SalesInvoicePosted>(kernel);

        await rig.Worker.HandleAsync(posted, Ct);
        var log = kernel.Log.Count;
        var again = await rig.Worker.HandleAsync(posted, Ct);

        Assert.Equal(RenderOutcomeKind.AlreadyRendered, again.Kind);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Single(kernel.Log, e => e.Event is DocumentRendered);
        Assert.Single(kernel.Log, e => e.Event is AttachmentAdded);
        Assert.Single(rig.Blobs.Blobs);
    }

    [Fact]
    public async Task D21_a_second_worker_racing_on_the_same_event_records_one_rendering()
    {
        // Two worker instances (a redeploy) both render; the derived command id makes the second a duplicate.
        var kernel = NewKernel(null, V1Invoice());
        var first = new WorkerRig(kernel);
        var second = new WorkerRig(kernel);
        var posted = LoggedEvent<SalesInvoicePosted>(kernel);

        var a = await first.Worker.HandleAsync(posted, Ct);
        var b = await second.Worker.HandleAsync(posted, Ct);

        Assert.Equal(RenderOutcomeKind.Rendered, a.Kind);
        Assert.Equal(RenderOutcomeKind.AlreadyRendered, b.Kind);
        Assert.Single(kernel.Log, e => e.Event is DocumentRendered);
    }

    // --- D22 --------------------------------------------------------------------------------------

    // Passes the define-time check (small literal ranges, review B1) but runs past the step limit when rendered.
    private const string LoopForever = "{% for i in (1..10000) %}{% for j in (1..10000) %}x{% endfor %}{% endfor %}";

    [Fact]
    public async Task D22_a_template_failure_is_recorded_with_its_error_and_nothing_is_stored()
    {
        var kernel = NewKernel(null, Template("inv-loop", LoopForever, DocumentLanguages.Et));
        Given(kernel, new ActivateTemplateVersion(Id(), "inv-loop", 1), V1Invoice());
        var rig = new WorkerRig(kernel);
        var posted = LoggedEvent<SalesInvoicePosted>(kernel);

        var outcome = await rig.Worker.HandleAsync(posted, Ct);

        Assert.Equal(RenderOutcomeKind.Failed, outcome.Kind);
        var failure = Assert.IsType<DocumentRenderFailed>(Assert.Single(kernel.Log, e => e.Event is DocumentRenderFailed).Event);
        Assert.Equal(
            (DocumentTypes.SalesInvoice, "SI-1", DocumentErrors.TemplateLimitExceeded, "body"),
            (failure.DocumentType, failure.DocumentNo, failure.Code, failure.Field));
        Assert.Equal(new TemplateRef(TemplateSource.Company, "inv-loop", 1, DocumentLanguages.Et), failure.Template);
        Assert.Equal(Json(failure), Json(outcome.Failure));
        Assert.Empty(rig.Pdf.Calls);
        Assert.Empty(rig.Blobs.Blobs);
        Assert.DoesNotContain(kernel.Log, e => e.Event is AttachmentAdded or DocumentRendered);
        Assert.Equal(Json(failure), Json(kernel.State<DocumentRenderState>(InvoiceDocument("SI-1"))!.LastFailure));
        Assert.Contains(kernel.Audit, a => a.CommandId == DocumentRenderWorker.FailureCommandId(posted));
    }

    [Fact]
    public async Task D22_after_fixing_the_template_a_render_request_renders_with_the_fixed_version()
    {
        var kernel = NewKernel(null, Template("inv-loop", LoopForever, DocumentLanguages.Et));
        Given(kernel, new ActivateTemplateVersion(Id(), "inv-loop", 1), V1Invoice());
        var rig = new WorkerRig(kernel);
        await rig.DeliverAllAsync();
        var delivered = kernel.Log.Count;

        Given(kernel, Template("inv-loop", "<p>fixed {{ document.number }}</p>", DocumentLanguages.Et), new ActivateTemplateVersion(Id(), "inv-loop", 2));
        var request = Run(kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1"));
        Assert.True(request.Committed, Json(request.Errors));
        Assert.Contains(request.Events, e => e.Event is DocumentRenderRequested { DocumentNo: "SI-1" } && e.Stream == InvoiceDocument("SI-1"));
        var outcomes = await rig.DeliverFromAsync(delivered);

        var rendered = Assert.Single(outcomes, o => o.Kind == RenderOutcomeKind.Rendered);
        Assert.Equal(new TemplateRef(TemplateSource.Company, "inv-loop", 2, DocumentLanguages.Et), rendered.Rendered!.Template);
        Assert.Contains("fixed SI-1", Assert.Single(rig.Pdf.Calls).Html, StringComparison.Ordinal);
        var state = kernel.State<DocumentRenderState>(InvoiceDocument("SI-1"))!;
        Assert.Equal(1, Assert.Single(state.Versions).Version);
        Assert.Null(Assert.Single(state.Versions).Reason);
        Assert.Null(state.LastFailure);
        Assert.Null(state.PendingRequest);
        Assert.Equal(1, state.Requests);
        var requested = LoggedEvent<DocumentRenderRequested>(kernel);
        Assert.Equal(DocumentRenderWorker.RenderingCommandId(requested), rendered.Rendered.AttachmentId);
    }

    [Fact]
    public async Task D22_a_redelivered_failure_records_it_once()
    {
        var kernel = NewKernel(null, Template("inv-loop", LoopForever, DocumentLanguages.Et));
        Given(kernel, new ActivateTemplateVersion(Id(), "inv-loop", 1), V1Invoice());
        var rig = new WorkerRig(kernel);
        var posted = LoggedEvent<SalesInvoicePosted>(kernel);

        await rig.Worker.HandleAsync(posted, Ct);
        await rig.Worker.HandleAsync(posted, Ct);

        Assert.Single(kernel.Log, e => e.Event is DocumentRenderFailed);
    }

    // --- D23 --------------------------------------------------------------------------------------

    [Fact]
    public async Task D23_an_unreachable_renderer_throws_records_nothing_and_the_next_delivery_renders()
    {
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);
        var posted = LoggedEvent<SalesInvoicePosted>(kernel);
        var log = kernel.Log.Count;
        rig.Pdf.Unavailable = true;

        await Assert.ThrowsAsync<PdfRendererUnavailableException>(() => rig.Worker.HandleAsync(posted, Ct));

        Assert.Equal(log, kernel.Log.Count);
        Assert.Empty(rig.Blobs.Blobs);
        rig.Pdf.Unavailable = false;
        Assert.Equal(RenderOutcomeKind.Rendered, (await rig.Worker.HandleAsync(posted, Ct)).Kind);
    }

    // --- D24 --------------------------------------------------------------------------------------

    [Fact]
    public async Task D24_a_template_change_after_rendering_never_changes_the_issued_pdf()
    {
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);
        await rig.DeliverAllAsync();
        var rendered = kernel.State<DocumentRenderState>(InvoiceDocument("SI-1"))!.Rendered!;
        var bytes = await rig.Content.ReadAsync(Tenant, Company, rendered.Sha256, Ct);
        var delivered = kernel.Log.Count;

        Given(kernel, Template("inv-new", "<p>new {{ document.number }}</p>", DocumentLanguages.Et), new ActivateTemplateVersion(Id(), "inv-new", 1));
        await rig.DeliverFromAsync(delivered);

        Assert.Equal(Json(rendered), Json(Assert.Single(kernel.State<DocumentRenderState>(InvoiceDocument("SI-1"))!.Versions)));
        Assert.Equal(bytes, await rig.Content.ReadAsync(Tenant, Company, rendered.Sha256, Ct));
        Assert.Single(rig.Pdf.Calls);
    }

    [Fact]
    public async Task D24_a_request_with_a_reason_renders_version_2_and_leaves_version_1_as_issued()
    {
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);
        await rig.DeliverAllAsync();
        var v1 = kernel.State<DocumentRenderState>(InvoiceDocument("SI-1"))!.Rendered!;
        var v1Bytes = await rig.Content.ReadAsync(Tenant, Company, v1.Sha256, Ct);
        Given(kernel, Template("inv-new", "<p>new {{ document.number }}</p>", DocumentLanguages.Et), new ActivateTemplateVersion(Id(), "inv-new", 1));
        var delivered = kernel.Log.Count;

        var request = Run(kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Corrected layout"));
        Assert.True(request.Committed, Json(request.Errors));
        Assert.Contains(request.Events, e => e.Event is DocumentRenderRequested { DocumentNo: "SI-1", Reason: "Corrected layout" });
        Assert.Equal("Corrected layout", kernel.State<DocumentRenderState>(InvoiceDocument("SI-1"))!.PendingRequest!.Reason);
        var outcome = Assert.Single(await rig.DeliverFromAsync(delivered), o => o.Kind == RenderOutcomeKind.Rendered);

        var requested = LoggedEvent<DocumentRenderRequested>(kernel);
        var state = kernel.State<DocumentRenderState>(InvoiceDocument("SI-1"))!;
        Assert.Equal(2, state.Versions.Count);
        Assert.Equal(Json(v1), Json(state.Versions[0]));
        var v2 = state.Versions[1];
        Assert.Equal(Json(v2), Json(outcome.Rendered));
        Assert.Equal(Json(v2), Json(state.Rendered));
        Assert.Equal(
            (2, "Corrected layout", new TemplateRef(TemplateSource.Company, "inv-new", 1, DocumentLanguages.Et), "SI-1 (2).pdf", requested.CommittedAt, DocumentRenderWorker.RenderingCommandId(requested)),
            (v2.Version, v2.Reason, v2.Template, v2.FileName, v2.RenderedAt, v2.AttachmentId));
        Assert.NotEqual(v1.Sha256, v2.Sha256);
        Assert.NotEqual(v1.HtmlSha256, v2.HtmlSha256);
        Assert.Null(state.PendingRequest);

        // Version 1 stays: its bytes, its attachment; version 2 is a second rendered attachment.
        Assert.Equal(v1Bytes, await rig.Content.ReadAsync(Tenant, Company, v1.Sha256, Ct));
        Assert.Equal(2, rig.Blobs.Blobs.Count);
        var attachments = kernel.State<RecordAttachmentsState>(InvoiceAttachments("SI-1"))!.Attachments;
        Assert.Equal([(v1.AttachmentId, "SI-1.pdf"), (v2.AttachmentId, "SI-1 (2).pdf")], attachments.Select(a => (a.AttachmentId, a.FileName)).ToArray());
        Assert.All(attachments, a => Assert.Equal(AttachmentSource.Rendered, a.Source));
    }

    [Fact]
    public async Task D24_rendering_the_same_posted_invoice_again_gives_the_same_content_hash_and_reuses_the_attachment()
    {
        // Same template version, same snapshot: the HTML hash is equal. The fake renderer's bytes depend only on the
        // HTML, so the PDF hash is equal too and version 2 points at version 1's attachment (no duplicate content).
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);
        await rig.DeliverAllAsync();
        Given(kernel, CustomerMoves()); // the customer's current data must not leak into a re-render either
        var delivered = kernel.Log.Count;

        Given(kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Customer asked for a copy"));
        await rig.DeliverFromAsync(delivered);

        var state = kernel.State<DocumentRenderState>(InvoiceDocument("SI-1"))!;
        Assert.Equal(2, state.Versions.Count);
        var (v1, v2) = (state.Versions[0], state.Versions[1]);
        Assert.Equal(v1.HtmlSha256, v2.HtmlSha256);
        Assert.Equal(HtmlHash(rig.Pdf.Calls[0]), v1.HtmlSha256);
        Assert.Equal(rig.Pdf.Calls[0].Html, rig.Pdf.Calls[1].Html);
        Assert.Equal((v1.Sha256, v1.AttachmentId), (v2.Sha256, v2.AttachmentId));
        Assert.Single(kernel.Log, e => e.Event is AttachmentAdded);
        Assert.Single(rig.Blobs.Blobs);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void D24_a_new_version_of_a_rendered_document_needs_a_reason(string? reason) =>
        WithCompany().GivenExecuted(V1Invoice(), Recording("SI-1"))
            .When(new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", reason))
            .ThenRefused(DocumentErrors.ReasonRequired, "reason");

    [Fact]
    public void D24_a_second_request_while_one_is_pending_is_refused() =>
        WithCompany().GivenExecuted(V1Invoice(), Recording("SI-1"), new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Copy"))
            .When(new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Another copy"))
            .ThenRefused(DocumentErrors.RenderPending);

    [Fact]
    public async Task D24_a_redelivered_render_request_makes_one_version()
    {
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);
        await rig.DeliverAllAsync();
        Given(kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Copy"));
        var requested = LoggedEvent<DocumentRenderRequested>(kernel);

        await rig.Worker.HandleAsync(requested, Ct);
        var again = await rig.Worker.HandleAsync(requested, Ct);

        Assert.Equal(RenderOutcomeKind.AlreadyRendered, again.Kind);
        Assert.Equal(2, kernel.State<DocumentRenderState>(InvoiceDocument("SI-1"))!.Versions.Count);
    }

    [Fact]
    public void D24_a_render_request_for_a_document_that_is_not_posted_is_refused() =>
        WithCompany()
            .When(new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-99"))
            .ThenRefused(DocumentErrors.UnknownDocument, "documentNo");

    // --- D25 --------------------------------------------------------------------------------------

    [Fact]
    public async Task D25_a_credit_memo_is_rendered_with_the_credit_memo_template_and_attached_to_itself()
    {
        var kernel = NewKernel(null, V1Invoice(), CreditMemo("SI-1", Nov6));
        var rig = new WorkerRig(kernel);

        var outcomes = await rig.DeliverAllAsync();

        var memo = Assert.Single(outcomes, o => o.DocumentType == DocumentTypes.SalesCreditMemo);
        Assert.Equal(RenderOutcomeKind.Rendered, memo.Kind);
        Assert.Equal(("SC-1", "SC-1.pdf"), (memo.DocumentNo, memo.Rendered!.FileName));
        Assert.Equal(new TemplateRef(TemplateSource.System, EstonianDocumentTemplates.SalesCreditMemoEt, 1, DocumentLanguages.Et), memo.Rendered.Template);
        var attachments = kernel.State<RecordAttachmentsState>(DocumentStreams.Attachments(Company, CreditMemoRecord("SC-1")))!;
        Assert.Equal("SC-1.pdf", Assert.Single(attachments.Attachments).FileName);
        Assert.Equal(2, outcomes.Count(o => o.Kind == RenderOutcomeKind.Rendered));
    }

    [Fact]
    public async Task D25_a_number_with_a_slash_and_a_space_gets_a_safe_file_name()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, [NewCompany(), new DefineNumberSeries(Id(), "SI", "2026/A ", 0), ApplyPack(), NewCustomer(), .. SellerSetup(), V1Invoice()]);
        var rig = new WorkerRig(kernel);

        var outcome = Assert.Single(await rig.DeliverAllAsync(), o => o.Kind == RenderOutcomeKind.Rendered);

        Assert.Equal("2026/A 1", outcome.DocumentNo);
        Assert.Equal("2026-A 1.pdf", outcome.Rendered!.FileName);
    }

    // --- D26 --------------------------------------------------------------------------------------

    [Fact]
    public async Task D26_a_preview_renders_a_draft_without_any_command_event_or_blob()
    {
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);
        var log = kernel.Log.Count;

        var preview = await rig.Worker.PreviewAsync(Company, DocumentTypes.SalesInvoice, "SI-1", new PreviewRequest(PreviewFormat.Html), Ct);

        Assert.Empty(preview.Errors);
        Assert.Equal("text/html; charset=utf-8", preview.MediaType);
        var html = Encoding.UTF8.GetString(preview.Content!);
        Assert.Contains("MUSTAND", Text(html), StringComparison.Ordinal);
        Assert.Contains("SI-1", html, StringComparison.Ordinal);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Empty(rig.Blobs.Blobs);
        Assert.Empty(rig.Pdf.Calls);
    }

    [Fact]
    public async Task D26_a_pdf_preview_goes_through_the_renderer_but_stores_nothing()
    {
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);
        var log = kernel.Log.Count;

        var preview = await rig.Worker.PreviewAsync(Company, DocumentTypes.SalesInvoice, "SI-1", new PreviewRequest(), Ct);

        Assert.Equal("application/pdf", preview.MediaType);
        Assert.Equal(FakePdfRenderer.PdfOf(Assert.Single(rig.Pdf.Calls).Html), preview.Content);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Empty(rig.Blobs.Blobs);
    }

    [Fact]
    public async Task D26_a_preview_with_a_company_template_uses_its_current_version_even_when_not_activated()
    {
        var kernel = NewKernel(null, V1Invoice(), Template("inv-try", "<p>try {{ document.number }}</p>"), Template("inv-try", "<p>try2 {{ document.number }} {{ render.is_draft }}</p>"));
        var rig = new WorkerRig(kernel);

        var preview = await rig.Worker.PreviewAsync(Company, DocumentTypes.SalesInvoice, "SI-1", new PreviewRequest(PreviewFormat.Html, TemplateCode: "inv-try"), Ct);

        Assert.Equal(new TemplateRef(TemplateSource.Company, "inv-try", 2, DocumentLanguages.En), preview.Template);
        Assert.Contains("try2 SI-1 true", Encoding.UTF8.GetString(preview.Content!), StringComparison.Ordinal);
    }

    [Fact]
    public async Task D26_a_preview_in_another_language_selects_that_language()
    {
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);

        var preview = await rig.Worker.PreviewAsync(Company, DocumentTypes.SalesInvoice, "SI-1", new PreviewRequest(PreviewFormat.Html, Language: DocumentLanguages.En), Ct);

        Assert.Equal(EstonianDocumentTemplates.SalesInvoiceEn, preview.Template!.Code);
    }

    [Fact]
    public async Task D26_a_preview_of_an_unknown_document_or_a_failing_template_returns_typed_errors()
    {
        var kernel = NewKernel(null, V1Invoice(), Template("inv-loop", LoopForever));
        var rig = new WorkerRig(kernel);

        var unknown = await rig.Worker.PreviewAsync(Company, DocumentTypes.SalesInvoice, "SI-404", new PreviewRequest(PreviewFormat.Html), Ct);
        var failing = await rig.Worker.PreviewAsync(Company, DocumentTypes.SalesInvoice, "SI-1", new PreviewRequest(PreviewFormat.Html, TemplateCode: "inv-loop"), Ct);

        Assert.Equal(DocumentErrors.UnknownDocument, Assert.Single(unknown.Errors).Code);
        Assert.Null(unknown.Content);
        Assert.Equal(DocumentErrors.TemplateLimitExceeded, Assert.Single(failing.Errors).Code);
        Assert.Null(failing.Content);
    }

    // --- D27 --------------------------------------------------------------------------------------

    private static RecordDocumentRendering Recording(string number, Guid? id = null, char sha = 'a') => new(
        id ?? Id(),
        DocumentTypes.SalesInvoice,
        number,
        new TemplateRef(TemplateSource.System, "system.sales-invoice.en", 1, DocumentLanguages.En),
        DocumentContract.Version,
        FakePdfRenderer.Version,
        new string(sha, 64),
        1234,
        PostedAt,
        new string('b', 64));

    [Fact]
    public void D27_recording_a_rendering_of_an_unknown_document_is_refused() =>
        WithCompany().When(Recording("SI-404")).ThenRefused(DocumentErrors.UnknownDocument, "documentNo");

    [Fact]
    public void D27_recording_a_rendering_emits_the_rendered_event_and_the_attachment()
    {
        var command = Recording("SI-1");
        var expected = new DocumentRendered(
            DocumentTypes.SalesInvoice, "SI-1", command.CommandId, command.Template, DocumentContract.Version, FakePdfRenderer.Version,
            new string('a', 64), 1234, "application/pdf", "SI-1.pdf", PostedAt, 1, new string('b', 64), null);

        WithCompany().GivenExecuted(V1Invoice())
            .When(command)
            .ThenEventsIn(InvoiceDocument("SI-1"), expected)
            .ThenEventsIn(
                InvoiceAttachments("SI-1"),
                new AttachmentAdded(command.CommandId, InvoiceRecord("SI-1"), new string('a', 64), 1234, "SI-1.pdf", "application/pdf", AttachmentSource.Rendered, RetentionClasses.SourceDocument, TestContexts.Default.Actor.Id));
    }

    [Fact]
    public void D27_recording_twice_is_refused_as_already_rendered() =>
        WithCompany().GivenExecuted(V1Invoice(), Recording("SI-1"))
            .When(Recording("SI-1"))
            .ThenRefused(DocumentErrors.AlreadyRendered);

    [Fact]
    public void D27_recording_after_a_request_is_the_next_version_with_the_requests_reason()
    {
        var command = Recording("SI-1", sha: 'c');
        var expected = new DocumentRendered(
            DocumentTypes.SalesInvoice, "SI-1", command.CommandId, command.Template, DocumentContract.Version, FakePdfRenderer.Version,
            new string('c', 64), 1234, "application/pdf", "SI-1 (2).pdf", PostedAt, 2, new string('b', 64), "Copy");

        WithCompany().GivenExecuted(V1Invoice(), Recording("SI-1"), new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Copy"))
            .When(command)
            .ThenEventsIn(InvoiceDocument("SI-1"), expected)
            .ThenEventsIn(
                InvoiceAttachments("SI-1"),
                new AttachmentAdded(command.CommandId, InvoiceRecord("SI-1"), new string('c', 64), 1234, "SI-1 (2).pdf", "application/pdf", AttachmentSource.Rendered, RetentionClasses.SourceDocument, TestContexts.Default.Actor.Id));
    }

    [Fact]
    public void D27_a_version_with_content_already_attached_points_at_that_attachment_and_adds_none()
    {
        var first = Recording("SI-1");
        var again = Recording("SI-1");

        var result = WithCompany().GivenExecuted(V1Invoice(), first, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Copy"))
            .When(again);

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var rendered = Assert.IsType<DocumentRendered>(Assert.Single(result.Executed.Events, e => e.Event is DocumentRendered).Event);
        Assert.Equal((2, first.CommandId), (rendered.Version, rendered.AttachmentId));
        Assert.DoesNotContain(result.Executed.Events, e => e.Event is AttachmentAdded);
    }

    [Fact]
    public void D27_simulating_a_recording_equals_committing_it()
    {
        var result = WithCompany().GivenExecuted(V1Invoice(), Recording("SI-1"), new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Copy"))
            .When(Recording("SI-1", sha: 'c'));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.False(result.Simulated.Committed);
        Assert.Equal(Json(result.Executed.Events.Select(e => (e.Stream, e.Event))), Json(result.Simulated.Events.Select(e => (e.Stream, e.Event))));
    }

    [Fact]
    public void D27_a_failure_for_an_unknown_document_is_refused() =>
        WithCompany()
            .When(new RecordDocumentRenderFailure(Id(), DocumentTypes.SalesInvoice, "SI-404", null, DocumentErrors.TemplateSyntax, "broken"))
            .ThenRefused(DocumentErrors.UnknownDocument, "documentNo");

    [Fact]
    public void D27_the_derived_command_ids_are_stable_and_distinct()
    {
        var kernel = NewKernel(null, V1Invoice());
        var posted = LoggedEvent<SalesInvoicePosted>(kernel);

        Assert.Equal(DocumentRenderWorker.RenderingCommandId(posted), DocumentRenderWorker.RenderingCommandId(posted with { }));
        Assert.NotEqual(DocumentRenderWorker.RenderingCommandId(posted), DocumentRenderWorker.FailureCommandId(posted));
        Assert.NotEqual(Guid.Empty, DocumentRenderWorker.RenderingCommandId(posted));
        Assert.NotEqual(DocumentRenderWorker.RenderingCommandId(posted), DocumentRenderWorker.RenderingCommandId(posted with { Version = posted.Version + 1 }));
    }
}
