using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec bank §4 (B30–B39): a person confirms a proposal by running the payment command it pre-fills, with the entry's
/// id; the bank module checks the entry and marks it matched in the same transaction. Existing payments are linked;
/// links are undone by unmatching or by reversing the payment. The bank module never posts a journal entry itself.
/// </summary>
public sealed class MatchingTests
{
    private static RecordReceivedPayment ConfirmL1(Guid? entry = null) =>
        BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: entry ?? E1, applications: Apply("SI-1"));

    [Fact]
    public void B30_recording_the_proposed_payment_with_the_entry_id_posts_it_and_matches_the_entry_in_one_transaction()
    {
        // [SCENARIO] B30: PR-1 as payments Y11, plus bank.entry-matched (L1, PR-1, recorded).
        var kernel = WithS1();

        var result = Ok(kernel, P, ConfirmL1());

        Assert.Equal("PR-1", Assert.Single(result.Numbers).Value);
        var entry = Assert.Single(result.JournalEntries);
        Assert.Equal(new[] { (BankGl, 434.00m), (Receivables, -434.00m) }, entry.Lines.Select(l => (l.Account, l.Amount.Amount)).ToArray());
        Assert.Equal(new BankEntryMatched(E1, "PR-1", BankMatchKind.Recorded), One<BankEntryMatched>(result));
        Assert.Contains(result.Events, e => e.Stream == BankStreams.Entry(Company, E1) && e.Event is BankEntryMatched);
        Assert.Equal(new BankEntryState(Entry(kernel, E1).Entry, BankEntryStatus.Matched, "PR-1"), Entry(kernel, E1));
        Assert.Equal(0m, Item(kernel, "SI-1").Remaining);
    }

    [Fact]
    public void B30_the_entry_events_follow_the_payment_events()
    {
        var kernel = WithS1();

        var result = Ok(kernel, P, ConfirmL1());

        var events = result.Events.Select(e => e.Event).ToArray();
        Assert.True(
            Array.FindIndex(events, e => e is PaymentRecorded) < Array.FindIndex(events, e => e is BankEntryMatched),
            "The entry is matched to the payment the same plan recorded, so its event comes after the payment's.");
    }

    [Fact]
    public void B31_any_payment_made_of_the_right_amount_date_and_account_can_record_an_entry_without_a_proposal()
    {
        // [SCENARIO] B31: the bank fee L4 is recorded as a payment made to V (a person decides; the proposal was none).
        var kernel = WithS1();

        var result = Ok(kernel, P, Pay(2.50m, Nov30, bankEntryId: E4));

        Assert.Equal("PM-2", Assert.Single(result.Numbers).Value);
        Assert.Equal(new BankEntryMatched(E4, "PM-2", BankMatchKind.Recorded), One<BankEntryMatched>(result));
    }

    [Fact]
    public void B32_a_payment_of_another_amount_is_refused_and_nothing_is_posted_or_drawn()
    {
        // [SCENARIO] B32
        var kernel = WithS1();

        Refused(kernel, P, BankTestData.Receive(400.00m, Nov10, bankEntryId: E1), BankErrors.EntryAmountMismatch, "amount");

        Assert.Equal(0L, kernel.LastSequence(Company, PaymentNumberSeries.Received));
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, E1).Status);
    }

    [Fact]
    public void B32_a_payment_dated_other_than_the_booking_date_is_refused() =>
        Refused(WithS1(), P, BankTestData.Receive(434.00m, Nov11, bankEntryId: E1), BankErrors.EntryDateMismatch, "postingDate");

    [Fact]
    public void B32_a_payment_to_another_gl_account_is_refused() =>
        Refused(WithS1(), P, BankTestData.Receive(434.00m, Nov10, bankAccount: Cash, bankEntryId: E1), BankErrors.EntryAccountMismatch, "bankAccount");

    [Fact]
    public void B32_a_payment_in_another_currency_is_refused()
    {
        var kernel = WithS1();
        Given(kernel, P, new CreateCurrency(Id(), Usd, "US dollar", 2), new SetExchangeRate(Id(), Usd, Nov1, 0.92m));

        Refused(kernel, P, BankTestData.Receive(434.00m, Nov10, currency: Usd, bankEntryId: E1), BankErrors.EntryCurrencyMismatch, "currency");
    }

    [Fact]
    public void B32_money_in_recorded_as_a_payment_made_and_money_out_as_a_receipt_are_refused()
    {
        var kernel = WithS1();

        Refused(kernel, P, Pay(434.00m, Nov10, bankEntryId: E1), BankErrors.EntryDirectionMismatch, "bankEntryId");
        Refused(kernel, P, BankTestData.Receive(2.50m, Nov30, bankEntryId: E4), BankErrors.EntryDirectionMismatch, "bankEntryId");
    }

    [Fact]
    public void B33_a_matched_entry_cannot_be_matched_again()
    {
        // [SCENARIO] B33
        var kernel = WithS1();
        Given(kernel, P, ConfirmL1());

        Refused(kernel, P, ConfirmL1(), BankErrors.EntryNotOpen, "bankEntryId");
        Assert.Equal("PR-1", Entry(kernel, E1).PaymentNo);
    }

    [Fact]
    public void B33_an_unknown_entry_is_refused() =>
        Refused(WithS1(), P, ConfirmL1(Guid.NewGuid()), BankErrors.EntryNotFound, "bankEntryId");

    [Fact]
    public void B33_a_payment_without_an_entry_id_is_untouched_by_the_bank_module()
    {
        var kernel = WithS1();

        var result = Ok(kernel, P, BankTestData.Receive(434.00m, Nov10, applications: Apply("SI-1")));

        Assert.Empty(All<BankEntryMatched>(result));
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, E1).Status);
    }

    [Fact]
    public void B34_linking_an_entry_to_an_existing_payment_posts_nothing()
    {
        // [SCENARIO] B34
        var kernel = WithS1();
        var journal = kernel.Journal.Count;

        var result = Ok(kernel, P, new MatchBankEntryToPayment(Id(), E3, "PM-1"));

        Assert.Equal(new BankEntryMatched(E3, "PM-1", BankMatchKind.Linked), One<BankEntryMatched>(result));
        Assert.Empty(result.JournalEntries);
        Assert.Equal(journal, kernel.Journal.Count);
        Assert.Equal(BankEntryStatus.Matched, Entry(kernel, E3).Status);
    }

    [Fact]
    public void B35_a_payment_can_be_linked_to_one_entry_only_and_an_entry_to_one_payment()
    {
        // [SCENARIO] B35
        var kernel = WithS1();
        Given(kernel, P, new MatchBankEntryToPayment(Id(), E3, "PM-1"));
        Given(kernel, P, Statement(S2Id, 555.50m, Debit(1000.00m, endToEndId: "PM-1", bankRef: "B1")));

        Refused(kernel, P, new MatchBankEntryToPayment(Id(), EntryId(S2Id, 1), "PM-1"), BankErrors.EntryPaymentAlreadyMatched, "paymentNo");

        Given(kernel, P, Pay(1000.00m));
        Refused(kernel, P, new MatchBankEntryToPayment(Id(), E3, "PM-2"), BankErrors.EntryNotOpen, "entryId");
    }

    [Fact]
    public void B35_a_payment_recorded_for_an_entry_cannot_be_linked_to_another()
    {
        var kernel = WithS1();
        Given(kernel, P, ConfirmL1());
        Given(kernel, P, Statement(S2Id, 555.50m, Credit(434.00m, bankRef: "B1")));

        Refused(kernel, P, new MatchBankEntryToPayment(Id(), EntryId(S2Id, 1), "PR-1"), BankErrors.EntryPaymentAlreadyMatched, "paymentNo");
    }

    [Fact]
    public void B35_a_link_checks_the_payment_like_a_recorded_one()
    {
        var kernel = WithS1();
        Given(kernel, P, Pay(999.00m), Pay(1000.00m, Nov19), Pay(1000.00m, bankAccount: Cash), BankTestData.Receive(1000.00m, Nov20)); // PM-2, PM-3, PM-4, PR-1

        Refused(kernel, P, new MatchBankEntryToPayment(Id(), E3, "PM-2"), BankErrors.EntryAmountMismatch, "paymentNo");
        Refused(kernel, P, new MatchBankEntryToPayment(Id(), E3, "PM-3"), BankErrors.EntryDateMismatch, "paymentNo");
        Refused(kernel, P, new MatchBankEntryToPayment(Id(), E3, "PM-4"), BankErrors.EntryAccountMismatch, "paymentNo");
        Refused(kernel, P, new MatchBankEntryToPayment(Id(), E3, "PR-1"), BankErrors.EntryDirectionMismatch, "paymentNo");
        Refused(kernel, P, new MatchBankEntryToPayment(Id(), E3, "PM-9"), PaymentErrors.PaymentNotFound, "paymentNo");
    }

    [Fact]
    public void B35_a_reversed_payment_cannot_be_linked()
    {
        var kernel = WithS1();
        Given(kernel, P, new ReversePayment(Id(), "PM-1", Nov21));

        Refused(kernel, P, new MatchBankEntryToPayment(Id(), E3, "PM-1"), BankErrors.EntryPaymentReversed, "paymentNo");
    }

    [Fact]
    public void B36_unmatching_opens_the_entry_again_and_leaves_the_payment_linkable()
    {
        // [SCENARIO] B36
        var kernel = WithS1();
        Given(kernel, P, new MatchBankEntryToPayment(Id(), E3, "PM-1"));
        var journal = kernel.Journal.Count;

        var result = Ok(kernel, P, new UnmatchBankEntry(Id(), E3));

        Assert.Equal(new BankEntryUnmatched(E3, "PM-1", BankUnmatchReason.Unmatched), One<BankEntryUnmatched>(result));
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, E3).Status);
        Assert.Null(Entry(kernel, E3).PaymentNo);
        Assert.Equal(journal, kernel.Journal.Count);
        Assert.Null(kernel.State<PaymentState>(PaymentStreams.Payment(Company, "PM-1"))!.ReversedOn);
        Ok(kernel, P, new MatchBankEntryToPayment(Id(), E3, "PM-1"));
    }

    [Fact]
    public void B36_unmatching_an_open_entry_is_refused() =>
        Refused(WithS1(), P, new UnmatchBankEntry(Id(), E3), BankErrors.EntryNotMatched, "entryId");

    [Fact]
    public void B37_reversing_the_payment_of_a_matched_entry_opens_the_entry_again()
    {
        // [SCENARIO] B37: unapply PR-1's settlement, then reverse PR-1; the reversal unmatches L1 in the same transaction.
        var kernel = WithS1();
        var confirm = ConfirmL1();
        Given(kernel, P, confirm, new UnapplySettlement(Id(), confirm.CommandId, Nov11));

        var result = Ok(kernel, P, new ReversePayment(Id(), "PR-1", Nov11));

        Assert.Equal(new BankEntryUnmatched(E1, "PR-1", BankUnmatchReason.PaymentReversed), One<BankEntryUnmatched>(result));
        Assert.Contains(result.Events, e => e.Event is PaymentReversed);
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, E1).Status);
    }

    [Fact]
    public void B37_reversing_a_payment_no_entry_is_matched_to_unmatches_nothing()
    {
        var kernel = WithS1();

        var result = Ok(kernel, P, new ReversePayment(Id(), "PM-1", Nov21));

        Assert.Empty(All<BankEntryUnmatched>(result));
    }

    [Fact]
    public void B38_matching_into_a_closed_period_is_refused_by_the_payment_and_the_entry_stays_open()
    {
        // [SCENARIO] B38
        var kernel = WithS1();
        Given(kernel, P, new ClosePeriod(Id(), Nov1));

        Refused(kernel, P, ConfirmL1(), PeriodErrorCodes.Closed);

        Assert.Equal(BankEntryStatus.Open, Entry(kernel, E1).Status);
    }

    [Fact]
    public void B39_retrying_the_confirmation_is_a_duplicate_one_payment_and_one_match()
    {
        // [SCENARIO] B39
        var kernel = WithS1();
        var confirm = ConfirmL1();
        var first = Ok(kernel, P, confirm);
        var log = kernel.Log.Count;
        var journal = kernel.Journal.Count;

        var retry = kernel.Execute(P, CommandPlan.Of(confirm));

        Assert.True(retry.Duplicate && retry.Committed);
        Assert.Equal(Json(first.Events), Json(retry.Events));
        Assert.Equal((log, journal), (kernel.Log.Count, kernel.Journal.Count));
        Assert.Single(kernel.Log, e => e.Event is BankEntryMatched);
        Assert.Equal(1L, kernel.LastSequence(Company, PaymentNumberSeries.Received));
    }

    [Fact]
    public void The_bank_module_never_posts_a_journal_entry_of_its_own()
    {
        // [INVARIANT] Matching posts only through payments: after importing, confirming, linking and unmatching, every
        // entry in the journal was posted by a payment command, and 1020's balance is the sum of the payments on it.
        var kernel = WithS1();
        Given(kernel, P, ConfirmL1(), new MatchBankEntryToPayment(Id(), E3, "PM-1"), new UnmatchBankEntry(Id(), E3), Pay(2.50m, Nov30, bankEntryId: E4));

        var bankCommands = kernel.Audit.Where(a => a.CommandName.StartsWith("bank", StringComparison.Ordinal)).Select(a => a.CommandId).ToHashSet();
        Assert.NotEmpty(bankCommands);
        Assert.DoesNotContain(kernel.Journal, e => bankCommands.Contains(e.CommandId));
        var payments = kernel.Log.Select(e => e.Event).OfType<PaymentRecorded>().Where(p => p.BankAccount == BankGl)
            .Sum(p => p.Direction == PaymentDirection.Received ? p.AmountAccounting : -p.AmountAccounting);
        Assert.Equal(payments, Balance(kernel, BankGl));
    }
}
