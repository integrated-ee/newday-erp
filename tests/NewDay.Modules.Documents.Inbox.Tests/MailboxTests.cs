using System.Text;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>Spec section 4 (IN20-IN27): the mailbox worker over the local provider, and company addresses.</summary>
public sealed partial class MailboxTests
{
    private static async Task<int> WaitingAsync(MailboxRig rig) => (await rig.Provider.FetchAsync(CompanyAddress, Ct)).Count;

    [Fact]
    public async Task IN20_a_mail_with_a_pdf_becomes_one_item_with_mail_provenance_and_both_files_are_evidence()
    {
        // [SCENARIO] IN20
        var rig = new MailboxRig();
        rig.Provider.Deliver(Mail(attachments: Pdf()));
        var providerId = Assert.Single(await rig.Provider.FetchAsync(CompanyAddress, Ct)).ProviderId;

        var outcomes = await rig.PollAsync();

        var outcome = Assert.Single(outcomes);
        Assert.Equal((InboxOutcomeKind.Received, M1Id, "invoice-a-1001.pdf", (Guid?)ItemOf(P1)), (outcome.Kind, outcome.MessageId, outcome.FileName, outcome.ItemId));
        Assert.Equal(P1, await rig.Content.ReadAsync(Tenant, Company, Sha(P1), Ct));
        Assert.Equal(RawMessage(), await rig.Content.ReadAsync(Tenant, Company, Sha(RawMessage()), Ct));

        var received = Assert.Single(Logged<InboxItemReceived>(rig.Kernel));
        Assert.Equal(StreamOf(P1), received.Stream);
        Assert.Equal(
            Json(new InboxItemReceived(ItemOf(P1), Sha(P1), P1.Length, "invoice-a-1001.pdf", InboundMediaTypes.Pdf, InboundKinds.Other, null, MailProvenance())),
            Json(received.Event));
        // Spec IN51: the derived command id is keyed by the provider's id of the message, not its Message-ID.
        Assert.Equal(InboxIds.ReceiveCommandId(Tenant, Company, providerId, Sha(P1)), received.CommandId);
    }

    [Fact]
    public async Task PV102_the_inbound_mail_worker_vouches_for_the_message_and_the_file()
    {
        // [SCENARIO] PV102 (#368 re-review M-B): a trusted in-process worker vouches for its sources, so they reach the
        // policy variable `sources` (and lower a consequence class only through this flag); the scheduler does not.
        var rig = new MailboxRig();
        rig.Provider.Deliver(Mail(attachments: Pdf()));

        await rig.PollAsync();

        var audit = Assert.Single(rig.Kernel.Audit);
        Assert.True(audit.Provenance.Vouched, "The mailbox worker vouches for the message and the file it stored.");
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == "email");
    }

    [Fact]
    public async Task IN20_the_audit_names_the_system_actor_the_message_and_the_file()
    {
        var rig = new MailboxRig();
        rig.Provider.Deliver(Mail(attachments: Pdf()));

        await rig.PollAsync();

        var audit = Assert.Single(rig.Kernel.Audit);
        Assert.Equal(("inbox.receive", InboundMailWorker.Actor), (audit.CommandName, audit.Actor));
        Assert.Equal(new Actor("inbox.mailbox", ActorKind.System), InboundMailWorker.Actor);
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == "email" && s.Id == M1SourceId && s.ContentHash == "sha256:" + Sha(RawMessage()));
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == "file" && s.ContentHash == "sha256:" + Sha(P1) && s.Label == "invoice-a-1001.pdf");
    }

    [Fact]
    public async Task IN20_a_recorded_message_is_acknowledged()
    {
        var rig = new MailboxRig();
        rig.Provider.Deliver(Mail(attachments: Pdf()));

        await rig.PollAsync();

        Assert.Equal(0, await WaitingAsync(rig));
        Assert.Empty(await rig.PollAsync());
    }

    [Fact]
    public async Task IN21_a_part_not_allowed_is_skipped_and_a_part_over_25_MiB_is_a_too_large_item_not_stored()
    {
        // [SCENARIO] IN21, IN55: nothing is lost silently; a part above the file limit is recorded, never stored.
        var rig = new MailboxRig();
        var exe = new InboundMailAttachment("tool.exe", "application/pdf", Encoding.ASCII.GetBytes("MZ\u0090\u0000 this is a program"));
        var big = new byte[InboxLimits.MaxBytes + 1];
        "%PDF-1.7\n"u8.CopyTo(big);
        var huge = new InboundMailAttachment("huge.pdf", "application/pdf", big);
        rig.Provider.Deliver(Mail(attachments: [Pdf(), exe, huge]));

        var outcomes = await rig.PollAsync();

        Assert.Equal(
            [(InboxOutcomeKind.Received, "invoice-a-1001.pdf"), (InboxOutcomeKind.Skipped, "tool.exe"), (InboxOutcomeKind.TooLarge, "huge.pdf")],
            outcomes.Select(o => (o.Kind, o.FileName)).ToArray());
        Assert.Contains(outcomes[1].Errors!, e => e.Code == InboxErrors.MediaTypeNotAllowed);
        Assert.Equal(ItemOf(big), outcomes[2].ItemId);
        var items = Logged<InboxItemReceived>(rig.Kernel).Select(e => (InboxItemReceived)e.Event).ToArray();
        Assert.Equal(2, items.Length);
        var tooLarge = Assert.Single(items, i => i.Kind == InboundKinds.TooLarge);
        Assert.Equal(("huge.pdf", InboundMediaTypes.Pdf, Sha(big), InboxLimits.MaxBytes + 1, (string?)null), (tooLarge.FileName, tooLarge.MediaType, tooLarge.ContentSha256, tooLarge.Length, tooLarge.Format));
        Assert.False(await rig.Content.ExistsAsync(Tenant, Company, Sha(big), Ct));
        Assert.True(await rig.Content.ExistsAsync(Tenant, Company, Sha(RawMessage()), Ct));
        Assert.Equal(0, await WaitingAsync(rig));
    }

    [Fact]
    public async Task IN21_the_declared_type_of_an_attachment_is_never_trusted()
    {
        // A PNG declared as a PDF is recorded as a PNG.
        var rig = new MailboxRig();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        rig.Provider.Deliver(Mail(attachments: new InboundMailAttachment("scan.pdf", "application/pdf", png)));

        await rig.PollAsync();

        Assert.Equal(InboundMediaTypes.Png, ((InboxItemReceived)Assert.Single(Logged<InboxItemReceived>(rig.Kernel)).Event).MediaType);
    }

    [Fact]
    public async Task IN22_a_mail_without_attachments_becomes_one_item_for_the_raw_message()
    {
        // [SCENARIO] IN22
        var rig = new MailboxRig();
        rig.Provider.Deliver(Mail());

        var outcomes = await rig.PollAsync();

        var raw = RawMessage();
        Assert.Equal((InboxOutcomeKind.Received, "message.eml"), (Assert.Single(outcomes).Kind, outcomes[0].FileName));
        var received = (InboxItemReceived)Assert.Single(Logged<InboxItemReceived>(rig.Kernel)).Event;
        Assert.Equal(
            (ItemOf(raw), Sha(raw), (long)raw.Length, "message.eml", InboundMediaTypes.Message, InboundKinds.Other, (string?)null, Sha(raw)),
            (received.ItemId, received.ContentSha256, received.Length, received.FileName, received.MediaType, received.Kind, received.Format, received.Provenance.MessageSha256));
    }

    [Fact]
    public async Task IN22_a_mail_whose_only_attachment_is_not_allowed_also_becomes_a_raw_message_item()
    {
        var rig = new MailboxRig();
        rig.Provider.Deliver(Mail(attachments: new InboundMailAttachment("archive.zip", "application/zip", "PK\u0003\u0004zip"u8.ToArray())));

        var outcomes = await rig.PollAsync();

        Assert.Contains(outcomes, o => o.Kind == InboxOutcomeKind.Skipped && o.FileName == "archive.zip");
        Assert.Contains(outcomes, o => o.Kind == InboxOutcomeKind.Received && o.FileName == "message.eml");
        Assert.Equal(InboundMediaTypes.Message, ((InboxItemReceived)Assert.Single(Logged<InboxItemReceived>(rig.Kernel)).Event).MediaType);
    }

    [Fact]
    public async Task IN23_the_same_file_in_another_mail_is_a_duplicate_and_the_mail_is_acknowledged()
    {
        // [SCENARIO] IN23
        var rig = new MailboxRig();
        rig.Provider.Deliver(Mail(attachments: Pdf()));
        await rig.PollAsync();
        rig.Provider.Deliver(Mail("<m2@vendor.example>", attachments: Pdf(name: "resent.pdf")));

        var outcomes = await rig.PollAsync();

        var outcome = Assert.Single(outcomes);
        Assert.Equal((InboxOutcomeKind.Duplicate, "<m2@vendor.example>", (Guid?)ItemOf(P1)), (outcome.Kind, outcome.MessageId, outcome.ItemId));
        Assert.Single(Logged<InboxItemReceived>(rig.Kernel));
        Assert.Equal(0, await WaitingAsync(rig));
    }

    [Fact]
    public async Task IN24_a_failure_while_recording_leaves_the_mail_listed_and_the_next_poll_records_it_once()
    {
        // [SCENARIO] IN24
        var rig = MailboxRig.Failing(failures: 1);
        rig.Provider.Deliver(Mail(attachments: Pdf()));

        var first = await rig.PollAsync();

        Assert.Equal(InboxOutcomeKind.Retry, Assert.Single(first).Kind);
        Assert.Empty(Logged<InboxItemReceived>(rig.Kernel));
        Assert.Equal(1, await WaitingAsync(rig));

        var second = await rig.PollAsync();

        Assert.Equal((InboxOutcomeKind.Received, (Guid?)ItemOf(P1)), (Assert.Single(second).Kind, second[0].ItemId));
        Assert.Single(Logged<InboxItemReceived>(rig.Kernel));
        Assert.Equal(0, await WaitingAsync(rig));
    }

    [Fact]
    public async Task IN24_a_message_listed_again_after_its_item_committed_never_makes_a_second_item()
    {
        // The acknowledgement was lost: the provider lists the message again.
        var rig = new MailboxRig();
        var mail = Mail(attachments: Pdf());
        rig.Provider.Deliver(mail);
        await rig.PollAsync();
        rig.Provider.Deliver(mail);

        var again = await rig.PollAsync();

        Assert.Contains(Assert.Single(again).Kind, new[] { InboxOutcomeKind.Duplicate, InboxOutcomeKind.Received });
        Assert.Equal(ItemOf(P1), again[0].ItemId);
        Assert.Single(Logged<InboxItemReceived>(rig.Kernel));
        Assert.Single(rig.Kernel.Audit);
        Assert.Equal(0, await WaitingAsync(rig));
    }

    [Fact]
    public async Task IN25_structured_files_are_classified_and_nothing_is_handed_on()
    {
        // [SCENARIO] IN25
        var rig = new MailboxRig();
        rig.Provider.Deliver(Mail(attachments:
        [
            new InboundMailAttachment("a-1001.xml", "text/xml", U1),
            new InboundMailAttachment("statement.xml", "application/octet-stream", S1),
        ]));

        await rig.PollAsync();

        var received = Logged<InboxItemReceived>(rig.Kernel).Select(e => (InboxItemReceived)e.Event).ToArray();
        Assert.Equal(
            [("a-1001.xml", InboundKinds.EInvoice, (string?)"peppol-bis-billing-3", InboundMediaTypes.Xml), ("statement.xml", InboundKinds.BankStatement, "camt.053", InboundMediaTypes.Xml)],
            received.Select(r => (r.FileName, r.Kind, r.Format, r.MediaType)).ToArray());
        Assert.All(rig.Kernel.Log, e => Assert.StartsWith("inbox.", e.ContractName, StringComparison.Ordinal));
        Assert.All(rig.Kernel.Audit, a => Assert.Equal("inbox.receive", a.CommandName));
    }

    [Fact]
    public async Task IN20_each_company_polls_only_its_own_address()
    {
        var rig = new MailboxRig();
        rig.Provider.Deliver(Mail(to: "invoices.other-ou-123456@in.localhost", attachments: Pdf()));

        Assert.Empty(await rig.PollAsync());
        Assert.Empty(rig.Kernel.Log);
    }

    // --- IN26 / IN52: addresses -----------------------------------------------------------------

    private static readonly InboxAddressOptions Options = new();

    private static readonly TenantId OtherTenant = new(new Guid("00000000-0000-0000-0000-0000000000a2"));

    [Fact]
    public void IN26_an_address_is_stable_per_company_and_distinct_between_companies_of_one_name()
    {
        // [SCENARIO] IN26, IN52
        var a = InboxAddresses.For(Tenant, Company, "Demo OÜ", Options);

        Assert.Equal(a, InboxAddresses.For(Tenant, Company, "Demo OÜ", Options));
        Assert.NotEqual(a, InboxAddresses.For(Tenant, OtherCompany, "Demo OÜ", Options));
        Assert.Matches(AddressShape("demo-ou"), a);
    }

    [Fact]
    public void IN52_the_same_name_and_company_id_in_two_tenants_get_different_addresses()
    {
        // Company ids can repeat across tenants (the dev demo company has one fixed id); the domain is shared.
        var mine = InboxAddresses.For(Tenant, Company, "Demo OÜ", Options);
        var theirs = InboxAddresses.For(OtherTenant, Company, "Demo OÜ", Options);

        Assert.NotEqual(mine, theirs);
        Assert.NotEqual(InboxAddresses.Suffix(Tenant, Company), InboxAddresses.Suffix(OtherTenant, Company));
    }

    [Fact]
    public void IN52_the_suffix_is_twelve_hex_digits_of_tenant_and_company_and_never_of_the_name()
    {
        var suffix = InboxAddresses.Suffix(Tenant, Company);

        Assert.Matches("^[0-9a-f]{12}$", suffix);
        Assert.Equal(suffix, InboxAddresses.Suffix(Tenant, Company));
        Assert.EndsWith("-" + suffix + "@in.localhost", InboxAddresses.For(Tenant, Company, "Demo OÜ", Options), StringComparison.Ordinal);
        Assert.EndsWith("-" + suffix + "@in.localhost", InboxAddresses.For(Tenant, Company, "Renamed AS", Options), StringComparison.Ordinal);
        Assert.EndsWith("-" + suffix + "@in.localhost", InboxAddresses.For(Tenant, Company, "!!!", Options), StringComparison.Ordinal);
    }

    [Fact]
    public void IN26_names_are_folded_to_lowercase_ascii_words_joined_by_hyphens()
    {
        Assert.Matches(AddressShape("oun-sokolaad-as"), InboxAddresses.For(Tenant, Company, "Õun & Šokolaad AS", Options));
        Assert.Matches(AddressShape("zuri-aou-ltd"), InboxAddresses.For(Tenant, Company, "  Žuri -- ÄÖÜ  Ltd. ", Options));
        Assert.Matches(AddressShape("company"), InboxAddresses.For(Tenant, Company, "!!!", Options));
    }

    [Fact]
    public void IN26_prefix_and_domain_come_from_configuration_and_the_local_part_stays_within_64_characters()
    {
        var custom = InboxAddresses.For(Tenant, Company, "Demo OÜ", new InboxAddressOptions("purchases", "in.example.test"));
        Assert.Matches("^purchases\\.demo-ou-[0-9a-f]{12}@in\\.example\\.test$", custom);

        var longName = string.Concat(Enumerable.Repeat("Väga Pika Nimega Ettevõte ", 8));
        var address = InboxAddresses.For(Tenant, Company, longName, Options);
        var local = address[..address.IndexOf('@', StringComparison.Ordinal)];
        Assert.True(local.Length <= 64, $"'{local}' has {local.Length} characters.");
        Assert.Matches("^invoices\\.[a-z0-9]+(-[a-z0-9]+)*-[0-9a-f]{12}$", local);
        Assert.DoesNotContain("--", local, StringComparison.Ordinal);
    }

    private static Regex AddressShape(string slug) => new($"^invoices\\.{Regex.Escape(slug)}-[0-9a-f]{{12}}@in\\.localhost$", RegexOptions.CultureInvariant);

    // --- IN27: the local provider ----------------------------------------------------------------

    [Fact]
    public async Task IN27_the_local_provider_lists_a_message_until_it_is_acknowledged_and_only_for_its_address()
    {
        // [SCENARIO] IN27
        var provider = new LocalInboundMailProvider();
        var m1 = Mail(attachments: Pdf());
        var m2 = Mail("<m2@vendor.example>");
        provider.Deliver(m1);
        provider.Deliver(m2);

        Assert.Equal([M1Id, "<m2@vendor.example>"], (await provider.FetchAsync(CompanyAddress, Ct)).Select(m => m.MessageId).ToArray());
        Assert.Equal([M1Id, "<m2@vendor.example>"], (await provider.FetchAsync(CompanyAddress.ToUpperInvariant(), Ct)).Select(m => m.MessageId).ToArray());
        Assert.Empty(await provider.FetchAsync("invoices.other-ou-123456@in.localhost", Ct));

        var listed = await provider.FetchAsync(CompanyAddress, Ct);
        await provider.AcknowledgeAsync(CompanyAddress, listed[0].ProviderId, Ct);

        var left = Assert.Single(await provider.FetchAsync(CompanyAddress, Ct));
        Assert.Equal(("<m2@vendor.example>", listed[1].ProviderId), (left.MessageId, left.ProviderId));
    }
}
