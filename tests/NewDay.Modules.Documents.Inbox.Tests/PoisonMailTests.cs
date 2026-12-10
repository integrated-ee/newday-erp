using System.Text;
using NewDay.Kernel;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// Spec IN49 and IN50 (review of 4db6de1): a message that keeps failing is retried a bounded number of times and then
/// kept as an <c>unreadable</c> item; a message larger than 30 MiB is recorded as a <c>too-large</c> item and not stored.
/// Either way it is acknowledged, so one bad message never blocks the mailbox, and nothing arrives silently.
/// </summary>
public sealed class PoisonMailTests
{
    [Fact]
    public void IN49_a_message_gets_five_attempts() => Assert.Equal(5, InboundMailWorker.MaxAttempts);

    [Fact]
    public async Task IN49_a_part_that_keeps_failing_is_retried_five_times_then_the_message_is_kept_as_unreadable()
    {
        // [SCENARIO] IN49
        var logger = new ListLogger();
        var rig = new MailboxRig(k => new PoisonKernel(k, Sha(P1)), logger: logger);
        rig.Provider.Deliver(Mail(attachments: Pdf()));

        for (var attempt = 1; attempt < InboundMailWorker.MaxAttempts; attempt++)
        {
            var outcomes = await rig.PollAsync();
            Assert.Contains(outcomes, o => o.Kind == InboxOutcomeKind.Retry);
            Assert.Equal(1, await rig.WaitingAsync());
            Assert.Empty(Logged<InboxItemReceived>(rig.Kernel));
        }

        var last = await rig.PollAsync();

        var unreadable = Assert.Single(last, o => o.Kind == InboxOutcomeKind.Unreadable);
        var raw = RawMessage();
        Assert.Equal((InboundMailWorker.MessageFileName, (Guid?)ItemOf(raw)), (unreadable.FileName, unreadable.ItemId));
        var item = (InboxItemReceived)Assert.Single(Logged<InboxItemReceived>(rig.Kernel)).Event;
        Assert.Equal(
            (InboundKinds.Unreadable, (string?)null, InboundMediaTypes.Message, InboundMailWorker.MessageFileName, Sha(raw), (long)raw.Length),
            (item.Kind, item.Format, item.MediaType, item.FileName, item.ContentSha256, item.Length));
        Assert.Equal((InboundChannel.Mailbox, VendorAddress, M1Id, Sha(raw)), (item.Provenance.Channel, item.Provenance.Sender, item.Provenance.MessageId, item.Provenance.MessageSha256));
        Assert.Equal(raw, await rig.Content.ReadAsync(Tenant, Company, Sha(raw), Ct));
        Assert.Equal(0, await rig.WaitingAsync());

        // Every failure is logged with its exception.
        Assert.True(logger.Entries.Count(e => e.Exception is InvalidOperationException) >= InboundMailWorker.MaxAttempts, string.Join(" / ", logger.Entries.Select(e => e.Message)));
    }

    [Fact]
    public void IN49_the_command_accepts_an_unreadable_raw_message_from_the_mailbox_only()
    {
        var raw = RawMessage();
        var unreadable = FromMail(raw, fileName: "message.eml", mediaType: InboundMediaTypes.Message, kind: InboundKinds.Unreadable);

        var accepted = InboxScenario().As(Mailbox).When(unreadable);
        Assert.Equal(InboundKinds.Unreadable, Assert.IsType<InboxItemReceived>(Assert.Single(accepted.Executed.Events).Event).Kind);

        InboxScenario().When(Upload(P1, kind: InboundKinds.Unreadable)).ThenRefused(InboxErrors.ClassificationInvalid, "kind");
        InboxScenario().As(Mailbox).When(unreadable with { Format = "x" }).ThenRefused(InboxErrors.ClassificationInvalid, "format");
    }

    [Fact]
    public async Task IN49_while_the_database_is_down_nothing_is_acknowledged_and_nothing_is_lost()
    {
        var rig = MailboxRig.Failing(int.MaxValue);
        rig.Provider.Deliver(Mail(attachments: Pdf()));

        for (var attempt = 0; attempt <= InboundMailWorker.MaxAttempts + 1; attempt++)
        {
            await rig.PollAsync();
        }

        Assert.Equal(1, await rig.WaitingAsync());
        Assert.Empty(rig.Kernel.Log);
    }

    [Fact]
    public async Task IN49_message_ids_are_escaped_in_the_log()
    {
        var logger = new ListLogger();
        var rig = MailboxRig.Failing(1, logger);
        rig.Provider.Deliver(Mail("<m1\r\nX-Injected: yes\u0000@vendor.example>", attachments: Pdf()));

        await rig.PollAsync();

        Assert.NotEmpty(logger.Entries);
        Assert.All(logger.Entries, e =>
        {
            Assert.DoesNotContain(e.Message, c => c is '\r' or '\n' or '\0');
            Assert.DoesNotContain(e.State, c => c is '\r' or '\n' or '\0');
        });
    }

    // --- IN50: too large ------------------------------------------------------------------------

    private static InboundMail WithRawOf(long bytes, params InboundMailAttachment[] attachments)
    {
        var head = RawMessage();
        var raw = new byte[bytes];
        head.CopyTo(raw, 0);
        for (var i = head.Length; i < raw.Length; i++)
        {
            raw[i] = (byte)'A';
        }

        return Mail(attachments: attachments) with { Raw = raw };
    }

    [Fact]
    public async Task IN50_a_message_over_30_MiB_is_a_too_large_item_and_nothing_is_stored()
    {
        // [SCENARIO] IN50
        var rig = new MailboxRig();
        var mail = WithRawOf(InboxLimits.MaxMessageBytes + 1, Pdf());
        rig.Provider.Deliver(mail);

        var outcomes = await rig.PollAsync();

        Assert.Equal(InboxOutcomeKind.TooLarge, Assert.Single(outcomes).Kind);
        var raw = mail.Raw.ToArray();
        var item = (InboxItemReceived)Assert.Single(Logged<InboxItemReceived>(rig.Kernel)).Event;
        Assert.Equal(
            (InboundKinds.TooLarge, InboundMediaTypes.Message, InboundMailWorker.MessageFileName, Sha(raw), InboxLimits.MaxMessageBytes + 1, (string?)Sha(raw)),
            (item.Kind, item.MediaType, item.FileName, item.ContentSha256, item.Length, item.Provenance.MessageSha256));
        Assert.Empty(rig.Blobs.Blobs);
        Assert.Equal(0, await rig.WaitingAsync());
    }

    [Fact]
    public async Task IN50_a_message_of_exactly_30_MiB_is_read_as_usual()
    {
        var rig = new MailboxRig();
        var mail = WithRawOf(InboxLimits.MaxMessageBytes, Pdf());
        rig.Provider.Deliver(mail);

        var outcomes = await rig.PollAsync();

        Assert.Equal((InboxOutcomeKind.Received, "invoice-a-1001.pdf"), (Assert.Single(outcomes).Kind, outcomes[0].FileName));
        Assert.True(await rig.Content.ExistsAsync(Tenant, Company, Sha(mail.Raw.ToArray()), Ct));
    }

    [Fact]
    public void IN50_the_command_accepts_a_too_large_message_beyond_the_file_limit_from_the_mailbox_only()
    {
        var raw = Encoding.ASCII.GetBytes("stand-in for a large message");
        var tooLarge = FromMail(raw, fileName: "message.eml", mediaType: InboundMediaTypes.Message, kind: InboundKinds.TooLarge) with { Length = InboxLimits.MaxMessageBytes + 1 };

        var accepted = InboxScenario().As(Mailbox).When(tooLarge);
        Assert.Equal(InboxLimits.MaxMessageBytes + 1, Assert.IsType<InboxItemReceived>(Assert.Single(accepted.Executed.Events).Event).Length);

        InboxScenario().When(Upload(P1, kind: InboundKinds.TooLarge) with { Length = InboxLimits.MaxBytes + 1 }).ThenRefused(InboxErrors.ClassificationInvalid, "kind");
        InboxScenario().As(Mailbox).When(FromMail(P1) with { Length = InboxLimits.MaxBytes + 1 }).ThenRefused(InboxErrors.LengthInvalid, "length");
    }
}
