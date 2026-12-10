using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;
using static NewDay.Modules.Banking.Tests.ProposalRules.BankRulesKit;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>
/// docs/specs/bank-entry-rules.md §5, <c>bank-entry.propose</c> (BER40–BER51, BER53, BER55–BER57): an outside matcher
/// proposes the match of one open entry; the same shape and state checks apply; the event replaces the current proposal
/// and clears a rejection; the same proposal again, or a rejected one again, writes nothing; accepting stays the payment
/// command's job. Every command is simulated first (<see cref="BankRulesKit.Both"/>).
/// </summary>
public sealed class BankEntryProposeTests
{
    /// <summary>S3 imported unbound: X1 open, no proposal.</summary>
    private static BankRuleWorld X1Open() => Plain(S3());

    private static TypedError ProposalInvalid(ExecutionResult result, string field, int check)
    {
        var error = ErrorOf(result, "bank-entry.proposal-invalid", field);
        Assert.Equal(CheckText[check], ArgOf(error, "problem"));
        return error;
    }

    [Fact]
    public void BER40_an_outside_matcher_proposes_and_the_event_records_the_external_proposal_and_its_actor()
    {
        // [SCENARIO] BER40: simulated, then executed (Both checks they agree and the simulation wrote nothing).
        var w = X1Open();

        var result = Commit(w, Ber40Propose(), Acme);

        var proposed = One<BankEntryProposed>(result);
        Assert.Equal(X1, proposed.EntryId);
        Assert.Equal(AcmeRecon, proposed.ProposedBy);
        Assert.Equal(
            Json(PendingBank.Proposal(BankProposalKind.RecordReceived, PendingBank.External, C, null, [Apply("SI-2", 124.00m)], null, AcmeSource, "RUN-77")),
            Json(proposed.Proposal));
        Assert.Equal(BankStreams.Entry(Company, X1), Assert.Single(result.Events).Stream);
        Assert.Empty(result.JournalEntries);
        Assert.Empty(result.Numbers);
        var state = Entry(w.Kernel, X1);
        Assert.Equal(BankEntryStatus.Open, state.Status);
        Assert.Equal(Json(proposed.Proposal), Json(PendingBank.ProposalOf(state)));
        Assert.Equal(AcmeRecon, PendingBank.ReplacementByOf(state));
        Assert.Equal(124.00m, Item(w.Kernel, "SI-2").Remaining);
    }

    [Fact]
    public async Task BER41_the_record_and_the_list_show_the_external_proposal_and_no_index_holds_the_external_ref()
    {
        // [SCENARIO] BER41
        var w = X1Open();
        Commit(w, Ber40Propose(), Acme);

        var view = Assert.IsType<BankEntryView>((await BankReads.ReadAsync(w.Kernel, BankReadNames.Entry, X1.ToString("D")))?.Values);
        Assert.Equal(BankEntryListStatus.Proposed, view.Status);
        Assert.Equal("External: acme-recon", PendingBank.ProposedByOf(view));
        Assert.Equal("RUN-77", PendingBank.ProposalExternalRefOf(view));
        Assert.Equal(AcmeRecon.Id, PendingBank.ProposedByActorOf(view)); // no identity directory in memory: the id

        var row = Assert.Single(await BankReads.AllAsync<BankProposalListRow>(w.Kernel, BankReadNames.ProposalList));
        Assert.Equal((X1.ToString("D"), PendingBank.External), (row.Id, row.Rule));
        Assert.Equal("External: acme-recon", PendingBank.ProposedByOf(row));
        Assert.Equal([X1.ToString("D")], (await BankReads.AllAsync<BankProposalListRow>(w.Kernel, BankReadNames.ProposalList, ("rule", PendingBank.External))).Select(r => r.Id));
        Assert.Empty(await BankReads.AllAsync<BankProposalListRow>(w.Kernel, BankReadNames.ProposalList, ("rule", PendingBank.Custom)));

        var store = new IndexKeyStore(w.Kernel);
        await store.ReadEveryBankListAsync(w.Kernel);
        Assert.True(store.IndexReads > 0, "The bank lists read list indexes (or the check proves nothing).");
        Assert.DoesNotContain(store.Keys, k => k.Contains("RUN", StringComparison.OrdinalIgnoreCase) || k.Contains("acme", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BER42_accepting_the_external_proposal_runs_the_payment_command_as_today()
    {
        // [SCENARIO] BER42 (as BER13)
        var w = X1Open();
        Commit(w, Ber40Propose(), Acme);

        var accepted = Commit(w, BankTestData.Receive(124.00m, Nov25, bankEntryId: X1, applications: Apply("SI-2", 124.00m)));

        Assert.Equal("PR-1", Assert.Single(accepted.Numbers).Value);
        Assert.Equal((BankEntryStatus.Matched, "PR-1"), (Entry(w.Kernel, X1).Status, Entry(w.Kernel, X1).PaymentNo));
        Assert.Equal(0m, Item(w.Kernel, "SI-2").Remaining);
    }

    [Fact]
    public void BER43_the_same_match_and_source_again_decides_nothing_whatever_its_external_ref_and_a_retry_is_a_duplicate()
    {
        // [SCENARIO] BER43
        var w = X1Open();
        var first = Ber40Propose();
        Commit(w, first, Acme);
        var log = w.Kernel.Log.Count;

        var again = Commit(w, Ber40Propose(externalRef: "RUN-78"), Acme);

        Assert.Empty(again.Events);
        Assert.False(again.Duplicate);
        Assert.Equal(log, w.Kernel.Log.Count);
        Assert.Equal("RUN-77", PendingBank.ExternalRefOf(PendingBank.ProposalOf(Entry(w.Kernel, X1))!));

        var retry = w.Kernel.Execute(Acme, CommandPlan.Of(first));
        Assert.True(retry.Duplicate);
        Assert.Equal(log, w.Kernel.Log.Count);
    }

    [Fact]
    public void BER44_an_outside_proposal_replaces_the_imported_one_and_the_imported_one_stays_in_history()
    {
        // [SCENARIO] BER44: S1 imported unbound, L1 proposed by reference (SI-1 434.00).
        var w = Plain(S1());

        Commit(w, Propose(E1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", 400.00m), Apply("SI-2", 34.00m)]), Acme);

        var state = Entry(w.Kernel, E1);
        var current = PendingBank.ProposalOf(state)!;
        Assert.Equal(PendingBank.External, current.Rule);
        Assert.Equal(Json(new[] { Apply("SI-1", 400.00m), Apply("SI-2", 34.00m) }), Json(current.Applications));
        Assert.Equal(BankProposalRules.Reference, state.Entry.Proposal!.Rule);
        Assert.Equal(BankProposalRules.Reference, w.Kernel.Log.Select(e => e.Event).OfType<BankEntryImported>().Single(e => e.EntryId == E1).Proposal!.Rule);
    }

    [Fact]
    public async Task BER44_the_record_pre_fills_the_external_proposals_applications()
    {
        // [SCENARIO] BER44: B30's pre-fill now carries those applications.
        var w = Plain(S1());
        Commit(w, Propose(E1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", 400.00m), Apply("SI-2", 34.00m)]), Acme);

        var view = Assert.IsType<BankEntryView>((await BankReads.ReadAsync(w.Kernel, BankReadNames.Entry, E1.ToString("D")))?.Values);

        Assert.Equal([new BankProposalApplicationView("SI-1", 400.00m), new BankProposalApplicationView("SI-2", 34.00m)], view.ProposalApplications);
        Assert.Equal(PendingBank.External, view.ProposalRule);
    }

    [Fact]
    public void BER45_a_rejected_match_proposed_again_decides_nothing_and_a_different_one_reopens_the_entry()
    {
        // [SCENARIO] BER45: B10; P rejects L1's proposal (BW30).
        var w = Plain(S1());
        Given(w.Kernel, P, new RejectBankEntryProposal(Id(), E1, "not this"));

        var same = Commit(w, Propose(E1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", 434.00m)]), Acme);

        Assert.Empty(same.Events);
        Assert.True(Entry(w.Kernel, E1).ProposalRejected);

        var other = Commit(w, Propose(E1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", 400.00m)]), Acme);

        Assert.Single(All<BankEntryProposed>(other));
        Assert.False(Entry(w.Kernel, E1).ProposalRejected);
    }

    [Fact]
    public void BER45_equal_match_compares_amounts_numerically_and_document_numbers_ordinally()
    {
        // Decision 9: 400.00 and 400 are the same amount; si-1 is another document than SI-1.
        var w = Plain(S1());
        Commit(w, Propose(E1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", 400.00m)]), Acme);
        Given(w.Kernel, P, new RejectBankEntryProposal(Id(), E1, "not this"));

        var sameValue = Commit(w, Propose(E1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", 400m)], source: "other-matcher"), Acme);

        Assert.Empty(sameValue.Events);
        Assert.True(Entry(w.Kernel, E1).ProposalRejected);
    }

    [Fact]
    public void BER45_applications_in_another_order_are_another_match()
    {
        // Decision 9: "the same applications in the same order".
        var w = Plain(S1());
        Commit(w, Propose(E1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", 400.00m), Apply("SI-2", 34.00m)]), Acme);

        var reordered = Commit(w, Propose(E1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-2", 34.00m), Apply("SI-1", 400.00m)]), Acme);

        Assert.Single(All<BankEntryProposed>(reordered));
    }

    [Fact]
    public void BER45_another_source_with_the_same_match_as_a_standing_proposal_is_saved()
    {
        // Decision 9: nothing is saved only when match AND source equal the current proposal's (or the match was rejected).
        var w = X1Open();
        Commit(w, Ber40Propose(), Acme);

        var result = Commit(w, Ber40Propose() with { CommandId = Id(), Source = "other-matcher" }, Acme);

        Assert.Equal("other-matcher", PendingBank.SourceOf(One<BankEntryProposed>(result).Proposal));
    }

    [Fact]
    public void BER46_rejecting_an_external_proposal_records_rule_external()
    {
        // [SCENARIO] BER46
        var w = X1Open();
        Commit(w, Ber40Propose(), Acme);

        var result = Commit(w, new RejectBankEntryProposal(Id(), X1, "wrong invoice"));

        Assert.Equal(new BankEntryProposalRejected(X1, PendingBank.External, "wrong invoice"), One<BankEntryProposalRejected>(result));
    }

    [Fact]
    public void BER47_linking_a_payment_is_saved_with_rule_external()
    {
        // [SCENARIO] BER47: L3 open (B10).
        var w = Plain(S1());

        var result = Commit(w, Propose(E3, BankProposalKind.LinkPayment, null, "PM-1", null), Acme);

        var proposal = One<BankEntryProposed>(result).Proposal;
        Assert.Equal((BankProposalKind.LinkPayment, PendingBank.External, "PM-1", (PartyRef?)null), (proposal.Kind, proposal.Rule, proposal.PaymentNo, proposal.Party));
        Assert.Empty(proposal.Applications);
    }

    [Fact]
    public void BER47_a_payment_to_link_passes_exactly_match_payments_checks()
    {
        // [SCENARIO] BER47: PM-1 reversed; 999.00 (PM-2); PM-9; PM-1 linked to another entry. All on paymentNo.
        var w = Plain(S1());
        Given(w.Kernel, P, new ReversePayment(Id(), "PM-1", Nov21));
        Assert.Equal(Nov21, w.Kernel.State<PaymentState>(PaymentStreams.Payment(Company, "PM-1"))!.ReversedOn);
        ErrorOf(Refuse(w, Propose(E3, BankProposalKind.LinkPayment, null, "PM-1", null), Acme), BankErrors.EntryPaymentReversed, "paymentNo");

        Given(w.Kernel, P, Pay(999.00m)); // PM-2
        ErrorOf(Refuse(w, Propose(E3, BankProposalKind.LinkPayment, null, "PM-2", null), Acme), BankErrors.EntryAmountMismatch, "paymentNo");
        ErrorOf(Refuse(w, Propose(E3, BankProposalKind.LinkPayment, null, "PM-9", null), Acme), PaymentErrors.PaymentNotFound, "paymentNo");

        Given(w.Kernel, P, Pay(1000.00m)); // PM-3
        Given(w.Kernel, P, Statement("LHV-OTHER", 0m, Debit(1000.00m, bankRef: "Z1")), new MatchBankEntryToPayment(Id(), EntryId("LHV-OTHER", 1), "PM-3"));
        ErrorOf(Refuse(w, Propose(E3, BankProposalKind.LinkPayment, null, "PM-3", null), Acme), BankErrors.EntryPaymentAlreadyMatched, "paymentNo");
    }

    public static TheoryData<string, string> Ber48Cases() => new()
    {
        { "record-made V", "kind" },
        { "no party", "partyId" },
        { "link with party", "partyId" },
        { "zero", "applications[0].amount" },
        { "si2 twice", "applications[1].documentNo" },
        { "three decimals", "applications[0].amount" },
        { "write off", "applications[0].writeOffRemainder" },
        { "over the entry", "applications" },
    };

    private static ProposeBankEntryMatch Ber48(string name) => name switch
    {
        "record-made V" => Propose(X1, BankProposalKind.RecordMade, VendorV, null, null),
        "no party" => Propose(X1, BankProposalKind.RecordReceived, null, null, [Apply("SI-2", 124.00m)]),
        "link with party" => Propose(X1, BankProposalKind.LinkPayment, CustomerC, null, null),
        "zero" => Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-2", 0.00m)]),
        "si2 twice" => Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-2", 100.00m), Apply("SI-2", 24.00m)]),
        "three decimals" => Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-2", 124.001m)]),
        "write off" => Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [new PaymentApplication("SI-2", 124.00m, true)]),
        "over the entry" => Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", 100.00m), Apply("SI-2", 124.00m)]),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static readonly Dictionary<string, int> Ber48Check = new()
    {
        ["record-made V"] = 1, ["no party"] = 3, ["link with party"] = 4, ["zero"] = 5, ["si2 twice"] = 5, ["three decimals"] = 5, ["write off"] = 5, ["over the entry"] = 6,
    };

    [Theory]
    [MemberData(nameof(Ber48Cases))]
    public void BER48_a_match_of_the_wrong_shape_is_refused_proposal_invalid_on_its_member(string name, string field)
    {
        // [SCENARIO] BER48
        var w = X1Open();

        var result = Refuse(w, Ber48(name), Acme);

        ProposalInvalid(result, field, Ber48Check[name]);
        Assert.All(result.Errors, e => Assert.Equal("bank-entry.proposal-invalid", e.Code));
    }

    [Fact]
    public void BER48_check_4_reports_only_its_first_offending_member()
    {
        // [SCENARIO] BER48: a link naming a party and no payment → partyId only, no paymentNo error.
        var w = X1Open();

        var result = Refuse(w, Ber48("link with party"), Acme);

        Assert.Equal(["partyId"], result.Errors.Select(e => e.Field));
        Assert.Equal("link-names-payment", result.Errors[0].Rule);
    }

    [Fact]
    public void BER48_a_mis_scaled_amount_reports_the_scale_and_not_the_sum()
    {
        // [SCENARIO] BER48: check 6 is tested only when check 5 found nothing.
        var w = X1Open();

        var result = Refuse(w, Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-2", 500.001m)]), Acme);

        Assert.Equal(["applications[0].amount"], result.Errors.Select(e => e.Field));
        Assert.Equal("applications-valid", result.Errors[0].Rule);
    }

    [Fact]
    public void BER48_every_failure_of_the_shape_check_is_reported()
    {
        // Step 4: "Every failure Problems returns is reported": a payment made for money in, with a blank document. Step 4
        // builds a record-made party as PurchaseStreams.Party(partyId) (kind vendor) whatever the id is, so check 3 passes
        // here even for a customer's id; checks 1 and 5 fail.
        var w = X1Open();

        var result = Refuse(w, Propose(X1, BankProposalKind.RecordMade, CustomerC, null, [Apply(" ", 10.00m)]), Acme);

        Assert.Equal(["kind", "applications[0].documentNo"], result.Errors.Select(e => e.Field));
        Assert.Equal(["kind-fits-direction", "applications-valid"], result.Errors.Select(e => e.Rule));
    }

    [Fact]
    public void BER49_the_state_check_refuses_with_its_own_codes_on_the_commands_fields()
    {
        // [SCENARIO] BER49: SI-1 closed; PI-1 open; SI-9 of C in USD; SI-2 partly settled (94.00 open).
        var w = Plain(
            S3(),
            BankTestData.Receive(434.00m, applications: Apply("SI-1")),
            BankTestData.Receive(30.00m, applications: Apply("SI-2", 30.00m)),
            new CreateCurrency(Id(), Usd, "US dollar", 2),
            new SetExchangeRate(Id(), Usd, Nov1, 0.92m),
            new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 50.00m)], Currency: Usd)); // SI-3 in USD
        const string usdInvoice = "SI-3";

        var closed = ErrorOf(Refuse(w, Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", 10.00m)]), Acme), "bank-entry.proposal-document-not-open", "applications[0].documentNo");
        Assert.Equal(("document-open", "SI-1"), (closed.Rule, ArgOf(closed, "document")));

        var vendors = ErrorOf(Refuse(w, Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("PI-1", 10.00m)]), Acme), "bank-entry.proposal-document-mismatch", "applications[0].documentNo");
        Assert.Equal("document-of-party", vendors.Rule);

        var usd = ErrorOf(Refuse(w, Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply(usdInvoice, 10.00m)]), Acme), "bank-entry.proposal-document-mismatch", "applications[0].documentNo");
        Assert.Equal("document-currency", usd.Rule);

        var over = ErrorOf(Refuse(w, Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-2", 100.00m)]), Acme), "bank-entry.proposal-amount-exceeds-open", "applications[0].amount");
        Assert.Equal(("amount-within-open", "94.00"), (over.Rule, ArgOf(over, "open")));

        var unknown = Guid.NewGuid();
        var party = ErrorOf(Refuse(w, Propose(X1, BankProposalKind.RecordReceived, unknown, null, null), Acme), "bank-entry.proposal-party-not-found", "partyId");
        Assert.Equal("party-exists", party.Rule);

        var onAccount = Commit(w, Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, null), Acme);
        Assert.Empty(One<BankEntryProposed>(onAccount).Proposal.Applications);
    }

    [Fact]
    public void BER49_a_document_on_the_other_side_is_refused_document_direction()
    {
        // The state check's right side: a payment made needs items with Remaining < 0; SI-2 is a receivable.
        var w = Plain(S1());

        var error = ErrorOf(Refuse(w, Propose(E4, BankProposalKind.RecordMade, VendorV, null, [Apply("SI-2", 2.50m)]), Acme), "bank-entry.proposal-document-mismatch", "applications[0].documentNo");

        Assert.Contains(error.Rule, new[] { "document-of-party", "document-direction" });
    }

    [Fact]
    public void BER50_only_an_open_entry_can_be_proposed()
    {
        // [SCENARIO] BER50: unknown; L1 matched (B30); S2's duplicate of A4; Y1 of a voided S4.
        var w = Plain(S1());
        Given(w.Kernel, P, BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")));
        Given(w.Kernel, P, Statement(S2Id, 555.50m, Debit(2.50m, bankRef: "A4")));
        Given(
            w.Kernel,
            P,
            new ImportBankStatement(Id(), Lhv, LhvIban, S4Id, Nov28, Nov28, Eur, 0.00m, 10.00m, [new BankStatementLine(Nov28, 10.00m, Nov28, "Y1")]),
            new VoidBankStatement(Id(), Lhv, S4Id, "wrong file"));
        Assert.Equal(BankEntryStatus.Duplicate, Entry(w.Kernel, EntryId(S2Id, 1)).Status);
        Assert.Equal(BankEntryStatus.Void, Entry(w.Kernel, EntryId(S4Id, 1)).Status);

        ErrorOf(Refuse(w, Propose(Guid.NewGuid(), BankProposalKind.RecordReceived, CustomerC, null, null), Acme), BankErrors.EntryNotFound, "entryId");
        foreach (var entry in new[] { E1, EntryId(S2Id, 1), EntryId(S4Id, 1) })
        {
            ErrorOf(Refuse(w, Propose(entry, BankProposalKind.RecordReceived, CustomerC, null, null), Acme), BankErrors.EntryNotOpen, "entryId");
        }
    }

    [Fact]
    public void BER50_a_posted_entry_is_not_open()
    {
        // Step 3: "matched, posted, duplicate or void".
        var w = Plain(S1());
        Given(w.Kernel, P, Post(E4, To(FinancialCosts)));

        ErrorOf(Refuse(w, Propose(E4, BankProposalKind.RecordMade, VendorV, null, null), Acme), BankErrors.EntryNotOpen, "entryId");
    }

    [Theory]
    [InlineData("")]
    [InlineData("acme recon")]
    [InlineData("<script>")]
    [InlineData("a23456789012345678901234567890123456789012345678901")]
    public void BER51_a_source_outside_1_to_50_of_letters_digits_dot_underscore_hyphen_is_refused(string source)
    {
        // [SCENARIO] BER51
        var w = X1Open();

        var error = ErrorOf(Refuse(w, Ber40Propose() with { Source = source }, Acme), "bank-entry.source-invalid", "source");

        Assert.Equal(("source-shape", "50"), (error.Rule, ArgOf(error, "max")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("r234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890X")]
    [InlineData("RUN-77\nRUN-78")]
    [InlineData("Mari Maasikas")]
    [InlineData("<b>x</b>")]
    public void BER51_an_external_ref_outside_1_to_100_of_its_characters_is_refused(string externalRef)
    {
        // [SCENARIO] BER51
        var w = X1Open();

        var error = ErrorOf(Refuse(w, Ber40Propose(externalRef: externalRef), Acme), "bank-entry.external-ref-invalid", "externalRef");

        Assert.Equal(("external-ref-shape", "100"), (error.Rule, ArgOf(error, "max")));
    }

    [Theory]
    [InlineData("acme-recon", "RUN-77/item#3")]
    [InlineData("a.b_c-D9", "x:y/z#1_2.3-4")]
    [InlineData("a2345678901234567890123456789012345678901234567890", "r23456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789X")]
    public void BER51_ids_of_the_allowed_characters_and_lengths_are_accepted(string source, string externalRef)
    {
        // [SCENARIO] BER51: RUN-77/item#3; and the upper bounds 50 and 100.
        var w = X1Open();

        var proposed = One<BankEntryProposed>(Commit(w, Ber40Propose(externalRef: externalRef) with { Source = source }, Acme));

        Assert.Equal((source, externalRef), (PendingBank.SourceOf(proposed.Proposal), PendingBank.ExternalRefOf(proposed.Proposal)));
    }

    [Fact]
    public void BER51_the_outside_text_is_checked_before_the_entry()
    {
        // Step order: 2 (outside text) before 3 (the entry): a bad source on an unknown entry reports the source only.
        var w = X1Open();

        var result = Refuse(w, Propose(Guid.NewGuid(), BankProposalKind.RecordReceived, CustomerC, null, null, source: "bad source"), Acme);

        Assert.Equal(["bank-entry.source-invalid"], result.Errors.Select(e => e.Code));
    }

    [Fact]
    public void BER53_an_agent_acting_for_a_person_proposes_and_is_the_recorded_actor()
    {
        // [SCENARIO] BER53 (kernel half; the display name comes from the identity directory on the host).
        var w = X1Open();

        var proposed = One<BankEntryProposed>(Commit(w, Ber40Propose() with { Source = "agent-g" }, TestContexts.AgentForUser));

        Assert.Equal(TestContexts.AgentForUser.Actor, proposed.ProposedBy);
        Assert.Equal(TestContexts.AgentForUser.Actor, PendingBank.ReplacementByOf(Entry(w.Kernel, X1)));
    }

    [Fact]
    public void BER55_unmatching_after_accepting_brings_the_external_proposal_back()
    {
        // [SCENARIO] BER55
        var w = X1Open();
        Commit(w, Ber40Propose(), Acme);
        Given(w.Kernel, P, BankTestData.Receive(124.00m, Nov25, bankEntryId: X1, applications: Apply("SI-2", 124.00m)));

        Given(w.Kernel, P, new UnmatchBankEntry(Id(), X1));

        var state = Entry(w.Kernel, X1);
        Assert.Equal(BankEntryStatus.Open, state.Status);
        Assert.Equal(PendingBank.External, PendingBank.ProposalOf(state)!.Rule);
        Assert.Equal(AcmeRecon, PendingBank.ReplacementByOf(state));
    }

    [Fact]
    public async Task BER56_posting_and_reversing_restores_the_external_proposal()
    {
        // [SCENARIO] BER56 (BW24 as amended)
        var w = X1Open();
        Commit(w, Ber40Propose(), Acme);
        Given(w.Kernel, P, Post(X1, To("3100")));
        Given(w.Kernel, P, Reverse(X1, Nov25));

        var view = Assert.IsType<BankEntryView>((await BankReads.ReadAsync(w.Kernel, BankReadNames.Entry, X1.ToString("D")))?.Values);

        Assert.Equal(BankEntryListStatus.Proposed, view.Status);
        Assert.Equal(PendingBank.External, view.ProposalRule);
        Assert.Equal("External: acme-recon", PendingBank.ProposedByOf(view));
    }

    [Fact]
    public void BER57_re_simulating_committed_proposals_at_their_read_versions_decides_the_same()
    {
        // [SCENARIO] BER57 (BER106): a kernel rebuilt from the log just before each command holds exactly the versions the
        // command read; simulating the command there gives what was committed, read set included.
        var w = Plain(S1(), S3());
        var beforeBer40 = w.Kernel.Replay();
        var ber40 = Ber40Propose();
        var committed40 = Commit(w, ber40, Acme);
        var beforeBer44 = w.Kernel.Replay();
        var ber44 = Propose(E1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", 400.00m), Apply("SI-2", 34.00m)]);
        var committed44 = Commit(w, ber44, Acme);

        Assert.Equal(Outcome(committed40), Outcome(beforeBer40.Simulate(Acme, CommandPlan.Of(ber40))));
        Assert.Equal(Outcome(committed44), Outcome(beforeBer44.Simulate(Acme, CommandPlan.Of(ber44))));
        Assert.Single(All<BankEntryProposed>(committed40));
        Assert.Single(All<BankEntryProposed>(committed44));
    }
}
