using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>Spec docs/specs/slice-4/inbox-hand-on.md §2 (IN70-IN80): bank statement items become a pending import a person confirms.</summary>
public sealed class BankHandOnTests
{
    private static StreamId ProposalStream(Guid item) => BankStreams.ImportProposal(Company, item);

    private static BankImportProposalState? Proposal(InMemoryKernel kernel, Guid item) => kernel.State<BankImportProposalState>(ProposalStream(item));

    private static bool IsBankBookEvent(Event e) => e is BankStatementImported or BankEntryImported;

    /// <summary>IN70's givens: S1 mailed and handed on.</summary>
    private static async Task<(HandOnRig Rig, Guid Item)> ProposedAsync()
    {
        var rig = new HandOnRig();
        var outcome = await rig.BankAsync(await rig.MailAsync(S1, "statement.xml"));
        Assert.Equal(InboxHandOnOutcomeKind.Proposed, outcome.Kind);
        return (rig, ItemOf(S1));
    }

    [Fact]
    public void Test_data_S1_is_a_camt053_statement_of_LHV_and_S9_of_an_unknown_IBAN()
    {
        var classifiers = InboxClassifiers.Of(HandOnModules());

        Assert.Equal(new InboundClassification(InboundKinds.BankStatement, Camt053Format.FormatCode), classifiers.Classify(S1));
        Assert.Equal(new InboundClassification(InboundKinds.BankStatement, Camt053Format.FormatCode), classifiers.Classify(S9));
        Assert.Equal((LhvIban, S1Id, -2.50m), (ImportS1().Iban, ImportS1().StatementId, Assert.Single(ImportS1().Lines).Amount));
        Assert.Equal(UnknownIban, Assert.Single(new Camt053Format().Read(S9).Statements).Iban);
    }

    [Fact]
    public void The_propose_command_id_is_derived_from_tenant_company_and_item()
    {
        var item = Guid.NewGuid();

        Assert.Equal(BankInboxWorker.ProposeCommandId(Tenant, Company, item), BankInboxWorker.ProposeCommandId(Tenant, Company, item));
        Assert.NotEqual(BankInboxWorker.ProposeCommandId(Tenant, Company, item), BankInboxWorker.ProposeCommandId(Tenant, OtherCompany, item));
        Assert.NotEqual(BankInboxWorker.ProposeCommandId(Tenant, Company, item), BankInboxWorker.ProposeCommandId(Tenant, Company, Guid.NewGuid()));
        Assert.NotEqual(BankInboxWorker.ProposeCommandId(Tenant, Company, item), EInvoicing.EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, item));
        Assert.Equal(new Actor("bank.inbox", ActorKind.System), BankInboxWorker.Actor);
        Assert.Equal($"bank.import-proposal/{Company.Value:D}:{item:D}", BankStreams.ImportProposal(Company, item).ToString());
    }

    [Fact]
    public async Task IN70_a_mailed_statement_becomes_a_pending_import_and_its_item_is_done_in_one_commit()
    {
        // [SCENARIO] IN70
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(S1, "statement.xml");
        var item = ItemOf(S1);

        var outcome = await rig.BankAsync(recorded);

        var record = Record(ProposalStream(item));
        Assert.Equal(new InboxHandOnOutcome(InboxHandOnOutcomeKind.Proposed, item, record), outcome with { Errors = null });
        var events = EventsOf(rig.Kernel, BankInboxWorker.ProposeCommandId(Tenant, Company, item));
        Assert.Equal(2, events.Length);
        Assert.Equal(ProposalStream(item), events[0].Stream);
        var proposed = Assert.IsType<BankImportProposed>(events[0].Event);
        Assert.Equal((item, item, Sha(S1), Camt053Format.FormatCode), (proposed.ProposalId, proposed.InboxItemId, proposed.ContentSha256, proposed.Format));
        Assert.Equal(Json(new[] { ImportStatementS1() }), Json(proposed.Statements));
        var statement = Assert.Single(proposed.Statements);
        Assert.Equal((Lhv, LhvIban, S1Id, Nov5, Nov5, "EUR", 100.00m, 97.50m), (statement.BankAccount, statement.Iban, statement.StatementId, statement.FromDate, statement.ToDate, statement.Currency, statement.OpeningBalance, statement.ClosingBalance));
        var line = Assert.Single(statement.Lines);
        Assert.Equal((Nov5, -2.50m, "F1"), (line.BookingDate, line.Amount, line.BankReference));
        Assert.Equal(new InboxItemCompleted(item, record), events[1].Event);
        Assert.Equal(StreamOf(S1), events[1].Stream);

        Assert.Equal(BankImportStatus.Pending, Proposal(rig.Kernel, item)!.Status);
        Assert.Equal((InboxItemStatus.Done, record), (Item(rig.Kernel, S1)!.Status, Item(rig.Kernel, S1)!.Record));
        Assert.DoesNotContain(rig.Kernel.Log, e => IsBankBookEvent(e.Event));
        Assert.Empty(rig.Kernel.Journal);
    }

    [Fact]
    public async Task PV102_the_bank_hand_on_vouches_for_its_item_file_and_mail()
    {
        // [SCENARIO] PV102 (#368 re-review M-B): a trusted in-process worker vouches for its sources, so they reach the
        // policy variable `sources` (and lower a consequence class only through this flag); the scheduler does not.
        var (rig, item) = await ProposedAsync();

        var audit = Assert.Single(rig.Kernel.Audit, a => a.CommandId == BankInboxWorker.ProposeCommandId(Tenant, Company, item));
        Assert.True(audit.Provenance.Vouched, "The bank hand-on worker vouches for the item, the file and the mail.");
    }

    [Fact]
    public async Task IN70_the_proposal_runs_as_the_bank_worker_with_the_item_file_and_mail_as_provenance()
    {
        var (rig, item) = await ProposedAsync();

        var audit = Assert.Single(rig.Kernel.Audit, a => a.CommandId == BankInboxWorker.ProposeCommandId(Tenant, Company, item));
        Assert.Equal(("bank-import.propose", BankInboxWorker.Actor), (audit.CommandName, audit.Actor));
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == InboxHandOn.ItemSource && s.Id == item.ToString("D"));
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == "file" && s.Id == Sha(S1) && s.ContentHash == "sha256:" + Sha(S1));
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == "email" && s.Id == M1SourceId && s.ContentHash == "sha256:" + Sha(RawMessage()));
    }

    [Fact]
    public async Task IN71_a_person_confirms_and_the_statement_is_imported_exactly_as_bank_statement_import_would()
    {
        // [SCENARIO] IN71
        var (rig, item) = await ProposedAsync();

        var result = Ok(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), item));

        var events = result.Events.ToArray();
        Assert.Equal(ProposalStream(item), events[0].Stream);
        Assert.Equal(Json(new BankImportConfirmed(item, [new BankImportedStatementRef(Lhv, S1Id)])), Json(events[0].Event));

        // The twin: the same company importing S1 directly.
        var twin = NewHandOnKernel();
        var direct = Ok(twin, Person, ImportS1());
        Assert.Equal(
            Json(direct.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }).ToArray()),
            Json(events.Skip(1).Select(e => new { stream = e.Stream.ToString(), e.Event }).ToArray()));
        Assert.Contains(events, e => e.Event is BankStatementImported);
        Assert.Contains(events, e => e.Event is BankEntryImported);
        Assert.Equal(BankImportStatus.Confirmed, Proposal(rig.Kernel, item)!.Status);
    }

    [Fact]
    public async Task IN72_an_agent_or_the_system_cannot_confirm()
    {
        // [SCENARIO] IN72
        var (rig, item) = await ProposedAsync();

        Refused(rig.Kernel, TestContexts.AgentForUser, new ConfirmBankImport(Id(), item), BankErrors.ImportNeedsPerson, "proposalId");
        Refused(rig.Kernel, BankWorker, new ConfirmBankImport(Id(), item), BankErrors.ImportNeedsPerson, "proposalId");
        Assert.DoesNotContain(rig.Kernel.Log, e => IsBankBookEvent(e.Event));
        Assert.Equal(BankImportStatus.Pending, Proposal(rig.Kernel, item)!.Status);
    }

    [Fact]
    public async Task IN72_confirming_an_unknown_or_handled_proposal_is_refused()
    {
        var (rig, item) = await ProposedAsync();

        Refused(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), Guid.NewGuid()), BankErrors.ImportNotFound, "proposalId");
        Ok(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), item));
        Refused(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), item), BankErrors.ImportNotPending, "proposalId");
        Assert.Single(All<BankStatementImported>(rig.Kernel));
    }

    [Fact]
    public async Task IN73_rejecting_sets_the_proposal_aside_and_imports_nothing()
    {
        // [SCENARIO] IN73
        var (rig, item) = await ProposedAsync();

        var result = Ok(rig.Kernel, TestContexts.AgentForUser, new RejectBankImport(Id(), item, "not our bank"));

        Assert.Equal(new BankImportRejected(item, "not our bank"), Assert.Single(result.Events).Event);
        var state = Proposal(rig.Kernel, item)!;
        Assert.Equal((BankImportStatus.Rejected, "not our bank"), (state.Status, state.Reason));
        Refused(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), item), BankErrors.ImportNotPending, "proposalId");
        Refused(rig.Kernel, Person, new RejectBankImport(Id(), item, "again"), BankErrors.ImportNotPending, "proposalId");
        Assert.DoesNotContain(rig.Kernel.Log, e => IsBankBookEvent(e.Event));
    }

    [Fact]
    public async Task IN73_a_blank_reason_is_refused()
    {
        var (rig, item) = await ProposedAsync();

        Refused(rig.Kernel, Person, new RejectBankImport(Id(), item, "  "), BankErrors.ImportReasonRequired, "reason");
    }

    [Fact]
    public async Task IN74_confirm_checks_again_and_refuses_a_statement_imported_meanwhile()
    {
        // [SCENARIO] IN74
        var (rig, item) = await ProposedAsync();
        Given(rig.Kernel, Person, ImportS1());

        Refused(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), item), BankErrors.StatementDuplicate, "statements[0].statementId");

        Assert.Equal(BankImportStatus.Pending, Proposal(rig.Kernel, item)!.Status);
        Assert.Single(All<BankStatementImported>(rig.Kernel));
    }

    [Fact]
    public async Task IN74_confirm_refuses_a_statement_whose_bank_account_was_blocked_meanwhile()
    {
        var (rig, item) = await ProposedAsync();
        Given(rig.Kernel, Person, new UpdateBankAccount(Id(), Lhv, Blocked: true));

        Refused(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), item), BankErrors.AccountBlocked, "statements[0].bankAccount");
    }

    [Fact]
    public async Task IN75_a_statement_already_imported_is_refused_and_recorded_on_the_item()
    {
        // [SCENARIO] IN75
        var rig = new HandOnRig();
        Given(rig.Kernel, Person, ImportS1());
        var recorded = await rig.MailAsync(S1);
        var item = ItemOf(S1);

        var outcome = await rig.BankAsync(recorded);

        Assert.Equal((InboxHandOnOutcomeKind.Refused, (Guid?)item), (outcome.Kind, outcome.ItemId));
        Assert.Contains(outcome.Errors!, e => e.Code == BankErrors.StatementDuplicate && e.Field == "statements[0].statementId");
        var refused = Assert.IsType<InboxHandOnRefused>(Assert.Single(EventsOf(rig.Kernel, InboxIds.HandOnRefusalCommandId(Tenant, Company, item))).Event);
        Assert.Equal("bank-import.propose", refused.Target);
        Assert.Contains(refused.Errors, e => e.Code == BankErrors.StatementDuplicate && e.Field == "statements[0].statementId");
        Assert.Null(Proposal(rig.Kernel, item));
        Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, S1)!.Status);
    }

    [Fact]
    public async Task IN76_an_unknown_IBAN_is_refused_and_recorded_and_a_redelivery_writes_nothing()
    {
        // [SCENARIO] IN76
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(S9);
        var item = ItemOf(S9);

        var outcome = await rig.BankAsync(recorded);

        Assert.Equal(InboxHandOnOutcomeKind.Refused, outcome.Kind);
        Assert.Contains(outcome.Errors!, e => e.Code == BankErrors.AccountNotFound && e.Field == "statements[0].iban");
        var state = Item(rig.Kernel, S9)!;
        Assert.Equal(InboxItemStatus.New, state.Status);
        Assert.Equal("bank-import.propose", state.HandOnRefusal?.Target);
        Assert.Contains(state.HandOnRefusal!.Errors, e => e.Code == BankErrors.AccountNotFound && e.Field == "statements[0].iban");
        Assert.Null(Proposal(rig.Kernel, item));

        var log = rig.Kernel.Log.Count;
        var again = await rig.BankAsync(recorded);
        Assert.Equal(InboxHandOnOutcomeKind.AlreadyRefused, again.Kind);
        Assert.Equal(log, rig.Kernel.Log.Count);
    }

    [Fact]
    public async Task IN77_an_unreadable_statement_is_refused_with_bank_file_unreadable()
    {
        // [SCENARIO] IN77
        var rig = new HandOnRig();
        var recorded = await rig.ReceiveAsAsync(BrokenStatement, InboundKinds.BankStatement, Camt053Format.FormatCode, mail: true);
        var item = ItemOf(BrokenStatement);

        var outcome = await rig.BankAsync(recorded);

        Assert.Equal(InboxHandOnOutcomeKind.Refused, outcome.Kind);
        var refused = Assert.Single(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Equal((item, "bank-import.propose"), (refused.ItemId, refused.Target));
        Assert.Contains(refused.Errors, e => e.Code == BankFileErrors.Unreadable && e.Field == "file");
        Assert.Empty(All<BankImportProposed>(rig.Kernel));
        Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, BrokenStatement)!.Status);
    }

    [Fact]
    public async Task IN78_a_redelivery_and_two_workers_give_one_proposal()
    {
        // [SCENARIO] IN78
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(S1);
        var second = new BankInboxWorker(rig.Simulating, rig.Kernel, rig.Content, [new Camt053Format()], Tenant);

        var outcomes = await Task.WhenAll(Task.Run(() => rig.BankAsync(recorded), Ct), Task.Run(() => second.HandleAsync(recorded, Ct), Ct));
        var again = await rig.BankAsync(recorded);

        Assert.Single(outcomes, o => o.Kind == InboxHandOnOutcomeKind.Proposed);
        Assert.All(outcomes.Where(o => o.Kind != InboxHandOnOutcomeKind.Proposed).Append(again), o => Assert.Contains(o.Kind, new[] { InboxHandOnOutcomeKind.NotNew, InboxHandOnOutcomeKind.AlreadyHandedOn }));
        Assert.Single(All<BankImportProposed>(rig.Kernel));
        Assert.Single(All<InboxItemCompleted>(rig.Kernel));
    }

    // ---- IN79: the propose command ---------------------------------------------------------------------------------

    private static ProposeBankImport Propose(Guid item, string? sha = null, IReadOnlyList<ProposedBankStatement>? statements = null) =>
        new(Id(), item, sha ?? Sha(S1), Camt053Format.FormatCode, statements ?? [ProposedS1()]);

    private static async Task<HandOnRig> WithS1ItemAsync()
    {
        var rig = new HandOnRig();
        await rig.MailAsync(S1);
        return rig;
    }

    [Fact]
    public async Task IN79_propose_records_the_statements_with_their_bank_account_and_completes_the_item()
    {
        var rig = await WithS1ItemAsync();
        var item = ItemOf(S1);

        var result = Ok(rig.Kernel, BankWorker, Propose(item));

        var events = result.Events.ToArray();
        Assert.Equal(Json(new BankImportProposed(item, item, Sha(S1), Camt053Format.FormatCode, [ImportStatementS1()])), Json(events[0].Event));
        Assert.Equal(new InboxItemCompleted(item, Record(ProposalStream(item))), events[1].Event);
        Assert.Equal(2, events.Length);
    }

    [Fact]
    public async Task IN79_propose_naming_an_unknown_or_done_item_is_refused()
    {
        var rig = await WithS1ItemAsync();

        Refused(rig.Kernel, BankWorker, Propose(Guid.NewGuid()), InboxErrors.ItemNotFound, "inboxItemId");
        Given(rig.Kernel, Person, new CompleteInboxItem(Id(), ItemOf(S1)));
        Refused(rig.Kernel, BankWorker, Propose(ItemOf(S1)), InboxErrors.ItemNotNew, "inboxItemId");
    }

    [Fact]
    public async Task IN79_propose_naming_the_item_of_another_file_or_kind_is_refused()
    {
        var rig = await WithS1ItemAsync();
        await rig.UploadAsync(P1, "p1.pdf");

        Refused(rig.Kernel, BankWorker, Propose(ItemOf(S1), sha: Sha(P1)), InboxErrors.HandOnMismatch, "contentSha256");
        Refused(rig.Kernel, BankWorker, Propose(ItemOf(P1), sha: Sha(P1)), InboxErrors.HandOnMismatch, "contentSha256");
    }

    [Fact]
    public async Task IN79_an_item_has_at_most_one_proposal_even_when_reopened()
    {
        var rig = await WithS1ItemAsync();
        var item = ItemOf(S1);
        Ok(rig.Kernel, BankWorker, Propose(item));
        Given(rig.Kernel, Person, new ReopenInboxItem(Id(), item, "look again"));

        Refused(rig.Kernel, BankWorker, Propose(item), BankErrors.ImportExists, "inboxItemId");
        Assert.Single(All<BankImportProposed>(rig.Kernel));
    }

    [Fact]
    public async Task IN79_a_proposal_without_statements_is_refused()
    {
        var rig = await WithS1ItemAsync();

        Refused(rig.Kernel, BankWorker, Propose(ItemOf(S1), statements: []), BankErrors.ImportEmpty, "statements");
    }

    [Fact]
    public async Task IN79_propose_applies_the_import_rules_to_each_statement()
    {
        // Whole file or nothing (open question 3): one bad statement refuses the proposal, with its index in the field.
        var rig = await WithS1ItemAsync();
        var good = ProposedS1();
        var unbalanced = good with { StatementId = "LHV-IN-2", ClosingBalance = 97.49m };
        var usd = good with { StatementId = "LHV-IN-3", Currency = "USD" };

        Refused(rig.Kernel, BankWorker, Propose(ItemOf(S1), statements: [good, unbalanced]), BankErrors.StatementUnbalanced, "statements[1].closingBalance");
        Refused(rig.Kernel, BankWorker, Propose(ItemOf(S1), statements: [good, usd]), BankErrors.StatementCurrencyMismatch, "statements[1].currency");
        Assert.Empty(All<BankImportProposed>(rig.Kernel));
    }

    [Fact]
    public async Task IN80_the_proposal_has_a_record_with_status_and_person_actions()
    {
        // [SCENARIO] IN80
        var (rig, item) = await ProposedAsync();
        var read = Assert.Single(rig.Kernel.Catalog.RecordReads, r => r.Entity == BankImportReadNames.Proposal);
        var scope = new ReadScope(Tenant, Company, rig.Kernel, rig.Kernel, rig.Kernel.Explainer());

        Assert.Equal(BankStreams.ImportProposalCategory, read.Category);
        var confirm = Assert.Single(read.Actions, a => a.Command == "bank-import.confirm");
        var reject = Assert.Single(read.Actions, a => a.Command == "bank-import.reject");
        Assert.Equal(("status", "pending"), (confirm.WhenField, confirm.WhenEquals));
        Assert.Equal(("status", "pending"), (reject.WhenField, reject.WhenEquals));

        var pending = await read.Read(scope, item.ToString("D"), Ct);
        Assert.Equal("pending", JsonElement.Parse(Json(pending!.Values)).GetProperty("status").GetString());
        Ok(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), item));
        var confirmed = await read.Read(scope, item.ToString("D"), Ct);
        Assert.Equal("confirmed", JsonElement.Parse(Json(confirmed!.Values)).GetProperty("status").GetString());
        Assert.Null(await read.Read(new ReadScope(Tenant, OtherCompany, rig.Kernel, rig.Kernel, rig.Kernel.Explainer()), item.ToString("D"), Ct));
    }
}
