using System.Text;
using NewDay.Localization.EU;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// Spec IN55 and IN56 (re-review of 968d556): anything above the 25 MiB file limit that a mail brings is a
/// <c>too-large</c> item, never stored and never lost; bank statement classification parses at most 5 MiB and
/// classifies a larger statement-rooted file by its root alone.
/// </summary>
public sealed class TooLargeAndStatementTests
{
    private static InboundMail WithRawOf(long bytes, params InboundMailAttachment[] attachments)
    {
        var head = RawMessage();
        var raw = new byte[bytes];
        head.CopyTo(raw, 0);
        raw.AsSpan(head.Length).Fill((byte)'A');
        return Mail(attachments: attachments) with { Raw = raw };
    }

    private static InboundMailAttachment Docx() =>
        new("contract.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "PK\u0003\u0004 a word document"u8.ToArray());

    [Fact]
    public async Task IN55_a_27_MiB_mail_with_only_a_docx_is_one_too_large_item_and_nothing_is_stored()
    {
        // [SCENARIO] IN55
        var rig = new MailboxRig();
        var mail = WithRawOf(27L * 1024 * 1024, Docx());
        rig.Provider.Deliver(mail);

        var outcomes = await rig.PollAsync();

        Assert.Contains(outcomes, o => o.Kind == InboxOutcomeKind.Skipped && o.FileName == "contract.docx");
        var raw = mail.Raw.ToArray();
        var tooLarge = Assert.Single(outcomes, o => o.Kind == InboxOutcomeKind.TooLarge);
        Assert.Equal((InboundMailWorker.MessageFileName, (Guid?)ItemOf(raw)), (tooLarge.FileName, tooLarge.ItemId));
        var item = (InboxItemReceived)Assert.Single(Logged<InboxItemReceived>(rig.Kernel)).Event;
        Assert.Equal(
            (InboundKinds.TooLarge, InboundMediaTypes.Message, InboundMailWorker.MessageFileName, Sha(raw), (long)raw.Length, (string?)Sha(raw)),
            (item.Kind, item.MediaType, item.FileName, item.ContentSha256, item.Length, item.Provenance.MessageSha256));
        Assert.Equal((VendorAddress, M1Id), (item.Provenance.Sender, item.Provenance.MessageId));
        Assert.Empty(rig.Blobs.Blobs);
        Assert.Equal(0, await rig.WaitingAsync());
    }

    [Fact]
    public async Task IN55_a_raw_message_of_exactly_25_MiB_without_an_allowed_part_is_an_ordinary_stored_item()
    {
        var rig = new MailboxRig();
        var mail = WithRawOf(InboxLimits.MaxBytes, Docx());
        rig.Provider.Deliver(mail);

        await rig.PollAsync();

        var raw = mail.Raw.ToArray();
        var item = (InboxItemReceived)Assert.Single(Logged<InboxItemReceived>(rig.Kernel)).Event;
        Assert.Equal((InboundKinds.Other, InboundMediaTypes.Message, InboxLimits.MaxBytes), (item.Kind, item.MediaType, item.Length));
        Assert.True(await rig.Content.ExistsAsync(Tenant, Company, Sha(raw), Ct));
    }

    [Fact]
    public void IN55_the_command_takes_a_too_large_part_from_the_mailbox_only_and_only_above_the_file_limit()
    {
        var part = FromMail(P1, fileName: "huge.pdf", kind: InboundKinds.TooLarge) with { Length = InboxLimits.MaxBytes + 1 };

        var accepted = InboxScenario().As(Mailbox).When(part);
        var received = Assert.IsType<InboxItemReceived>(Assert.Single(accepted.Executed.Events).Event);
        Assert.Equal((InboundKinds.TooLarge, InboundMediaTypes.Pdf, InboxLimits.MaxBytes + 1), (received.Kind, received.MediaType, received.Length));

        InboxScenario().As(Mailbox).When(part with { Length = InboxLimits.MaxBytes }).ThenRefused(InboxErrors.LengthInvalid, "length");
        InboxScenario().When(Upload(P1, kind: InboundKinds.TooLarge) with { Length = InboxLimits.MaxBytes + 1 }).ThenRefused(InboxErrors.ClassificationInvalid, "kind");
    }

    // --- IN56 --------------------------------------------------------------------------------------

    /// <summary>A well-formed camt.053-rooted document of about <paramref name="bytes"/> bytes that is no valid statement.</summary>
    private static byte[] CamtRooted(int bytes)
    {
        var builder = new StringBuilder(bytes + 64)
            .Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?><Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:camt.053.001.02\"><BkToCstmrStmt>");
        while (builder.Length < bytes - 40)
        {
            builder.Append("<x/>");
        }

        return Encoding.ASCII.GetBytes(builder.Append("</BkToCstmrStmt></Document>").ToString());
    }

    private static long Allocated(Action action)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Fact]
    public void IN56_a_6_MiB_camt_rooted_file_is_classified_by_its_root_without_a_full_parse()
    {
        // [SCENARIO] IN56
        var content = CamtRooted(6 * 1024 * 1024);
        Assert.True(content.Length > InboxLimits.MaxStatementParseBytes);
        var classifiers = InboxClassifiers.Of(ClassifyingModules());
        classifiers.Classify("<warm-up/>"u8);
        InboundClassification? result = null;

        var allocated = Allocated(() => result = classifiers.Classify(content));

        Assert.Equal(new InboundClassification(InboundKinds.BankStatement, Camt053Format.FormatCode), result);
        Assert.True(allocated < 6L * content.Length, $"Classifying a {content.Length:N0}-byte statement-rooted file allocated {allocated:N0} bytes: it was parsed.");
    }

    [Fact]
    public void IN56_up_to_5_MiB_a_statement_is_parsed_so_a_camt_rooted_file_that_is_no_statement_is_other()
    {
        var content = CamtRooted(4 * 1024 * 1024);

        Assert.Equal(InboundClassification.Other, InboxClassifiers.Of(ClassifyingModules()).Classify(content));
        Assert.Equal(new InboundClassification(InboundKinds.BankStatement, Camt053Format.FormatCode), InboxClassifiers.Of(ClassifyingModules()).Classify(S1));
    }

    [Fact]
    public void IN56_the_parse_limit_is_5_MiB() => Assert.Equal(5 * 1024 * 1024, InboxLimits.MaxStatementParseBytes);
}
