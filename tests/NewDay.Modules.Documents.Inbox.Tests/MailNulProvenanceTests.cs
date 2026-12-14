using NewDay.Kernel;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// Issue #201 (kernel hardening), orchestrator decision 3, the mailbox: a sender's attachment name and Message-ID are text
/// from outside that reach the provenance of <c>inbox.receive</c>. The attachment name is cleaned of control characters
/// before it becomes the item's file name and the file's label (spec IN42), and the Message-ID only ever reaches the
/// provenance as its SHA-256 (agent-redaction decision 8), so a U+0000 in either never reaches a provenance member and
/// the mail is received, not retried as a failure.
/// </summary>
public sealed class MailNulProvenanceTests
{
    [Theory]
    [InlineData("in\0voice.pdf", "invoice.pdf")]
    [InlineData("invoice.pdf\0", "invoice.pdf")]
    [InlineData("\0", "attachment")]
    [InlineData("\0\0.pdf", ".pdf")]
    public async Task A_NUL_in_an_attachment_name_is_cleaned_out_of_the_item_and_the_label(string name, string kept)
    {
        // [SCENARIO] #201 decision 3 with IN42: the label is the cleaned name, the same as the item's file name.
        var rig = new MailboxRig();
        rig.Provider.Deliver(Mail(attachments: Pdf(name: name)));

        var outcome = Assert.Single(await rig.PollAsync());

        Assert.Equal((InboxOutcomeKind.Received, kept), (outcome.Kind, outcome.FileName));
        var audit = Assert.Single(rig.Kernel.Audit);
        var file = Assert.Single(audit.Provenance.Sources, s => s.Kind == "file");
        Assert.Equal(kept, file.Label);
        Assert.Equal(kept, Assert.IsType<InboxItemReceived>(Assert.Single(Logged<InboxItemReceived>(rig.Kernel)).Event).FileName);
    }

    [Fact]
    public async Task A_message_id_with_a_NUL_is_unparseable_and_the_email_source_falls_back_to_the_raw_mail_hash()
    {
        // [SCENARIO] #201 decision 3 with IN48: the Message-ID is refused as unparseable, so the e-mail source's id is
        // sha256: and the hash of the raw message (SourceIds.OfEmail without a Message-ID), never the header.
        const string messageId = "<a\0b@vendor.example>";
        var rig = new MailboxRig();
        rig.Provider.Deliver(Mail(messageId: messageId, attachments: Pdf()));

        var outcome = Assert.Single(await rig.PollAsync());

        Assert.Equal(InboxOutcomeKind.Received, outcome.Kind);
        var audit = Assert.Single(rig.Kernel.Audit);
        var email = Assert.Single(audit.Provenance.Sources, s => s.Kind == SourceIds.Email);
        Assert.Equal("sha256:" + Sha(RawMessage(messageId)), email.Id);
        Assert.All(audit.Provenance.Sources, s => Assert.False(ProvenanceText.HasNul(s.Id) || ProvenanceText.HasNul(s.Label) || ProvenanceText.HasNul(s.ContentHash)));
    }
}
