using NewDay.Kernel;
using NewDay.Modules.Payments;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;
using static NewDay.Modules.Banking.Tests.ProposalRules.BankRulesKit;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>
/// docs/specs/bank-entry-rules.md §3, a bound provider (BER10–BER15), and §6's simulation and replay of the import
/// (BER60, BER64): the bound provider decides the proposal, the handler marks it with the provider's name, the binding and
/// every provider read enter the read set, and a binding change never reproposes an imported entry.
/// </summary>
public sealed class BankRuleBoundTests
{
    [Fact]
    public void BER10_a_bound_provider_proposes_from_its_own_record_and_the_proposal_names_the_provider()
    {
        // [SCENARIO] BER10
        var w = Ber10();

        var result = Commit(w, S3());

        var proposal = Assert.Single(Imported(result));
        Assert.Equal(
            Json(PendingBank.Proposal(BankProposalKind.RecordReceived, PendingBank.Custom, C, null, [Apply("SI-2", 124.00m)], provider: BankRuleToys.Hint)),
            Json(proposal));
        Assert.Null(PendingBank.SourceOf(proposal!));
        Assert.True(HasRead(result, RuleBindings.RecordOf(Company, Slot), 1), "the binding at version 1 is not in the read set");
        Assert.True(HasRead(result, BankRuleToys.HintOf(Company, "X1"), 1), "the provider's own read is not in the read set");
        Assert.Equal(1, w.Spy[BankRuleToys.Hint]);
    }

    [Fact]
    public async Task BER11_a_provider_that_passes_the_built_in_answer_through_is_still_named()
    {
        // [SCENARIO] BER11: no hint records; toy.hint answers previous for each line.
        var w = World();
        Bind(w, BankRuleToys.Hint);

        var result = Commit(w, S1());

        Assert.Equal(Json(B11(BankRuleToys.Hint)), Json(Imported(result)));
        Assert.Equal(4, w.Spy[BankRuleToys.Hint]);
        var rows = await BankReads.AllAsync<BankProposalListRow>(w.Kernel, BankReadNames.ProposalList);
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal("Toy hint", PendingBank.ProposedByOf(r)));
    }

    [Fact]
    public async Task BER12_a_provider_that_answers_null_leaves_every_entry_unmatched()
    {
        // [SCENARIO] BER12
        var w = World();
        Bind(w, BankRuleToys.None);

        var result = Commit(w, S1());

        Assert.Equal([null, null, null, null], Imported(result));
        Assert.All([E1, E2, E3, E4], e => Assert.Equal(BankEntryStatus.Open, Entry(w.Kernel, e).Status));
        Assert.Empty(await BankReads.AllAsync<BankProposalListRow>(w.Kernel, BankReadNames.ProposalList));
        var l1 = Assert.IsType<BankEntryView>((await BankReads.ReadAsync(w.Kernel, BankReadNames.Entry, E1.ToString("D")))?.Values);
        Assert.Equal(BankEntryListStatus.Unmatched, l1.Status);
    }

    [Fact]
    public async Task BER13_the_record_pre_fills_the_payment_from_a_providers_proposal_and_running_it_matches_the_entry()
    {
        // [SCENARIO] BER13
        var w = Ber10();
        Commit(w, S3());

        var view = Assert.IsType<BankEntryView>((await BankReads.ReadAsync(w.Kernel, BankReadNames.Entry, X1.ToString("D")))?.Values);

        Assert.Equal(("record-received", PendingBank.Custom, 124.00m, Nov25, BankGl), (view.ProposalKind, view.ProposalRule, view.PaymentAmount, view.BookingDate, view.GlAccount));
        Assert.Equal(new RecordRef(CustomerC.ToString("D"), CustomerName), view.ProposalParty);
        Assert.Equal([new BankProposalApplicationView("SI-2", 124.00m)], view.ProposalApplications);
        Assert.Equal("Toy hint", PendingBank.ProposedByOf(view));

        var accepted = Commit(w, BankTestData.Receive(124.00m, Nov25, bankEntryId: X1, applications: Apply("SI-2", 124.00m)));

        Assert.Equal("PR-1", Assert.Single(accepted.Numbers).Value);
        Assert.Equal(0m, Item(w.Kernel, "SI-2").Remaining);
        Assert.Equal((BankEntryStatus.Matched, "PR-1"), (Entry(w.Kernel, X1).Status, Entry(w.Kernel, X1).PaymentNo));
    }

    [Fact]
    public void BER14_a_binding_change_never_reproposes_an_imported_entry()
    {
        // [SCENARIO] BER14
        var w = Ber10();
        Commit(w, S3());

        Bind(w, "built-in");

        var proposal = PendingBank.ProposalOf(Entry(w.Kernel, X1));
        Assert.Equal(BankRuleToys.Hint, PendingBank.ProviderOf(proposal!));
        Assert.Equal(PendingBank.Custom, proposal!.Rule);
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public void BER15_a_binding_in_company_A_never_runs_its_provider_in_company_B()
    {
        // [SCENARIO] BER15 / BER108: A bound as BER10; B unbound, with the same hint record.
        var w = Ber10();
        AddCompanyB(w);
        SetHint(w, "X1", Received(PendingBank.Custom, Apply("SI-2", 124.00m)), InB);

        var (_, executed) = Both(w, InB, S3());

        Assert.True(executed.Committed, Json(executed.Errors));
        Assert.Null(Assert.Single(All<BankEntryImported>(executed)).Proposal);
        Assert.Equal(0, w.Spy.AllCalls);
        Assert.Equal(BankEntryStatus.Open, w.Kernel.State<BankEntryState>(BankStreams.Entry(CompanyB, X1In(CompanyB)))!.Status);
    }

    [Fact]
    public void BER60_simulating_the_bound_import_gives_the_events_and_read_set_that_execute_commits()
    {
        // [SCENARIO] BER60 (and BER16's "nothing is written; the import afterwards commits the same", in the kernel): Both
        // compares events, errors and read streams of the simulation and the execution and checks the simulation wrote nothing.
        var w = Ber10();

        var (simulated, executed) = Both(w, P, S3());

        Assert.False(simulated.Committed);
        Assert.True(executed.Committed);
        Assert.Equal(BankRuleToys.Hint, PendingBank.ProviderOf(Assert.Single(Imported(simulated))!));
        Assert.Equal(Json(Imported(simulated)), Json(Imported(executed)));
        Assert.Equal(1, w.Spy[BankRuleToys.Hint]);
    }

    [Fact]
    public void BER64_replaying_the_log_rebuilds_entry_states_current_proposals_and_their_markers()
    {
        // [SCENARIO] BER64: BER10 (X1 by toy.hint), BER11 (S1 by toy.hint) and BER40 (an outside proposal of L4) committed.
        var w = Ber10();
        Commit(w, S3());
        Commit(w, S1());
        Commit(w, Propose(E4, BankProposalKind.RecordMade, VendorV, null, null, externalRef: "RUN-9"), Acme);
        Given(w.Kernel, P, new RejectBankEntryProposal(Id(), E1, "no"));

        var replayed = w.Kernel.Replay();

        foreach (var entry in new[] { X1, E1, E2, E3, E4 })
        {
            var before = Entry(w.Kernel, entry);
            var after = Entry(replayed, entry);
            Assert.Equal(Json(before), Json(after));
            Assert.Equal(Json(PendingBank.ProposalOf(before)), Json(PendingBank.ProposalOf(after)));
            Assert.Equal(PendingBank.ReplacementByOf(before), PendingBank.ReplacementByOf(after));
            Assert.Equal(before.ProposalRejected, after.ProposalRejected);
        }

        Assert.Equal(AcmeRecon, PendingBank.ReplacementByOf(Entry(replayed, E4)));
        Assert.Equal(AcmeSource, PendingBank.SourceOf(PendingBank.ProposalOf(Entry(replayed, E4))!));
        Assert.True(Entry(replayed, E1).ProposalRejected);
    }
}
