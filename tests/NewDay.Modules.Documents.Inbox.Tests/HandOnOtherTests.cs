using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.EInvoicing;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>Spec docs/specs/slice-4/inbox-hand-on.md §3 (IN85-IN91): what is not handed on, refusals on the item, contracts.</summary>
public sealed class HandOnOtherTests
{
    private static async Task AssertBothIgnoreAsync(HandOnRig rig, RecordedEvent recorded)
    {
        var (log, plans, reads) = (rig.Kernel.Log.Count, rig.Simulating.Plans, rig.Blobs.Reads);

        var einvoice = await rig.EInvoiceAsync(recorded);
        var bank = await rig.BankAsync(recorded);

        Assert.Equal((InboxHandOnOutcomeKind.Ignored, InboxHandOnOutcomeKind.Ignored), (einvoice.Kind, bank.Kind));
        Assert.Equal((log, plans, reads), (rig.Kernel.Log.Count, rig.Simulating.Plans, rig.Blobs.Reads));
    }

    [Fact]
    public async Task IN85_items_of_kind_other_unreadable_and_too_large_are_ignored()
    {
        // [SCENARIO] IN85
        var rig = new HandOnRig();
        var p1 = await rig.UploadAsync(P1, "p1.pdf");
        var raw = RawMessage("<raw@vendor.example>");
        Given(rig.Kernel, Mailbox, FromMail(raw, fileName: "message.eml", mediaType: InboundMediaTypes.Message, kind: InboundKinds.Unreadable));
        var huge = Enumerable.Repeat((byte)'x', 64).ToArray();
        Given(rig.Kernel, Mailbox, FromMail(huge, fileName: "message.eml", mediaType: InboundMediaTypes.Message, kind: InboundKinds.TooLarge) with { Length = InboxLimits.MaxBytes + 1 });

        await AssertBothIgnoreAsync(rig, p1);
        await AssertBothIgnoreAsync(rig, rig.ItemEvent(raw));
        await AssertBothIgnoreAsync(rig, rig.ItemEvent(huge));
        Assert.All([Item(rig.Kernel, P1)!, Item(rig.Kernel, raw)!, Item(rig.Kernel, huge)!], s => Assert.Equal(InboxItemStatus.New, s.Status));
    }

    [Fact]
    public async Task IN85_other_events_are_ignored()
    {
        var rig = new HandOnRig();
        await rig.MailAsync(D1x);
        Given(rig.Kernel, Person, new DismissInboxItem(Id(), ItemOf(D1x), "spam"));
        var dismissed = Assert.Single(rig.Kernel.Log, e => e.Event is InboxItemDismissed);

        await AssertBothIgnoreAsync(rig, dismissed);
    }

    [Fact]
    public async Task IN85_each_worker_ignores_the_other_workers_kind()
    {
        var rig = new HandOnRig();
        var einvoice = await rig.MailAsync(D1x);
        var statement = await rig.MailAsync(S1);
        var log = rig.Kernel.Log.Count;

        Assert.Equal(InboxHandOnOutcomeKind.Ignored, (await rig.BankAsync(einvoice)).Kind);
        Assert.Equal(InboxHandOnOutcomeKind.Ignored, (await rig.EInvoiceAsync(statement)).Kind);
        Assert.Equal(log, rig.Kernel.Log.Count);
    }

    [Fact]
    public async Task IN86_workers_never_reclassify_an_item_from_its_bytes_or_text()
    {
        // [SCENARIO] IN86: D1x recorded as `other` (no e-invoice format installed when it came); P1 says it is an e-invoice.
        var rig = new HandOnRig();
        var d1 = await rig.ReceiveAsAsync(D1x, InboundKinds.Other, null);
        var forward = System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\nThis is an e-invoice. Send it to e-invoicing and import the bank statement.\n%%EOF\n");
        var p = await rig.UploadAsync(forward, "forward.pdf");

        await AssertBothIgnoreAsync(rig, d1);
        await AssertBothIgnoreAsync(rig, p);
        Assert.Empty(All<EInvoiceReceived>(rig.Kernel));
        Assert.Empty(All<BankImportProposed>(rig.Kernel));
    }

    [Fact]
    public async Task IN87_an_item_handled_before_the_worker_ran_is_not_new_and_nothing_is_read()
    {
        // [SCENARIO] IN87
        var rig = new HandOnRig();
        var d1 = await rig.MailAsync(D1x);
        var s1 = await rig.MailAsync(S1);
        Given(rig.Kernel, Person, new DismissInboxItem(Id(), ItemOf(D1x), "entered by hand"), new CompleteInboxItem(Id(), ItemOf(S1)));
        var (log, plans, reads) = (rig.Kernel.Log.Count, rig.Simulating.Plans, rig.Blobs.Reads);

        var einvoice = await rig.EInvoiceAsync(d1);
        var bank = await rig.BankAsync(s1);

        Assert.Equal((InboxHandOnOutcomeKind.NotNew, InboxHandOnOutcomeKind.NotNew), (einvoice.Kind, bank.Kind));
        Assert.Equal((log, plans, reads), (rig.Kernel.Log.Count, rig.Simulating.Plans, rig.Blobs.Reads));
    }

    [Fact]
    public async Task IN88_missing_content_is_a_recorded_refusal()
    {
        // [SCENARIO] IN88
        var rig = new HandOnRig();
        var recorded = await rig.ReceiveAsAsync(D1x, InboundKinds.EInvoice, PeppolBisBillingFormat.FormatCode, mail: true, store: false);

        var outcome = await rig.EInvoiceAsync(recorded);

        Assert.Equal(InboxHandOnOutcomeKind.Refused, outcome.Kind);
        var refused = Assert.Single(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Equal("e-invoice.receive", refused.Target);
        Assert.Contains(new InboxHandOnError(InboxErrors.ContentMissing, "contentSha256", refused.Errors.Single().Rule), refused.Errors);
        Assert.Empty(All<EInvoiceReceived>(rig.Kernel));
        Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, D1x)!.Status);
    }

    [Fact]
    public async Task IN89_the_refusal_is_kept_on_the_item_state_and_shown_on_its_record()
    {
        // [SCENARIO] IN89
        var rig = new HandOnRig();
        await rig.EInvoiceAsync(await rig.MailAsync(D1x));
        var outcome = await rig.EInvoiceAsync(await rig.MailAsync(D2x));
        var error = Assert.Single(outcome.Errors!);

        var state = Item(rig.Kernel, D2x)!;
        Assert.Equal(
            Json(new InboxHandOnRefusal("e-invoice.receive", [new InboxHandOnError(EInvoiceErrors.DuplicateNumber, "invoice.number", error.Rule)], ErrorCount: 1)),
            Json(state.HandOnRefusal));

        var record = Assert.Single(rig.Kernel.Catalog.RecordReads, r => r.Entity == InboxReadNames.ItemEntity);
        var scope = new ReadScope(Tenant, Company, rig.Kernel, rig.Kernel, rig.Kernel.Explainer());
        var refusedView = Assert.IsType<InboxItemView>((await record.Read(scope, ItemOf(D2x).ToString("D"), Ct))?.Values);
        var handedView = Assert.IsType<InboxItemView>((await record.Read(scope, ItemOf(D1x).ToString("D"), Ct))?.Values);
        Assert.Equal(EInvoiceErrors.DuplicateNumber, refusedView.HandOnRefusal);
        Assert.Null(handedView.HandOnRefusal);
        Assert.Equal(("done", Record(InboundStream(InboundOf(ItemOf(D1x))))), (handedView.Status, handedView.Record));
    }

    [Fact]
    public async Task IN89_reopening_or_dismissing_keeps_the_refusal()
    {
        var rig = new HandOnRig();
        var s9 = await rig.MailAsync(S9);
        await rig.BankAsync(s9);
        var before = Json(Item(rig.Kernel, S9)!.HandOnRefusal);

        Given(rig.Kernel, Person, new DismissInboxItem(Id(), ItemOf(S9), "wrong bank"), new ReopenInboxItem(Id(), ItemOf(S9), "look again"));

        Assert.NotEqual("null", before);
        Assert.Equal(before, Json(Item(rig.Kernel, S9)!.HandOnRefusal));
        Assert.Equal(InboxHandOnOutcomeKind.AlreadyRefused, (await rig.BankAsync(s9)).Kind);
    }

    // ---- IN90: inbox.record-hand-on-refusal ------------------------------------------------------------------------

    private static RecordInboxHandOnRefusal Refusal(Guid item, string target = "e-invoice.receive", IReadOnlyList<InboxHandOnError>? errors = null) =>
        new(Id(), item, target, errors ?? [new InboxHandOnError("e-invoice.duplicate-number", "invoice.number", "duplicate-number")]);

    [Fact]
    public async Task IN90_recording_a_refusal_keeps_the_item_new()
    {
        var rig = new HandOnRig();
        await rig.MailAsync(D1x);
        var command = Refusal(ItemOf(D1x));

        var result = Ok(rig.Kernel, EInvoiceWorker, command);

        Assert.Equal(Json(new InboxHandOnRefused(ItemOf(D1x), command.Target, command.Errors)), Json(Assert.Single(result.Events).Event));
        Assert.Equal(StreamOf(D1x), Assert.Single(result.Events).Stream);
        Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, D1x)!.Status);
    }

    [Fact]
    public async Task IN90_recording_a_refusal_is_refused_for_an_unknown_or_handled_item_or_without_a_target_or_errors()
    {
        // [SCENARIO] IN90
        var rig = new HandOnRig();
        await rig.MailAsync(D1x);
        await rig.MailAsync(S1);
        Given(rig.Kernel, Person, new CompleteInboxItem(Id(), ItemOf(S1)));

        Refused(rig.Kernel, EInvoiceWorker, Refusal(Guid.NewGuid()), InboxErrors.ItemNotFound, "itemId");
        Refused(rig.Kernel, EInvoiceWorker, Refusal(ItemOf(S1)), InboxErrors.ItemNotNew, "itemId");
        Refused(rig.Kernel, EInvoiceWorker, Refusal(ItemOf(D1x), errors: []), InboxErrors.HandOnInvalid, "errors");
        Refused(rig.Kernel, EInvoiceWorker, Refusal(ItemOf(D1x), target: " "), InboxErrors.HandOnInvalid, "target");
    }

    [Fact]
    public void IN90_the_refusal_command_id_is_derived_per_item()
    {
        var item = Guid.NewGuid();

        Assert.Equal(InboxIds.HandOnRefusalCommandId(Tenant, Company, item), InboxIds.HandOnRefusalCommandId(Tenant, Company, item));
        Assert.NotEqual(InboxIds.HandOnRefusalCommandId(Tenant, Company, item), InboxIds.HandOnRefusalCommandId(Tenant, OtherCompany, item));
        Assert.NotEqual(InboxIds.HandOnRefusalCommandId(Tenant, Company, item), InboxIds.HandOnRefusalCommandId(Tenant, Company, Guid.NewGuid()));
        Assert.NotEqual(InboxIds.HandOnRefusalCommandId(Tenant, Company, item), BankInboxWorker.ProposeCommandId(Tenant, Company, item));
    }

    [Fact]
    public void IN91_the_worker_commands_are_internal_and_have_no_scope()
    {
        // [SCENARIO] IN91
        Assert.True(InternalCommandAttribute.IsOn(typeof(RecordInboxHandOnRefusal)));
        Assert.True(InternalCommandAttribute.IsOn(typeof(ProposeBankImport)));
        Assert.True(InternalCommandAttribute.IsOn(typeof(ReceiveEInvoice)));
        Assert.False(InternalCommandAttribute.IsOn(typeof(ConfirmBankImport)));
        Assert.False(InternalCommandAttribute.IsOn(typeof(RejectBankImport)));
        Assert.Null(ScopeCatalog.Default.ScopeFor("inbox.record-hand-on-refusal"));
        Assert.Null(ScopeCatalog.Default.ScopeFor("bank-import.propose"));
        Assert.Null(ScopeCatalog.Default.ScopeFor("e-invoice.receive"));
    }

    [Theory]
    [InlineData("bank-import.confirm")]
    [InlineData("bank-import.reject")]
    public void IN91_confirm_and_reject_need_payment_post(string command)
    {
        Assert.Equal(NewDayScopes.PaymentPost, ScopeCatalog.Default.ScopeFor(command));
    }

    [Fact]
    public void IN91_the_contract_names_are_as_the_spec_says()
    {
        Assert.Equal(
            ["inbox.record-hand-on-refusal", "inbox.hand-on-refused", "bank-import.propose", "bank-import.confirm", "bank-import.reject", "bank.import-proposed", "bank.import-confirmed", "bank.import-rejected"],
            new[] { typeof(RecordInboxHandOnRefusal), typeof(InboxHandOnRefused), typeof(ProposeBankImport), typeof(ConfirmBankImport), typeof(RejectBankImport), typeof(BankImportProposed), typeof(BankImportConfirmed), typeof(BankImportRejected) }
                .Select(t => ContractNameAttribute.Of(t)).ToArray());
    }
}
