using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;
using static NewDay.Modules.Documents.Tests.Emails.EmailTestData;

namespace NewDay.Modules.Documents.Tests.Emails;

/// <summary>
/// Spec docs/specs/slice-4/email.md E20–E30: provider delivery events, recording outcomes and address flags. Every
/// scenario also proves simulate equals commit.
/// </summary>
public sealed class EmailDeliveryStatusTests
{
    private static readonly SendDocumentEmail M1 = new(new Guid("e1000000-0000-4000-8000-000000000001"), DocumentTypes.SalesInvoice, "SI-1", To);

    private static readonly SendDocumentEmail M2 = new(new Guid("e1000000-0000-4000-8000-000000000002"), DocumentTypes.SalesInvoice, "SI-1", To);

    private static RecordEmailSent Sent(SendDocumentEmail message, string provider = "fake-1") => new(Id(), message.CommandId, "fake", provider);

    private static RecordEmailDeliveryStatus Status(SendDocumentEmail message, EmailDeliveryStatus status, string? detail = null) => new(Id(), message.CommandId, status, detail);

    private static RecordEmailFailure Failure(SendDocumentEmail message) => new(Id(), message.CommandId, EmailErrors.SendFailed, "451 4.3.0 Try again later");

    /// <summary>The company with SI-1 rendered and <paramref name="more"/>.</summary>
    private static Scenario Given(params Command[] more) =>
        Scenario.For(AllModules()).GivenExecuted([.. Setup(), V1Invoice(), Rendered(), .. more]);

    private static EmailStatus StatusOf(ScenarioResult result, SendDocumentEmail message) => Message(result.Kernel, message.CommandId)!.Status;

    // --- E20 ---------------------------------------------------------------------------------------

    [Fact]
    public void E20_delivered_is_recorded_and_flags_nothing()
    {
        var result = Given(M1, Sent(M1)).When(Status(M1, EmailDeliveryStatus.Delivered, "250 2.0.0 OK"));

        result.ThenEvents(new EmailDeliveryStatusRecorded(M1.CommandId, EmailDeliveryStatus.Delivered, To, "250 2.0.0 OK"));
        Assert.Equal(EmailStatus.Delivered, StatusOf(result, M1));
        Assert.Null(Flag(result.Kernel, To));
    }

    [Fact]
    public void E20_the_state_keeps_the_request_transport_and_provider_id()
    {
        var result = Given(M1, Sent(M1, "queue-77")).When(Status(M1, EmailDeliveryStatus.Delivered));

        var state = Message(result.Kernel, M1.CommandId)!;
        Assert.Equal((M1.CommandId, To), (state.Request.MessageId, state.Request.To));
        Assert.Equal(("fake", "queue-77", (string?)null), (state.Transport, state.ProviderMessageId, state.Code));
    }

    // --- E21 ---------------------------------------------------------------------------------------

    [Fact]
    public void E21_a_soft_bounce_then_delivery()
    {
        var soft = Given(M1, Sent(M1)).When(Status(M1, EmailDeliveryStatus.SoftBounce, "452 4.2.2 Mailbox full"));
        Assert.Equal(EmailStatus.SoftBounce, StatusOf(soft, M1));
        Assert.Equal("452 4.2.2 Mailbox full", Message(soft.Kernel, M1.CommandId)!.Detail);
        Assert.Null(Flag(soft.Kernel, To));

        var delivered = Given(M1, Sent(M1), Status(M1, EmailDeliveryStatus.SoftBounce, "452 4.2.2 Mailbox full")).When(Status(M1, EmailDeliveryStatus.Delivered));
        Assert.Equal(EmailStatus.Delivered, StatusOf(delivered, M1));
        Assert.DoesNotContain(delivered.Kernel.Log, e => e.Event is EmailAddressFlagged);
    }

    // --- E22 ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(EmailDeliveryStatus.HardBounce, EmailStatus.HardBounce)]
    [InlineData(EmailDeliveryStatus.Complaint, EmailStatus.Complaint)]
    [InlineData(EmailDeliveryStatus.Suppressed, EmailStatus.Suppressed)]
    public void E22_a_hard_bounce_complaint_or_suppression_sets_the_status_and_flags_the_address(EmailDeliveryStatus status, EmailStatus expected)
    {
        var result = Given(M1, Sent(M1)).When(Status(M1, status, "user unknown"));

        result.ThenEventsIn(MessageStream(M1.CommandId), new EmailDeliveryStatusRecorded(M1.CommandId, status, To, "user unknown"));
        result.ThenEventsIn(AddressStream(To), new EmailAddressFlagged(To, status, M1.CommandId, "user unknown"));
        Assert.Equal(2, result.Executed.Events.Count);
        Assert.Equal(expected, StatusOf(result, M1));
        result.ThenState(AddressStream(To), new EmailAddressState(To, true, status, M1.CommandId, "user unknown"));
    }

    [Fact]
    public void E22_a_hard_bounce_may_arrive_before_sent_is_recorded_at_sending()
    {
        // The worker records the server's refusal of the recipient while the message is still requested.
        var result = Given(M1).When(Status(M1, EmailDeliveryStatus.HardBounce, Bounce550));

        Assert.Equal(EmailStatus.HardBounce, StatusOf(result, M1));
        Assert.True(Flag(result.Kernel, To)!.Flagged);
    }

    // --- E23 ---------------------------------------------------------------------------------------

    [Fact]
    public void E23_a_delivery_after_a_hard_bounce_is_recorded_but_does_not_hide_the_bounce()
    {
        var result = Given(M1, Sent(M1), Status(M1, EmailDeliveryStatus.HardBounce, "user unknown")).When(Status(M1, EmailDeliveryStatus.Delivered));

        result.ThenEvents(new EmailDeliveryStatusRecorded(M1.CommandId, EmailDeliveryStatus.Delivered, To, null));
        Assert.Equal(EmailStatus.HardBounce, StatusOf(result, M1));
        Assert.Equal("user unknown", Message(result.Kernel, M1.CommandId)!.Detail);
        Assert.True(Flag(result.Kernel, To)!.Flagged);
    }

    [Fact]
    public void E23_a_soft_bounce_after_a_complaint_does_not_hide_the_complaint()
    {
        var result = Given(M1, Sent(M1), Status(M1, EmailDeliveryStatus.Complaint)).When(Status(M1, EmailDeliveryStatus.SoftBounce));

        Assert.Equal(EmailStatus.Complaint, StatusOf(result, M1));
    }

    [Fact]
    public void E23_a_complaint_after_delivery_shows_the_complaint()
    {
        var result = Given(M1, Sent(M1), Status(M1, EmailDeliveryStatus.Delivered)).When(Status(M1, EmailDeliveryStatus.Complaint, "abuse report"));

        Assert.Equal(EmailStatus.Complaint, StatusOf(result, M1));
        result.ThenEventsIn(AddressStream(To), new EmailAddressFlagged(To, EmailDeliveryStatus.Complaint, M1.CommandId, "abuse report"));
    }

    // --- E24 ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(EmailDeliveryStatus.Delivered)]
    [InlineData(EmailDeliveryStatus.SoftBounce)]
    [InlineData(EmailDeliveryStatus.HardBounce)]
    public void E24_the_same_status_again_records_nothing(EmailDeliveryStatus status)
    {
        var result = Given(M1, Sent(M1), Status(M1, status, "first")).When(Status(M1, status, "again"));

        result.ThenNoEvents();
        Assert.Equal("first", Message(result.Kernel, M1.CommandId)!.Detail);
    }

    // --- E25 ---------------------------------------------------------------------------------------

    [Fact]
    public void E25_while_flagged_a_second_bounce_adds_no_second_flag()
    {
        var result = Given(M1, M2, Sent(M1), Sent(M2), Status(M1, EmailDeliveryStatus.HardBounce, "user unknown"))
            .When(Status(M2, EmailDeliveryStatus.HardBounce, "user unknown"));

        result.ThenEvents(new EmailDeliveryStatusRecorded(M2.CommandId, EmailDeliveryStatus.HardBounce, To, "user unknown"));
        Assert.Equal(EmailStatus.HardBounce, StatusOf(result, M2));
        Assert.Equal(M1.CommandId, Flag(result.Kernel, To)!.MessageId);
    }

    [Fact]
    public void E25_after_the_flag_is_cleared_a_new_bounce_flags_the_address_again()
    {
        var m3 = Send();
        var result = Given(
                M1,
                Status(M1, EmailDeliveryStatus.HardBounce, Bounce550),
                new ClearEmailAddressFlag(Id(), To, "Customer confirmed the address"),
                m3)
            .When(Status(m3, EmailDeliveryStatus.HardBounce, Bounce550));

        result.ThenEventsIn(AddressStream(To), new EmailAddressFlagged(To, EmailDeliveryStatus.HardBounce, m3.CommandId, Bounce550));
        result.ThenState(AddressStream(To), new EmailAddressState(To, true, EmailDeliveryStatus.HardBounce, m3.CommandId, Bounce550));
    }

    // --- E26 ---------------------------------------------------------------------------------------

    [Fact]
    public void E26_an_unknown_message_or_a_failed_one_is_refused()
    {
        Given().When(Status(M1, EmailDeliveryStatus.Delivered)).ThenRefused(EmailErrors.UnknownMessage, "messageId");
        Given(M1, Failure(M1)).When(Status(M1, EmailDeliveryStatus.Delivered)).ThenRefused(EmailErrors.AlreadyRecorded, "messageId");
    }

    [Fact]
    public void E26_a_message_of_another_company_is_unknown()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        DocumentsTestData.Given(kernel, [.. Setup(), V1Invoice(), Rendered(), M1]);
        var other = TestContexts.Default with { Company = new CompanyId(new Guid("0b000000-0000-4000-8000-0000000000b2")) };

        var result = kernel.Execute(other, CommandPlan.Of(Status(M1, EmailDeliveryStatus.Delivered)));

        Assert.Equal(EmailErrors.UnknownMessage, Refusal(result, EmailErrors.UnknownMessage).Code);
    }

    // --- E27, E28: recording outcomes ----------------------------------------------------------------

    [Fact]
    public void E27_recording_an_outcome_of_an_unknown_message_is_refused()
    {
        Given().When(Sent(M1)).ThenRefused(EmailErrors.UnknownMessage, "messageId");
        Given().When(Failure(M1)).ThenRefused(EmailErrors.UnknownMessage, "messageId");
    }

    [Fact]
    public void E28_record_sent_on_a_requested_message_emits_sent()
    {
        Given(M1).When(Sent(M1, "queue-1")).ThenEvents(new EmailSent(M1.CommandId, "fake", "queue-1"));
        Given(M1).When(Failure(M1)).ThenEvents(new EmailFailed(M1.CommandId, EmailErrors.SendFailed, "451 4.3.0 Try again later"));
    }

    [Fact]
    public void E28_a_second_outcome_is_refused_whatever_the_first_was()
    {
        Given(M1, Sent(M1)).When(Sent(M1, "fake-2")).ThenRefused(EmailErrors.AlreadyRecorded, "messageId");
        Given(M1, Sent(M1)).When(Failure(M1)).ThenRefused(EmailErrors.AlreadyRecorded, "messageId");
        Given(M1, Failure(M1)).When(Sent(M1)).ThenRefused(EmailErrors.AlreadyRecorded, "messageId");
        Given(M1, Failure(M1)).When(Failure(M1)).ThenRefused(EmailErrors.AlreadyRecorded, "messageId");
        Given(M1, Status(M1, EmailDeliveryStatus.HardBounce, Bounce550)).When(Sent(M1)).ThenRefused(EmailErrors.AlreadyRecorded, "messageId");
        Given(M1, Status(M1, EmailDeliveryStatus.HardBounce, Bounce550)).When(Failure(M1)).ThenRefused(EmailErrors.AlreadyRecorded, "messageId");
    }

    [Fact]
    public void E28_a_failed_message_keeps_its_code_and_text()
    {
        var result = Given(M1).When(new RecordEmailFailure(Id(), M1.CommandId, EmailErrors.RejectedByServer, "554 5.7.1 Message rejected"));

        var state = Message(result.Kernel, M1.CommandId)!;
        Assert.Equal((EmailStatus.Failed, EmailErrors.RejectedByServer, "554 5.7.1 Message rejected"), (state.Status, state.Code, state.Detail));
        Assert.Null(state.Transport);
    }

    // --- E29, E30: address flags ---------------------------------------------------------------------

    [Fact]
    public void E29_a_person_clears_a_flag_with_a_reason_and_the_address_can_be_used_again()
    {
        var clear = new ClearEmailAddressFlag(Id(), "Arved@acme.ee", "Customer confirmed the address");
        var result = Given(M1, Status(M1, EmailDeliveryStatus.HardBounce, Bounce550)).When(clear);

        result.ThenEvents(new EmailAddressFlagCleared(To, "Customer confirmed the address"));
        Assert.False(Flag(result.Kernel, To)!.Flagged);

        var sendAgain = Given(M1, Status(M1, EmailDeliveryStatus.HardBounce, Bounce550), clear).When(Send());
        Assert.True(sendAgain.Executed.Committed, Json(sendAgain.Executed.Errors));
    }

    [Fact]
    public void E30_clearing_needs_a_reason_a_flagged_address_and_a_valid_one()
    {
        var flagged = new Command[] { M1, Status(M1, EmailDeliveryStatus.HardBounce, Bounce550) };

        Given(flagged).When(new ClearEmailAddressFlag(Id(), To, "  ")).ThenRefused(EmailErrors.ReasonRequired, "reason");
        Given(flagged).When(new ClearEmailAddressFlag(Id(), "other@acme.ee", "ok")).ThenRefused(EmailErrors.AddressNotFlagged, "address");
        Given([.. flagged, new ClearEmailAddressFlag(Id(), To, "ok")]).When(new ClearEmailAddressFlag(Id(), To, "again")).ThenRefused(EmailErrors.AddressNotFlagged, "address");
        Given(flagged).When(new ClearEmailAddressFlag(Id(), "nope", "ok")).ThenRefused(EmailErrors.AddressInvalid, "address");
    }

    [Fact]
    public void E30_a_soft_bounce_or_delivery_never_flags()
    {
        var result = Given(M1, Sent(M1), Status(M1, EmailDeliveryStatus.SoftBounce)).When(Status(M1, EmailDeliveryStatus.Delivered));

        Assert.DoesNotContain(result.Kernel.Log, e => e.Stream.Category == EmailStreams.AddressCategory);
        Given(M1, Sent(M1), Status(M1, EmailDeliveryStatus.Delivered)).When(new ClearEmailAddressFlag(Id(), To, "ok"))
            .ThenRefused(EmailErrors.AddressNotFlagged, "address");
    }
}
