using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Documents;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>Spec §4 and §5 through the outbound worker (N23–N28, N31, N33–N35), with the fake channel and the fake PDF renderer.</summary>
public sealed class OutboundWorkerTests
{
    /// <summary>Set up (no auto-send), SI-1 posted and rendered, and sent: the request is the last logged event.</summary>
    private static async Task<(EInvoicingRig Rig, RecordedEvent Request)> RequestedAsync(bool render = true, Func<IKernel, IKernel>? outboundKernel = null, bool onTheTestsClock = false)
    {
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(), Si1());
        var rig = new EInvoicingRig(kernel, clock, outboundKernel?.Invoke(kernel), onTheTestsClock ? new EInvoiceWorkerOptions(Time: clock) : null);
        if (render)
        {
            await rig.RenderFromAsync();
        }

        RunOk(kernel, Send());
        return (rig, rig.Logged<EInvoiceSendRequested>());
    }

    [Fact]
    public async Task PV102_the_outbound_e_invoice_worker_vouches_for_the_event_it_acts_on()
    {
        // [SCENARIO] PV102 (#368 re-review M-B): a trusted in-process worker vouches for its sources, so they reach the
        // policy variable `sources` (and lower a consequence class only through this flag); the scheduler does not.
        var (rig, request) = await RequestedAsync();

        await rig.Outbound.HandleAsync(request, Ct);

        var sent = rig.Logged<EInvoiceSent>();
        var audit = Assert.Single(rig.Kernel.Audit, a => a.CommandId == sent.CommandId);
        Assert.True(audit.Provenance.Vouched, "The outbound worker vouches for the send request it acts on.");
    }

    [Fact]
    public async Task N23_the_worker_serializes_stores_attaches_the_pdf_sends_and_records()
    {
        // [SCENARIO] N23
        var (rig, request) = await RequestedAsync();
        var rendered = rig.Kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!.Rendered!;
        var pdf = await rig.Content.ReadAsync(Tenant, Company, rendered.Sha256, Ct);

        var outcome = await rig.Outbound.HandleAsync(request, Ct);

        Assert.Equal((EInvoiceOutcomeKind.Sent, Si, "SI-1"), (outcome.Kind, outcome.DocumentType, outcome.DocumentNo));
        var fileId = EInvoiceOutboundWorker.FileId(Tenant, request);
        Assert.InRange(fileId.Length, 1, 20);
        var expectedBytes = new TestJsonFormat().Serialize(Si1Model(), new EInvoiceSerializeContext(fileId, DateOnly.FromDateTime(request.CommittedAt.UtcDateTime)));

        var message = Assert.Single(rig.Channel.Sends);
        Assert.Equal(EInvoiceOutboundWorker.RecordCommandId(Tenant, request), message.MessageKey);
        Assert.Equal(fileId, message.FileId);
        Assert.Equal(("SI-1", EInvoiceKind.Invoice, TestJsonFormat.FormatCode, "SI-1.json"), (message.DocumentNo, message.Kind, message.Format, message.FileName));
        Assert.Equal(expectedBytes, message.Content.ToArray());
        Assert.Equal(pdf, message.Pdf?.ToArray());
        Assert.Equal("SI-1.pdf", message.PdfFileName);
        Assert.Equal(Json(Buyer()), Json(message.Buyer));
        Assert.Equal(Json(new EInvoiceChannelAccount(Tenant, Company, CompanyRegNo, CompanyVatNo)), Json(message.Account));

        // The XML is in the content store under its SHA-256, and the record names it.
        var sha = Sha256(expectedBytes);
        Assert.Equal(expectedBytes, await rig.Content.ReadAsync(Tenant, Company, sha, Ct));
        var sent = rig.Logged<EInvoiceSent>();
        Assert.Equal(Json(new EInvoiceSent(Si, "SI-1", 1, sha, expectedBytes.Length, "SI-1.json", "msg-1", false, "local")), Json(sent.Event));
        Assert.Equal(EInvoiceOutboundWorker.RecordCommandId(Tenant, request), sent.CommandId);
        Assert.Equal(EInvoiceOutboundWorker.Actor, Assert.Single(rig.Kernel.Audit, a => a.CommandId == sent.CommandId).Actor);
        Assert.Equal(OutboundEInvoiceStatus.Sent, OutboundState(rig.Kernel)!.Status);
        Assert.Equal(("msg-1", sha), (OutboundState(rig.Kernel)!.Attempts[0].MessageId, OutboundState(rig.Kernel)!.Attempts[0].ContentSha256));
    }

    [Fact]
    public async Task N24_a_redelivered_request_is_already_recorded_and_the_channel_is_not_called_again()
    {
        // [SCENARIO] N24
        var (rig, request) = await RequestedAsync();
        await rig.Outbound.HandleAsync(request, Ct);

        var again = await rig.Outbound.HandleAsync(request, Ct);

        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, again.Kind);
        Assert.Single(rig.Channel.Sends);
        Assert.Single(Logged<EInvoiceSent>(rig.Kernel));
    }

    [Fact]
    public async Task N25_after_a_crash_between_send_and_record_the_retry_sends_the_same_bytes_and_records_already_sent_once()
    {
        // [SCENARIO] N25: the first delivery's record fails (the database connection is lost); the channel already has
        // the message. The next delivery sends the same key and bytes; "already sent" counts as success.
        IKernel? crashing = null;
        var (rig, request) = await RequestedAsync(outboundKernel: k => crashing = new CrashingKernel(k));

        await Assert.ThrowsAnyAsync<Exception>(() => rig.Outbound.HandleAsync(request, Ct));
        Assert.Empty(Logged<EInvoiceSent>(rig.Kernel));
        var outcome = await rig.Outbound.HandleAsync(request, Ct);

        Assert.Equal(EInvoiceOutcomeKind.Sent, outcome.Kind);
        Assert.Equal(2, rig.Channel.Sends.Count);
        Assert.Equal(rig.Channel.Sends[0].MessageKey, rig.Channel.Sends[1].MessageKey);
        Assert.Equal(rig.Channel.Sends[0].Content.ToArray(), rig.Channel.Sends[1].Content.ToArray());
        var sent = Assert.Single(Logged<EInvoiceSent>(rig.Kernel));
        Assert.True(sent.AlreadySent);
        Assert.Equal("msg-1", sent.MessageId);
        Assert.NotNull(crashing);
    }

    [Fact]
    public async Task N26_a_permanent_refusal_by_the_channel_is_recorded_as_failed()
    {
        // [SCENARIO] N26
        var (rig, request) = await RequestedAsync();
        rig.Channel.Reject = _ => new EInvoiceProblem(EInvoiceErrors.ReceiverNotRegistered, "Acme OÜ is not in the receiver register.");

        var outcome = await rig.Outbound.HandleAsync(request, Ct);

        Assert.Equal(EInvoiceOutcomeKind.Failed, outcome.Kind);
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(Json(new EInvoiceSendFailed(Si, "SI-1", 1, EInvoiceErrors.ReceiverNotRegistered, "Acme OÜ is not in the receiver register.", null, null)), Json(failed));
        Assert.Equal(OutboundEInvoiceStatus.Failed, OutboundState(rig.Kernel)!.Status);
        Assert.Empty(Logged<EInvoiceSent>(rig.Kernel));
    }

    [Fact]
    public async Task N27_an_unreachable_channel_records_nothing_and_the_next_delivery_sends()
    {
        // [SCENARIO] N27
        var (rig, request) = await RequestedAsync();
        rig.Channel.Unavailable = true;
        var logged = rig.Kernel.Log.Count;

        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => rig.Outbound.HandleAsync(request, Ct));
        Assert.Equal(logged, rig.Kernel.Log.Count);
        Assert.Equal(OutboundEInvoiceStatus.Requested, OutboundState(rig.Kernel)!.Status);

        rig.Channel.Unavailable = false;
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Outbound.HandleAsync(request, Ct)).Kind);
    }

    [Fact]
    public async Task N27_giving_up_records_channel_unavailable_once_and_a_late_delivery_changes_nothing()
    {
        // [SCENARIO] N27
        var (rig, request) = await RequestedAsync();

        var outcome = await rig.Outbound.GiveUpAsync(request, new EInvoiceChannelUnavailableException("down"), Ct);
        var again = await rig.Outbound.GiveUpAsync(request, new EInvoiceChannelUnavailableException("down"), Ct);

        Assert.Equal(EInvoiceOutcomeKind.Failed, outcome.Kind);
        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, again.Kind);
        Assert.Equal(EInvoiceErrors.ChannelUnavailable, Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel)).Code);
        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, (await rig.Outbound.HandleAsync(request, Ct)).Kind);
        Assert.Empty(rig.Channel.Sends);
        Assert.Equal(5, new EInvoiceWorkerOptions().MaxAttempts);
    }

    [Fact]
    public async Task N28_before_the_pdf_is_rendered_nothing_is_sent_and_afterwards_it_goes_with_the_pdf()
    {
        // [SCENARIO] N28
        var (rig, request) = await RequestedAsync(render: false);

        await Assert.ThrowsAsync<EInvoicePdfNotReadyException>(() => rig.Outbound.HandleAsync(request, Ct));
        Assert.Empty(rig.Channel.Sends);
        Assert.Empty(Logged<EInvoiceSent>(rig.Kernel));

        await rig.RenderFromAsync();
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Outbound.HandleAsync(request, Ct)).Kind);
        Assert.NotNull(Assert.Single(rig.Channel.Sends).Pdf);
    }

    [Fact]
    public async Task N28_when_rendering_failed_the_e_invoice_does_not_go_without_its_pdf()
    {
        // [SCENARIO] N28 as changed by #907: the documents worker gave up on SI-1. How it waits then is in PdfRequiredTests.
        var (rig, request) = await RequestedAsync(render: false);
        var posting = rig.Logged<SalesInvoicePosted>();
        await rig.Render.GiveUpAsync(posting, new InvalidOperationException("renderer broke"), Ct);

        await Assert.ThrowsAnyAsync<EInvoicePdfNotReadyException>(() => rig.Outbound.HandleAsync(request, Ct));

        Assert.Empty(rig.Channel.Sends);
        Assert.Empty(Logged<EInvoiceSent>(rig.Kernel));
    }

    [Fact]
    public async Task N28_without_waiting_for_pdfs_the_worker_sends_at_once()
    {
        // [SCENARIO] N28: a company without the documents module (AttachPdf false) never waits.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(), Si1(), Send());
        var rig = new EInvoicingRig(kernel, clock, options: new EInvoiceWorkerOptions(AttachPdf: false));

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Outbound.HandleAsync(rig.Logged<EInvoiceSendRequested>(), Ct)).Kind);
        Assert.Null(Assert.Single(rig.Channel.Sends).Pdf);
    }

    [Fact]
    public async Task N31_status_refresh_records_a_delivery_once()
    {
        // [SCENARIO] N31
        var (rig, request) = await RequestedAsync();
        await rig.Outbound.HandleAsync(request, Ct);
        rig.Channel.Statuses["msg-1"] = new EInvoiceDeliveryReport(EInvoiceDeliveryState.Delivered, null);

        var first = await rig.Outbound.RefreshStatusesAsync(Company, Ct);
        var logged = rig.Kernel.Log.Count;
        var second = await rig.Outbound.RefreshStatusesAsync(Company, Ct);

        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(first).Kind);
        Assert.DoesNotContain(second, o => o.Kind == EInvoiceOutcomeKind.StatusRecorded);
        Assert.Equal(logged, rig.Kernel.Log.Count);
        Assert.Equal(Json(new EInvoiceDeliveryStatusRecorded(Si, "SI-1", 1, EInvoiceDeliveryState.Delivered, null)), Json(Assert.Single(Logged<EInvoiceDeliveryStatusRecorded>(rig.Kernel))));
        Assert.Equal(OutboundEInvoiceStatus.Delivered, OutboundState(rig.Kernel)!.Status);
    }

    [Fact]
    public async Task N31_nothing_known_yet_records_nothing()
    {
        // [SCENARIO] N31: a sent attempt the channel knows nothing about yet stays sent. Changed by #1028: the worker goes by
        // the test's clock, so the refresh comes right after the sending. On the system clock the attempt is weeks old, and
        // decision 53 of e-invoice-channel-seams marks an attempt without a report after 7 days.
        var (rig, request) = await RequestedAsync(onTheTestsClock: true);
        await rig.Outbound.HandleAsync(request, Ct);
        var logged = rig.Kernel.Log.Count;

        var outcomes = await rig.Outbound.RefreshStatusesAsync(Company, Ct);

        Assert.DoesNotContain(outcomes, o => o.Kind == EInvoiceOutcomeKind.StatusRecorded);
        Assert.Equal(logged, rig.Kernel.Log.Count);
        Assert.Equal(OutboundEInvoiceStatus.Sent, OutboundState(rig.Kernel)!.Status);
    }

    [Fact]
    public async Task N33_auto_send_runs_e_invoice_send_with_an_id_derived_from_the_posting()
    {
        // [SCENARIO] N33: C (10000001) is in the fake channel's register.
        var rig = EInvoicingRig.Create(SetUp(autoSend: true), Si1());
        var posting = rig.Logged<SalesInvoicePosted>();

        var outcome = await rig.Outbound.HandleAsync(posting, Ct);
        var again = await rig.Outbound.HandleAsync(posting, Ct);

        Assert.Equal(EInvoiceOutcomeKind.Requested, outcome.Kind);
        Assert.NotEqual(EInvoiceOutcomeKind.AutoSendRefused, again.Kind);
        var request = rig.Logged<EInvoiceSendRequested>();
        Assert.Equal(EInvoiceOutboundWorker.AutoSendCommandId(Tenant, posting), request.CommandId);
        Assert.Equal(EInvoiceOutboundWorker.Actor, Assert.Single(rig.Kernel.Audit, a => a.CommandId == request.CommandId).Actor);
        Assert.Equal(Json(Si1Model()), Json(((EInvoiceSendRequested)request.Event).Invoice));
    }

    [Fact]
    public async Task N33_auto_send_also_sends_credit_memos()
    {
        // [SCENARIO] N33
        var rig = EInvoicingRig.Create(SetUp(autoSend: true), Si1(), CreditSi1());

        Assert.Equal(EInvoiceOutcomeKind.Requested, (await rig.Outbound.HandleAsync(rig.Logged<SalesCreditMemoPosted>(), Ct)).Kind);
        Assert.Equal("SC-1", ((EInvoiceSendRequested)rig.Logged<EInvoiceSendRequested>().Event).DocumentNo);
    }

    [Fact]
    public async Task N34_auto_send_off_not_set_up_or_not_a_receiver_records_nothing()
    {
        // [SCENARIO] N34
        var off = EInvoicingRig.Create(SetUp(autoSend: false), Si1());
        Assert.Equal(EInvoiceOutcomeKind.Ignored, (await off.Outbound.HandleAsync(off.Logged<SalesInvoicePosted>(), Ct)).Kind);
        Assert.Equal(0, off.Channel.ReceiverChecks);

        var notSetUp = EInvoicingRig.Create(Si1());
        Assert.Equal(EInvoiceOutcomeKind.Ignored, (await notSetUp.Outbound.HandleAsync(notSetUp.Logged<SalesInvoicePosted>(), Ct)).Kind);

        var notReceiver = EInvoicingRig.Create(SetUp(autoSend: true), Si1());
        notReceiver.Channel.Receivers.Clear();
        var logged = notReceiver.Kernel.Log.Count;
        Assert.Equal(EInvoiceOutcomeKind.NotAReceiver, (await notReceiver.Outbound.HandleAsync(notReceiver.Logged<SalesInvoicePosted>(), Ct)).Kind);
        Assert.Equal(logged, notReceiver.Kernel.Log.Count);
        Assert.Equal(1, notReceiver.Channel.ReceiverChecks);

        // N104 (#194 item 84): the not-a-receiver posting carries the auto-send marker from its own commit; nothing else.
        foreach (var rig in new[] { off, notSetUp, notReceiver })
        {
            Assert.DoesNotContain(rig.Kernel.Log, e => e.ContractName.StartsWith("e-invoice.", StringComparison.Ordinal) && e.ContractName != "e-invoice.auto-send-requested");
        }
    }

    [Fact]
    public async Task N35_a_refused_auto_send_is_recorded_and_a_person_can_send_later_without_a_reason()
    {
        // [SCENARIO] N35: no document profile yet (BR-08); the refusal is recorded; after the profile is set, a person
        // sends without a reason, because no attempt was made.
        var clock = new TestClock(Start);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        Given(kernel, Person, NewCompany(), ApplyPack(), BankLhv(), NewCustomer(), SetUp(autoSend: true), Si1());
        var rig = new EInvoicingRig(kernel, clock);

        var outcome = await rig.Outbound.HandleAsync(rig.Logged<SalesInvoicePosted>(), Ct);

        Assert.Equal(EInvoiceOutcomeKind.AutoSendRefused, outcome.Kind);
        var refused = Assert.Single(Logged<EInvoiceAutoSendRefused>(kernel));
        Assert.Contains(refused.Problems, p => p.Rule == "BR-08" && p.Field == "invoice.seller.address");
        var state = OutboundState(kernel)!;
        Assert.Equal(OutboundEInvoiceStatus.Refused, state.Status);
        Assert.Empty(state.Attempts);
        Assert.NotEmpty(state.Refusal);

        RunOk(kernel, Profile());
        RunOk(kernel, Send());
        Assert.Equal(OutboundEInvoiceStatus.Requested, OutboundState(kernel)!.Status);
        Assert.Equal(1, Assert.Single(OutboundState(kernel)!.Attempts).Attempt);
        Assert.Empty(OutboundState(kernel)!.Refusal);
    }

    [Fact]
    public async Task Events_that_are_not_e_invoicing_triggers_are_ignored()
    {
        // [SCENARIO] N23: the worker reacts to postings and send requests only; the company's creation is not one.
        var rig = EInvoicingRig.Create(SetUp(autoSend: true), Si1());
        var logged = rig.Kernel.Log.Count;

        Assert.Equal(EInvoiceOutcomeKind.Ignored, (await rig.Outbound.HandleAsync(rig.Kernel.Log[0], Ct)).Kind);
        Assert.Equal(logged, rig.Kernel.Log.Count);
        Assert.Equal(0, rig.Channel.ReceiverChecks);
    }
}
