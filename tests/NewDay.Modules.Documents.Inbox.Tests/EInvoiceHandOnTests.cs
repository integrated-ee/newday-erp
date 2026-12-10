using NewDay.Kernel;
using NewDay.Localization.EU;
using NewDay.Modules.Purchasing;
using NewDay.Modules.EInvoicing;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>Spec docs/specs/slice-4/inbox-hand-on.md §1 (IN60-IN68): e-invoice items handed on to <c>e-invoice.receive</c>.</summary>
public sealed class EInvoiceHandOnTests
{
    [Fact]
    public void Test_data_D1x_is_classified_as_a_peppol_e_invoice_and_reads_back_as_D1()
    {
        // Guards the givens: the bytes the workers get are what the spec's test data says.
        var classification = InboxClassifiers.Of(HandOnModules()).Classify(D1x);
        var (format, read) = EInvoiceFormats.Read(D1x, EInvoiceProviders.Of(HandOnModules()).Formats);

        Assert.Equal(new InboundClassification(InboundKinds.EInvoice, PeppolBisBillingFormat.FormatCode), classification);
        Assert.Equal(PeppolBisBillingFormat.FormatCode, format);
        Assert.Equal(("A-1001", 421.60m, VendorVReg), (read.Invoice!.Number, read.Invoice.Totals.Payable, read.Invoice.Seller.RegistrationNumber));
        Assert.NotEqual(Sha(D1x), Sha(D2x));
    }

    [Fact]
    public void The_derived_ids_are_those_of_the_inbox_channel_with_the_item_id_as_message_id()
    {
        var item = Guid.NewGuid();

        Assert.Equal(EInvoiceInboundWorker.InboundId(Tenant, Company, "inbox", item.ToString("D")), EInvoiceInboxWorker.InboundId(Tenant, Company, item));
        Assert.Equal(EInvoiceInboundWorker.ReceiveCommandId(Tenant, Company, "inbox", item.ToString("D")), EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, item));
        Assert.NotEqual(EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, item), EInvoiceInboxWorker.ReceiveCommandId(Tenant, OtherCompany, item));
        Assert.Equal("inbox", EInvoiceInboxWorker.ChannelCode);
        Assert.Equal(new Actor("e-invoicing.inbox", ActorKind.System), EInvoiceInboxWorker.Actor);
    }

    [Fact]
    public async Task IN60_a_mailed_e_invoice_is_received_and_its_item_completed_in_one_commit()
    {
        // [SCENARIO] IN60
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(D1x, "a-1001.xml");
        var item = ItemOf(D1x);
        var inboundId = InboundOf(item);

        var outcome = await rig.EInvoiceAsync(recorded);

        var record = Record(InboundStream(inboundId));
        Assert.Equal(new InboxHandOnOutcome(InboxHandOnOutcomeKind.HandedOn, item, record), outcome with { Errors = null });
        var commandId = EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, item);
        var events = EventsOf(rig.Kernel, commandId);
        Assert.Equal(2, events.Length);
        var received = Assert.IsType<EInvoiceReceived>(events[0].Event);
        Assert.Equal(InboundStream(inboundId), events[0].Stream);
        Assert.Equal(new InboxItemCompleted(item, record), events[1].Event);
        Assert.Equal(StreamOf(D1x), events[1].Stream);

        var (_, read) = EInvoiceFormats.Read(D1x, EInvoiceProviders.Of(HandOnModules()).Formats);
        Assert.Equal(
            (inboundId, "inbox", item.ToString("D"), Sha(D1x), (long)D1x.Length, PeppolBisBillingFormat.FormatCode, (Guid?)VendorV, (Guid?)item, 0),
            (received.InboundId, received.Channel, received.MessageId, received.ContentSha256, received.Length, received.Format, received.VendorId, received.InboxItemId, received.Problems.Count));
        Assert.Equal(Json(read.Invoice), Json(received.Invoice));
        Assert.Equal(("A-1001", 421.60m), (received.Invoice!.Number, received.Invoice.Totals.Payable));

        var state = Item(rig.Kernel, D1x)!;
        Assert.Equal((InboxItemStatus.Done, record), (state.Status, state.Record));
        Assert.Equal(InboundEInvoiceStatus.Received, rig.Kernel.State<InboundEInvoiceState>(InboundStream(inboundId))!.Status);
    }

    [Fact]
    public async Task PV102_the_e_invoice_hand_on_vouches_for_its_item_file_and_mail()
    {
        // [SCENARIO] PV102 (#368 re-review M-B): a trusted in-process worker vouches for its sources, so they reach the
        // policy variable `sources` (and lower a consequence class only through this flag); the scheduler does not.
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(D1x);
        var item = ItemOf(D1x);

        await rig.EInvoiceAsync(recorded);

        var audit = Assert.Single(rig.Kernel.Audit, a => a.CommandId == EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, item));
        Assert.True(audit.Provenance.Vouched, "The hand-on worker vouches for the item, the file and the mail.");
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == "email");
    }

    [Fact]
    public async Task IN60_the_receive_runs_as_the_hand_on_actor_with_the_item_file_and_mail_as_provenance()
    {
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(D1x);
        var item = ItemOf(D1x);

        await rig.EInvoiceAsync(recorded);

        var audit = Assert.Single(rig.Kernel.Audit, a => a.CommandId == EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, item));
        Assert.Equal("e-invoice.receive", audit.CommandName);
        Assert.Equal(EInvoiceInboxWorker.Actor, audit.Actor);
        var sources = audit.Provenance.Sources;
        var itemSource = Assert.Single(sources, s => s.Kind == InboxHandOn.ItemSource);
        Assert.Equal(item.ToString("D"), itemSource.Id);
        var file = Assert.Single(sources, s => s.Kind == "file");
        Assert.Equal((Sha(D1x), "sha256:" + Sha(D1x)), (file.Id, file.ContentHash));
        var email = Assert.Single(sources, s => s.Kind == "email");
        Assert.Equal((M1SourceId, "sha256:" + Sha(RawMessage())), (email.Id, email.ContentHash));
    }

    [Fact]
    public async Task IN61_an_uploaded_e_invoice_is_handed_on_with_no_email_source()
    {
        // [SCENARIO] IN61
        var rig = new HandOnRig();
        var recorded = await rig.UploadAsync(D1x);
        var item = ItemOf(D1x);

        var outcome = await rig.EInvoiceAsync(recorded);

        Assert.Equal(InboxHandOnOutcomeKind.HandedOn, outcome.Kind);
        var received = Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        Assert.Equal((item, "inbox", item.ToString("D")), (received.InboxItemId, received.Channel, received.MessageId));
        var audit = Assert.Single(rig.Kernel.Audit, a => a.CommandId == EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, item));
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == InboxHandOn.ItemSource && s.Id == item.ToString("D"));
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == "file" && s.Id == Sha(D1x));
        Assert.DoesNotContain(audit.Provenance.Sources, s => s.Kind == "email");
        Assert.Equal(InboxItemStatus.Done, Item(rig.Kernel, D1x)!.Status);
    }

    [Fact]
    public async Task IN62_a_redelivery_writes_nothing_and_reports_the_item_handled()
    {
        // [SCENARIO] IN62
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(D1x);
        await rig.EInvoiceAsync(recorded);
        var log = rig.Kernel.Log.Count;

        var again = await rig.EInvoiceAsync(recorded);

        Assert.Contains(again.Kind, new[] { InboxHandOnOutcomeKind.NotNew, InboxHandOnOutcomeKind.AlreadyHandedOn });
        Assert.Equal(log, rig.Kernel.Log.Count);
        Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        Assert.Single(All<InboxItemCompleted>(rig.Kernel));
    }

    [Fact]
    public async Task IN62_a_reopened_item_is_not_handed_on_again()
    {
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(D1x);
        await rig.EInvoiceAsync(recorded);
        Given(rig.Kernel, Person, new ReopenInboxItem(Id(), ItemOf(D1x), "look again"));
        var log = rig.Kernel.Log.Count;

        var again = await rig.EInvoiceAsync(recorded);

        Assert.Equal(InboxHandOnOutcomeKind.AlreadyHandedOn, again.Kind);
        Assert.Equal(log, rig.Kernel.Log.Count);
        Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, D1x)!.Status);
    }

    [Fact]
    public async Task IN62_two_workers_on_one_item_hand_it_on_once()
    {
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(D1x);
        var second = new EInvoiceInboxWorker(rig.Simulating, rig.Kernel, rig.Content, EInvoiceProviders.Of(HandOnModules()), Tenant);

        var outcomes = await Task.WhenAll(
            Task.Run(() => rig.EInvoiceAsync(recorded), Ct),
            Task.Run(() => second.HandleAsync(recorded, Ct), Ct));

        Assert.Single(outcomes, o => o.Kind == InboxHandOnOutcomeKind.HandedOn);
        Assert.Single(outcomes, o => o.Kind is InboxHandOnOutcomeKind.NotNew or InboxHandOnOutcomeKind.AlreadyHandedOn);
        Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        Assert.Single(All<InboxItemCompleted>(rig.Kernel));
    }

    [Fact]
    public async Task IN63_a_duplicate_invoice_number_is_refused_and_the_refusal_recorded_on_the_item()
    {
        // [SCENARIO] IN63
        var rig = new HandOnRig();
        await rig.EInvoiceAsync(await rig.MailAsync(D1x));
        var d2 = await rig.MailAsync(D2x, "a-1001-again.xml");
        var item = ItemOf(D2x);

        var outcome = await rig.EInvoiceAsync(d2);

        Assert.Equal((InboxHandOnOutcomeKind.Refused, (Guid?)item, (string?)null), (outcome.Kind, outcome.ItemId, outcome.Record));
        var error = Assert.Single(outcome.Errors!, e => e.Code == EInvoiceErrors.DuplicateNumber);
        Assert.Equal("invoice.number", error.Field);
        Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        var refusalId = InboxIds.HandOnRefusalCommandId(Tenant, Company, item);
        var refused = Assert.IsType<InboxHandOnRefused>(Assert.Single(EventsOf(rig.Kernel, refusalId)).Event);
        Assert.Equal((item, "e-invoice.receive"), (refused.ItemId, refused.Target));
        Assert.Contains(new InboxHandOnError(EInvoiceErrors.DuplicateNumber, "invoice.number", error.Rule), refused.Errors);
        var audit = Assert.Single(rig.Kernel.Audit, a => a.CommandId == refusalId);
        Assert.Equal(EInvoiceInboxWorker.Actor, audit.Actor);
        var state = Item(rig.Kernel, D2x)!;
        Assert.Equal(InboxItemStatus.New, state.Status);
        Assert.Equal("e-invoice.receive", state.HandOnRefusal?.Target);
    }

    [Fact]
    public async Task IN63_a_refused_item_delivered_again_is_already_refused_and_nothing_is_written()
    {
        var rig = new HandOnRig();
        await rig.EInvoiceAsync(await rig.MailAsync(D1x));
        var d2 = await rig.MailAsync(D2x);
        await rig.EInvoiceAsync(d2);
        var (log, plans, reads) = (rig.Kernel.Log.Count, rig.Simulating.Plans, rig.Blobs.Reads);

        var again = await rig.EInvoiceAsync(d2);

        Assert.Equal(InboxHandOnOutcomeKind.AlreadyRefused, again.Kind);
        Assert.Equal((log, plans, reads), (rig.Kernel.Log.Count, rig.Simulating.Plans, rig.Blobs.Reads));
    }

    [Fact]
    public async Task IN64_a_file_received_before_through_the_operator_is_refused_as_a_duplicate_file()
    {
        // [SCENARIO] IN64
        var rig = new HandOnRig();
        var (format, read) = EInvoiceFormats.Read(D1x, EInvoiceProviders.Of(HandOnModules()).Formats);
        Given(rig.Kernel, Person with { Actor = EInvoiceInboundWorker.Actor }, new ReceiveEInvoice(
            Id(), EInvoiceInboundWorker.InboundId(Tenant, Company, "ee-operator", "m-1"), "ee-operator", "m-1", Sha(D1x), D1x.Length, format, read.Invoice, read.Problems, VendorId: VendorV));
        var recorded = await rig.MailAsync(D1x);

        var outcome = await rig.EInvoiceAsync(recorded);

        Assert.Equal(InboxHandOnOutcomeKind.Refused, outcome.Kind);
        Assert.Contains(outcome.Errors!, e => e.Code == EInvoiceErrors.DuplicateFile && e.Field == "contentSha256");
        Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        var refused = Assert.Single(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Contains(refused.Errors, e => e.Code == EInvoiceErrors.DuplicateFile && e.Field == "contentSha256");
        Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, D1x)!.Status);
    }

    [Fact]
    public async Task IN65_an_unreadable_e_invoice_is_handed_on_as_unreadable()
    {
        // [SCENARIO] IN65: U1 is a UBL Invoice by its root but has no invoice e-invoicing can read.
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(U1);
        Assert.Equal(InboundKinds.EInvoice, ((InboxItemReceived)recorded.Event).Kind);
        var item = ItemOf(U1);

        var outcome = await rig.EInvoiceAsync(recorded);

        var inboundId = InboundOf(item);
        Assert.Equal((InboxHandOnOutcomeKind.HandedOn, Record(InboundStream(inboundId))), (outcome.Kind, outcome.Record));
        var received = Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        Assert.Null(received.Invoice);
        Assert.NotEmpty(received.Problems);
        Assert.Equal(item, received.InboxItemId);
        Assert.Equal(InboundEInvoiceStatus.Unreadable, rig.Kernel.State<InboundEInvoiceState>(InboundStream(inboundId))!.Status);
        Assert.Equal(InboxItemStatus.Done, Item(rig.Kernel, U1)!.Status);
    }

    [Fact]
    public async Task IN66_an_unmatched_seller_is_received_without_a_vendor()
    {
        // [SCENARIO] IN66: a valid invoice (its seller has a VAT number, as BR-S-02 requires of standard-rated lines)
        // whose seller no vendor matches.
        var rig = new HandOnRig();
        var recorded = await rig.UploadAsync(D1Unmatched);

        var outcome = await rig.EInvoiceAsync(recorded);

        Assert.Equal(InboxHandOnOutcomeKind.HandedOn, outcome.Kind);
        var received = Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        Assert.Null(received.VendorId);
        Assert.Equal(("A-2001", "99999999", UnmatchedSellerVat), (received.Invoice!.Number, received.Invoice.Seller.RegistrationNumber, received.Invoice.Seller.VatNumber));
        Assert.Empty(received.Problems);
        Assert.Equal(InboundEInvoiceStatus.Received, rig.Kernel.State<InboundEInvoiceState>(InboundStream(InboundOf(ItemOf(D1Unmatched))))!.Status);
    }

    [Fact]
    public async Task IN66_a_matched_vendor_is_the_one_whose_registration_number_the_seller_has()
    {
        // A wrong implementation that takes the first vendor (or none) fails here: W has no identifier of the seller.
        var rig = new HandOnRig();
        var other = new Guid("00000000-0000-4000-8000-0000000340f2");
        Given(rig.Kernel, Person, new CreateVendor(Id(), other, "Muu OÜ", global::NewDay.Localization.EE.EstonianPostingGroups.Domestic, 14, "10000009", "EE100000009", "Tartu", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic));

        await rig.EInvoiceAsync(await rig.UploadAsync(D1x));

        Assert.Equal(VendorV, Assert.Single(All<EInvoiceReceived>(rig.Kernel)).VendorId);
    }

    // ---- IN67: the receive command with an inbox item ------------------------------------------------------------

    private static async Task<(HandOnRig Rig, Guid Item)> WithD1ItemAsync()
    {
        var rig = new HandOnRig();
        await rig.MailAsync(D1x);
        return (rig, ItemOf(D1x));
    }

    private static ReceiveEInvoice ReceiveFor(Guid item, byte[] content, string channel = "inbox", string? messageId = null, Guid? inboxItemId = null, bool withItem = true)
    {
        var (format, read) = EInvoiceFormats.Read(content, EInvoiceProviders.Of(HandOnModules()).Formats);
        return new ReceiveEInvoice(
            Id(), EInvoiceInboundWorker.InboundId(Tenant, Company, channel, messageId ?? item.ToString("D")), channel, messageId ?? item.ToString("D"), Sha(content), content.Length,
            format, read.Invoice, read.Problems, VendorId: VendorV, InboxItemId: withItem ? inboxItemId ?? item : null);
    }

    [Fact]
    public async Task IN67_receive_with_an_item_completes_it_in_the_same_step_and_simulates_the_same()
    {
        var (rig, item) = await WithD1ItemAsync();
        var command = ReceiveFor(item, D1x);

        var result = Ok(rig.Kernel, EInvoiceWorker, command);

        var events = result.Events.Select(e => e.Event).ToArray();
        Assert.Equal(2, events.Length);
        Assert.Equal(item, Assert.IsType<EInvoiceReceived>(events[0]).InboxItemId);
        Assert.Equal(new InboxItemCompleted(item, Record(InboundStream(command.InboundId))), events[1]);
    }

    [Fact]
    public async Task IN67_receive_naming_an_unknown_item_is_refused()
    {
        var (rig, _) = await WithD1ItemAsync();

        Refused(rig.Kernel, EInvoiceWorker, ReceiveFor(Guid.NewGuid(), D1x), InboxErrors.ItemNotFound, "inboxItemId");
    }

    [Fact]
    public async Task IN67_receive_naming_another_companys_item_is_refused_as_not_found()
    {
        var (rig, _) = await WithD1ItemAsync();
        Given(rig.Kernel, Person with { Company = OtherCompany }, Upload(D2x, fileName: "d2.xml", mediaType: InboundMediaTypes.Xml, kind: InboundKinds.EInvoice, format: PeppolBisBillingFormat.FormatCode));
        var foreign = ItemOf(D2x, OtherCompany);

        Refused(rig.Kernel, EInvoiceWorker, ReceiveFor(foreign, D2x), InboxErrors.ItemNotFound, "inboxItemId");
    }

    [Fact]
    public async Task IN67_receive_naming_a_dismissed_item_is_refused()
    {
        var (rig, item) = await WithD1ItemAsync();
        Given(rig.Kernel, Person, new DismissInboxItem(Id(), item, "spam"));

        Refused(rig.Kernel, EInvoiceWorker, ReceiveFor(item, D1x), InboxErrors.ItemNotNew, "inboxItemId");
    }

    [Fact]
    public async Task IN67_receive_naming_the_item_of_another_file_is_refused()
    {
        var (rig, item) = await WithD1ItemAsync();

        Refused(rig.Kernel, EInvoiceWorker, ReceiveFor(item, D2x), InboxErrors.HandOnMismatch, "contentSha256");
    }

    [Fact]
    public async Task IN67_receive_naming_an_item_of_kind_other_is_refused()
    {
        var rig = new HandOnRig();
        await rig.ReceiveAsAsync(D1x, InboundKinds.Other, null);

        Refused(rig.Kernel, EInvoiceWorker, ReceiveFor(ItemOf(D1x), D1x), InboxErrors.HandOnMismatch, "contentSha256");
    }

    [Fact]
    public async Task IN67_the_inbox_channel_without_an_item_is_refused()
    {
        var (rig, item) = await WithD1ItemAsync();

        Refused(rig.Kernel, EInvoiceWorker, ReceiveFor(item, D1x, withItem: false), InboxErrors.HandOnMismatch, "inboxItemId");
    }

    [Fact]
    public async Task IN67_an_item_with_another_channel_or_message_id_is_refused()
    {
        var (rig, item) = await WithD1ItemAsync();

        Refused(rig.Kernel, EInvoiceWorker, ReceiveFor(item, D1x, channel: "fake"), InboxErrors.HandOnMismatch, "channel");
        Refused(rig.Kernel, EInvoiceWorker, ReceiveFor(item, D1x, messageId: "m-1"), InboxErrors.HandOnMismatch, "messageId");
        Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, D1x)!.Status);
    }

    [Fact]
    public async Task IN68_a_receive_from_a_channel_without_an_item_leaves_the_inbox_item_new()
    {
        // [SCENARIO] IN68
        var (rig, _) = await WithD1ItemAsync();
        var (format, read) = EInvoiceFormats.Read(D1x, EInvoiceProviders.Of(HandOnModules()).Formats);

        var result = Ok(rig.Kernel, Person with { Actor = EInvoiceInboundWorker.Actor }, new ReceiveEInvoice(
            Id(), EInvoiceInboundWorker.InboundId(Tenant, Company, "ee-operator", "m-9"), "ee-operator", "m-9", Sha(D1x), D1x.Length, format, read.Invoice, read.Problems, VendorId: VendorV));

        Assert.Null(Assert.IsType<EInvoiceReceived>(Assert.Single(result.Events).Event).InboxItemId);
        Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, D1x)!.Status);
    }
}
