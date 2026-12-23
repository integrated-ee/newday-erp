using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>Spec §1 (N1–N3) and the send command of §4 (N20–N22, N29, N30). Every scenario also simulates.</summary>
public sealed class SetupAndSendTests
{
    [Fact]
    public void N1_set_up_saves_a_versioned_record_with_both_switches_on_by_default()
    {
        // [SCENARIO] N1
        var result = WithCompany().When(new SetUpEInvoicing(Id(), FakeChannel.ChannelCode, TestJsonFormat.FormatCode));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Equal(
            Json(new EInvoicingSetup(FakeChannel.ChannelCode, TestJsonFormat.FormatCode, AutoSend: true, Receive: true, Version: 1)),
            Json(result.Kernel.State<EInvoicingSetup>(EInvoicingStreams.Setup(Company))));
    }

    [Fact]
    public void N1_the_same_values_again_save_nothing_and_a_change_saves_version_2()
    {
        // [SCENARIO] N1: unchanged → no version; autoSend false → version 2, version 1 kept in history.
        var kernel = NewKernel(null, new SetUpEInvoicing(Id(), FakeChannel.ChannelCode, TestJsonFormat.FormatCode));
        var versionsBefore = kernel.RecordVersions.Count;

        RunOk(kernel, new SetUpEInvoicing(Id(), FakeChannel.ChannelCode, TestJsonFormat.FormatCode));
        Assert.Equal(versionsBefore, kernel.RecordVersions.Count);
        Assert.Equal(1, kernel.State<EInvoicingSetup>(EInvoicingStreams.Setup(Company))!.Version);

        RunOk(kernel, new SetUpEInvoicing(Id(), FakeChannel.ChannelCode, TestJsonFormat.FormatCode, AutoSend: false));
        var setup = kernel.State<EInvoicingSetup>(EInvoicingStreams.Setup(Company))!;
        Assert.Equal((false, true, 2L), (setup.AutoSend, setup.Receive, setup.Version));
        Assert.Equal(2, kernel.RecordVersions.Count(v => v.Record == EInvoicingStreams.Setup(Company)));
    }

    [Fact]
    public void N2_unknown_channel_and_format_are_refused_on_their_fields_together()
    {
        // [SCENARIO] N2
        WithCompany().When(new SetUpEInvoicing(Id(), "nope", TestJsonFormat.FormatCode)).ThenRefused(EInvoiceErrors.ChannelUnknown, "channel");
        WithCompany().When(new SetUpEInvoicing(Id(), FakeChannel.ChannelCode, "nope")).ThenRefused(EInvoiceErrors.FormatUnknown, "format");

        var both = WithCompany().When(new SetUpEInvoicing(Id(), "nope", "nope"));
        both.ThenRefused(EInvoiceErrors.ChannelUnknown, "channel").ThenRefused(EInvoiceErrors.FormatUnknown, "format");
    }

    [Fact]
    public void N3_a_format_the_channel_does_not_carry_is_refused()
    {
        // [SCENARIO] N3: the Estonian operator sends e-arve only, not Peppol UBL.
        WithCompany().When(new SetUpEInvoicing(Id(), EstonianOperator.ChannelCode, PeppolBisBillingFormat.FormatCode))
            .ThenRefused(EInvoiceErrors.FormatNotSupported, "format");

        // The test channel does not carry e-arve either; the operator with e-arve is accepted.
        WithCompany().When(new SetUpEInvoicing(Id(), FakeChannel.ChannelCode, EArveFormat.FormatCode)).ThenRefused(EInvoiceErrors.FormatNotSupported, "format");
        Assert.True(WithCompany().When(new SetUpEInvoicing(Id(), EstonianOperator.ChannelCode, EArveFormat.FormatCode)).Executed.Succeeded);
    }

    [Fact]
    public void N20_send_emits_send_requested_with_the_model_and_the_attempt_is_requested()
    {
        // [SCENARIO] N20: the command does no I/O; the event carries the whole checked model.
        var result = WithCompany().GivenExecuted(SetUp(), Si1()).When(Send());

        result.ThenEventsIn(Outbound(), new EInvoiceSendRequested(Si, "SI-1", 1, FakeChannel.ChannelCode, TestJsonFormat.FormatCode, null, Si1Model(), "Europe/Tallinn", EInvoiceEnvironments.Local));
        Assert.Single(result.Executed.Events);
        var state = result.Kernel.State<OutboundEInvoiceState>(Outbound())!;
        Assert.Equal(OutboundEInvoiceStatus.Requested, state.Status);
        var attempt = Assert.Single(state.Attempts);
        Assert.Equal((1, OutboundEInvoiceStatus.Requested, FakeChannel.ChannelCode, TestJsonFormat.FormatCode), (attempt.Attempt, attempt.Status, attempt.Channel, attempt.Format));
    }

    [Fact]
    public void N21_without_set_up_the_send_is_refused_suggesting_set_up()
    {
        // [SCENARIO] N21
        var result = WithCompany().GivenExecuted(Si1()).When(Send());

        result.ThenRefused(EInvoiceErrors.NotSetUp);
        Assert.Equal("e-invoice.set-up", Error(result.Executed, EInvoiceErrors.NotSetUp).Suggestion?.Command);
    }

    [Fact]
    public void N21_an_unknown_document_type_or_number_is_refused_on_its_field()
    {
        // [SCENARIO] N21
        WithCompany().GivenExecuted(SetUp(), Si1()).When(Send("SI-1", "quote")).ThenRefused(EInvoiceErrors.UnknownDocumentType, "documentType");
        WithCompany().GivenExecuted(SetUp(), Si1()).When(Send("SI-9")).ThenRefused(EInvoiceErrors.UnknownDocument, "documentNo");
        // A credit memo number asked for as an invoice is not an invoice.
        WithCompany().GivenExecuted(SetUp(), Si1(), CreditSi1()).When(Send("SC-1", Si)).ThenRefused(EInvoiceErrors.UnknownDocument, "documentNo");
    }

    [Fact]
    public void N22_a_second_send_while_one_is_requested_is_refused()
    {
        // [SCENARIO] N22
        WithCompany().GivenExecuted(SetUp(), Si1(), Send()).When(Send(reason: "again")).ThenRefused(EInvoiceErrors.SendPending, "documentNo");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void N29_a_resend_after_a_sent_attempt_needs_a_reason(string? reason)
    {
        // [SCENARIO] N29
        WithCompany().GivenExecuted(SetUp(), Si1(), Send(), Sent(1)).When(Send(reason: reason)).ThenRefused(EInvoiceErrors.ReasonRequired, "reason");
    }

    [Fact]
    public void N29_a_resend_after_a_failure_needs_a_reason_too()
    {
        // [SCENARIO] N29
        WithCompany().GivenExecuted(SetUp(), Si1(), Send(), Failed(1)).When(Send()).ThenRefused(EInvoiceErrors.ReasonRequired, "reason");
    }

    [Fact]
    public void N29_a_resend_with_a_reason_is_attempt_2_with_the_same_model_even_after_the_customer_moved()
    {
        // [SCENARIO] N29 and N5: the model is rebuilt from the posted event, never from the customer's current record.
        var result = WithCompany().GivenExecuted(SetUp(), Si1(), Send(), Sent(1), CustomerMoves()).When(Send(reason: "Buyer lost it"));

        result.ThenEventsIn(Outbound(), new EInvoiceSendRequested(Si, "SI-1", 2, FakeChannel.ChannelCode, TestJsonFormat.FormatCode, "Buyer lost it", Si1Model(), "Europe/Tallinn", EInvoiceEnvironments.Local));
        var state = result.Kernel.State<OutboundEInvoiceState>(Outbound())!;
        Assert.Equal(new[] { 1, 2 }, state.Attempts.Select(a => a.Attempt));
        Assert.Equal(OutboundEInvoiceStatus.Sent, state.Attempts[0].Status);
        Assert.Equal(OutboundEInvoiceStatus.Requested, state.Attempts[1].Status);
        Assert.Equal("Buyer lost it", state.Attempts[1].Reason);
    }

    [Fact]
    public void N30_recording_an_attempt_that_is_not_pending_is_refused_on_attempt()
    {
        // [SCENARIO] N30
        WithCompany().GivenExecuted(SetUp(), Si1(), Send()).When(Sent(2)).ThenRefused(EInvoiceErrors.AttemptNotPending, "attempt");
        WithCompany().GivenExecuted(SetUp(), Si1(), Send(), Sent(1)).When(Sent(1)).ThenRefused(EInvoiceErrors.AttemptNotPending, "attempt");
        WithCompany().GivenExecuted(SetUp(), Si1(), Send(), Sent(1)).When(Failed(1)).ThenRefused(EInvoiceErrors.AttemptNotPending, "attempt");
        WithCompany().GivenExecuted(SetUp(), Si1()).When(Sent(1)).ThenRefused(EInvoiceErrors.AttemptNotPending, "attempt");
    }

    [Fact]
    public void N30_record_sent_and_record_failure_emit_their_events_and_move_the_status()
    {
        // [SCENARIO] N23/N26 at the command level: what the worker records.
        var sent = WithCompany().GivenExecuted(SetUp(), Si1(), Send()).When(Sent(1));
        sent.ThenEventsIn(Outbound(), new EInvoiceSent(Si, "SI-1", 1, new string('a', 64), 120, "SI-1.json", "msg-1", false));
        Assert.Equal(OutboundEInvoiceStatus.Sent, sent.Kernel.State<OutboundEInvoiceState>(Outbound())!.Status);

        var failed = WithCompany().GivenExecuted(SetUp(), Si1(), Send()).When(Failed(1));
        failed.ThenEventsIn(Outbound(), new EInvoiceSendFailed(Si, "SI-1", 1, EInvoiceErrors.ReceiverNotRegistered, "Not a receiver.", null, null));
        var state = failed.Kernel.State<OutboundEInvoiceState>(Outbound())!;
        Assert.Equal(OutboundEInvoiceStatus.Failed, state.Status);
        Assert.Equal(EInvoiceErrors.ReceiverNotRegistered, state.Attempts[0].Error?.Code);
    }

    [Fact]
    public void N32_a_delivery_status_for_an_attempt_never_sent_is_refused()
    {
        // [SCENARIO] N32
        WithCompany().GivenExecuted(SetUp(), Si1(), Send())
            .When(new RecordEInvoiceDeliveryStatus(Id(), Si, "SI-1", 1, EInvoiceDeliveryState.Delivered))
            .ThenRefused(EInvoiceErrors.AttemptNotSent, "attempt");
    }

    [Fact]
    public void N31_the_same_delivery_status_twice_records_nothing_the_second_time()
    {
        // [SCENARIO] N31 at the command level.
        var delivered = new RecordEInvoiceDeliveryStatus(Id(), Si, "SI-1", 1, EInvoiceDeliveryState.Delivered);
        var result = WithCompany().GivenExecuted(SetUp(), Si1(), Send(), Sent(1), delivered)
            .When(new RecordEInvoiceDeliveryStatus(Id(), Si, "SI-1", 1, EInvoiceDeliveryState.Delivered));

        result.ThenNoEvents();
        Assert.Equal(OutboundEInvoiceStatus.Delivered, result.Kernel.State<OutboundEInvoiceState>(Outbound())!.Status);
    }

    [Fact]
    public void N31_a_receiver_rejection_keeps_its_detail_and_a_resend_then_needs_a_reason()
    {
        // [SCENARIO] N31
        var rejected = new RecordEInvoiceDeliveryStatus(Id(), Si, "SI-1", 1, EInvoiceDeliveryState.ReceiverRejected, "Wrong buyer");
        var result = WithCompany().GivenExecuted(SetUp(), Si1(), Send(), Sent(1)).When(rejected);

        result.ThenEventsIn(Outbound(), new EInvoiceDeliveryStatusRecorded(Si, "SI-1", 1, EInvoiceDeliveryState.ReceiverRejected, "Wrong buyer"));
        var state = result.Kernel.State<OutboundEInvoiceState>(Outbound())!;
        Assert.Equal(OutboundEInvoiceStatus.ReceiverRejected, state.Status);
        Assert.Equal("Wrong buyer", state.Attempts[0].Detail);

        WithCompany().GivenExecuted(SetUp(), Si1(), Send(), Sent(1), rejected with { CommandId = Id() }).When(Send()).ThenRefused(EInvoiceErrors.ReasonRequired, "reason");
    }

    [Fact]
    public void N36_posting_an_invoice_sends_nothing_its_only_e_invoice_event_is_the_auto_send_marker()
    {
        // [SCENARIO] N36 (changed by N104, #194 item 84): sending is never part of posting, even with auto-send on; the
        // posting's only e-invoicing event is the marker e-invoice.auto-send-requested.
        var result = WithCompany().GivenExecuted(SetUp(autoSend: true)).When(Si1());

        Assert.True(result.Executed.Succeeded);
        Assert.DoesNotContain(result.Executed.Events, e => e.Event.GetType().Assembly == typeof(EInvoicingModule).Assembly && e.Event is not EInvoiceAutoSendRequested);
        Assert.DoesNotContain(result.Kernel.Log, e => e.ContractName.StartsWith("e-invoice.", StringComparison.Ordinal) && e.ContractName != "e-invoice.auto-send-requested");
        Assert.Single(result.Executed.Events, e => e.Event is EInvoiceAutoSendRequested);
    }

    /// <summary>The worker's record of attempt <paramref name="attempt"/> of SI-1 as sent.</summary>
    internal static RecordEInvoiceSent Sent(int attempt) =>
        new(Id(), Si, "SI-1", attempt, new string('a', 64), 120, "SI-1.json", "msg-" + attempt.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The worker's record of attempt <paramref name="attempt"/> of SI-1 as failed (not a receiver).</summary>
    internal static RecordEInvoiceSendFailure Failed(int attempt) =>
        new(Id(), Si, "SI-1", attempt, EInvoiceErrors.ReceiverNotRegistered, "Not a receiver.");
}
