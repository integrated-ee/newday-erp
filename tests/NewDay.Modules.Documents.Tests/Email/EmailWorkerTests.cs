using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;
using static NewDay.Modules.Documents.Tests.Emails.EmailTestData;

namespace NewDay.Modules.Documents.Tests.Emails;

/// <summary>Spec docs/specs/slice-4/email.md E12–E19: the email worker and its retries, with a fake transport and the real content store.</summary>
public sealed class EmailWorkerTests
{
    // --- E12 ---------------------------------------------------------------------------------------

    [Fact]
    public async Task E12_the_worker_hands_the_transport_the_message_with_the_stored_pdf_and_records_it_as_sent()
    {
        var rig = await RigAsync();
        var send = Send();
        var trigger = rig.Request(send);
        var requested = (DocumentEmailRequested)trigger.Event;

        var outcome = await rig.Worker.HandleAsync(trigger, Ct);

        Assert.Equal(new EmailOutcome(EmailOutcomeKind.Sent, send.CommandId), outcome);
        var email = Assert.Single(rig.Transport.Calls);
        Assert.Equal($"{send.CommandId:D}@newday.test", email.MessageId);
        Assert.Equal(new EmailAddress(SenderAddress, CompanyName), email.From);
        Assert.Equal(ProfileEmail, email.ReplyTo?.Address);
        Assert.Equal([To], email.To.Select(a => a.Address).ToArray());
        Assert.Equal(requested.Subject, email.Subject);
        Assert.Equal(EtInvoiceSubject, email.Subject);
        Assert.Equal(requested.Body, email.TextBody);
        var attachment = Assert.Single(email.Attachments);
        Assert.Equal(("SI-1.pdf", "application/pdf"), (attachment.FileName, attachment.MediaType));
        var stored = await rig.Render.Content.ReadAsync(Tenant, Company, rig.Pdf.Sha256, Ct);
        Assert.NotNull(stored);
        Assert.Equal(stored, attachment.Content);
        Assert.Equal(rig.Pdf.Sha256, Sha256(attachment.Content));

        Assert.Equal(Json(new Event[] { requested, new EmailSent(send.CommandId, "fake", "fake-1") }), Json(rig.MessageEvents(send.CommandId)));
        var state = Message(rig.Kernel, send.CommandId)!;
        Assert.Equal((EmailStatus.Sent, "fake", "fake-1"), (state.Status, state.Transport, state.ProviderMessageId));
    }

    [Fact]
    public async Task PV102_the_email_worker_vouches_for_the_event_it_acts_on()
    {
        // [SCENARIO] PV102 (#368 re-review M-B): a trusted in-process worker vouches for its sources, so they reach the
        // policy variable `sources` (and lower a consequence class only through this flag); the scheduler does not.
        var rig = await RigAsync();
        var trigger = rig.Request(Send());

        await rig.Worker.HandleAsync(trigger, Ct);

        var audit = Assert.Single(rig.Kernel.Audit, a => a.CommandName == "email.record-sent");
        Assert.True(audit.Provenance.Vouched, "The e-mail worker vouches for the send request it acts on.");
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == "event");
    }

    [Fact]
    public async Task E12_the_outcome_is_recorded_by_the_documents_email_system_actor_with_a_command_id_derived_from_the_request()
    {
        var rig = await RigAsync();
        var trigger = rig.Request(Send());

        await rig.Worker.HandleAsync(trigger, Ct);

        Assert.Equal(new Actor("documents.email", ActorKind.System), DocumentEmailWorker.Actor);
        var audit = Assert.Single(rig.Kernel.Audit, a => a.CommandName == "email.record-sent");
        Assert.Equal(DocumentEmailWorker.Actor, audit.Actor);
        Assert.Equal(Company, audit.Company);
        Assert.Equal(DocumentEmailWorker.SentCommandId(trigger), audit.CommandId);
    }

    [Fact]
    public async Task E12_derived_command_ids_are_stable_per_request_and_differ_by_kind_and_request()
    {
        var rig = await RigAsync();
        var one = rig.Request(Send());
        var two = rig.Request(Send());

        Guid[] Ids(RecordedEvent t) => [DocumentEmailWorker.SentCommandId(t), DocumentEmailWorker.BounceCommandId(t), DocumentEmailWorker.FailureCommandId(t)];

        Assert.Equal(Ids(one), Ids(one));
        Assert.Equal(3, Ids(one).Distinct().Count());
        Assert.Empty(Ids(one).Intersect(Ids(two)));
        Assert.DoesNotContain(one.CommandId, Ids(one));
    }

    [Fact]
    public void E12_the_message_id_header_is_the_message_id_at_the_senders_domain()
    {
        var id = new Guid("4f1c2d3e-0000-4000-8000-000000000001");

        Assert.Equal("4f1c2d3e-0000-4000-8000-000000000001@newday.test", DocumentEmailWorker.MessageIdHeader(id, new EmailSender("invoices@newday.test")));
        Assert.Equal("4f1c2d3e-0000-4000-8000-000000000001@mail.example.com", DocumentEmailWorker.MessageIdHeader(id, new EmailSender("Arved@Mail.Example.com")));
    }

    [Fact]
    public async Task E12_without_a_profile_e_mail_the_message_has_no_reply_to()
    {
        var rig = await RigAsync(profileEmail: null);

        await rig.Worker.HandleAsync(rig.Request(Send()), Ct);

        Assert.Null(Assert.Single(rig.Transport.Calls).ReplyTo);
    }

    [Fact]
    public async Task E12_the_message_carries_the_users_message_and_the_english_texts_for_an_english_pdf()
    {
        var rig = await RigAsync(language: DocumentLanguages.En);

        await rig.Worker.HandleAsync(rig.Request(Send(message: "See you soon.")), Ct);

        var email = Assert.Single(rig.Transport.Calls);
        Assert.Equal(EnInvoiceSubject, email.Subject);
        Assert.Equal("Hello,\n\nPlease find attached invoice SI-1 of 5 Nov 2026 for 434.00 EUR, due 19 Nov 2026.\n\nSee you soon.\n\nDemo OÜ", email.TextBody);
    }

    // --- E13, E14 ----------------------------------------------------------------------------------

    [Fact]
    public async Task E13_events_that_are_not_requests_are_ignored()
    {
        var rig = await RigAsync();

        var outcomes = await rig.DeliverFromAsync(0);

        Assert.NotEmpty(outcomes);
        Assert.All(outcomes, o => Assert.Equal(EmailOutcomeKind.Ignored, o.Kind));
        Assert.Empty(rig.Transport.Calls);
    }

    [Fact]
    public async Task E14_a_redelivered_request_or_a_second_worker_sends_nothing_more()
    {
        var rig = await RigAsync();
        var send = Send();
        var trigger = rig.Request(send);
        await rig.Worker.HandleAsync(trigger, Ct);
        var second = new DocumentEmailWorker(rig.Kernel, rig.Kernel, rig.Transport, rig.Render.Content, Sender, Tenant);

        var again = await rig.Worker.HandleAsync(trigger, Ct);
        var other = await second.HandleAsync(trigger, Ct);

        Assert.Equal(new EmailOutcome(EmailOutcomeKind.AlreadyHandled, send.CommandId), again);
        Assert.Equal(new EmailOutcome(EmailOutcomeKind.AlreadyHandled, send.CommandId), other);
        Assert.Single(rig.Transport.Calls);
        Assert.Single(rig.Kernel.Log, e => e.Event is EmailSent);
    }

    [Fact]
    public async Task E14_each_request_is_sent_once_when_the_whole_log_is_delivered_twice()
    {
        var rig = await RigAsync();
        var a = Send(to: "a@acme.ee");
        var b = Send(to: "b@acme.ee");
        rig.Request(a);
        rig.Request(b);

        await rig.DeliverFromAsync(0);
        await rig.DeliverFromAsync(0);

        Assert.Equal(["a@acme.ee", "b@acme.ee"], rig.Transport.Calls.Select(c => c.To.Single().Address).ToArray());
        Assert.Equal(EmailStatus.Sent, Message(rig.Kernel, a.CommandId)!.Status);
        Assert.Equal(EmailStatus.Sent, Message(rig.Kernel, b.CommandId)!.Status);
    }

    // --- E15 ---------------------------------------------------------------------------------------

    [Fact]
    public async Task E15_a_recipient_refused_permanently_is_a_hard_bounce_that_flags_the_address_and_nothing_is_sent()
    {
        var rig = await RigAsync();
        rig.Transport.Answer = FakeEmailTransport.RecipientRefused;
        var send = Send();
        var trigger = rig.Request(send);

        var outcome = await rig.Worker.HandleAsync(trigger, Ct);

        Assert.Equal(new EmailOutcome(EmailOutcomeKind.Bounced, send.CommandId), outcome);
        Assert.Equal(
            Json(new Event[] { trigger.Event, new EmailDeliveryStatusRecorded(send.CommandId, EmailDeliveryStatus.HardBounce, To, Bounce550) }),
            Json(rig.MessageEvents(send.CommandId)));
        Assert.Equal(
            Json(new Event[] { new EmailAddressFlagged(To, EmailDeliveryStatus.HardBounce, send.CommandId, Bounce550) }),
            Json(rig.Kernel.Log.Where(e => e.Stream == AddressStream(To)).Select(e => e.Event).ToArray()));
        Assert.DoesNotContain(rig.Kernel.Log, e => e.Event is EmailSent);
        Assert.Equal(EmailStatus.HardBounce, Message(rig.Kernel, send.CommandId)!.Status);
        Assert.Equal(Bounce550, Message(rig.Kernel, send.CommandId)!.Detail);
        Assert.Equal(new EmailAddressState(To, true, EmailDeliveryStatus.HardBounce, send.CommandId, Bounce550), Flag(rig.Kernel, To));
        var audit = Assert.Single(rig.Kernel.Audit, a => a.CommandName == "email.record-delivery-status");
        Assert.Equal((DocumentEmailWorker.Actor, DocumentEmailWorker.BounceCommandId(trigger)), (audit.Actor, audit.CommandId));
    }

    [Fact]
    public async Task E15_a_bounced_request_redelivered_is_not_sent_again()
    {
        var rig = await RigAsync();
        rig.Transport.Answer = FakeEmailTransport.RecipientRefused;
        var trigger = rig.Request(Send());
        await rig.Worker.HandleAsync(trigger, Ct);
        rig.Transport.Answer = null;

        var again = await rig.Worker.HandleAsync(trigger, Ct);

        Assert.Equal(EmailOutcomeKind.AlreadyHandled, again.Kind);
        Assert.Single(rig.Transport.Calls);
    }

    // --- E16 ---------------------------------------------------------------------------------------

    [Fact]
    public async Task E16_an_unreachable_transport_records_nothing_and_the_next_delivery_sends()
    {
        var rig = await RigAsync();
        var send = Send();
        var trigger = rig.Request(send);
        rig.Transport.Throw = new EmailTransportException("Connection refused");

        await Assert.ThrowsAsync<EmailTransportException>(() => rig.Worker.HandleAsync(trigger, Ct));

        Assert.Equal([trigger.Event], rig.MessageEvents(send.CommandId));
        Assert.Equal(EmailStatus.Requested, Message(rig.Kernel, send.CommandId)!.Status);

        rig.Transport.Throw = null;
        var outcome = await rig.Worker.HandleAsync(trigger, Ct);

        Assert.Equal(EmailOutcomeKind.Sent, outcome.Kind);
        Assert.Single(rig.Kernel.Log, e => e.Event is EmailSent);
    }

    [Fact]
    public async Task E16_retries_never_give_up_on_an_unreachable_transport()
    {
        var rig = await RigAsync();
        var send = Send();
        var trigger = rig.Request(send);
        rig.Transport.Throw = new EmailTransportException("Connection refused");
        var retries = new EmailRetries(maxAttempts: 3);

        for (var attempt = 0; attempt < 10; attempt++)
        {
            await Assert.ThrowsAsync<EmailTransportException>(() => retries.HandleAsync(rig.Worker, trigger, Ct));
        }

        Assert.Equal([trigger.Event], rig.MessageEvents(send.CommandId));
        Assert.Equal(10, rig.Transport.Calls.Count);
    }

    [Fact]
    public void E16_what_is_transient()
    {
        var retries = new EmailRetries();

        Assert.True(retries.IsTransient(new EmailTransportException("down")));
        Assert.False(retries.IsTransient(new EmailTransportException("450 busy") { IsConnectionFailure = false, Code = 450 }));
        Assert.True(retries.IsTransient(new IOException("reset")));
        Assert.True(retries.IsTransient(new TimeoutException()));
        Assert.True(retries.IsTransient(new InvalidOperationException("wrapped", new System.Net.Sockets.SocketException())));
        Assert.False(retries.IsTransient(new InvalidOperationException("bug")));
        Assert.True(new EmailRetries(isTransient: e => e is ArgumentException).IsTransient(new ArgumentException("conflict")));
        Assert.Equal(5, EmailRetries.DefaultMaxAttempts);
        Assert.Throws<ArgumentOutOfRangeException>(() => new EmailRetries(0));
    }

    // --- E17 ---------------------------------------------------------------------------------------

    // Deferrals (4xx) are given up by time, not by count: see EmailReviewTests E51.

    [Fact]
    public async Task E17_giving_up_records_the_failure_with_the_last_errors_text_once()
    {
        var rig = await RigAsync();
        var send = Send();
        var trigger = rig.Request(send);

        var outcome = await rig.Worker.GiveUpAsync(trigger, new InvalidOperationException("boom at the server"), Ct);
        var again = await rig.Worker.GiveUpAsync(trigger, new InvalidOperationException("boom at the server"), Ct);

        Assert.Equal(EmailOutcomeKind.Failed, outcome.Kind);
        Assert.Equal(EmailOutcomeKind.AlreadyHandled, again.Kind);
        var failed = Assert.Single(rig.Kernel.Log, e => e.Event is EmailFailed).Event as EmailFailed;
        Assert.Equal(EmailErrors.SendFailed, failed!.Code);
        Assert.Contains("boom at the server", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task E17_an_unexpected_error_is_retried_up_to_the_attempts_then_given_up()
    {
        var rig = await RigAsync();
        var send = Send();
        var trigger = rig.Request(send);
        rig.Transport.Throw = new InvalidOperationException("unexpected");
        var retries = new EmailRetries(maxAttempts: 2);

        await Assert.ThrowsAsync<InvalidOperationException>(() => retries.HandleAsync(rig.Worker, trigger, Ct));
        var outcome = await retries.HandleAsync(rig.Worker, trigger, Ct);

        Assert.Equal(EmailOutcomeKind.Failed, outcome.Kind);
        Assert.Equal(EmailErrors.SendFailed, Message(rig.Kernel, send.CommandId)!.Code);
    }

    // --- E18 ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(554, "554 5.7.1 Message rejected as spam")]
    [InlineData(552, "552 5.3.4 Message size exceeds fixed limit")]
    public async Task E18_a_message_refused_permanently_fails_at_the_first_attempt_without_flagging_the_address(int code, string detail)
    {
        var rig = await RigAsync();
        rig.Transport.Answer = _ => new EmailSendResult(EmailSendOutcome.MessageRejected, Code: code, Detail: detail, Permanent: true);
        var send = Send();
        var trigger = rig.Request(send);

        var outcome = await new EmailRetries(maxAttempts: 5).HandleAsync(rig.Worker, trigger, Ct);

        Assert.Equal(new EmailOutcome(EmailOutcomeKind.Failed, send.CommandId), outcome);
        Assert.Single(rig.Transport.Calls);
        var failed = Assert.IsType<EmailFailed>(rig.MessageEvents(send.CommandId)[^1]);
        Assert.Equal(EmailErrors.RejectedByServer, failed.Code);
        Assert.Contains(detail, failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Kernel.Log, e => e.Stream.Category == EmailStreams.AddressCategory);
        Assert.Null(Flag(rig.Kernel, To));
    }

    // --- E19 ---------------------------------------------------------------------------------------

    [Fact]
    public async Task E19_a_pdf_missing_from_the_content_store_fails_without_calling_the_transport()
    {
        var rig = await RigAsync();
        var send = Send();
        var trigger = rig.Request(send);
        var emptyStore = new ContentStore(new MemoryBlobStore());
        var worker = new DocumentEmailWorker(rig.Kernel, rig.Kernel, rig.Transport, emptyStore, Sender, Tenant);

        var outcome = await worker.HandleAsync(trigger, Ct);

        Assert.Equal(new EmailOutcome(EmailOutcomeKind.Failed, send.CommandId), outcome);
        Assert.Empty(rig.Transport.Calls);
        Assert.Equal(EmailErrors.AttachmentMissing, Assert.IsType<EmailFailed>(rig.MessageEvents(send.CommandId)[^1]).Code);
    }

    [Fact]
    public async Task E19_the_attachment_is_the_version_the_request_named_even_after_a_newer_version()
    {
        // The request fixes the PDF; a version rendered after the request does not change what is sent.
        var rig = await RigAsync();
        var send = Send();
        var trigger = rig.Request(send);
        var v1 = rig.Pdf;
        Ok(rig.Kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Corrected layout"));
        Ok(rig.Kernel, Rendered(sha256: new string('d', 64)));

        await rig.Worker.HandleAsync(trigger, Ct);

        var attachment = Assert.Single(Assert.Single(rig.Transport.Calls).Attachments);
        Assert.Equal("SI-1.pdf", attachment.FileName);
        Assert.Equal(v1.Sha256, Sha256(attachment.Content));
    }
}
