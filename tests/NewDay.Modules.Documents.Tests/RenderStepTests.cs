using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 22 Dec 2026 "Every worker's lease" (#906), WL11 for the render worker: it asks
/// whether its server still has the lease (<see cref="DocumentRenderWorker.BeforeStep"/>) once everything was read and before the PDF
/// is made, and not between the PDF, or the renderer's refusal, and its record. Written with the code.
/// </summary>
public sealed class RenderStepTests
{
    /// <summary>Passes the check when it is defined, and runs past the step limit when it is rendered.</summary>
    private const string LoopForever = "{% for i in (1..10000) %}{% for j in (1..10000) %}x{% endfor %}{% endfor %}";

    private static readonly string[] Done = ["read", "ask", "pdf", "documents.record-rendering"];

    private static readonly string[] Failed = ["read", "ask", "documents.record-render-failure"];

    private static DocumentRenderWorker WorkerOf(WorkerSteps steps) =>
        new(steps, steps, new Renderer(steps), new ContentStore(new MemoryBlobStore()), TemplateSelector.SystemTemplatesOf(AllModules()), Tenant) { BeforeStep = steps.AskAsync };

    /// <summary>SI-1 posted, with the company's own template when one is given.</summary>
    private static (InMemoryKernel Kernel, RecordedEvent Posted) Invoice(string? template = null)
    {
        var kernel = template is null ? NewKernel() : NewKernel(null, Template("inv-own", template, DocumentLanguages.Et));
        Given(kernel, template is null ? [V1Invoice()] : [new ActivateTemplateVersion(Id(), "inv-own", 1), V1Invoice()]);
        return (kernel, LoggedEvent<SalesInvoicePosted>(kernel));
    }

    [Theory]
    [InlineData(null, RenderOutcomeKind.Rendered)]
    [InlineData(LoopForever, RenderOutcomeKind.Failed)]
    public async Task WL11_it_asks_once_after_everything_was_read(string? template, RenderOutcomeKind outcome)
    {
        // [SCENARIO] WL11: also when there will be no PDF, because the template fails.
        var (kernel, posted) = Invoice(template);
        using var steps = new WorkerSteps(kernel);

        Assert.Equal(outcome, (await WorkerOf(steps).HandleAsync(posted, steps.Held)).Kind);

        Assert.Equal(template is null ? Done : Failed, steps.Log);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(LoopForever)]
    public async Task WL11_without_the_lease_no_pdf_is_made_and_nothing_is_recorded(string? template)
    {
        // [SCENARIO] WL11: also through the host's retries, which must not count the lost lease as a failed attempt: they have one here.
        var (kernel, posted) = Invoice(template);
        using var steps = new WorkerSteps(kernel, loseAt: 1);
        var worker = WorkerOf(steps);
        var log = kernel.Log.Count;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RenderRetries(maxAttempts: 1).HandleAsync(worker, posted, steps.Held));

        Assert.Equal(["read", "ask"], steps.Log);
        Assert.Equal(log, kernel.Log.Count);
        await worker.HandleAsync(posted, Ct);
        Assert.Equal(template is null ? Done : Failed, steps.Log.Skip(2));
    }

    [Fact]
    public async Task WL11_giving_up_asks_unless_it_records_what_the_renderer_answered()
    {
        // [SCENARIO] WL11: the renderer's refusal belongs to the call that was made. Any other failure does not.
        var (kernel, posted) = Invoice();
        using var steps = new WorkerSteps(kernel, loseAt: 1);
        var worker = WorkerOf(steps);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.GiveUpAsync(posted, new InvalidOperationException("the content store is full"), steps.Held));
        Assert.DoesNotContain(kernel.Log, e => e.Event is DocumentRenderFailed);

        var asked = steps.Log.Count(s => s == WorkerSteps.Ask);
        var refused = new PdfRendererUnavailableException("HTTP 400") { IsConnectionFailure = false, StatusCode = 400 };
        Assert.Equal(RenderOutcomeKind.Failed, (await worker.GiveUpAsync(posted, refused, Ct)).Kind);
        Assert.Equal(asked, steps.Log.Count(s => s == WorkerSteps.Ask));
        Assert.Single(kernel.Log, e => e.Event is DocumentRenderFailed);
    }

    private sealed class Renderer(WorkerSteps steps) : IPdfRenderer
    {
        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default)
        {
            steps.Note("pdf");
            return Task.FromResult(new RenderedPdf(FakePdfRenderer.PdfOf(html.Html), FakePdfRenderer.Version));
        }
    }
}
