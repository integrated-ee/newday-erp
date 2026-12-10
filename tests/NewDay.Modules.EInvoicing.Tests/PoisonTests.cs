using System.Text;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Review findings on #162 (implementer's tests): a poison message never stops the inbox or the outbox, auto-send never
/// back-fills postings of before it was turned on, and every change of a delivery status is recorded.
/// </summary>
public sealed class PoisonTests
{
    private const decimal Huge = 79228162514264337593543950335m;

    [Fact]
    public void Rules_refuse_amounts_out_of_range_instead_of_overflowing()
    {
        var huge = D1() with
        {
            Lines = [D1().Lines[0] with { NetAmount = Huge, NetPrice = Huge }, D1().Lines[1] with { NetAmount = Huge }],
            Totals = D1().Totals with { LineNetTotal = Huge, TaxInclusive = Huge, Payable = Huge },
        };

        var errors = EInvoiceRules.Check(huge);

        Assert.Contains(errors, e => e.Rule == EInvoiceRules.RangeRule && e.Field == "invoice.lines[0].netAmount");
        Assert.Contains(errors, e => e.Rule == EInvoiceRules.RangeRule && e.Field == "invoice.totals.payable");
        Assert.All(errors, e => Assert.Equal(EInvoiceErrors.BusinessRule, e.Code));
    }

    [Fact]
    public async Task An_inbound_file_with_an_overflowing_amount_needs_attention_and_the_inbox_goes_on()
    {
        var rig = EInvoicingRig.Create(SetUp());
        var poison = D1() with { Totals = D1().Totals with { TaxInclusive = Huge, Payable = Huge }, Lines = [D1().Lines[0] with { NetAmount = Huge }, D1().Lines[1]] };
        rig.Channel.Inbox.Add(new EInvoiceInboundMessage("m-poison", Bytes(poison, "poison"), null));
        rig.Channel.Inbox.Add(new EInvoiceInboundMessage("m-good", Bytes(D1("A-2002")), null));

        var outcomes = await rig.Inbound.PollAsync(Company, Ct);

        Assert.Equal(EInvoiceOutcomeKind.NeedsAttention, Assert.Single(outcomes, o => o.MessageId == "m-poison").Kind);
        Assert.Equal(EInvoiceOutcomeKind.Received, Assert.Single(outcomes, o => o.MessageId == "m-good").Kind);
        var received = Logged<EInvoiceReceived>(rig.Kernel).Single(r => r.MessageId == "m-poison");
        Assert.Contains(received.Problems, p => p.Rule == EInvoiceRules.RangeRule);
    }

    [Fact]
    public async Task A_message_that_breaks_its_format_is_recorded_unreadable_and_the_inbox_goes_on()
    {
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp());
        var channel = new FakeChannel();
        var providers = new EInvoiceProviderSet([new ThrowingFormat(), new TestJsonFormat()], [FakeChannel.Info]);
        var inbound = new EInvoiceInboundWorker(kernel, kernel, new Documents.ContentStore(new MemoryBlobStore()), providers, [channel], Tenant, clock);
        channel.Inbox.Add(new EInvoiceInboundMessage("m-boom", Encoding.UTF8.GetBytes(ThrowingFormat.Marker + "1}"), null));
        channel.Inbox.Add(new EInvoiceInboundMessage("m-good", Bytes(D1()), null));

        var outcomes = await inbound.PollAsync(Company, Ct);

        Assert.Equal(EInvoiceOutcomeKind.Unreadable, Assert.Single(outcomes, o => o.MessageId == "m-boom").Kind);
        Assert.Equal(EInvoiceOutcomeKind.Received, Assert.Single(outcomes, o => o.MessageId == "m-good").Kind);
        var boom = Logged<EInvoiceReceived>(kernel).Single(r => r.MessageId == "m-boom");
        Assert.Null(boom.Invoice);
        Assert.Equal(EInvoiceErrors.FieldInvalid, Assert.Single(boom.Problems).Code);
    }

    [Fact]
    public async Task An_outbound_request_that_keeps_failing_is_recorded_as_failed_after_the_last_attempt()
    {
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(), Si1(), Send());
        var channel = new FakeChannel();
        var providers = new EInvoiceProviderSet([new ThrowingFormat(TestJsonFormat.FormatCode)], [FakeChannel.Info]);
        var outbound = new EInvoiceOutboundWorker(kernel, kernel, new Documents.ContentStore(new MemoryBlobStore()), providers, [channel], Tenant, new EInvoiceWorkerOptions(AttachPdf: false));
        var retries = new EInvoiceRetries(maxAttempts: 3);
        var request = LoggedEvent<EInvoiceSendRequested>(kernel);

        await Assert.ThrowsAnyAsync<Exception>(() => retries.HandleAsync(outbound, request, Ct));
        await Assert.ThrowsAnyAsync<Exception>(() => retries.HandleAsync(outbound, request, Ct));
        var outcome = await retries.HandleAsync(outbound, request, Ct);

        Assert.Equal(EInvoiceOutcomeKind.Failed, outcome.Kind);
        Assert.Equal(EInvoiceErrors.ChannelRejected, Assert.Single(Logged<EInvoiceSendFailed>(kernel)).Code);
        Assert.Empty(channel.Sends);
        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, (await retries.HandleAsync(outbound, request, Ct)).Kind);
    }

    [Fact]
    public void Text_xml_cannot_carry_is_refused_before_the_request_is_made()
    {
        var kernel = NewKernel(
            null,
            new SetUpEInvoicing(Id(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, AutoSend: false),
            new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 100.00m, "Paper\u000Bwhite")]));

        var result = Run(kernel, Send());

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Rule == EArveFormat.XmlTextRule && e.Field == "invoice.lines[0].itemName");
        Assert.Empty(Logged<EInvoiceSendRequested>(kernel));
    }

    [Fact]
    public async Task Auto_send_never_back_fills_postings_of_before_it_was_turned_on()
    {
        // Decision (review of #162): only postings committed after the setup version that turned auto-send on.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, Si1());
        clock.Advance(TimeSpan.FromMinutes(1));
        Given(kernel, Person, SetUp(autoSend: true));
        clock.Advance(TimeSpan.FromMinutes(1));
        Given(kernel, Person, Si1() with { CommandId = Id() });
        var rig = new EInvoicingRig(kernel, clock);
        var postings = kernel.Log.Where(e => e.Event is SalesInvoicePosted).ToArray();

        Assert.Equal(EInvoiceOutcomeKind.Ignored, (await rig.Outbound.HandleAsync(postings[0], Ct)).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Requested, (await rig.Outbound.HandleAsync(postings[1], Ct)).Kind);
        Assert.Equal("SI-2", Assert.Single(Logged<EInvoiceSendRequested>(kernel)).DocumentNo);

        // Off, a posting, on again: the posting made while it was off is not sent either.
        clock.Advance(TimeSpan.FromMinutes(1));
        Given(kernel, Person, SetUp(autoSend: false));
        clock.Advance(TimeSpan.FromMinutes(1));
        Given(kernel, Person, Si1() with { CommandId = Id() });
        clock.Advance(TimeSpan.FromMinutes(1));
        Given(kernel, Person, SetUp(autoSend: true));
        var third = kernel.Log.Last(e => e.Event is SalesInvoicePosted);
        Assert.Equal(EInvoiceOutcomeKind.Ignored, (await rig.Outbound.HandleAsync(third, Ct)).Kind);
    }

    [Fact]
    public async Task Every_change_of_a_delivery_status_is_recorded()
    {
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(), Si1(), Send());
        var rig = new EInvoicingRig(kernel, clock, options: new EInvoiceWorkerOptions(AttachPdf: false, Time: clock));
        await rig.Outbound.HandleAsync(rig.Logged<EInvoiceSendRequested>(), Ct);

        foreach (var status in new[] { EInvoiceDeliveryState.Delivered, EInvoiceDeliveryState.ReceiverRejected, EInvoiceDeliveryState.Delivered })
        {
            rig.Channel.Statuses["msg-1"] = new EInvoiceDeliveryReport(status, status == EInvoiceDeliveryState.ReceiverRejected ? "Wrong buyer" : null);
            Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await rig.Outbound.RefreshStatusesAsync(Company, Ct)).Kind);
            Assert.Empty(await rig.Outbound.RefreshStatusesAsync(Company, Ct));
        }

        Assert.Equal(
            new[] { EInvoiceDeliveryState.Delivered, EInvoiceDeliveryState.ReceiverRejected, EInvoiceDeliveryState.Delivered },
            Logged<EInvoiceDeliveryStatusRecorded>(kernel).Select(e => e.Status));
        Assert.Equal(OutboundEInvoiceStatus.Delivered, OutboundState(kernel)!.Status);
    }

    [Fact]
    public async Task The_channel_is_not_asked_again_once_the_status_window_has_passed()
    {
        // Open question 29: 30 days after the last change (delivered or rejected) the channel is no longer asked.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(), Si1(), Send());
        var rig = new EInvoicingRig(kernel, clock, options: new EInvoiceWorkerOptions(AttachPdf: false, Time: clock));
        await rig.Outbound.HandleAsync(rig.Logged<EInvoiceSendRequested>(), Ct);
        rig.Channel.Statuses["msg-1"] = new EInvoiceDeliveryReport(EInvoiceDeliveryState.Delivered, null);
        Assert.Single(await rig.Outbound.RefreshStatusesAsync(Company, Ct));

        clock.Advance(TimeSpan.FromDays(31));
        rig.Channel.Statuses["msg-1"] = new EInvoiceDeliveryReport(EInvoiceDeliveryState.ReceiverRejected, "Too late");

        Assert.Empty(await rig.Outbound.RefreshStatusesAsync(Company, Ct));
        Assert.Single(Logged<EInvoiceDeliveryStatusRecorded>(kernel));
    }

    [Fact]
    public async Task Without_a_channel_connection_a_request_is_recorded_failed_not_left_pending()
    {
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(), Si1(), Send());
        var outbound = new EInvoiceOutboundWorker(kernel, kernel, new Documents.ContentStore(new MemoryBlobStore()), EInvoiceProviders.Of(AllModules()), [], Tenant, new EInvoiceWorkerOptions(AttachPdf: false));

        var outcome = await outbound.HandleAsync(LoggedEvent<EInvoiceSendRequested>(kernel), Ct);

        Assert.Equal(EInvoiceOutcomeKind.Failed, outcome.Kind);
        Assert.Equal(EInvoiceErrors.ChannelUnavailable, Assert.Single(Logged<EInvoiceSendFailed>(kernel)).Code);
        Assert.Equal(OutboundEInvoiceStatus.Failed, OutboundState(kernel)!.Status);
    }

    [Fact]
    public async Task A_request_waits_thirty_deliveries_for_its_pdf_then_is_recorded_failed()
    {
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(), Si1(), Send());
        var rig = new EInvoicingRig(kernel, clock);
        var retries = new EInvoiceRetries();
        var request = rig.Logged<EInvoiceSendRequested>();

        for (var i = 1; i < retries.PdfAttempts; i++)
        {
            await Assert.ThrowsAsync<EInvoicePdfNotReadyException>(() => retries.HandleAsync(rig.Outbound, request, Ct));
        }

        var outcome = await retries.HandleAsync(rig.Outbound, request, Ct);

        Assert.Equal((30, 5), (retries.PdfAttempts, retries.MaxAttempts));
        Assert.Equal(EInvoiceOutcomeKind.Failed, outcome.Kind);
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(kernel));
        Assert.Equal(EInvoiceErrors.ChannelRejected, failed.Code);
        Assert.Contains("PDF", failed.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Channel.Sends);
    }

    [Fact]
    public async Task A_transient_error_while_recording_is_retried_on_the_next_poll_not_made_unreadable()
    {
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp());
        var channel = new FakeChannel();
        var content = new Documents.ContentStore(new MemoryBlobStore());
        var inbound = new EInvoiceInboundWorker(new CrashingKernel(kernel, failures: 1), kernel, content, EInvoiceProviders.Of(AllModules()), [channel], Tenant, clock);
        channel.Inbox.Add(new EInvoiceInboundMessage("m-1", Bytes(D1()), null));
        channel.Inbox.Add(new EInvoiceInboundMessage("m-2", Bytes(D1("A-2002"), "m-2"), null));

        var first = await inbound.PollAsync(Company, Ct);

        Assert.Equal(EInvoiceOutcomeKind.Retry, Assert.Single(first, o => o.MessageId == "m-1").Kind);
        Assert.Equal(EInvoiceOutcomeKind.Received, Assert.Single(first, o => o.MessageId == "m-2").Kind);
        Assert.DoesNotContain(Logged<EInvoiceReceived>(kernel), r => r.MessageId == "m-1");

        clock.Advance(TimeSpan.FromMinutes(3));
        var second = await inbound.PollAsync(Company, Ct);

        Assert.Equal(EInvoiceOutcomeKind.Received, Assert.Single(second, o => o.MessageId == "m-1").Kind);
        Assert.Equal(Json(D1()), Json(Logged<EInvoiceReceived>(kernel).Single(r => r.MessageId == "m-1").Invoice));
    }

    /// <summary>A format that recognizes its marker and throws on every parse and serialize, as a buggy or attacked parser would.</summary>
    private sealed class ThrowingFormat(string code = "throwing") : IEInvoiceFormat
    {
        public const string Marker = "{\"boom\":";

        public string Code => code;

        public string MediaType => "application/json";

        public string FileExtension => ".json";

        public bool Recognizes(ReadOnlySpan<byte> content) => content.StartsWith(Encoding.UTF8.GetBytes(Marker));

        public IReadOnlyList<TypedError> Validate(EInvoice invoice) => [];

        public byte[] Serialize(EInvoice invoice, EInvoiceSerializeContext context) => throw new InvalidOperationException("The format cannot write this.");

        public EInvoiceParseResult Parse(ReadOnlyMemory<byte> content) => throw new OverflowException("Value was either too large or too small for a Decimal.");
    }
}
