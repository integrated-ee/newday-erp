using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>Spec section 1 (IN1-IN9): <c>inbox.receive</c>. Every scenario is simulated and executed (design rule 3).</summary>
public sealed class ReceiveTests
{
    [Fact]
    public void IN1_an_upload_becomes_a_new_item_with_its_derived_id_and_upload_provenance()
    {
        // [SCENARIO] IN1
        var command = Upload(P1);

        InboxScenario().When(command)
            .ThenEvents(new InboxItemReceived(ItemOf(P1), Sha(P1), P1.Length, "p1.pdf", InboundMediaTypes.Pdf, InboundKinds.Other, null, UploadProvenance()))
            .ThenState(StreamOf(P1), new InboxItemState(
                ItemOf(P1), Sha(P1), P1.Length, "p1.pdf", InboundMediaTypes.Pdf, InboundKinds.Other, null, UploadProvenance(), InboxItemStatus.New, null, null));
    }

    [Fact]
    public void IN1_the_item_is_written_to_its_content_addressed_stream()
    {
        var result = InboxScenario().When(Upload(P1));

        var emitted = Assert.Single(result.Executed.Events);
        Assert.Equal(StreamOf(P1), emitted.Stream);
        Assert.Equal($"inbox.item/{Company.Value:D}:{ItemOf(P1):D}", emitted.Stream.ToString());
    }

    [Fact]
    public void IN1_the_item_id_is_derived_from_tenant_company_and_hash_and_nothing_else()
    {
        var id = InboxIds.Item(Tenant, Company, Sha(P1));

        Assert.Equal(id, InboxIds.Item(Tenant, Company, Sha(P1)));
        Assert.NotEqual(id, InboxIds.Item(Tenant, OtherCompany, Sha(P1)));
        Assert.NotEqual(id, InboxIds.Item(new TenantId(Guid.NewGuid()), Company, Sha(P1)));
        Assert.NotEqual(id, InboxIds.Item(Tenant, Company, Sha(P2)));
        Assert.Equal(8, id.Version); // a derived id (RFC 9562 version 8), which clients can never choose
    }

    [Fact]
    public void IN2_a_mail_attachment_records_the_full_mail_provenance_as_given()
    {
        // [SCENARIO] IN2
        InboxScenario().As(Mailbox).When(FromMail(P1))
            .ThenEvents(new InboxItemReceived(ItemOf(P1), Sha(P1), P1.Length, "invoice-a-1001.pdf", InboundMediaTypes.Pdf, InboundKinds.Other, null, MailProvenance()));
    }

    [Fact]
    public void IN2_the_received_time_is_the_commands_not_the_kernels_clock()
    {
        var later = new DateTimeOffset(2026, 11, 7, 8, 30, 0, TimeSpan.Zero);

        var result = InboxScenario().As(Mailbox).When(FromMail(P1, receivedAt: later));

        var received = Assert.IsType<InboxItemReceived>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal(later, received.Provenance.ReceivedAt);
    }

    [Fact]
    public void IN3_failed_mail_authentication_is_recorded_not_refused()
    {
        // [SCENARIO] IN3: results are provenance; policies match on them later, the handler never decides on them.
        var failed = new MailAuthentication(MailAuthResult.Fail, MailAuthResult.None, MailAuthResult.Fail);

        InboxScenario().As(Mailbox).When(FromMail(P1, authentication: failed))
            .ThenEvents(new InboxItemReceived(ItemOf(P1), Sha(P1), P1.Length, "invoice-a-1001.pdf", InboundMediaTypes.Pdf, InboundKinds.Other, null, MailProvenance(failed)));
    }

    [Fact]
    public void IN4_the_same_bytes_again_are_refused_as_a_duplicate_whatever_the_channel_or_name()
    {
        // [SCENARIO] IN4
        InboxScenario().GivenExecuted(Upload(P1))
            .When(Upload(P1, fileName: "copy.pdf"))
            .ThenRefused(InboxErrors.Duplicate, "contentSha256");

        InboxScenario().GivenExecuted(Upload(P1))
            .As(Mailbox)
            .When(FromMail(P1, fileName: "other-name.pdf"))
            .ThenRefused(InboxErrors.Duplicate, "contentSha256");
    }

    [Fact]
    public void IN4_the_duplicate_refusal_names_the_existing_item()
    {
        var result = InboxScenario().GivenExecuted(Upload(P1)).When(Upload(P1, fileName: "copy.pdf"));

        var error = Assert.Single(result.Executed.Errors, e => e.Code == InboxErrors.Duplicate);
        Assert.Contains(ItemOf(P1).ToString("D"), error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IN4_a_retry_with_the_same_command_id_is_a_kernel_duplicate_and_writes_no_second_event()
    {
        var kernel = NewKernel();
        var command = Upload(P1);
        Given(kernel, Person, command);

        var retry = kernel.Execute(Person, CommandPlan.Of(command));

        Assert.True(retry.Duplicate, Json(retry));
        Assert.Single(Logged<InboxItemReceived>(kernel));
    }

    [Fact]
    public void IN4_a_different_file_is_another_item()
    {
        var kernel = NewKernel();
        Given(kernel, Person, Upload(P1), Upload(P2, fileName: "p2.pdf"));

        Assert.Equal(
            [StreamOf(P1).ToString(), StreamOf(P2).ToString()],
            Logged<InboxItemReceived>(kernel).Select(e => e.Stream.ToString()).ToArray());
    }

    [Theory]
    [InlineData("dismiss")]
    [InlineData("complete")]
    public void IN5_evidence_is_kept_once_even_after_the_item_was_handled(string handled)
    {
        // [SCENARIO] IN5
        Command handle = handled == "dismiss" ? new DismissInboxItem(Id(), ItemOf(P1), "spam") : new CompleteInboxItem(Id(), ItemOf(P1));

        InboxScenario().GivenExecuted(Upload(P1), handle)
            .When(Upload(P1, fileName: "again.pdf"))
            .ThenRefused(InboxErrors.Duplicate, "contentSha256");
    }

    [Fact]
    public void IN6_another_company_of_the_tenant_may_receive_the_same_bytes()
    {
        // [SCENARIO] IN6
        var kernel = NewKernel();
        Given(kernel, Person, Upload(P1));
        var companyB = Person with { Company = OtherCompany };

        var result = kernel.Execute(companyB, CommandPlan.Of(Upload(P1)));

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        var received = Logged<InboxItemReceived>(kernel);
        Assert.Equal(2, received.Length);
        Assert.Equal(StreamOf(P1, OtherCompany), received[1].Stream);
        Assert.Equal(ItemOf(P1, OtherCompany), ((InboxItemReceived)received[1].Event).ItemId);
        Assert.NotEqual(ItemOf(P1), ItemOf(P1, OtherCompany));
    }

    // --- IN7: validation --------------------------------------------------------------------------

    private static readonly Dictionary<string, Func<ReceiveInboundFile>> Invalid = new(StringComparer.Ordinal)
    {
        ["hash-short"] = () => Upload(P1) with { ContentSha256 = Sha(P1)[..63] },
        ["hash-upper"] = () => Upload(P1) with { ContentSha256 = Sha(P1).ToUpperInvariant() },
        ["hash-not-hex"] = () => Upload(P1) with { ContentSha256 = new string('g', 64) },
        ["length-zero"] = () => Upload(P1) with { Length = 0 },
        ["length-negative"] = () => Upload(P1) with { Length = -1 },
        ["length-over"] = () => Upload(P1) with { Length = InboxLimits.MaxBytes + 1 },
        ["name-empty"] = () => Upload(P1, fileName: ""),
        ["name-blank"] = () => Upload(P1, fileName: "   "),
        ["name-long"] = () => Upload(P1, fileName: new string('a', 252) + ".pdf"),
        ["name-slash"] = () => Upload(P1, fileName: "dir/a.pdf"),
        ["name-backslash"] = () => Upload(P1, fileName: "dir\\a.pdf"),
        ["name-dots"] = () => Upload(P1, fileName: ".."),
        ["name-control"] = () => Upload(P1, fileName: "a\u0007.pdf"),
        ["type-zip"] = () => Upload(P1, mediaType: "application/zip"),
        ["type-message-upload"] = () => Upload(P1, mediaType: InboundMediaTypes.Message),
        ["type-declared-html"] = () => Upload(P1, mediaType: "text/html"),
        ["at-offset"] = () => Upload(P1, receivedAt: new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.FromHours(2))),
    };

    [Theory]
    [InlineData("hash-short", InboxErrors.Sha256Invalid, "contentSha256")]
    [InlineData("hash-upper", InboxErrors.Sha256Invalid, "contentSha256")]
    [InlineData("hash-not-hex", InboxErrors.Sha256Invalid, "contentSha256")]
    [InlineData("length-zero", InboxErrors.LengthInvalid, "length")]
    [InlineData("length-negative", InboxErrors.LengthInvalid, "length")]
    [InlineData("length-over", InboxErrors.LengthInvalid, "length")]
    [InlineData("name-empty", InboxErrors.FileNameInvalid, "fileName")]
    [InlineData("name-blank", InboxErrors.FileNameInvalid, "fileName")]
    [InlineData("name-long", InboxErrors.FileNameInvalid, "fileName")]
    [InlineData("name-slash", InboxErrors.FileNameInvalid, "fileName")]
    [InlineData("name-backslash", InboxErrors.FileNameInvalid, "fileName")]
    [InlineData("name-dots", InboxErrors.FileNameInvalid, "fileName")]
    [InlineData("name-control", InboxErrors.FileNameInvalid, "fileName")]
    [InlineData("type-zip", InboxErrors.MediaTypeNotAllowed, "mediaType")]
    [InlineData("type-message-upload", InboxErrors.MediaTypeNotAllowed, "mediaType")]
    [InlineData("type-declared-html", InboxErrors.MediaTypeNotAllowed, "mediaType")]
    [InlineData("at-offset", InboxErrors.ReceivedAtInvalid, "receivedAt")]
    public void IN7_a_malformed_receive_is_refused_and_writes_nothing(string invalid, string code, string field)
    {
        // [SCENARIO] IN7
        var result = InboxScenario().When(Invalid[invalid]()).ThenRefused(code, field);

        Assert.Empty(result.Kernel.Log);
    }

    [Fact]
    public void IN7_a_file_of_exactly_the_limit_is_accepted() =>
        InboxScenario().When(Upload(P1) with { Length = InboxLimits.MaxBytes })
            .ThenEvents(new InboxItemReceived(ItemOf(P1), Sha(P1), InboxLimits.MaxBytes, "p1.pdf", InboundMediaTypes.Pdf, InboundKinds.Other, null, UploadProvenance()));

    [Theory]
    [InlineData(InboundMediaTypes.Pdf)]
    [InlineData(InboundMediaTypes.Xml)]
    [InlineData(InboundMediaTypes.Csv)]
    [InlineData(InboundMediaTypes.Png)]
    [InlineData(InboundMediaTypes.Jpeg)]
    [InlineData(InboundMediaTypes.Tiff)]
    public void IN7_every_allowed_media_type_is_accepted_on_an_upload(string mediaType)
    {
        var result = InboxScenario().When(Upload(P1, mediaType: mediaType));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.Equal(mediaType, Assert.IsType<InboxItemReceived>(Assert.Single(result.Executed.Events).Event).MediaType);
    }

    [Fact]
    public void IN7_a_raw_message_is_accepted_from_the_mailbox()
    {
        var raw = RawMessage();
        var command = FromMail(raw, fileName: "message.eml", mediaType: InboundMediaTypes.Message) with { MessageSha256 = Sha(raw) };

        var result = InboxScenario().As(Mailbox).When(command);

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    // --- IN8: provenance per channel --------------------------------------------------------------

    private static readonly Dictionary<string, Func<ReceiveInboundFile>> BadProvenance = new(StringComparer.Ordinal)
    {
        ["mail-no-sender"] = () => FromMail(P1) with { Sender = null },
        ["mail-blank-sender"] = () => FromMail(P1) with { Sender = " " },
        ["mail-sender-no-at"] = () => FromMail(P1) with { Sender = "billing.vendor.example" },
        ["mail-sender-two-at"] = () => FromMail(P1) with { Sender = "a@b@vendor.example" },
        ["mail-sender-space"] = () => FromMail(P1) with { Sender = "bill ing@vendor.example" },
        ["mail-sender-no-domain"] = () => FromMail(P1) with { Sender = "billing@" },
        ["mail-no-recipient"] = () => FromMail(P1) with { Recipient = null },
        ["mail-no-message-id"] = () => FromMail(P1) with { MessageId = null },
        ["mail-no-message-hash"] = () => FromMail(P1) with { MessageSha256 = null },
        ["mail-bad-message-hash"] = () => FromMail(P1) with { MessageSha256 = "abc" },
        ["mail-no-authentication"] = () => FromMail(P1) with { Authentication = null },
        ["upload-sender"] = () => Upload(P1) with { Sender = VendorAddress },
        ["upload-recipient"] = () => Upload(P1) with { Recipient = CompanyAddress },
        ["upload-message-hash"] = () => Upload(P1) with { MessageSha256 = Sha(P1) },
        ["upload-authentication"] = () => Upload(P1) with { Authentication = AllPass },
    };

    [Theory]
    [InlineData("mail-no-sender", "sender")]
    [InlineData("mail-blank-sender", "sender")]
    [InlineData("mail-sender-no-at", "sender")]
    [InlineData("mail-sender-two-at", "sender")]
    [InlineData("mail-sender-space", "sender")]
    [InlineData("mail-sender-no-domain", "sender")]
    [InlineData("mail-no-recipient", "recipient")]
    [InlineData("mail-no-message-id", "messageId")]
    [InlineData("mail-no-message-hash", "messageSha256")]
    [InlineData("mail-bad-message-hash", "messageSha256")]
    [InlineData("mail-no-authentication", "authentication")]
    [InlineData("upload-sender", "sender")]
    [InlineData("upload-recipient", "recipient")]
    [InlineData("upload-message-hash", "messageSha256")]
    [InlineData("upload-authentication", "authentication")]
    public void IN8_provenance_must_fit_the_channel(string invalid, string field)
    {
        // [SCENARIO] IN8
        var result = InboxScenario().As(Mailbox).When(BadProvenance[invalid]()).ThenRefused(InboxErrors.ProvenanceInvalid, field);

        Assert.Empty(result.Kernel.Log);
    }

    [Fact]
    public void IN8_a_file_drop_may_carry_a_drop_id_but_no_mail_authentication()
    {
        var drop = Upload(P1) with { Channel = InboundChannel.FileDrop, MessageId = "drop-7" };

        var accepted = InboxScenario().When(drop);
        Assert.True(accepted.Executed.Committed, Json(accepted.Executed.Errors));
        var provenance = Assert.IsType<InboxItemReceived>(Assert.Single(accepted.Executed.Events).Event).Provenance;
        Assert.Equal((InboundChannel.FileDrop, "drop-7", (MailAuthentication?)null), (provenance.Channel, provenance.MessageId, provenance.Authentication));

        InboxScenario().When(drop with { Authentication = AllPass }).ThenRefused(InboxErrors.ProvenanceInvalid, "authentication");
    }

    // --- IN9: classification ----------------------------------------------------------------------

    [Theory]
    [InlineData(InboundKinds.EInvoice, null, "format")]
    [InlineData(InboundKinds.BankStatement, "", "format")]
    [InlineData(InboundKinds.Other, "x", "format")]
    [InlineData("E Invoice", "peppol-bis-billing-3", "kind")]
    [InlineData("", null, "kind")]
    public void IN9_kind_and_format_must_fit_together(string kind, string? format, string field)
    {
        // [SCENARIO] IN9
        InboxScenario().When(Upload(P1, kind: kind, format: format)).ThenRefused(InboxErrors.ClassificationInvalid, field);
    }

    [Fact]
    public void IN9_a_classified_file_keeps_its_kind_and_format()
    {
        InboxScenario().When(Upload(S1, fileName: "statement.xml", mediaType: InboundMediaTypes.Xml, kind: InboundKinds.BankStatement, format: "camt.053"))
            .ThenEvents(new InboxItemReceived(ItemOf(S1), Sha(S1), S1.Length, "statement.xml", InboundMediaTypes.Xml, InboundKinds.BankStatement, "camt.053", UploadProvenance()));
    }

    [Fact]
    public void IN1_receiving_posts_nothing_and_draws_no_number()
    {
        var result = InboxScenario().When(Upload(P1));

        Assert.Empty(result.Executed.JournalEntries);
        Assert.Empty(result.Executed.Steps.SelectMany(s => s.Numbers));
    }
}
