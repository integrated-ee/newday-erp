using NewDay.Kernel;
using NewDay.Modules.Finance;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec docs/specs/bank-web.md §2 (BW20–BW25): <c>bank-entry.reverse-posting</c> is the compensating command of a posting
/// (design rule 4): the same number, every line negated on the reversal's date, the entry open again as it was. And §3
/// (BW30, BW31): <c>bank-entry.reject-proposal</c>.
/// </summary>
public sealed class ReversePostingAndProposalTests
{
    [Fact]
    public void BW20_reversing_negates_the_posting_under_the_same_number_and_opens_the_entry_again()
    {
        // [SCENARIO] BW20
        var kernel = WithS1();
        Given(kernel, P, Post(E4, To(FinancialCosts)));
        var before = Snapshot(kernel);

        var result = Ok(kernel, P, Reverse(E4, Nov30));

        var reversed = One<BankEntryPostingReversed>(result);
        Assert.Equal((E4, "BP-1", Nov30), (reversed.EntryId, reversed.PostingNo, reversed.PostingDate));
        Assert.Empty(reversed.TaxLines);
        var entry = Assert.Single(result.JournalEntries);
        Assert.Equal((Nov30, "BP-1"), (entry.PostingDate, entry.DocumentNo));
        Assert.Equal(new[] { (BankGl, 2.50m), (FinancialCosts, -2.50m) }, entry.Lines.Select(l => (l.Account, l.Amount.Amount)).ToArray());
        Assert.Empty(result.Numbers);
        Assert.Equal(1L, kernel.LastSequence(Company, BankNumberSeries.Posting));

        var state = Entry(kernel, E4);
        Assert.Equal((BankEntryStatus.Open, (string?)null, (string?)null), (state.Status, state.PostingNo, state.PaymentNo));
        Assert.NotEqual(before, Snapshot(kernel));
    }

    [Fact]
    public void BW21_a_posting_in_a_closed_period_is_reversed_in_an_open_one_with_its_vat_on_the_reversal_date()
    {
        // [SCENARIO] BW21
        var kernel = WithS9();
        Given(kernel, P, Post(EM1, To(OperatingExpenses, tax: Standard)), new ClosePeriod(Id(), Nov1));

        Refused(kernel, P, Reverse(EM1, Nov30), PeriodErrorCodes.Closed);
        var result = Ok(kernel, P, Reverse(EM1, Dec1));

        var entry = Assert.Single(result.JournalEntries);
        Assert.Equal(Dec1, entry.PostingDate);
        Assert.Equal(new[] { (BankGl, 12.40m), (OperatingExpenses, -10.00m), (VatDeductible, -2.40m) }, entry.Lines.Select(l => (l.Account, l.Amount.Amount)).ToArray());
        var vat = entry.Lines.Single(l => l.Account == VatDeductible);
        Assert.True(vat.TaxDate is null || vat.TaxDate == Dec1, "The reversal's VAT falls on its own date.");
        Assert.Equal(
            new PostedBankEntryTaxLine(Standard, TaxTreatment.Normal, 24m, Dec1, 10.00m, 2.40m, 10.00m, 2.40m, VatDeductible, null),
            Assert.Single(One<BankEntryPostingReversed>(result).TaxLines));
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, EM1).Status);
    }

    [Fact]
    public void BW22_only_a_posted_entry_can_be_reversed_and_not_before_its_posting()
    {
        // [SCENARIO] BW22
        var kernel = WithS1();
        Given(kernel, P, BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")));

        Refused(kernel, P, Reverse(E4, Nov30), BankErrors.EntryNotPosted, "entryId");
        Refused(kernel, P, Reverse(E1, Nov30), BankErrors.EntryNotPosted, "entryId");
        Given(kernel, P, Post(E4, To(FinancialCosts)));
        Refused(kernel, P, Reverse(E4, Nov21), BankErrors.EntryReversalBeforePosting, "postingDate");
        Given(kernel, P, Reverse(E4, Nov30));
        Refused(kernel, P, Reverse(E4, Nov30), BankErrors.EntryNotPosted, "entryId");
        Refused(kernel, P, Reverse(Guid.NewGuid(), Nov30), BankErrors.EntryNotFound, "entryId");
    }

    [Fact]
    public void BW23_posting_again_after_a_reversal_draws_a_new_number()
    {
        // [SCENARIO] BW23
        var kernel = WithS1();
        Given(kernel, P, Post(E4, To(FinancialCosts)), Reverse(E4, Nov30));

        var result = Ok(kernel, P, Post(E4, To(OperatingExpenses)));

        Assert.Equal("BP-2", Assert.Single(result.Numbers).Value);
        Assert.Equal((BankEntryStatus.Posted, (string?)"BP-2"), (Entry(kernel, E4).Status, Entry(kernel, E4).PostingNo));
    }

    [Fact]
    public void BW24_a_reversal_restores_the_entry_with_its_proposal_exactly()
    {
        // [SCENARIO] BW24
        var kernel = WithS1();
        var before = Json(Entry(kernel, E1));
        Assert.NotNull(Entry(kernel, E1).Entry.Proposal);

        Given(kernel, P, Post(E1, To("3100")), Reverse(E1, Nov10));

        Assert.Equal(before, Json(Entry(kernel, E1)));
    }

    [Fact]
    public void BW25_a_statement_with_a_posted_entry_cannot_be_voided()
    {
        // [SCENARIO] BW25
        var kernel = WithS1();
        Given(kernel, P, Post(E4, To(FinancialCosts)));

        var error = Refused(kernel, P, new VoidBankStatement(Id(), Lhv, S1Id, "wrong file"), BankErrors.StatementHasMatchedEntries, "statementId");

        Assert.Equal("bank-entry.reverse-posting", error.Suggestion?.Command);
    }

    [Fact]
    public void BW20_retrying_a_reversal_is_a_duplicate()
    {
        var kernel = WithS1();
        Given(kernel, P, Post(E4, To(FinancialCosts)));
        var reverse = Reverse(E4, Nov30);
        var first = Ok(kernel, P, reverse);
        var journal = kernel.Journal.Count;

        var retry = kernel.Execute(P, CommandPlan.Of(reverse));

        Assert.True(retry.Duplicate && retry.Committed, Json(retry.Errors));
        Assert.Equal(Json(first.Events), Json(retry.Events));
        Assert.Equal(journal, kernel.Journal.Count);
    }

    [Fact]
    public void BW30_rejecting_a_proposal_leaves_the_entry_open_without_one()
    {
        // [SCENARIO] BW30
        var kernel = WithS1();

        var result = Ok(kernel, P, new RejectBankEntryProposal(Id(), E1, "not this invoice"));

        Assert.Equal(new BankEntryProposalRejected(E1, BankProposalRules.Reference, "not this invoice"), One<BankEntryProposalRejected>(result));
        Assert.Contains(result.Events, e => e.Stream == BankStreams.Entry(Company, E1) && e.Event is BankEntryProposalRejected);
        var state = Entry(kernel, E1);
        Assert.Equal((BankEntryStatus.Open, true), (state.Status, state.ProposalRejected));
        Assert.Empty(result.JournalEntries);
    }

    [Fact]
    public void BW31_rejecting_needs_an_open_entry_with_a_proposal()
    {
        // [SCENARIO] BW31
        var kernel = WithS1();
        Given(kernel, P, BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")));

        Refused(kernel, P, new RejectBankEntryProposal(Id(), E4), BankErrors.EntryNoProposal, "entryId");
        Refused(kernel, P, new RejectBankEntryProposal(Id(), E1), BankErrors.EntryNotOpen, "entryId");
        Refused(kernel, P, new RejectBankEntryProposal(Id(), Guid.NewGuid()), BankErrors.EntryNotFound, "entryId");
        Given(kernel, P, new RejectBankEntryProposal(Id(), E2));
        Refused(kernel, P, new RejectBankEntryProposal(Id(), E2), BankErrors.EntryNoProposal, "entryId");
    }

    [Fact]
    public void BW30_a_rejected_proposal_does_not_stop_a_person_recording_the_payment()
    {
        // As B31: an entry without a proposal can still be matched by a person.
        var kernel = WithS1();
        Given(kernel, P, new RejectBankEntryProposal(Id(), E1));

        Ok(kernel, P, BankTestData.Receive(434.00m, Nov10, bankEntryId: E1));

        Assert.Equal(BankEntryStatus.Matched, Entry(kernel, E1).Status);
    }
}
