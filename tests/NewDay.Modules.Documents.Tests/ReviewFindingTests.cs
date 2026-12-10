using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// The review of PR #260: templates cannot exhaust memory or time (B1), cannot reach out of the page (B2, the policy;
/// the Docker test D40c checks Gotenberg), a document that keeps failing never blocks the event log (B3), a request
/// arriving while the posting renders keeps its own render (minor 3), attachments are read per record (M1), and
/// amounts use the currency's precision (minor 10).
/// </summary>
public sealed class ReviewFindingTests
{
    // --- B1: resource exhaustion (D17) ------------------------------------------------------------

    [Theory]
    [InlineData("{% assign r = (1..50000000) %}{{ r.size }}")]
    [InlineData("{% for i in (1..2000000000) limit: 5 %}x{% endfor %}")]
    [InlineData("{% for i in (1..10001) %}x{% endfor %}")]
    [InlineData("{% for i in (1..document.lines.size) %}x{% endfor %}")]
    public void D17_ranges_must_be_small_literal_ranges(string body)
    {
        var errors = DocumentTemplateEngine.Check(DocumentTypes.SalesInvoice, new TemplateContent(body));

        Assert.Contains(errors, e => e.Code == DocumentErrors.TemplateLimitExceeded && e.Field == "body");
        var rendered = DocumentTemplateEngine.Render(new TemplateContent(body), V1Model(), Settings());
        Assert.Null(rendered.Html);
        Assert.Equal(DocumentErrors.TemplateLimitExceeded, Assert.Single(rendered.Errors).Code);
    }

    [Fact]
    public void D17_a_small_literal_range_is_fine() =>
        Assert.Empty(DocumentTemplateEngine.Check(DocumentTypes.SalesInvoice, new TemplateContent("{% for i in (1..10000) %}{{ i }}{% endfor %}")));

    [Theory]
    [InlineData("{% assign s = 'x' %}{% for i in (1..40) %}{% assign s = s | append: s %}{% endfor %}{{ s }}", "append")]
    [InlineData("{% assign s = 'x' | prepend: 'y' %}", "prepend")]
    [InlineData("{{ document.number | replace: 'S', 'SSSSSSSS' }}", "replace")]
    [InlineData("{{ document.lines | map: 'description' | join: ', ' }}", "join")]
    [InlineData("{{ document.customer.name | raw }}", "raw")]
    public void D17_filters_that_grow_text_or_skip_encoding_are_refused(string body, string filter)
    {
        var errors = DocumentTemplateEngine.Check(DocumentTypes.SalesInvoice, new TemplateContent(body));

        Assert.Contains(errors, e => e.Code == DocumentErrors.TemplateFilterNotAllowed && e.Rule == filter && e.Field == "body");
        Assert.Null(DocumentTemplateEngine.Render(new TemplateContent(body), V1Model(), Settings()).Html);
    }

    [Fact]
    public void D17_the_raw_tag_is_refused() =>
        Assert.Contains(
            DocumentTemplateEngine.Check(DocumentTypes.SalesInvoice, new TemplateContent("{% raw %}{{ x }}{% endraw %}")),
            e => e.Code == DocumentErrors.TemplateSyntax && e.Rule == "no-raw");

    [Theory]
    [InlineData("{% capture s %}0123456789{% endcapture %}{% for i in (1..40) %}{% capture s %}{{ s }}{{ s }}{% endcapture %}{% endfor %}{{ s.size }}")]
    [InlineData("{% capture s %}{% for j in (1..10) %}{% for i in (1..10000) %}xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx{% endfor %}{% endfor %}{% endcapture %}")]
    public void D17_capture_is_refused(string body)
    {
        // Second review, major 3: captured text builds up in memory before anything counts it.
        Assert.Contains(
            DocumentTemplateEngine.Check(DocumentTypes.SalesInvoice, new TemplateContent(body)),
            e => e.Code == DocumentErrors.TemplateSyntax && e.Rule == "no-capture");
        Assert.Null(DocumentTemplateEngine.Render(new TemplateContent(body), V1Model(), Settings()).Html);
    }

    /// <summary>
    /// Upper bound on how long a stopped render may take (#568). The engine's own clock stop and the wait-gives-up
    /// fallback share the error code <c>template.limit-exceeded</c>, so the tests tell them apart by the message ("longer
    /// than 0.2 s" names the limit the clock used). Time only guards against the original regression, a render that ran
    /// for half a minute, so the bound is generous enough that a loaded machine never decides the result.
    /// </summary>
    private static readonly TimeSpan GenerousBound = TimeSpan.FromSeconds(30);

    [Fact]
    public void D17_comparisons_in_loops_check_the_clock_and_stop_within_the_time_limit()
    {
        // Second review, blocker 2: `contains` over a range printed nothing and ran for half a minute. With a 200 ms limit
        // (the product's is 5 s, which only waits longer) the clock in the comparisons stops it; the message names that limit.
        var body = "{% assign r = (1..10000) %}{% for i in (1..10000) %}{% for j in (1..10000) %}{% if r contains 9999 %}{% endif %}{% endfor %}{% endfor %}";
        var limit = TimeSpan.FromMilliseconds(200);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var rendered = DocumentTemplateEngine.Render(new TemplateContent(body), V1Model(), Settings(), limit);

        Assert.True(clock.Elapsed < GenerousBound, $"It took {clock.Elapsed}: nothing inside the render stopped it.");
        var error = Assert.Single(rendered.Errors);
        Assert.Equal(DocumentErrors.TemplateLimitExceeded, error.Code);
        Assert.Contains("longer than 0.2 s", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void D17_a_render_stops_at_its_time_limit()
    {
        // Steps well under the limit that each take a while and allocate little: searching a 10,000-number range 30,000
        // times takes about a second here. With a 200 ms limit (the product's is 5 s) the clock stops it.
        var body = "{% assign r = (1..10000) %}{% for i in (1..300) %}{% for j in (1..100) %}{% if r contains 99999 %}{% endif %}{% endfor %}{% endfor %}";
        Assert.Empty(DocumentTemplateEngine.Check(DocumentTypes.SalesInvoice, new TemplateContent(body)));
        Assert.Equal(TimeSpan.FromSeconds(5), DocumentTemplateEngine.MaxRenderTime);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var rendered = DocumentTemplateEngine.Render(new TemplateContent(body), V1Model(), Settings(), TimeSpan.FromMilliseconds(200));

        var error = Assert.Single(rendered.Errors);
        Assert.Equal(DocumentErrors.TemplateLimitExceeded, error.Code);
        Assert.Contains("longer than 0.2 s", error.Message, StringComparison.Ordinal);
        Assert.True(clock.Elapsed < GenerousBound, $"It took {clock.Elapsed}: nothing inside the render stopped it.");
    }

    [Theory]
    [InlineData("body")]
    [InlineData("css")]
    [InlineData("header")]
    [InlineData("footer")]
    public void D17_a_part_larger_than_allowed_is_too_large(string part)
    {
        var size = part is "body" or "css" ? DocumentTemplateEngine.MaxBodyLength + 1 : DocumentTemplateEngine.MaxHeaderLength + 1;
        var big = new string('a', size);
        var content = part switch
        {
            "body" => new TemplateContent(big),
            "css" => new TemplateContent("x", Css: big),
            "header" => new TemplateContent("x", Header: big),
            _ => new TemplateContent("x", Footer: big),
        };

        Assert.Contains(DocumentTemplateEngine.Check(DocumentTypes.SalesInvoice, content), e => e.Code == DocumentErrors.TemplateTooLarge && e.Field == part);
        Assert.Equal(DocumentErrors.TemplateTooLarge, Assert.Single(DocumentTemplateEngine.Render(content, V1Model(), Settings()).Errors).Code);
    }

    [Fact]
    public void D17_a_long_literal_compared_in_a_loop_is_too_large_before_it_can_run() =>
        Assert.Contains(
            DocumentTemplateEngine.Check(
                DocumentTypes.SalesInvoice,
                new TemplateContent("{% for i in (1..10000) %}{% if '" + new string('a', 5_000_000) + "' contains 'b' %}{% endif %}{% endfor %}")),
            e => e.Code == DocumentErrors.TemplateTooLarge);

    [Fact]
    public void D17_a_company_template_larger_than_allowed_cannot_be_defined() =>
        WithCompany().When(Template("inv-big", new string('a', DocumentTemplateEngine.MaxBodyLength + 1))).ThenRefused(DocumentErrors.TemplateTooLarge, "body");

    [Fact]
    public void D17_the_shipped_templates_render_60_lines_well_within_the_step_limit()
    {
        var model = V1Model() with
        {
            Lines = [.. Enumerable.Range(1, 60).Select(i => V1Model().Lines[0] with { LineNo = i, Description = "Rida " + i })],
        };

        foreach (var template in TemplateSelector.SystemTemplatesOf(AllModules()).Where(t => t.DocumentType == DocumentTypes.SalesInvoice))
        {
            RenderOk(template.Content, model, new RenderSettings(template.Language, RenderTime));
        }
    }

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    public static TheoryData<string, string> DeepTemplates => new()
    {
        { "1,000 nested ifs", Repeat("{% if true %}", 1000) + Repeat("{% endif %}", 1000) },
        { "5,000 nested ifs", Repeat("{% if true %}", 5000) + Repeat("{% endif %}", 5000) },
        { "3,000 nested loops", Repeat("{% for i in (1..1) %}", 3000) + Repeat("{% endfor %}", 3000) },
        { "10,000 ors", "{% if true" + Repeat(" or true", 10000) + " %}x{% endif %}" },
        { "10,000 ands", "{% if true" + Repeat(" and true", 10000) + " %}x{% endif %}" },
    };

    [Theory]
    [MemberData(nameof(DeepTemplates))]
    public async Task D17_deep_nesting_is_a_typed_error_never_a_crash(string name, string body)
    {
        // Second review, blocker 1: in a child process, so a regression to a stack overflow cannot end the test host.
        var (exitCode, output) = await ChildProcessProbe.RunAsync(body);

        Assert.True(exitCode == 0, $"{name}: the child process ended with {exitCode}: {output}");
        Assert.Contains("check=template.limit-exceeded", output, StringComparison.Ordinal);
        Assert.Contains("render=template.limit-exceeded", output, StringComparison.Ordinal);
    }

    [Fact]
    public void D17_nested_small_loops_beyond_the_step_limit_fail_at_render_time_with_a_typed_error()
    {
        var body = "{% for i in (1..10000) %}{% for j in (1..10000) %}x{% endfor %}{% endfor %}";
        Assert.Empty(DocumentTemplateEngine.Check(DocumentTypes.SalesInvoice, new TemplateContent(body)));

        var rendered = DocumentTemplateEngine.Render(new TemplateContent(body), V1Model(), Settings());

        Assert.Equal(DocumentErrors.TemplateLimitExceeded, Assert.Single(rendered.Errors).Code);
    }

    [Fact]
    public void D17_a_company_template_with_an_unbounded_range_cannot_be_defined() =>
        WithCompany().When(Template("inv-big", "{% assign r = (1..50000000) %}")).ThenRefused(DocumentErrors.TemplateLimitExceeded, "body");

    // --- B2: the page's policy -----------------------------------------------------------------------

    [Fact]
    public void Every_page_starts_with_a_policy_that_forbids_scripts_and_network()
    {
        var html = RenderOk(new TemplateContent("<p>{{ document.number }}</p>", "<b>h</b>", "<b>f</b>"), V1Model(), Settings());

        foreach (var page in new[] { html.Html, html.HeaderHtml!, html.FooterHtml! })
        {
            Assert.StartsWith(
                "<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src file: data:; img-src data:; base-uri 'none'\">",
                page,
                StringComparison.Ordinal);
        }
    }

    // --- B3: poison events -----------------------------------------------------------------------------

    /// <summary>A renderer that refuses every document (an HTTP 400 from Gotenberg), or one that cannot be reached.</summary>
    private sealed class FailingRenderer(bool connection) : IPdfRenderer
    {
        public int Calls { get; private set; }

        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new PdfRendererUnavailableException("refused") { IsConnectionFailure = connection, StatusCode = connection ? null : 400 };
        }
    }

    private static DocumentRenderWorker WorkerWith(InMemoryKernel kernel, IPdfRenderer pdf) =>
        new(kernel, kernel, pdf, new ContentStore(new MemoryBlobStore()), TemplateSelector.SystemTemplatesOf(AllModules()), Tenant);

    [Fact]
    public async Task B3_a_renderer_that_always_refuses_is_retried_then_recorded_as_the_documents_failure_and_the_next_event_is_handled()
    {
        var kernel = NewKernel(null, V1Invoice(), V1Invoice());
        var renderer = new FailingRenderer(connection: false);
        var worker = WorkerWith(kernel, renderer);
        var retries = new RenderRetries(maxAttempts: 5);
        var postings = kernel.Log.Where(e => e.Event is SalesInvoicePosted).ToArray();

        // An error answer of the renderer is tried twice (so a stuck event holds every tenant about a minute at most):
        // attempt 1 throws and the subscriber delivers the event again; attempt 2 records the failure.
        await Assert.ThrowsAsync<PdfRendererUnavailableException>(() => retries.HandleAsync(worker, postings[0], Ct));
        var outcome = await retries.HandleAsync(worker, postings[0], Ct);

        Assert.Equal(RenderOutcomeKind.Failed, outcome.Kind);
        Assert.Equal(DocumentErrors.RendererRejected, outcome.Failure!.Code);
        var state = kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!;
        Assert.Equal(DocumentErrors.RendererRejected, state.LastFailure!.Code);
        Assert.Empty(state.Versions);
        Assert.Equal(2, renderer.Calls);

        // The subscriber moves on: the next document gets its own attempts.
        await Assert.ThrowsAsync<PdfRendererUnavailableException>(() => retries.HandleAsync(worker, postings[1], Ct));
        Assert.Equal(3, renderer.Calls);
    }

    /// <summary>A renderer whose calls fail with a given exception.</summary>
    private sealed class ThrowingRenderer(Exception failure) : IPdfRenderer
    {
        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default) => throw failure;
    }

    public static TheoryData<string> TransientFailures => ["io", "timeout", "socket", "custom"];

    [Theory]
    [MemberData(nameof(TransientFailures))]
    public async Task B3_transient_failures_are_retried_without_giving_up(string kind)
    {
        // Second review, minor 4: the database or the network briefly gone is not the document's fault.
        Exception failure = kind switch
        {
            "io" => new IOException("connection reset"),
            "timeout" => new TimeoutException("the database did not answer"),
            "socket" => new System.Net.Sockets.SocketException(10061),
            _ => new InvalidOperationException("conflict"),
        };
        var kernel = NewKernel(null, V1Invoice());
        var worker = WorkerWith(kernel, new ThrowingRenderer(failure));
        var retries = new RenderRetries(maxAttempts: 2, isTransient: e => e is InvalidOperationException { Message: "conflict" });
        var posting = LoggedEvent<SalesInvoicePosted>(kernel);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            await Assert.ThrowsAsync(failure.GetType(), () => retries.HandleAsync(worker, posting, Ct));
        }

        Assert.DoesNotContain(kernel.Log, e => e.Event is DocumentRenderFailed);
    }

    [Fact]
    public async Task B3_an_unexpected_failure_is_retried_up_to_the_maximum_then_recorded()
    {
        var kernel = NewKernel(null, V1Invoice());
        var worker = WorkerWith(kernel, new ThrowingRenderer(new InvalidOperationException("bug")));
        var retries = new RenderRetries(maxAttempts: 3);
        var posting = LoggedEvent<SalesInvoicePosted>(kernel);

        await Assert.ThrowsAsync<InvalidOperationException>(() => retries.HandleAsync(worker, posting, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => retries.HandleAsync(worker, posting, Ct));
        var outcome = await retries.HandleAsync(worker, posting, Ct);

        Assert.Equal(DocumentErrors.RenderError, outcome.Failure!.Code);
    }

    [Fact]
    public async Task B3_a_renderer_that_cannot_be_reached_is_retried_without_giving_up()
    {
        var kernel = NewKernel(null, V1Invoice());
        var worker = WorkerWith(kernel, new FailingRenderer(connection: true));
        var retries = new RenderRetries(maxAttempts: 2);
        var posting = LoggedEvent<SalesInvoicePosted>(kernel);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            await Assert.ThrowsAsync<PdfRendererUnavailableException>(() => retries.HandleAsync(worker, posting, Ct));
        }

        Assert.DoesNotContain(kernel.Log, e => e.Event is DocumentRenderFailed);
    }

    [Fact]
    public async Task B3_after_giving_up_a_render_request_renders_again()
    {
        var kernel = NewKernel(null, V1Invoice());
        var retries = new RenderRetries(maxAttempts: 1);
        await retries.HandleAsync(WorkerWith(kernel, new FailingRenderer(connection: false)), LoggedEvent<SalesInvoicePosted>(kernel), Ct);
        var rig = new WorkerRig(kernel);
        var delivered = kernel.Log.Count;

        Given(kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1"));
        await rig.DeliverFromAsync(delivered);

        var state = kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!;
        Assert.Equal(1, Assert.Single(state.Versions).Version);
        Assert.Null(state.LastFailure);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(30, 60)]
    public void B3_the_backoff_doubles_up_to_a_minute(int failures, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), RenderRetries.Backoff(TimeSpan.FromSeconds(1), failures));

    // --- minor 3: a request arriving while the posting renders ---------------------------------------

    /// <summary>A renderer that, during its first render, lets a person request a new version (the race of minor 3).</summary>
    private sealed class RequestingRenderer(InMemoryKernel kernel) : IPdfRenderer
    {
        private readonly FakePdfRenderer _inner = new();
        private bool _requested;

        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default)
        {
            if (!_requested)
            {
                _requested = true;
                Given(kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1"));
            }

            return _inner.RenderAsync(html, cancellationToken);
        }
    }

    [Fact]
    public async Task A_request_made_while_the_posting_renders_stays_pending_and_gets_its_own_version()
    {
        var kernel = NewKernel(null, V1Invoice());
        var worker = WorkerWith(kernel, new RequestingRenderer(kernel));
        var posting = LoggedEvent<SalesInvoicePosted>(kernel);

        var first = await worker.HandleAsync(posting, Ct);

        Assert.Equal(RenderOutcomeKind.Rendered, first.Kind);
        var state = kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!;
        Assert.Equal(1, Assert.Single(state.Versions).Version);
        Assert.NotNull(state.PendingRequest);

        var second = await worker.HandleAsync(LoggedEvent<DocumentRenderRequested>(kernel), Ct);

        Assert.Equal(RenderOutcomeKind.Rendered, second.Kind);
        state = kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!;
        Assert.Equal([1, 2], state.Versions.Select(v => v.Version).ToArray());
        Assert.Null(state.PendingRequest);
    }

    [Fact]
    public void A_postings_rendering_can_only_be_version_1()
    {
        var recording = new RecordDocumentRendering(
            Id(), DocumentTypes.SalesInvoice, "SI-1", new TemplateRef(TemplateSource.System, "system.sales-invoice.en", 1, DocumentLanguages.En),
            DocumentContract.Version, FakePdfRenderer.Version, new string('a', 64), 10, RenderTime, new string('b', 64));

        WithCompany().GivenExecuted(V1Invoice(), recording, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Copy"))
            .When(recording with { CommandId = Id(), Sha256 = new string('c', 64), FromPosting = true })
            .ThenRefused(DocumentErrors.AlreadyRendered);
    }

    // --- minor 4: derived command ids --------------------------------------------------------------

    [Fact]
    public void Derived_command_ids_differ_for_the_same_number_and_version_in_another_company()
    {
        var other = new CompanyId(new Guid("0d000000-0000-4000-8000-0000000000e2"));
        RecordedEvent Posted(CompanyId company) => new(SalesStreams.Invoice(company, "SI-1"), 1, 1, Id(), "sales.invoice-posted", new DocumentRenderRequested("x", "SI-1", null), RenderTime);

        Assert.NotEqual(DocumentRenderWorker.RenderingCommandId(Posted(Company)), DocumentRenderWorker.RenderingCommandId(Posted(other)));
        Assert.NotEqual(DocumentRenderWorker.FailureCommandId(Posted(Company)), DocumentRenderWorker.FailureCommandId(Posted(other)));
    }

    // --- M1: attachments are read per record --------------------------------------------------------

    private static ReadScope Scope(InMemoryKernel kernel, CompanyId? company = null) =>
        new(TestContexts.Default.Tenant, company ?? Company, kernel, kernel, kernel.Explainer());

    private static async Task<AttachmentRow[]> AttachmentsAsync(InMemoryKernel kernel, CompanyId? company, params (string Name, string Value)[] filters)
    {
        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == DocumentReadNames.AttachmentsQuery);
        var page = await query.Read(Scope(kernel, company), new QueryRequest(filters.ToDictionary(f => f.Name, f => f.Value), null, 100), Ct);
        return [.. page.Rows.Cast<AttachmentRow>()];
    }

    [Fact]
    public async Task M1_the_query_reads_one_records_attachments_and_never_another_companys()
    {
        var kernel = NewKernel(null, V1Invoice(), V1Invoice());
        Given(
            kernel,
            new AddAttachment(Id(), InvoiceRecord("SI-1"), new string('a', 64), 10, "a.pdf", "application/pdf"),
            new AddAttachment(Id(), InvoiceRecord("SI-2"), new string('b', 64), 10, "b.pdf", "application/pdf"));

        Assert.Equal(["a.pdf"], (await AttachmentsAsync(kernel, null, ("record", InvoiceRecord("SI-1")))).Select(r => r.FileName).ToArray());
        Assert.Equal(["a.pdf", "b.pdf"], (await AttachmentsAsync(kernel, null)).Select(r => r.FileName).Order(StringComparer.Ordinal).ToArray());
        var other = new CompanyId(new Guid("0d000000-0000-4000-8000-0000000000e2"));
        Assert.Empty(await AttachmentsAsync(kernel, other, ("record", InvoiceRecord("SI-1"))));
        Assert.Empty(await AttachmentsAsync(kernel, other));
    }

    [Fact]
    public async Task M1_a_records_attachments_page_in_the_order_added_and_a_removed_one_leaves_the_list()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero));
        var kernel = NewKernel(clock, V1Invoice());
        var adds = Enumerable.Range(1, 3).Select(i => new AddAttachment(Id(), InvoiceRecord("SI-1"), new string((char)('a' + i), 64), 10, $"{i}.pdf", "application/pdf")).ToArray();
        foreach (var add in adds)
        {
            clock.Now = clock.Now.AddMinutes(1);
            Given(kernel, add);
        }

        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == DocumentReadNames.AttachmentsQuery);
        var filter = new Dictionary<string, string> { ["record"] = InvoiceRecord("SI-1") };
        var first = await query.Read(Scope(kernel), new QueryRequest(filter, null, 2), Ct);
        var second = await query.Read(Scope(kernel), new QueryRequest(filter, first.Next, 2), Ct);

        Assert.Equal(["1.pdf", "2.pdf"], first.Rows.Cast<AttachmentRow>().Select(r => r.FileName).ToArray());
        Assert.NotNull(first.Next);
        Assert.Equal(["3.pdf"], second.Rows.Cast<AttachmentRow>().Select(r => r.FileName).ToArray());
        Assert.Null(second.Next);
        await Assert.ThrowsAsync<FormatException>(() => query.Read(Scope(kernel), new QueryRequest(filter, "elsewhere", 2), Ct));

        Given(kernel, new RemoveAttachment(Id(), InvoiceRecord("SI-1"), adds[1].CommandId));
        Assert.Equal(["1.pdf", "3.pdf"], (await AttachmentsAsync(kernel, null, ("record", InvoiceRecord("SI-1")))).Select(r => r.FileName).ToArray());
    }

    // --- minor 10: the currency's precision ----------------------------------------------------------

    [Fact]
    public void Money_prints_the_document_currencys_precision_and_base_amounts_their_own()
    {
        var model = V1Model() with { Currency = "JPY", CurrencyDecimals = 0, Totals = V1Model().Totals with { Total = 1234.5m, TaxBaseCurrency = 84.5m } };

        var html = RenderOk(new TemplateContent("[{{ document.totals.total | money }}][{{ document.totals.tax_base_currency | money: document.base_currency_decimals }}]"), model, Settings());

        Assert.Contains("[1,235][84.50]", html.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_worker_renders_a_zero_decimal_currency_without_decimals()
    {
        var kernel = NewKernel(
            null,
            new NewDay.Modules.Finance.CreateCurrency(Id(), "JPY", "Yen", 0),
            new NewDay.Modules.Finance.SetExchangeRate(Id(), "JPY", new DateOnly(2026, 1, 1), 0.006m),
            new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 1000m)], Currency: "JPY"));
        var rig = new WorkerRig(kernel);

        await rig.DeliverAllAsync();

        var text = Text(Assert.Single(rig.Pdf.Calls).Html);
        Assert.Contains("Kokku (JPY) 1 240", text, StringComparison.Ordinal);
        Assert.DoesNotContain("1 240,00", text, StringComparison.Ordinal);
    }
}

/// <summary>Runs alone: it measures the whole process's allocations, which other tests running at the same time would inflate.</summary>
[CollectionDefinition(nameof(AllocationMeasurement), DisableParallelization = true)]
public sealed class AllocationMeasurement
{
}

/// <summary>Third review of PR #260: a render stops at its allocation budget (<see cref="DocumentTemplateEngine.MaxRenderAllocation"/>).</summary>
[Collection(nameof(AllocationMeasurement))]
public sealed class RenderAllocationTests
{
    [Fact]
    public void D17_a_render_stops_at_its_allocation_budget()
    {
        // Third review: sorting a long list in a loop prints nothing and allocated 2.7 GB before the clock stopped it.
        var body = "{% assign r = (1..10000) %}{% for i in (1..10000) %}{% assign s = r | sort | reverse | sort %}{% endfor %}";
        Assert.Empty(DocumentTemplateEngine.Check(DocumentTypes.SalesInvoice, new TemplateContent(body)));
        long allocated = 0;
        TemplateRenderResult? rendered = null;
        var thread = new Thread(() =>
        {
            // Engine work runs on its own thread; measure the whole process's allocations around the call.
            // A long clock so only the allocation budget can stop it: on a busy runner the 5 s wall clock can win (#278).
            var before = GC.GetTotalAllocatedBytes(precise: true);
            rendered = DocumentTemplateEngine.Render(new TemplateContent(body), V1Model(), Settings(), TimeSpan.FromMinutes(2));
            allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        });
        thread.Start();
        thread.Join();

        var error = Assert.Single(rendered!.Errors);
        Assert.Equal(DocumentErrors.TemplateLimitExceeded, error.Code);
        Assert.Contains("allocates more than 256 MB", error.Message, StringComparison.Ordinal);
        Assert.True(allocated < 512L * 1024 * 1024, $"The render allocated {allocated / (1024 * 1024)} MB.");
    }

}
