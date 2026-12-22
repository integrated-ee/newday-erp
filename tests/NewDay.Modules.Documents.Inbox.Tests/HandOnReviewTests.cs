using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.EInvoicing;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// Spec docs/specs/slice-4/inbox-hand-on.md §4 (IN93-IN103, IN106-IN108), decided by the orchestrator in the review of
/// #334: failures that are refusals and failures that are not, reopened items, mail authentication, the refusal size
/// cap, the format check, the unknown-IBAN suggestion, confirming against duplicates, the completed-by-hand rule in the
/// handlers and who counts as an authenticated uploader. The subscriber side of IN93-IN95 and IN106 is in
/// NewDay.Host.Tests (InboxHandOnHostTests), IN104 in <see cref="HandOnPostgresTests"/>.
/// </summary>
public sealed class HandOnReviewTests
{
    private const string ContentDamaged = "inbox.content-damaged";

    private const string SenderNotAuthenticated = "e-invoice.sender-not-authenticated";

    private static StreamId ProposalStream(Guid item) => BankStreams.ImportProposal(Company, item);

    private static BankImportProposalState? Proposal(InMemoryKernel kernel, Guid item) => kernel.State<BankImportProposalState>(ProposalStream(item));

    // ---- IN93: damaged content is a refusal on the first attempt ---------------------------------------------------

    [Fact]
    public async Task IN93_damaged_e_invoice_bytes_are_a_recorded_refusal_on_the_first_attempt()
    {
        // [SCENARIO] IN93
        var rig = new HandOnRig(inner => new DamagingBlobStore(inner, Sha(D1x)));
        var recorded = await rig.MailAsync(D1x);
        var item = ItemOf(D1x);
        await Assert.ThrowsAsync<ContentIntegrityException>(() => rig.Content.ReadAsync(Tenant, Company, Sha(D1x), Ct));
        var reads = rig.Blobs.Reads;

        var outcome = await rig.EInvoiceAsync(recorded);

        Assert.Equal((InboxHandOnOutcomeKind.Refused, (Guid?)item), (outcome.Kind, outcome.ItemId));
        Assert.Contains(outcome.Errors!, e => e.Code == ContentDamaged && e.Field == "contentSha256");
        var refusal = Assert.Single(EventsOf(rig.Kernel, InboxIds.HandOnRefusalCommandId(Tenant, Company, item)));
        var refused = Assert.IsType<InboxHandOnRefused>(refusal.Event);
        Assert.Equal((item, "e-invoice.receive"), (refused.ItemId, refused.Target));
        var error = Assert.Single(refused.Errors);
        Assert.Equal((ContentDamaged, "contentSha256"), (error.Code, error.Field));
        Assert.Equal(EInvoiceInboxWorker.Actor, Assert.Single(rig.Kernel.Audit, a => a.CommandId == refusal.CommandId).Actor);
        Assert.Empty(All<EInvoiceReceived>(rig.Kernel));
        Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, D1x)!.Status);
        Assert.Equal(1, rig.Blobs.Reads - reads);

        // Never retried: delivered again, it is already refused and nothing is read.
        Assert.Equal(InboxHandOnOutcomeKind.AlreadyRefused, (await rig.EInvoiceAsync(recorded)).Kind);
        Assert.Equal(1, rig.Blobs.Reads - reads);
    }

    [Fact]
    public async Task IN93_damaged_statement_bytes_are_a_recorded_refusal_of_the_proposal()
    {
        var rig = new HandOnRig(inner => new DamagingBlobStore(inner, Sha(S1)));
        var recorded = await rig.MailAsync(S1);

        var outcome = await rig.BankAsync(recorded);

        Assert.Equal(InboxHandOnOutcomeKind.Refused, outcome.Kind);
        var refused = Assert.Single(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Equal((ItemOf(S1), "bank-import.propose"), (refused.ItemId, refused.Target));
        Assert.Equal((ContentDamaged, "contentSha256"), (Assert.Single(refused.Errors).Code, refused.Errors[0].Field));
        Assert.Empty(All<BankImportProposed>(rig.Kernel));
    }

    // ---- IN94: a failure that is not a refusal is thrown, not recorded ---------------------------------------------

    [Fact]
    public async Task IN94_an_unavailable_content_store_makes_the_worker_throw_and_record_nothing_until_it_gives_the_bytes()
    {
        // [SCENARIO] IN94 (worker side): three failed reads, then the bytes.
        UnavailableBlobStore? store = null;
        var rig = new HandOnRig(inner => store = new UnavailableBlobStore(inner, Sha(D1x), failures: 3));
        var recorded = await rig.MailAsync(D1x);
        var log = rig.Kernel.Log.Count;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => rig.EInvoiceAsync(recorded));
            Assert.Equal(log, rig.Kernel.Log.Count);
            Assert.Null(Item(rig.Kernel, D1x)!.HandOnRefusal);
        }

        var outcome = await rig.EInvoiceAsync(recorded);

        Assert.Equal(InboxHandOnOutcomeKind.HandedOn, outcome.Kind);
        Assert.Equal(4, store!.Reads);
        Assert.Equal(ItemOf(D1x), Assert.Single(All<EInvoiceReceived>(rig.Kernel)).InboxItemId);
        Assert.Empty(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Equal(InboxItemStatus.Done, Item(rig.Kernel, D1x)!.Status);
    }

    public static TheoryData<string> KernelFailures => ["database", "conflict"];

    [Theory]
    [MemberData(nameof(KernelFailures))]
    public async Task IN94_a_kernel_that_fails_to_execute_makes_the_worker_throw_and_record_nothing(string failure)
    {
        // A lost database connection or the kernel's conflict exception is not a refusal: nothing is recorded on the
        // item (the kernel would let the refusal through: it fails only once), and the next delivery hands it on.
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(D1x);
        Func<Exception> error = failure == "conflict" ? () => new KernelConflictException("Conflicted too many times.") : () => new IOException("The connection to the database was lost.");
        var worker = new EInvoiceInboxWorker(new ThrowingKernel(rig.Simulating, 1, error), rig.Kernel, rig.Content, EInvoiceProviders.Of(HandOnModules()), Tenant);
        var log = rig.Kernel.Log.Count;

        await Assert.ThrowsAnyAsync<Exception>(() => worker.HandleAsync(recorded, Ct));

        Assert.Equal(log, rig.Kernel.Log.Count);
        Assert.Null(Item(rig.Kernel, D1x)!.HandOnRefusal);
        Assert.Equal(InboxHandOnOutcomeKind.HandedOn, (await worker.HandleAsync(recorded, Ct)).Kind);
        Assert.Empty(All<InboxHandOnRefused>(rig.Kernel));
    }

    [Fact]
    public async Task IN94_a_bank_worker_whose_content_store_fails_throws_and_records_nothing()
    {
        UnavailableBlobStore? store = null;
        var rig = new HandOnRig(inner => store = new UnavailableBlobStore(inner, Sha(S1), failures: 1));
        var recorded = await rig.MailAsync(S1);

        await Assert.ThrowsAnyAsync<Exception>(() => rig.BankAsync(recorded));

        Assert.Empty(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Equal(InboxHandOnOutcomeKind.Proposed, (await rig.BankAsync(recorded)).Kind);
        Assert.Equal(2, store!.Reads);
    }

    // ---- IN95: the subscriber's limits (the subscriber itself: NewDay.Host.Tests) ----------------------------------

    [Fact]
    public void IN95_the_subscriber_tries_an_event_ten_times_and_waits_at_most_five_minutes_between_attempts()
    {
        // [SCENARIO] IN95, the numbers.
        Assert.Equal(10, InboxHandOnService.MaxAttempts);
        Assert.Equal(TimeSpan.FromMinutes(5), InboxHandOnService.MaxBackoff);
        Assert.Equal("Inbox:HandOnRetryDelay", InboxHandOnService.RetryDelayKey);
    }

    [Fact]
    public void IN95_the_backoff_starts_at_the_first_wait_doubles_and_is_capped_at_five_minutes()
    {
        var first = TimeSpan.FromSeconds(2);

        Assert.Equal(first, InboxHandOnService.Backoff(1, first));
        Assert.Equal(TimeSpan.FromSeconds(4), InboxHandOnService.Backoff(2, first));
        Assert.Equal(TimeSpan.FromSeconds(256), InboxHandOnService.Backoff(8, first));
        Assert.Equal(TimeSpan.FromMinutes(5), InboxHandOnService.Backoff(9, first));
        Assert.Equal(TimeSpan.FromMinutes(5), InboxHandOnService.Backoff(InboxHandOnService.MaxAttempts, first));
        Assert.Equal(TimeSpan.FromMilliseconds(1), InboxHandOnService.Backoff(1, TimeSpan.FromMilliseconds(1)));
    }

    [Fact]
    public void IN95_the_backoff_never_decreases_never_exceeds_the_cap_and_does_not_overflow()
    {
        foreach (var first in new[] { TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(1) })
        {
            var waits = Enumerable.Range(1, 200).Select(n => InboxHandOnService.Backoff(n, first)).ToArray();

            Assert.All(waits, w => Assert.InRange(w, first, InboxHandOnService.MaxBackoff));
            Assert.True(waits.Zip(waits.Skip(1)).All(p => p.First <= p.Second), $"The backoff from {first} decreases somewhere.");
            Assert.Equal(InboxHandOnService.MaxBackoff, waits[^1]);
            Assert.Equal(InboxHandOnService.MaxBackoff, InboxHandOnService.Backoff(int.MaxValue, first));
        }
    }

    // ---- IN96: an item reopened before any hand-on is handed on ----------------------------------------------------

    [Fact]
    public async Task IN96_items_dismissed_before_the_workers_ran_are_handed_on_when_reopened()
    {
        // [SCENARIO] IN96
        var rig = new HandOnRig();
        var d1 = await rig.MailAsync(D1x);
        var s1 = await rig.MailAsync(S1, "statement.xml");
        Given(rig.Kernel, Person, new DismissInboxItem(Id(), ItemOf(D1x), "later"), new DismissInboxItem(Id(), ItemOf(S1), "later"));
        Assert.Equal((InboxHandOnOutcomeKind.NotNew, InboxHandOnOutcomeKind.NotNew), ((await rig.EInvoiceAsync(d1)).Kind, (await rig.BankAsync(s1)).Kind));

        Given(rig.Kernel, Person, new ReopenInboxItem(Id(), ItemOf(D1x), "hand it on"), new ReopenInboxItem(Id(), ItemOf(S1), "hand it on"));
        var einvoice = await rig.EInvoiceAsync(rig.ReopenedEvent(D1x));
        var bank = await rig.BankAsync(rig.ReopenedEvent(S1));

        var invoiceItem = ItemOf(D1x);
        var invoiceRecord = Record(InboundStream(InboundOf(invoiceItem)));
        Assert.Equal(new InboxHandOnOutcome(InboxHandOnOutcomeKind.HandedOn, invoiceItem, invoiceRecord), einvoice with { Errors = null });
        var receive = EventsOf(rig.Kernel, EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, invoiceItem));
        Assert.Equal(2, receive.Length);
        var received = Assert.IsType<EInvoiceReceived>(receive[0].Event);
        Assert.Equal((invoiceItem, (Guid?)VendorV, "A-1001"), (received.InboxItemId, received.VendorId, received.Invoice?.Number));
        Assert.Equal(new InboxItemCompleted(invoiceItem, invoiceRecord), receive[1].Event);
        Assert.Equal((InboxItemStatus.Done, invoiceRecord), (Item(rig.Kernel, D1x)!.Status, Item(rig.Kernel, D1x)!.Record));

        var statementItem = ItemOf(S1);
        var proposalRecord = Record(ProposalStream(statementItem));
        Assert.Equal(new InboxHandOnOutcome(InboxHandOnOutcomeKind.Proposed, statementItem, proposalRecord), bank with { Errors = null });
        var propose = EventsOf(rig.Kernel, BankInboxWorker.ProposeCommandId(Tenant, Company, statementItem));
        Assert.Equal(2, propose.Length);
        Assert.Equal(Json(new[] { ImportStatementS1() }), Json(Assert.IsType<BankImportProposed>(propose[0].Event).Statements));
        Assert.Equal(new InboxItemCompleted(statementItem, proposalRecord), propose[1].Event);
        Assert.Equal(BankImportStatus.Pending, Proposal(rig.Kernel, statementItem)!.Status);
        Assert.Equal(InboxItemStatus.Done, Item(rig.Kernel, S1)!.Status);
    }

    [Fact]
    public async Task IN96_a_reopened_event_delivered_again_is_not_new_and_hands_on_nothing_more()
    {
        var rig = new HandOnRig();
        await rig.MailAsync(D1x);
        await rig.MailAsync(S1);
        Given(rig.Kernel, Person, new DismissInboxItem(Id(), ItemOf(D1x), "later"), new DismissInboxItem(Id(), ItemOf(S1), "later"));
        Given(rig.Kernel, Person, new ReopenInboxItem(Id(), ItemOf(D1x), "hand it on"), new ReopenInboxItem(Id(), ItemOf(S1), "hand it on"));
        await rig.EInvoiceAsync(rig.ReopenedEvent(D1x));
        await rig.BankAsync(rig.ReopenedEvent(S1));
        var log = rig.Kernel.Log.Count;

        var einvoice = await rig.EInvoiceAsync(rig.ReopenedEvent(D1x));
        var bank = await rig.BankAsync(rig.ReopenedEvent(S1));

        Assert.Equal((InboxHandOnOutcomeKind.NotNew, InboxHandOnOutcomeKind.NotNew), (einvoice.Kind, bank.Kind));
        Assert.Equal(log, rig.Kernel.Log.Count);
        Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        Assert.Single(All<BankImportProposed>(rig.Kernel));
    }

    [Fact]
    public async Task IN96_each_worker_ignores_a_reopened_item_of_another_kind_without_reading_it()
    {
        var rig = new HandOnRig();
        await rig.MailAsync(D1x);
        await rig.MailAsync(S1);
        await rig.UploadAsync(P1, "p1.pdf");
        foreach (var file in new[] { D1x, S1, P1 })
        {
            Given(rig.Kernel, Person, new DismissInboxItem(Id(), ItemOf(file), "later"), new ReopenInboxItem(Id(), ItemOf(file), "look again"));
        }

        var (log, plans, reads) = (rig.Kernel.Log.Count, rig.Simulating.Plans, rig.Blobs.Reads);

        Assert.Equal(InboxHandOnOutcomeKind.Ignored, (await rig.BankAsync(rig.ReopenedEvent(D1x))).Kind);
        Assert.Equal(InboxHandOnOutcomeKind.Ignored, (await rig.EInvoiceAsync(rig.ReopenedEvent(S1))).Kind);
        Assert.Equal(InboxHandOnOutcomeKind.Ignored, (await rig.EInvoiceAsync(rig.ReopenedEvent(P1))).Kind);
        Assert.Equal(InboxHandOnOutcomeKind.Ignored, (await rig.BankAsync(rig.ReopenedEvent(P1))).Kind);
        Assert.Equal((log, plans, reads), (rig.Kernel.Log.Count, rig.Simulating.Plans, rig.Blobs.Reads));
    }

    // ---- IN97: an item handed on or refused stays as it is when reopened -------------------------------------------

    [Fact]
    public async Task IN97_items_a_person_completed_by_hand_and_reopened_are_not_handed_on()
    {
        // [SCENARIO] IN97, orchestrator decision (review of #334): the person is working the item; a hand-on could
        // duplicate what they entered. Neither the reopened event nor the received one delivered again hands it on.
        var rig = new HandOnRig();
        var d1 = await rig.MailAsync(D1x);
        var s1 = await rig.MailAsync(S1);
        Given(rig.Kernel, Person, new CompleteInboxItem(Id(), ItemOf(D1x)), new CompleteInboxItem(Id(), ItemOf(S1)));
        Given(rig.Kernel, Person, new ReopenInboxItem(Id(), ItemOf(D1x), "not finished"), new ReopenInboxItem(Id(), ItemOf(S1), "not finished"));
        Assert.Equal((InboxItemStatus.New, InboxItemStatus.New), (Item(rig.Kernel, D1x)!.Status, Item(rig.Kernel, S1)!.Status));
        var (log, plans, reads) = (rig.Kernel.Log.Count, rig.Simulating.Plans, rig.Blobs.Reads);

        var outcomes = new[]
        {
            await rig.EInvoiceAsync(rig.ReopenedEvent(D1x)),
            await rig.EInvoiceAsync(d1),
            await rig.BankAsync(rig.ReopenedEvent(S1)),
            await rig.BankAsync(s1),
        };

        Assert.All(outcomes, o => Assert.Equal(InboxHandOnOutcomeKind.NotNew, o.Kind));
        Assert.Equal((log, plans, reads), (rig.Kernel.Log.Count, rig.Simulating.Plans, rig.Blobs.Reads));
        Assert.Empty(All<EInvoiceReceived>(rig.Kernel));
        Assert.Empty(All<BankImportProposed>(rig.Kernel));
        Assert.Empty(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Equal((InboxItemStatus.New, InboxItemStatus.New), (Item(rig.Kernel, D1x)!.Status, Item(rig.Kernel, S1)!.Status));
    }

    [Fact]
    public async Task IN97_reopened_items_that_were_handed_on_or_refused_stay_as_they_are()
    {
        // [SCENARIO] IN97
        var rig = new HandOnRig();
        Assert.Equal(InboxHandOnOutcomeKind.HandedOn, (await rig.EInvoiceAsync(await rig.MailAsync(D1x))).Kind);
        Assert.Equal(InboxHandOnOutcomeKind.Proposed, (await rig.BankAsync(await rig.MailAsync(S1))).Kind);
        Assert.Equal(InboxHandOnOutcomeKind.Refused, (await rig.BankAsync(await rig.MailAsync(S9))).Kind);
        var s9Refusal = Json(Item(rig.Kernel, S9)!.HandOnRefusal);
        Given(rig.Kernel, Person, new DismissInboxItem(Id(), ItemOf(S9), "wrong bank"));
        Given(rig.Kernel, Person, new ReopenInboxItem(Id(), ItemOf(D1x), "look again"), new ReopenInboxItem(Id(), ItemOf(S1), "look again"), new ReopenInboxItem(Id(), ItemOf(S9), "look again"));
        var log = rig.Kernel.Log.Count;

        var d1 = await rig.EInvoiceAsync(rig.ReopenedEvent(D1x));
        var s1 = await rig.BankAsync(rig.ReopenedEvent(S1));
        var reads = rig.Blobs.Reads;
        var s9 = await rig.BankAsync(rig.ReopenedEvent(S9));

        Assert.Equal(
            (InboxHandOnOutcomeKind.AlreadyHandedOn, InboxHandOnOutcomeKind.AlreadyHandedOn, InboxHandOnOutcomeKind.AlreadyRefused),
            (d1.Kind, s1.Kind, s9.Kind));
        Assert.Equal(log, rig.Kernel.Log.Count);
        Assert.Equal(reads, rig.Blobs.Reads);
        Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        Assert.Single(All<BankImportProposed>(rig.Kernel));
        Assert.Single(All<InboxHandOnRefused>(rig.Kernel));
        Assert.All(new[] { D1x, S1, S9 }, f => Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, f)!.Status));
        Assert.Null(Item(rig.Kernel, S1)!.HandOnRefusal);
        Assert.Equal(s9Refusal, Json(Item(rig.Kernel, S9)!.HandOnRefusal));
    }

    // ---- IN98: mail whose DMARC did not pass -----------------------------------------------------------------------

    [Theory]
    [InlineData(MailAuthResult.Fail)]
    [InlineData(MailAuthResult.None)]
    [InlineData(MailAuthResult.TempError)]
    public async Task IN98_an_e_invoice_from_mail_whose_DMARC_did_not_pass_is_received_with_a_problem_and_no_vendor(MailAuthResult dmarc)
    {
        // [SCENARIO] IN98: SPF and DKIM pass; DMARC alone decides.
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(D1x, authentication: new MailAuthentication(MailAuthResult.Pass, MailAuthResult.Pass, dmarc));
        var item = ItemOf(D1x);

        var outcome = await rig.EInvoiceAsync(recorded);

        Assert.Equal(InboxHandOnOutcomeKind.HandedOn, outcome.Kind);
        var received = Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        Assert.Null(received.VendorId);
        Assert.Equal(("A-1001", VendorVReg, 421.60m), (received.Invoice?.Number, received.Invoice?.Seller.RegistrationNumber, received.Invoice?.Totals.Payable));
        Assert.Equal(SenderNotAuthenticated, Assert.Single(received.Problems).Code);
        Assert.Equal(item, received.InboxItemId);
        Assert.Equal(InboundEInvoiceStatus.NeedsAttention, rig.Kernel.State<InboundEInvoiceState>(InboundStream(InboundOf(item)))!.Status);
        Assert.Equal(InboxItemStatus.Done, Item(rig.Kernel, D1x)!.Status);
    }

    [Fact]
    public async Task IN98_with_DMARC_pass_the_vendor_is_matched_even_when_SPF_and_DKIM_fail()
    {
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(D1x, authentication: new MailAuthentication(MailAuthResult.Fail, MailAuthResult.Fail, MailAuthResult.Pass));

        await rig.EInvoiceAsync(recorded);

        var received = Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        Assert.Equal(VendorV, received.VendorId);
        Assert.Empty(received.Problems);
        Assert.Equal(InboundEInvoiceStatus.Received, rig.Kernel.State<InboundEInvoiceState>(InboundStream(InboundOf(ItemOf(D1x))))!.Status);
    }

    [Fact]
    public async Task IN98_an_upload_by_a_signed_in_person_counts_as_authenticated()
    {
        var rig = new HandOnRig();
        var recorded = await rig.UploadAsync(D1x);
        Assert.Null(Item(rig.Kernel, D1x)!.Provenance.Authentication);

        await rig.EInvoiceAsync(recorded);

        var received = Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        Assert.Equal(VendorV, received.VendorId);
        Assert.DoesNotContain(received.Problems, p => p.Code == SenderNotAuthenticated);
    }

    // ---- IN99: a refusal records at most 50 errors and their number ------------------------------------------------

    /// <summary>A camt.053 statement of LHV for 5 Nov whose <paramref name="lines"/> lines (−0.01 each) are all dated 6 Nov, outside its period.</summary>
    private static byte[] StatementWithLinesOutsideItsPeriod(int lines)
    {
        var entries = new StringBuilder();
        for (var i = 0; i < lines; i++)
        {
            entries.Append(System.Globalization.CultureInfo.InvariantCulture, $"<Ntry><Amt Ccy=\"EUR\">0.01</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts><BookgDt><Dt>2026-11-06</Dt></BookgDt><AcctSvcrRef>L{i}</AcctSvcrRef></Ntry>\n");
        }

        var closing = (100.00m - (lines * 0.01m)).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        return Encoding.UTF8.GetBytes(
            $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
              <BkToCstmrStmt>
                <GrpHdr><MsgId>MSG-IN-1000</MsgId><CreDtTm>2026-11-06T06:00:00</CreDtTm></GrpHdr>
                <Stmt>
                  <Id>LHV-IN-1000</Id>
                  <FrToDt><FrDtTm>2026-11-05T00:00:00</FrDtTm><ToDtTm>2026-11-05T23:59:59</ToDtTm></FrToDt>
                  <Acct><Id><IBAN>{LhvIban}</IBAN></Id><Ccy>EUR</Ccy></Acct>
                  <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">100.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
                  <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">{closing}</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
                  {entries}
                </Stmt>
              </BkToCstmrStmt>
            </Document>
            """);
    }

    [Fact]
    public async Task IN99_a_statement_with_1000_bad_lines_is_refused_with_the_first_50_errors_and_their_number()
    {
        // [SCENARIO] IN99
        var file = StatementWithLinesOutsideItsPeriod(1000);
        var read = Assert.Single(new Camt053Format().Read(file).Statements);
        Assert.Equal((1000, 90.00m), (read.Lines.Count, read.ClosingBalance));
        var rig = new HandOnRig();
        var recorded = await rig.ReceiveAsAsync(file, InboundKinds.BankStatement, Camt053Format.FormatCode, mail: true);

        var outcome = await rig.BankAsync(recorded);

        Assert.Equal(InboxHandOnOutcomeKind.Refused, outcome.Kind);
        var refused = Assert.Single(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Equal("bank-import.propose", refused.Target);
        Assert.Equal(1000, refused.ErrorCount);
        Assert.Equal(
            Enumerable.Range(0, 50).Select(i => (BankErrors.StatementLineOutsidePeriod, (string?)$"statements[0].lines[{i}].bookingDate")).ToArray(),
            refused.Errors.Select(e => (e.Code, e.Field)).ToArray());
        var state = Item(rig.Kernel, file)!.HandOnRefusal!;
        Assert.Equal((50, (int?)1000), (state.Errors.Count, state.ErrorCount));
        Assert.Empty(All<BankImportProposed>(rig.Kernel));
    }

    [Fact]
    public async Task IN99_a_refusal_with_few_errors_records_them_all_and_their_number()
    {
        var rig = new HandOnRig();
        await rig.EInvoiceAsync(await rig.MailAsync(D1x));

        await rig.EInvoiceAsync(await rig.MailAsync(D2x));

        var refused = Assert.Single(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Equal((1, (int?)1), (refused.Errors.Count, refused.ErrorCount));
        Assert.Equal((int?)1, Item(rig.Kernel, D2x)!.HandOnRefusal!.ErrorCount);
    }

    private static InboxHandOnError[] Errors(int count) =>
        [.. Enumerable.Range(0, count).Select(i => new InboxHandOnError(BankErrors.StatementLineOutsidePeriod, $"statements[0].lines[{i}].bookingDate", "line-in-period"))];

    [Fact]
    public async Task IN99_recording_more_than_50_errors_or_fewer_than_listed_is_refused()
    {
        var rig = new HandOnRig();
        await rig.MailAsync(S1);
        var item = ItemOf(S1);

        Refused(rig.Kernel, BankWorker, new RecordInboxHandOnRefusal(Id(), item, "bank-import.propose", Errors(51), 51), InboxErrors.HandOnInvalid, "errors");
        Refused(rig.Kernel, BankWorker, new RecordInboxHandOnRefusal(Id(), item, "bank-import.propose", Errors(5), 3), InboxErrors.HandOnInvalid, "errorCount");

        var result = Ok(rig.Kernel, BankWorker, new RecordInboxHandOnRefusal(Id(), item, "bank-import.propose", Errors(50), 1000));
        var refused = Assert.IsType<InboxHandOnRefused>(Assert.Single(result.Events).Event);
        Assert.Equal((50, (int?)1000), (refused.Errors.Count, refused.ErrorCount));
    }

    // ---- IN100: the proposal's format is the item's -----------------------------------------------------------------

    [Fact]
    public async Task IN100_a_proposal_in_another_format_than_the_items_is_refused()
    {
        // [SCENARIO] IN100
        var rig = new HandOnRig();
        await rig.MailAsync(S1);
        Assert.Equal(Camt053Format.FormatCode, Item(rig.Kernel, S1)!.Format);

        Refused(rig.Kernel, BankWorker, new ProposeBankImport(Id(), ItemOf(S1), Sha(S1), "camt.054", [ProposedS1()]), InboxErrors.HandOnMismatch, "format");

        Assert.Empty(All<BankImportProposed>(rig.Kernel));
        Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, S1)!.Status);
    }

    // ---- IN101: the unknown-IBAN refusal suggests the bank statement import ----------------------------------------

    private static void AssertSuggestsTheStatementImport(TypedError error)
    {
        Assert.NotNull(error.Suggestion);
        Assert.Equal("bank-account.create", error.Suggestion!.Command);
        Assert.Contains(UnknownIban, error.Suggestion.Reason, StringComparison.Ordinal);
        Assert.Contains("POST /bank/statements", error.Suggestion.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("on again", error.Suggestion.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task IN101_the_unknown_IBAN_refusal_suggests_importing_the_file_through_the_bank_statement_import()
    {
        // [SCENARIO] IN101
        var rig = new HandOnRig();

        var outcome = await rig.BankAsync(await rig.MailAsync(S9));

        AssertSuggestsTheStatementImport(Assert.Single(outcome.Errors!, e => e.Code == BankErrors.AccountNotFound && e.Field == "statements[0].iban"));
    }

    [Fact]
    public async Task IN101_the_propose_command_gives_the_same_suggestion()
    {
        var rig = new HandOnRig();
        await rig.MailAsync(S9);
        var read = Assert.Single(new Camt053Format().Read(S9).Statements);
        var statement = new ProposedBankStatement(read.Iban, read.StatementId, read.FromDate, read.ToDate, read.Currency, read.OpeningBalance, read.ClosingBalance, read.Lines);

        var error = Refused(rig.Kernel, BankWorker, new ProposeBankImport(Id(), ItemOf(S9), Sha(S9), Camt053Format.FormatCode, [statement]), BankErrors.AccountNotFound, "statements[0].iban");

        AssertSuggestsTheStatementImport(error);
    }

    // ---- IN102, IN103: confirming checks duplicates of content and of other proposals --------------------------------

    private static async Task<(HandOnRig Rig, Guid Item)> ProposedAsync()
    {
        var rig = new HandOnRig();
        Assert.Equal(InboxHandOnOutcomeKind.Proposed, (await rig.BankAsync(await rig.MailAsync(S1, "statement.xml"))).Kind);
        return (rig, ItemOf(S1));
    }

    [Fact]
    public async Task IN102_confirming_a_statement_whose_content_was_imported_meanwhile_under_another_id_is_a_duplicate_file()
    {
        // [SCENARIO] IN102
        var (rig, item) = await ProposedAsync();
        Given(rig.Kernel, Person, ImportS1() with { StatementId = "LHV-IN-1-COPY" });

        Refused(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), item), BankErrors.StatementDuplicateFile, "statements[0].statementId");

        Assert.Equal(BankImportStatus.Pending, Proposal(rig.Kernel, item)!.Status);
        Assert.Equal("LHV-IN-1-COPY", Assert.Single(All<BankStatementImported>(rig.Kernel)).StatementId);
    }

    [Fact]
    public async Task IN103_of_two_pending_proposals_of_one_statement_only_the_first_confirmed_imports()
    {
        // [SCENARIO] IN103: the same statement S1 in two files (another MsgId, so other bytes and another item).
        var s1Again = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(S1).Replace("MSG-IN-1", "MSG-IN-1-AGAIN", StringComparison.Ordinal));
        Assert.NotEqual(Sha(S1), Sha(s1Again));
        var rig = new HandOnRig();
        Assert.Equal(InboxHandOnOutcomeKind.Proposed, (await rig.BankAsync(await rig.MailAsync(S1, "s1.xml"))).Kind);
        Assert.Equal(InboxHandOnOutcomeKind.Proposed, (await rig.BankAsync(await rig.MailAsync(s1Again, "s1-again.xml"))).Kind);
        var (first, second) = (ItemOf(S1), ItemOf(s1Again));

        Ok(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), first));
        Refused(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), second), BankErrors.StatementDuplicate, "statements[0].statementId");

        Assert.Equal((BankImportStatus.Confirmed, BankImportStatus.Pending), (Proposal(rig.Kernel, first)!.Status, Proposal(rig.Kernel, second)!.Status));
        Assert.Single(All<BankStatementImported>(rig.Kernel));
        Assert.Single(All<BankEntryImported>(rig.Kernel));
    }

    // ---- IN106: the completed-by-hand rule holds in the handlers ---------------------------------------------------

    /// <summary><c>e-invoice.receive</c> of <paramref name="content"/>'s item as the worker builds it, with <paramref name="vendorId"/>.</summary>
    private static ReceiveEInvoice ReceiveWithItem(byte[] content, Guid? vendorId)
    {
        var item = ItemOf(content);
        var (format, read) = EInvoiceFormats.Read(content, EInvoiceProviders.Of(HandOnModules()).Formats);
        return new ReceiveEInvoice(
            Id(), InboundOf(item), "inbox", item.ToString("D"), Sha(content), content.Length, format, read.Invoice, read.Problems, VendorId: vendorId, InboxItemId: item);
    }

    private static ProposeBankImport ProposeS1() => new(Id(), ItemOf(S1), Sha(S1), Camt053Format.FormatCode, [ProposedS1()]);

    private static bool HandsOn(CommandPlan plan) => plan.Commands.Any(c => c is ReceiveEInvoice or ProposeBankImport);

    /// <summary>A person completes <paramref name="content"/>'s item by hand and reopens it.</summary>
    private static void CompleteAndReopenByHand(InMemoryKernel kernel, byte[] content) =>
        Given(kernel, Person, new CompleteInboxItem(Id(), ItemOf(content)), new ReopenInboxItem(Id(), ItemOf(content), "entering it by hand"));

    private static Type[] ItemStream(InMemoryKernel kernel, byte[] content) =>
        [.. kernel.Log.Where(e => e.Stream == StreamOf(content)).Select(e => e.Event.GetType())];

    [Fact]
    public async Task IN106_an_e_invoice_item_a_person_completes_and_reopens_before_the_workers_command_commits_is_not_handed_on()
    {
        // [SCENARIO] IN106, orchestrator decision (review of #334): the worker read the item while it was new and never
        // completed; the person acts before its e-invoice.receive commits; the handler's item check refuses it.
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(D1x);
        var item = ItemOf(D1x);
        Assert.False(Item(rig.Kernel, D1x)!.CompletedBefore);
        var interceptor = new InterceptingKernel(rig.Simulating, HandsOn, () => CompleteAndReopenByHand(rig.Kernel, D1x));
        var worker = new EInvoiceInboxWorker(interceptor, rig.Kernel, rig.Content, EInvoiceProviders.Of(HandOnModules()), Tenant);

        var outcome = await worker.HandleAsync(recorded, Ct);

        Assert.True(interceptor.Intercepted, "The worker must have issued e-invoice.receive (it read the item while it was new).");
        Assert.Equal(InboxHandOnOutcomeKind.NotNew, outcome.Kind);
        Assert.Empty(All<EInvoiceReceived>(rig.Kernel));
        Assert.Empty(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Empty(EventsOf(rig.Kernel, EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, item)));
        Assert.Null(rig.Kernel.State<InboundEInvoiceState>(InboundStream(InboundOf(item))));
        Assert.Equal([typeof(InboxItemReceived), typeof(InboxItemCompleted), typeof(InboxItemReopened)], ItemStream(rig.Kernel, D1x));
        var state = Item(rig.Kernel, D1x)!;
        Assert.Equal((InboxItemStatus.New, (string?)null, (InboxHandOnRefusal?)null), (state.Status, state.Record, state.HandOnRefusal));

        // Its reopened event, delivered next, hands nothing on either (IN97).
        var log = rig.Kernel.Log.Count;
        Assert.Equal(InboxHandOnOutcomeKind.NotNew, (await rig.EInvoiceAsync(rig.ReopenedEvent(D1x))).Kind);
        Assert.Equal(log, rig.Kernel.Log.Count);
    }

    [Fact]
    public async Task IN106_a_statement_item_a_person_completes_and_reopens_before_the_workers_command_commits_is_not_proposed()
    {
        // [SCENARIO] IN106, the bank worker.
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(S1, "statement.xml");
        var item = ItemOf(S1);
        var interceptor = new InterceptingKernel(rig.Simulating, HandsOn, () => CompleteAndReopenByHand(rig.Kernel, S1));
        var worker = new BankInboxWorker(interceptor, rig.Kernel, rig.Content, [new Camt053Format()], Tenant);

        var outcome = await worker.HandleAsync(recorded, Ct);

        Assert.True(interceptor.Intercepted, "The worker must have issued bank-import.propose (it read the item while it was new).");
        Assert.Equal(InboxHandOnOutcomeKind.NotNew, outcome.Kind);
        Assert.Empty(All<BankImportProposed>(rig.Kernel));
        Assert.Empty(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Null(Proposal(rig.Kernel, item));
        Assert.Equal([typeof(InboxItemReceived), typeof(InboxItemCompleted), typeof(InboxItemReopened)], ItemStream(rig.Kernel, S1));
        var state = Item(rig.Kernel, S1)!;
        Assert.Equal((InboxItemStatus.New, (string?)null, (InboxHandOnRefusal?)null), (state.Status, state.Record, state.HandOnRefusal));
    }

    [Fact]
    public async Task IN106_receive_and_propose_naming_an_item_a_person_completed_and_reopened_are_refused_as_not_new()
    {
        // [SCENARIO] IN106, the commands issued directly: the item is new again, but it was completed before.
        var rig = new HandOnRig();
        await rig.MailAsync(D1x);
        await rig.MailAsync(S1, "statement.xml");
        CompleteAndReopenByHand(rig.Kernel, D1x);
        CompleteAndReopenByHand(rig.Kernel, S1);
        Assert.Equal((InboxItemStatus.New, InboxItemStatus.New), (Item(rig.Kernel, D1x)!.Status, Item(rig.Kernel, S1)!.Status));

        Refused(rig.Kernel, EInvoiceWorker, ReceiveWithItem(D1x, VendorV), InboxErrors.ItemNotNew, "inboxItemId");
        Refused(rig.Kernel, EInvoiceWorker, ReceiveWithItem(D1x, null), InboxErrors.ItemNotNew, "inboxItemId");
        Refused(rig.Kernel, BankWorker, ProposeS1(), InboxErrors.ItemNotNew, "inboxItemId");

        Assert.Empty(All<EInvoiceReceived>(rig.Kernel));
        Assert.Empty(All<BankImportProposed>(rig.Kernel));
    }

    [Fact]
    public async Task IN106_the_same_commands_hand_on_an_item_that_was_only_dismissed_and_reopened()
    {
        // The control of the test above: an item never completed (dismissed, then reopened) is new for a hand-on (IN96).
        var rig = new HandOnRig();
        await rig.MailAsync(D1x);
        await rig.MailAsync(S1, "statement.xml");
        foreach (var file in new[] { D1x, S1 })
        {
            Given(rig.Kernel, Person, new DismissInboxItem(Id(), ItemOf(file), "later"), new ReopenInboxItem(Id(), ItemOf(file), "hand it on"));
        }

        Ok(rig.Kernel, EInvoiceWorker, ReceiveWithItem(D1x, VendorV));
        Ok(rig.Kernel, BankWorker, ProposeS1());

        Assert.Equal((InboxItemStatus.Done, InboxItemStatus.Done), (Item(rig.Kernel, D1x)!.Status, Item(rig.Kernel, S1)!.Status));
    }

    // ---- IN107: only a person's upload counts as authenticated -----------------------------------------------------

    public static TheoryData<ActorKind, InboundChannel> NotAPerson => new()
    {
        { ActorKind.Agent, InboundChannel.Upload },
        { ActorKind.Plugin, InboundChannel.Upload },
        { ActorKind.System, InboundChannel.Upload },
        { ActorKind.System, InboundChannel.FileDrop },
    };

    [Theory]
    [MemberData(nameof(NotAPerson))]
    public async Task IN107_an_e_invoice_uploaded_by_anyone_but_a_person_is_received_with_a_problem_and_no_vendor(ActorKind kind, InboundChannel channel)
    {
        // [SCENARIO] IN107, orchestrator decision (review of #334).
        var rig = new HandOnRig();
        var recorded = await rig.UploadAsAsync(D1x, new Actor("uploader-1", kind), channel);
        var item = ItemOf(D1x);
        var provenance = Item(rig.Kernel, D1x)!.Provenance;
        Assert.Equal((channel, "uploader-1", (ActorKind?)kind, (MailAuthentication?)null), (provenance.Channel, provenance.ReceivedBy, provenance.ReceivedByKind, provenance.Authentication));

        var outcome = await rig.EInvoiceAsync(recorded);

        Assert.Equal(InboxHandOnOutcomeKind.HandedOn, outcome.Kind);
        var received = Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        Assert.Null(received.VendorId);
        Assert.Equal(("A-1001", VendorVReg, 421.60m), (received.Invoice?.Number, received.Invoice?.Seller.RegistrationNumber, received.Invoice?.Totals.Payable));
        Assert.Equal(SenderNotAuthenticated, Assert.Single(received.Problems).Code);
        Assert.Equal(item, received.InboxItemId);
        Assert.Equal(InboundEInvoiceStatus.NeedsAttention, rig.Kernel.State<InboundEInvoiceState>(InboundStream(InboundOf(item)))!.Status);
        Assert.Equal(InboxItemStatus.Done, Item(rig.Kernel, D1x)!.Status);
    }

    [Fact]
    public async Task IN107_the_same_bytes_uploaded_by_a_person_record_the_person_and_match_the_vendor()
    {
        var rig = new HandOnRig();
        var recorded = await rig.UploadAsync(D1x);
        var provenance = Item(rig.Kernel, D1x)!.Provenance;
        Assert.Equal((Person.Actor.Id, (ActorKind?)ActorKind.Person), (provenance.ReceivedBy, provenance.ReceivedByKind));

        Assert.Equal(InboxHandOnOutcomeKind.HandedOn, (await rig.EInvoiceAsync(recorded)).Kind);

        var received = Assert.Single(All<EInvoiceReceived>(rig.Kernel));
        Assert.Equal(VendorV, received.VendorId);
        Assert.Empty(received.Problems);
        Assert.Equal(InboundEInvoiceStatus.Received, rig.Kernel.State<InboundEInvoiceState>(InboundStream(InboundOf(ItemOf(D1x))))!.Status);
    }

    [Fact]
    public async Task IN107_a_mailbox_item_records_no_uploader_kind()
    {
        var rig = new HandOnRig();
        await rig.MailAsync(D1x);

        Assert.Null(Item(rig.Kernel, D1x)!.Provenance.ReceivedByKind);
    }

    // ---- IN108: the handler refuses a vendor for an unauthenticated item --------------------------------------------

    [Fact]
    public async Task IN108_receive_naming_an_unauthenticated_mail_item_with_a_vendor_is_refused_on_the_vendor()
    {
        // [SCENARIO] IN108: the command issued directly, not by the worker (which passes no vendor for such an item).
        var rig = new HandOnRig();
        await rig.MailAsync(D1x, authentication: new MailAuthentication(MailAuthResult.Pass, MailAuthResult.Pass, MailAuthResult.Fail));

        Refused(rig.Kernel, EInvoiceWorker, ReceiveWithItem(D1x, VendorV), SenderNotAuthenticated, "vendorId");

        Assert.Empty(All<EInvoiceReceived>(rig.Kernel));
        Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, D1x)!.Status);

        // Without a vendor it is received, with the problem.
        var result = Ok(rig.Kernel, EInvoiceWorker, ReceiveWithItem(D1x, null));
        var received = Assert.IsType<EInvoiceReceived>(result.Events[0].Event);
        Assert.Null(received.VendorId);
        Assert.Contains(received.Problems, p => p.Code == SenderNotAuthenticated);
    }

    [Fact]
    public async Task IN108_receive_naming_an_item_an_agent_uploaded_with_a_vendor_is_refused_on_the_vendor()
    {
        // [SCENARIO] IN108 with IN107: an agent's upload is no more authenticated than unauthenticated mail.
        var rig = new HandOnRig();
        await rig.UploadAsAsync(D1x, new Actor("agent-1", ActorKind.Agent));

        Refused(rig.Kernel, EInvoiceWorker, ReceiveWithItem(D1x, VendorV), SenderNotAuthenticated, "vendorId");

        Assert.Empty(All<EInvoiceReceived>(rig.Kernel));
        Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, D1x)!.Status);
    }

    [Fact]
    public async Task IN108_an_authenticated_item_with_a_vendor_is_received_with_that_vendor()
    {
        // The control: mail whose DMARC passed (SPF and DKIM failing), and a person's upload.
        var rig = new HandOnRig();
        await rig.MailAsync(D1x, authentication: new MailAuthentication(MailAuthResult.Fail, MailAuthResult.Fail, MailAuthResult.Pass));
        await rig.UploadAsync(D1Unmatched);

        var mailed = Assert.IsType<EInvoiceReceived>(Ok(rig.Kernel, EInvoiceWorker, ReceiveWithItem(D1x, VendorV)).Events[0].Event);
        var uploaded = Assert.IsType<EInvoiceReceived>(Ok(rig.Kernel, EInvoiceWorker, ReceiveWithItem(D1Unmatched, null)).Events[0].Event);

        Assert.Equal(VendorV, mailed.VendorId);
        Assert.Empty(mailed.Problems);
        Assert.DoesNotContain(uploaded.Problems, p => p.Code == SenderNotAuthenticated);
    }
}
