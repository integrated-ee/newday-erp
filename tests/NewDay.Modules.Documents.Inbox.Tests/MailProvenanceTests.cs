using NewDay.Kernel;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// Spec IN47, IN48 and IN51 (review of 4db6de1): message ids are restricted, a mail whose sender or message id cannot be
/// parsed still arrives (nothing arrives silently), and messages are acknowledged by the provider's own id.
/// </summary>
public sealed class MailProvenanceTests
{
    // --- IN47: the message id rule at the command ----------------------------------------------

    [Theory]
    [InlineData("<a\u0000b@vendor.example>")]
    [InlineData("<a\r\nb@vendor.example>")]
    [InlineData("<a b@vendor.example>")]
    [InlineData("<a\tb@vendor.example>")]
    [InlineData("<a\u0085b@vendor.example>")]
    [InlineData("<a​b@vendor.example>")]
    public void IN47_a_message_id_with_control_characters_or_whitespace_is_refused(string messageId)
    {
        // [SCENARIO] IN47
        var result = InboxScenario().As(Mailbox).When(FromMail(P1) with { MessageId = messageId }).ThenRefused(InboxErrors.ProvenanceInvalid, "messageId");

        Assert.Empty(result.Kernel.Log);
    }

    [Fact]
    public void IN47_a_message_id_of_255_characters_is_kept_and_256_is_refused()
    {
        var longest = "<" + new string('x', InboxLimits.MaxMessageIdLength - 2) + ">";
        var accepted = InboxScenario().As(Mailbox).When(FromMail(P1) with { MessageId = longest });
        Assert.Equal(longest, Assert.IsType<InboxItemReceived>(Assert.Single(accepted.Executed.Events).Event).Provenance.MessageId);

        InboxScenario().As(Mailbox).When(FromMail(P1) with { MessageId = longest + "x" }).ThenRefused(InboxErrors.ProvenanceInvalid, "messageId");
    }

    [Theory]
    [InlineData("\"john doe\"@vendor.example")]
    [InlineData("\"john\"@vendor.example")]
    [InlineData("<>")]
    [InlineData(".john@vendor.example")]
    [InlineData("jo..hn@vendor.example")]
    [InlineData("john@vendor..example")]
    public void IN47_a_sender_that_is_not_a_plain_address_is_refused_at_the_command(string sender) =>
        InboxScenario().As(Mailbox).When(FromMail(P1) with { Sender = sender }).ThenRefused(InboxErrors.ProvenanceInvalid, "sender");

    // --- IN48: unparseable provenance at the command -------------------------------------------

    [Fact]
    public void IN48_a_mail_with_an_unparseable_sender_is_received_with_the_sender_marked()
    {
        // [SCENARIO] IN48
        var command = FromMail(P1) with { Sender = null, Unparseable = [InboxProvenanceFields.Sender] };

        var result = InboxScenario().As(Mailbox).When(command);

        var provenance = Assert.IsType<InboxItemReceived>(Assert.Single(result.Executed.Events).Event).Provenance;
        Assert.Null(provenance.Sender);
        Assert.Equal([InboxProvenanceFields.Sender], provenance.Unparseable);
        Assert.Equal((CompanyAddress, M1Id), (provenance.Recipient, provenance.MessageId));
    }

    [Fact]
    public void IN48_sender_and_message_id_may_both_be_unparseable()
    {
        var command = FromMail(P1) with { Sender = null, MessageId = null, Unparseable = [InboxProvenanceFields.Sender, InboxProvenanceFields.MessageId] };

        var result = InboxScenario().As(Mailbox).When(command);

        var provenance = Assert.IsType<InboxItemReceived>(Assert.Single(result.Executed.Events).Event).Provenance;
        Assert.Equal((null, null), (provenance.Sender, provenance.MessageId));
        Assert.Equal([InboxProvenanceFields.MessageId, InboxProvenanceFields.Sender], provenance.Unparseable!.Order(StringComparer.Ordinal).ToArray());
    }

    private static readonly Dictionary<string, Func<ReceiveInboundFile>> BadUnparseable = new(StringComparer.Ordinal)
    {
        ["marked-but-given"] = () => FromMail(P1) with { Unparseable = [InboxProvenanceFields.Sender] },
        ["unknown-field"] = () => FromMail(P1) with { Unparseable = ["subject"] },
        ["twice"] = () => FromMail(P1) with { Sender = null, Unparseable = [InboxProvenanceFields.Sender, InboxProvenanceFields.Sender] },
        ["upload"] = () => Upload(P1) with { Unparseable = [InboxProvenanceFields.Sender] },
        ["file-drop"] = () => Upload(P1) with { Channel = InboundChannel.FileDrop, Unparseable = [InboxProvenanceFields.MessageId] },
    };

    [Theory]
    [InlineData("marked-but-given", "sender")]
    [InlineData("unknown-field", "unparseable")]
    [InlineData("twice", "unparseable")]
    [InlineData("upload", "unparseable")]
    [InlineData("file-drop", "unparseable")]
    public void IN48_unparseable_marks_must_fit(string invalid, string field) =>
        InboxScenario().As(Mailbox).When(BadUnparseable[invalid]()).ThenRefused(InboxErrors.ProvenanceInvalid, field);

    // --- IN48: the worker -----------------------------------------------------------------------

    private static InboundMail Raw(string messageId, string from) =>
        Mail(messageId, attachments: Pdf()) with { From = from };

    [Theory]
    [InlineData("", VendorAddress, null, "messageId")]
    [InlineData("<a b@vendor.example>", VendorAddress, null, "messageId")]
    [InlineData("<a\r\nInjected: yes@vendor.example>", VendorAddress, null, "messageId")]
    [InlineData("<a\u0000b@vendor.example>", VendorAddress, null, "messageId")]
    [InlineData(M1Id, "<>", "sender", null)]
    [InlineData(M1Id, "", "sender", null)]
    [InlineData(M1Id, "\"john doe\"@vendor.example", "sender", null)]
    [InlineData(M1Id, "john@", "sender", null)]
    [InlineData("", "<>", "sender", "messageId")]
    public async Task IN48_a_mail_with_unparseable_provenance_still_becomes_an_item(string messageId, string from, string? badSender, string? badMessageId)
    {
        var rig = new MailboxRig();
        rig.Provider.Deliver(Raw(messageId, from));

        var outcomes = await rig.PollAsync();

        Assert.Equal(InboxOutcomeKind.Received, Assert.Single(outcomes).Kind);
        var provenance = ((InboxItemReceived)Assert.Single(Logged<InboxItemReceived>(rig.Kernel)).Event).Provenance;
        string[] expected = [.. new[] { badSender, badMessageId }.OfType<string>()];
        Assert.Equal(expected.Order(StringComparer.Ordinal), (provenance.Unparseable ?? []).Order(StringComparer.Ordinal));
        Assert.Equal(badSender is null ? VendorAddress : null, provenance.Sender);
        Assert.Equal(badMessageId is null ? M1Id : null, provenance.MessageId);
        Assert.Equal((CompanyAddress, AllPass), (provenance.Recipient, provenance.Authentication));
        Assert.Equal(0, await rig.WaitingAsync());
    }

    [Fact]
    public async Task IN48_a_mail_with_parseable_provenance_marks_nothing()
    {
        var rig = new MailboxRig();
        rig.Provider.Deliver(Mail(attachments: Pdf()));

        await rig.PollAsync();

        var provenance = ((InboxItemReceived)Assert.Single(Logged<InboxItemReceived>(rig.Kernel)).Event).Provenance;
        Assert.True(provenance.Unparseable is null || provenance.Unparseable.Count == 0);
    }

    [Fact]
    public async Task IN48_an_unparseable_message_retried_before_acknowledgement_still_makes_one_item()
    {
        // The derived command id comes from the provider's id, so a broken Message-ID does not break idempotency.
        var rig = MailboxRig.Failing(failures: 1);
        rig.Provider.Deliver(Raw("", "<>"));

        await rig.PollAsync();
        await rig.PollAsync();

        Assert.Single(Logged<InboxItemReceived>(rig.Kernel));
        Assert.Equal(0, await rig.WaitingAsync());
    }

    // --- IN51: provider ids ---------------------------------------------------------------------

    [Fact]
    public async Task IN51_the_local_provider_gives_each_delivery_its_own_id_and_acknowledges_by_it()
    {
        // [SCENARIO] IN51
        var provider = new LocalInboundMailProvider();
        provider.Deliver(Mail(attachments: Pdf()));
        provider.Deliver(Mail(attachments: Pdf(P2, "p2.pdf"))); // the same Message-ID again (a resend)

        var listed = await provider.FetchAsync(CompanyAddress, Ct);

        Assert.Equal(2, listed.Count);
        Assert.All(listed, m => Assert.False(string.IsNullOrWhiteSpace(m.ProviderId)));
        Assert.NotEqual(listed[0].ProviderId, listed[1].ProviderId);

        await provider.AcknowledgeAsync(CompanyAddress, M1Id, Ct); // a Message-ID is not an acknowledgement key
        Assert.Equal(2, (await provider.FetchAsync(CompanyAddress, Ct)).Count);

        await provider.AcknowledgeAsync(CompanyAddress, listed[0].ProviderId, Ct);
        Assert.Equal(listed[1].ProviderId, Assert.Single(await provider.FetchAsync(CompanyAddress, Ct)).ProviderId);
    }

    [Fact]
    public async Task IN51_two_messages_with_one_message_id_are_two_messages()
    {
        var rig = new MailboxRig();
        rig.Provider.Deliver(Mail(attachments: Pdf()));
        rig.Provider.Deliver(Mail(attachments: Pdf(P2, "p2.pdf")));

        var outcomes = await rig.PollAsync();

        Assert.Equal(2, outcomes.Count(o => o.Kind == InboxOutcomeKind.Received));
        Assert.Equal(2, Logged<InboxItemReceived>(rig.Kernel).Length);
        Assert.Equal(0, await rig.WaitingAsync());
    }
}
