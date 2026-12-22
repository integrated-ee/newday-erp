using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Documents;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 14a (#907): an e-invoice is not sent without its PDF. A rendering that
/// failed is asked for again while the send waits, and when the time is up the document says that it was not sent, and why.
/// T is the first failure.
/// </summary>
public sealed class PdfRequiredTests
{
    private static readonly DateTimeOffset T = Start;

    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    /// <summary>24 hours, one pause and the minute to the next round.</summary>
    private static readonly TimeSpan LongestWait = Day + Minutes(16);

    private static TimeSpan Minutes(double minutes) => TimeSpan.FromMinutes(minutes);

    /// <summary>A renderer that refuses while <see cref="Broken"/>.</summary>
    private sealed class BreakableRenderer : IPdfRenderer
    {
        private readonly FakePdfRenderer _inner = new();

        public bool Broken { get; set; } = true;

        /// <summary>Nobody answers: the render subscriber records nothing and tries again.</summary>
        public bool Unreachable { get; set; }

        public int Tries { get; private set; }

        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default)
        {
            Tries++;
            if (Unreachable)
            {
                return Task.FromException<RenderedPdf>(new PdfRendererUnavailableException("The renderer cannot be reached."));
            }

            return Broken ? Task.FromException<RenderedPdf>(new InvalidOperationException("The renderer broke.")) : _inner.RenderAsync(html, cancellationToken);
        }
    }

    /// <summary>The server: the send rig, and the render subscriber with its own cursor, which gives up on what the renderer cannot make.</summary>
    private sealed class World
    {
        private int _cursor;

        public World(int invoices, bool autoSend = false)
        {
            var clock = new TestClock(T);
            var kernel = NewCompanyKernel(clock, SetUp(autoSend), Customer(Buyer1, "Acme", "10000001", country: Home));
            for (var i = 0; i < invoices; i++)
            {
                Given(kernel, Person, InvoiceTo(Buyer1));
            }

            Rig = new SendRig(kernel, clock, new SeamChannel(clock), new EInvoiceWorkerOptions(AttachPdf: true), pdf: Renderer);
        }

        public SendRig Rig { get; }

        public BreakableRenderer Renderer { get; } = new();

        public InMemoryKernel Kernel => Rig.Kernel;

        public int RenderRequests => Logged<DocumentRenderRequested>(Kernel).Count;

        public DocumentRenderState? Pdf(string number = "SI-1") =>
            Kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, number));

        /// <summary>The render subscriber handles everything it has not seen.</summary>
        public async Task RenderAsync()
        {
            for (; _cursor < Kernel.Log.Count; _cursor++)
            {
                var recorded = Kernel.Log[_cursor];
                try
                {
                    await Rig.Render.HandleAsync(recorded, Ct);
                }
                catch (PdfRendererUnavailableException)
                {
                    return; // delivered again later, before anything else
                }
                catch (InvalidOperationException e)
                {
                    await Rig.Render.GiveUpAsync(recorded, e, Ct);
                }
            }
        }

        /// <summary>A round every minute; the render subscriber catches up after each.</summary>
        public async Task<IReadOnlyList<EInvoiceOutcome>> RunUntilAsync(DateTimeOffset until, bool render = true)
        {
            var outcomes = new List<EInvoiceOutcome>();
            while (Rig.Clock.Now + Minutes(1) <= until)
            {
                Rig.Clock.Advance(Minutes(1));
                outcomes.AddRange(await Rig.RoundAsync());
                if (render)
                {
                    await RenderAsync();
                }
            }

            return outcomes;
        }
    }

    /// <summary>SI-1's PDF could not be made, a person asked to send it, and the subscriber got the request.</summary>
    private static async Task<(World World, RecordedEvent Request, string Reason)> WaitingForItsPdfAsync()
    {
        var world = new World(1);
        await world.RenderAsync();
        var failure = world.Pdf()?.LastFailure;
        Assert.NotNull(failure); // Test setup.
        RunOk(world.Kernel, Send());
        var request = Request(world.Kernel);

        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await world.Rig.DeliverAsync(request)).Kind);
        return (world, request, failure.Message);
    }

    /// <summary>The attempt ended as not sent, because of its PDF, and nobody was called.</summary>
    private static async Task AssertNotSentAsync(World world, string reason)
    {
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(world.Kernel));
        Assert.Equal(("SI-1", 1, EInvoiceErrors.PdfRequired), (failed.DocumentNo, failed.Attempt, failed.Code));
        Assert.Contains(reason, failed.Message, StringComparison.Ordinal);
        Assert.Contains("not sent", failed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("not known", failed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(world.Rig.Channel.Calls);
        Assert.Empty(await world.Rig.RowsAsync());
        var view = await ViewAsync(world.Kernel);
        Assert.Equal("failed", view.Status);
        Assert.Contains(reason, view.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ES29v_a_request_whose_pdf_could_not_be_made_waits_and_asks_for_the_pdf_again()
    {
        // [SCENARIO] ES29v
        var (world, request, reason) = await WaitingForItsPdfAsync();

        var row = Assert.Single(await world.Rig.RowsAsync());
        Assert.Equal((request.Stream, request.Version, T, T + Minutes(1), 1), (row.Stream, row.Version, row.FirstFailureAt, row.NextAt, row.Failures));
        Assert.Contains(reason, row.LastError, StringComparison.Ordinal);
        Assert.Equal("SI-1", Assert.Single(Logged<DocumentRenderRequested>(world.Kernel)).DocumentNo);
        Assert.NotNull(world.Pdf()!.PendingRequest);
        Assert.Empty(world.Rig.Channel.Calls);
        Assert.False(world.Rig.Pause.IsOn(world.Rig.Channel.Code));
        Assert.Equal(OutboundEInvoiceStatus.Requested, OutboundState(world.Kernel)!.Status);
    }

    [Fact]
    public async Task ES29v1_once_the_pdf_can_be_made_the_e_invoice_goes_out_once_with_it()
    {
        // [SCENARIO] ES29v1
        var (world, request, _) = await WaitingForItsPdfAsync();
        await world.RenderAsync();
        await world.RunUntilAsync(T + Minutes(10));
        world.Rig.Restart();
        await world.Rig.DeliverAsync(request);
        Assert.Equal(T, Assert.Single(await world.Rig.RowsAsync()).FirstFailureAt);
        Assert.Empty(world.Rig.Channel.Calls);

        world.Renderer.Broken = false;
        await world.RunUntilAsync(T + Minutes(60));

        var sent = Assert.Single(world.Rig.Channel.Sends);
        Assert.Equal(EInvoiceOutboundWorker.RecordCommandId(Tenant, request), sent.Message.MessageKey);
        var pdf = await world.Rig.Content.ReadAsync(Tenant, Company, world.Pdf()!.Rendered!.Sha256, Ct);
        Assert.Equal(pdf, sent.Message.Pdf?.ToArray());
        Assert.Equal("SI-1.pdf", sent.Message.PdfFileName);
        Assert.Equal(1, Assert.Single(Logged<EInvoiceSent>(world.Kernel)).Attempt);
        Assert.Single(world.Pdf()!.Versions);
        Assert.Empty(await world.Rig.RowsAsync());
    }

    [Fact]
    public async Task ES29v2_after_24_hours_the_document_says_it_was_not_sent_and_why()
    {
        // [SCENARIO] ES29v2: the tries come after 1, 2, 4, 8 and then every 15 minutes, about a hundred in a day.
        var (world, _, reason) = await WaitingForItsPdfAsync();
        await world.RenderAsync();
        await world.RunUntilAsync(T + Day - Minutes(1));
        Assert.Equal(OutboundEInvoiceStatus.Requested, OutboundState(world.Kernel)!.Status);
        Assert.InRange(world.Renderer.Tries, 90, 105);

        await world.RunUntilAsync(T + LongestWait);

        await AssertNotSentAsync(world, reason);
        Assert.Null(world.Pdf()!.PendingRequest); // the last try asks for nothing
        var tries = world.Renderer.Tries;
        await world.RunUntilAsync(T + LongestWait + Day);
        Assert.Equal(tries, world.Renderer.Tries);

        // A person sends it again once the renderer works.
        world.Renderer.Broken = false;
        Assert.Equal(EInvoiceErrors.ReasonRequired, Assert.Single(Run(world.Kernel, Send()).Errors).Code);
        RunOk(world.Kernel, Send(reason: "The PDF can be made again"));
        await world.Rig.DeliverAsync(Request(world.Kernel));
        await world.RenderAsync();
        await world.RunUntilAsync(world.Rig.Clock.Now + Minutes(20));
        Assert.Equal(2, Assert.Single(Logged<EInvoiceSent>(world.Kernel)).Attempt);
        Assert.NotNull(Assert.Single(world.Rig.Channel.Sends).Message.Pdf);
    }

    [Fact]
    public async Task ES29v3_a_pdf_that_is_asked_for_already_is_not_asked_for_again()
    {
        // [SCENARIO] ES29v3: the render subscriber stands still for two hours. A second request would be refused.
        var (world, _, reason) = await WaitingForItsPdfAsync();

        await world.RunUntilAsync(T + TimeSpan.FromHours(2), render: false);

        Assert.Equal(1, world.RenderRequests);
        var row = Assert.Single(await world.Rig.RowsAsync());
        Assert.Contains(reason, row.LastError, StringComparison.Ordinal);
        Assert.True(row.Failures >= 5, $"{row.Failures} tries in two hours.");

        world.Renderer.Broken = false;
        await world.RenderAsync();
        await world.RunUntilAsync(world.Rig.Clock.Now + Minutes(16));

        Assert.NotNull(Assert.Single(world.Rig.Channel.Sends).Message.Pdf);
        Assert.Equal(1, world.RenderRequests);
        Assert.Empty(await world.Rig.RowsAsync());
    }

    [Fact]
    public async Task ES29v4_a_pdf_that_never_comes_is_waited_for_a_day_not_for_thirty_tries()
    {
        // [SCENARIO] ES29v4: thirty tries would be over after about seven hours.
        var (world, _, reason) = await WaitingForItsPdfAsync();

        await world.RunUntilAsync(T + Day - Minutes(1), render: false);
        Assert.Empty(Logged<EInvoiceSendFailed>(world.Kernel));
        Assert.Single(await world.Rig.RowsAsync());

        await world.RunUntilAsync(T + LongestWait, render: false);

        await AssertNotSentAsync(world, reason);
    }

    [Fact]
    public async Task ES29v5_a_pdf_that_cannot_be_made_does_not_hold_up_the_other_documents()
    {
        // [SCENARIO] ES29v5: SI-2 has its PDF and waits for the channel, which answers again. SI-1 is due first.
        var world = new World(1);
        await world.RenderAsync();
        world.Renderer.Broken = false;
        Given(world.Kernel, Person, InvoiceTo(Buyer1));
        await world.RenderAsync();
        world.Renderer.Broken = true;
        RunOk(world.Kernel, Send("SI-1"));
        RunOk(world.Kernel, Send("SI-2"));
        await world.Rig.DeliverAsync(Request(world.Kernel, "SI-1"));
        world.Rig.Clock.Advance(TimeSpan.FromSeconds(1));
        world.Rig.Channel.GoDown();
        await world.Rig.DeliverAsync(Request(world.Kernel, "SI-2"));
        world.Rig.Channel.ComeUp();
        await world.RenderAsync();
        world.Rig.Clock.Now = T + Minutes(2);

        var round = await world.Rig.RoundAsync();

        Assert.Equal([("SI-1", EInvoiceOutcomeKind.Waiting), ("SI-2", EInvoiceOutcomeKind.Sent)], round.Select(o => (o.DocumentNo!, o.Kind)));
        Assert.Equal(Request(world.Kernel, "SI-1").Stream, Assert.Single(await world.Rig.RowsAsync()).Stream);
    }

    [Fact]
    public async Task ES29v6_a_document_that_has_a_pdf_is_sent_with_it_when_a_newer_one_failed()
    {
        // [SCENARIO] ES29v6
        var world = new World(1);
        world.Renderer.Broken = false;
        await world.RenderAsync();
        var first = world.Pdf()!.Rendered!.Sha256;
        world.Renderer.Broken = true;
        RunOk(world.Kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Corrected layout"));
        await world.RenderAsync();
        Assert.NotNull(world.Pdf()!.LastFailure); // Test setup.
        RunOk(world.Kernel, Send());

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await world.Rig.DeliverAsync(Request(world.Kernel))).Kind);

        Assert.Equal(await world.Rig.Content.ReadAsync(Tenant, Company, first, Ct), Assert.Single(world.Rig.Channel.Sends).Message.Pdf?.ToArray());
        Assert.Equal(1, world.RenderRequests);
    }

    [Fact]
    public async Task ES29v7_once_the_channel_was_called_nobody_claims_it_was_not_sent()
    {
        // [SCENARIO] ES29v7: the last failure is the channel's, and a call that fails may have got through.
        var (world, _, _) = await WaitingForItsPdfAsync();
        await world.RenderAsync();
        await world.RunUntilAsync(T + TimeSpan.FromHours(2));
        world.Renderer.Broken = false;
        world.Rig.Channel.GoDown("timeout after 120 s");

        await world.RunUntilAsync(T + LongestWait);

        Assert.NotEmpty(world.Rig.Channel.Sends);
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(world.Kernel));
        Assert.Equal(EInvoiceErrors.ChannelUnavailable, failed.Code);
        Assert.Contains("timeout after 120 s", failed.Message, StringComparison.Ordinal);
        Assert.Contains("not known", failed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("not sent", failed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await world.Rig.RowsAsync());
    }

    [Fact]
    public async Task ES29v8_an_automatic_send_waits_for_its_pdf_too()
    {
        // [SCENARIO] ES29v8
        var world = new World(1, autoSend: true);
        await world.RenderAsync();

        Assert.Equal(EInvoiceOutcomeKind.Requested, (await world.Rig.DeliverAsync(Posting(world.Kernel))).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await world.Rig.DeliverAsync(Request(world.Kernel))).Kind);

        Assert.Empty(world.Rig.Channel.Sends);
        Assert.Equal(1, world.RenderRequests);
    }

    /// <summary>SI-1 is requested while the renderer cannot be reached, and the log delivered it as often as it does without a row.</summary>
    private static async Task<(World World, RecordedEvent Request)> WithoutARendererAsync()
    {
        var world = new World(1);
        world.Renderer.Unreachable = true;
        await world.RenderAsync();
        Assert.Null(world.Pdf()?.LastFailure); // Test setup: nothing says that it failed.
        RunOk(world.Kernel, Send());
        var request = Request(world.Kernel);
        for (var delivery = 1; delivery < 30; delivery++)
        {
            await Assert.ThrowsAnyAsync<EInvoicePdfNotReadyException>(() => world.Rig.DeliverAsync(request));
        }

        Assert.Empty(await world.Rig.RowsAsync());
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await world.Rig.DeliverAsync(request)).Kind);
        return (world, request);
    }

    [Fact]
    public async Task ES29v9_a_renderer_that_cannot_be_reached_is_waited_for_like_a_rendering_that_failed()
    {
        // [SCENARIO] ES29v9: the posting's own rendering is still to come, so a request for another would make a second version.
        var (world, request) = await WithoutARendererAsync();
        var row = Assert.Single(await world.Rig.RowsAsync());
        Assert.Equal((request.Stream, request.Version, T, T + Minutes(1), 1), (row.Stream, row.Version, row.FirstFailureAt, row.NextAt, row.Failures));
        Assert.Contains("PDF", row.LastError, StringComparison.Ordinal);
        await world.RunUntilAsync(T + TimeSpan.FromHours(3));
        Assert.Equal(OutboundEInvoiceStatus.Requested, OutboundState(world.Kernel)!.Status);

        world.Renderer.Unreachable = false;
        world.Renderer.Broken = false;
        await world.RunUntilAsync(T + TimeSpan.FromHours(4));

        Assert.NotNull(Assert.Single(world.Rig.Channel.Sends).Message.Pdf);
        Assert.Single(world.Pdf()!.Versions);
        Assert.Equal(0, world.RenderRequests);
        Assert.Empty(await world.Rig.RowsAsync());
    }

    [Fact]
    public async Task ES29v10_a_renderer_that_never_answers_ends_as_not_sent_after_24_hours()
    {
        // [SCENARIO] ES29v10
        var (world, _) = await WithoutARendererAsync();
        await world.RunUntilAsync(T + Day - Minutes(1));
        Assert.Equal(OutboundEInvoiceStatus.Requested, OutboundState(world.Kernel)!.Status);

        await world.RunUntilAsync(T + LongestWait);

        await AssertNotSentAsync(world, "PDF");
        Assert.Equal(0, world.RenderRequests);
    }

    private enum Step
    {
        RendererBreaks,
        RendererWorks,
        ChannelDown,
        ChannelUp,
        Restart,
        Minutes,
        Hours,
    }

    [Fact]
    public void No_e_invoice_goes_out_without_its_pdf_and_every_request_ends()
    {
        // [INVARIANT] "No e-invoice without its PDF": three requests whose PDFs failed, then any history.
        Gen.Select(Gen.Enum<Step>(), Gen.Int[1, 40]).Array[1, 25].Sample(
            steps =>
            {
                var world = new World(3);
                RunAsync(world, steps).GetAwaiter().GetResult();

                Assert.All(world.Rig.Channel.Sends, s => Assert.NotNull(s.Message.Pdf));
                Assert.Empty(world.Rig.RowsAsync().GetAwaiter().GetResult());
                foreach (var number in new[] { "SI-1", "SI-2", "SI-3" })
                {
                    var failed = Logged<EInvoiceSendFailed>(world.Kernel).SingleOrDefault(f => f.DocumentNo == number);
                    var sent = Logged<EInvoiceSent>(world.Kernel).SingleOrDefault(s => s.DocumentNo == number);
                    Assert.True(sent is null != failed is null, $"{number} must end once: sent {sent is not null}, failed {failed is not null}.");
                    if (failed is not null)
                    {
                        // The document says what was missing in the end: its PDF, or else the channel.
                        Assert.Equal(world.Pdf(number)?.Rendered is null ? EInvoiceErrors.PdfRequired : EInvoiceErrors.ChannelUnavailable, failed.Code);
                    }
                }
            },
            iter: 40);

        static async Task RunAsync(World world, (Step Step, int Amount)[] steps)
        {
            await world.RenderAsync();
            foreach (var number in new[] { "SI-1", "SI-2", "SI-3" })
            {
                RunOk(world.Kernel, Send(number));
                await world.Rig.DeliverAsync(Request(world.Kernel, number));
            }

            foreach (var (step, amount) in steps)
            {
                switch (step)
                {
                    case Step.RendererBreaks: world.Renderer.Broken = true; break;
                    case Step.RendererWorks: world.Renderer.Broken = false; break;
                    case Step.ChannelDown: world.Rig.Channel.GoDown(); break;
                    case Step.ChannelUp: world.Rig.Channel.ComeUp(); break;
                    case Step.Restart: world.Rig.Restart(); break;
                    case Step.Minutes: await world.RunUntilAsync(world.Rig.Clock.Now + Minutes(amount)); break;
                    default: await world.RunUntilAsync(world.Rig.Clock.Now + Minutes(amount * 10)); break;
                }
            }

            await world.RunUntilAsync(world.Rig.Clock.Now > T + LongestWait ? world.Rig.Clock.Now : T + LongestWait);
        }
    }
}
