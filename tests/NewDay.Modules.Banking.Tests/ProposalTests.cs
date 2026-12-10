using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec bank §3 (B22–B29): proposals come from typed fields by fixed rules - the structured reference, reference
/// tokens in the remittance text that pass a scheme's check digits, the end-to-end id, and the counterparty IBAN of
/// a vendor account in effect. Payer names and other text decide nothing (design rule 7). A proposal never applies itself.
/// </summary>
public sealed class ProposalTests
{
    private static BankEntryProposal? ProposalOf(InMemoryKernel kernel, params BankStatementLine[] lines)
    {
        var result = Ok(kernel, P, Statement("S-" + Guid.NewGuid().ToString("N")[..8], 0m, lines));
        return All<BankEntryImported>(result)[0].Proposal;
    }

    private static BankEntryProposal Receive(string rule, PartyRef party, params PaymentApplication[] applications) =>
        new(BankProposalKind.RecordReceived, rule, party, null, applications);

    [Theory]
    [InlineData("13")]
    [InlineData(" 13 ")]
    [InlineData("1 3")]
    public void B22_the_structured_reference_proposes_the_open_invoice_that_carries_it(string reference)
    {
        // [SCENARIO] B22: compared normalised (no spaces, upper case), as payments compares references.
        var kernel = WithInvoices();

        var proposal = ProposalOf(kernel, Credit(434.00m, reference: reference));

        Assert.Equal(Json(Receive(BankProposalRules.Reference, C, new PaymentApplication("SI-1", 434.00m))), Json(proposal));
    }

    [Fact]
    public void B22_a_proposal_applies_nothing_by_itself()
    {
        var kernel = WithInvoices();
        var journal = kernel.Journal.Count;

        ProposalOf(kernel, Credit(434.00m, reference: "13"));

        Assert.Equal(434.00m, Item(kernel, "SI-1").Remaining);
        Assert.Equal(journal, kernel.Journal.Count);
        Assert.Empty(kernel.Log.Select(e => e.Event).OfType<PaymentRecorded>());
    }

    [Fact]
    public void B22_a_partly_paid_invoice_is_proposed_with_what_is_open_of_it()
    {
        var kernel = WithInvoices();
        Given(kernel, P, BankTestData.Receive(200.00m, applications: Apply("SI-1")));

        var proposal = ProposalOf(kernel, Credit(234.00m, reference: "13"));

        Assert.Equal(Json(Receive(BankProposalRules.Reference, C, new PaymentApplication("SI-1", 234.00m))), Json(proposal));
    }

    [Fact]
    public void B23_an_overpayment_proposes_the_whole_open_amount_and_leaves_the_rest_on_the_payment()
    {
        // [SCENARIO] B23
        var proposal = ProposalOf(WithInvoices(), Credit(500.00m, reference: "13"));

        Assert.Equal(Json(Receive(BankProposalRules.Reference, C, new PaymentApplication("SI-1", 434.00m))), Json(proposal));
    }

    [Fact]
    public void B23_an_underpayment_proposes_the_amount_paid()
    {
        var proposal = ProposalOf(WithInvoices(), Credit(100.00m, reference: "13"));

        Assert.Equal(Json(Receive(BankProposalRules.Reference, C, new PaymentApplication("SI-1", 100.00m))), Json(proposal));
    }

    [Fact]
    public void B24_a_closed_invoice_gives_no_proposal()
    {
        // [SCENARIO] B24
        var kernel = WithInvoices();
        Given(kernel, P, BankTestData.Receive(434.00m, applications: Apply("SI-1")));

        Assert.Null(ProposalOf(kernel, Credit(434.00m, reference: "13")));
    }

    [Fact]
    public void B24_a_reference_no_invoice_carries_gives_no_proposal() =>
        Assert.Null(ProposalOf(WithInvoices(), Credit(434.00m, reference: "14")));

    [Fact]
    public void B24_a_debit_with_a_customer_reference_gives_no_receipt_proposal() =>
        // Money out never proposes recording a receipt, whatever its reference.
        Assert.Null(ProposalOf(WithInvoices(), new BankStatementLine(Nov10, -434.00m, Nov10, null, null, null, PayerIban, "13", null)));

    [Fact]
    public void B25_a_token_of_the_remittance_text_that_passes_the_7_3_1_check_proposes_its_invoice()
    {
        // [SCENARIO] B25: "2026" is tried too and finds nothing; "26" is SI-2's reference.
        var proposal = ProposalOf(WithInvoices(), Credit(124.00m, remittance: "Arve 2026, ref 26."));

        Assert.Equal(Json(Receive(BankProposalRules.RemittanceReference, C, new PaymentApplication("SI-2", 124.00m))), Json(proposal));
    }

    [Fact]
    public void B25_a_token_with_a_wrong_check_digit_is_never_looked_up()
    {
        // "27" fails 7-3-1 (the check digit of 2 is 6), so even an item whose stored reference were 27 is not proposed; no
        // valid token -> no proposal. "SI-2" is a document number, not a reference.
        Assert.Null(ProposalOf(WithInvoices(), Credit(124.00m, remittance: "Arve SI-2 viide 27")));
    }

    [Fact]
    public void B25_the_structured_reference_wins_over_a_token_in_the_text()
    {
        var proposal = ProposalOf(WithInvoices(), Credit(434.00m, reference: "13", remittance: "viide 26"));

        Assert.Equal(Json(Receive(BankProposalRules.Reference, C, new PaymentApplication("SI-1", 434.00m))), Json(proposal));
    }

    [Fact]
    public void B25_the_payer_name_decides_nothing()
    {
        // A line naming customer D as payer with C's reference still proposes C's invoice; and D's name alone proposes nothing.
        var kernel = WithInvoices();
        var withReference = new BankStatementLine(Nov10, 434.00m, Nov10, null, null, CustomerDName, PayerIban, "13", null);
        var nameOnly = new BankStatementLine(Nov10, 124.00m, Nov10, null, null, CustomerName, PayerIban, null, CustomerName + " SI-2");

        Assert.Equal(C, ProposalOf(kernel, withReference)!.Party);
        Assert.Null(ProposalOf(kernel, nameOnly));
    }

    [Fact]
    public void B26_an_rf_reference_in_the_text_is_found_in_any_case()
    {
        // [SCENARIO] B26: an RF company; SI-1's reference is RF82SI1 (payments Y62).
        var kernel = WithParties();
        Given(kernel, P, new SetPaymentSetup(Id(), ReferenceScheme: PaymentReferences.Rf), Si1());

        var proposal = ProposalOf(kernel, Credit(434.00m, remittance: "makse rf82si1 aitäh"));

        Assert.Equal(Json(Receive(BankProposalRules.RemittanceReference, C, new PaymentApplication("SI-1", 434.00m))), Json(proposal));
    }

    [Fact]
    public void B27_a_debit_whose_end_to_end_id_is_an_unlinked_payment_made_from_this_account_proposes_linking_it()
    {
        // [SCENARIO] B27
        var proposal = ProposalOf(WithInvoicesAndPm1(), Debit(1000.00m, endToEndId: "PM-1"));

        Assert.Equal(Json(new BankEntryProposal(BankProposalKind.LinkPayment, BankProposalRules.EndToEndId, null, "PM-1", [])), Json(proposal));
    }

    [Fact]
    public void B27_no_link_is_proposed_for_another_amount_another_account_a_reversed_or_a_received_payment()
    {
        var kernel = WithInvoicesAndPm1();
        Assert.Null(ProposalOf(kernel, Debit(999.99m, endToEndId: "PM-1")));

        Given(kernel, P, Pay(50.00m, bankAccount: Cash));               // PM-2 from cash
        Assert.Null(ProposalOf(kernel, Debit(50.00m, endToEndId: "PM-2")));

        Given(kernel, P, Pay(60.00m), new ReversePayment(Id(), "PM-3", Nov21)); // PM-3 reversed
        Assert.Null(ProposalOf(kernel, Debit(60.00m, endToEndId: "PM-3")));

        Given(kernel, P, BankTestData.Receive(70.00m));                // PR-1, money in
        Assert.Null(ProposalOf(kernel, Debit(70.00m, endToEndId: "PR-1")));
    }

    [Fact]
    public void B27_a_payment_already_linked_to_an_entry_is_not_proposed_again()
    {
        var kernel = WithS1();
        Given(kernel, P, new MatchBankEntryToPayment(Id(), E3, "PM-1"));

        Assert.Null(ProposalOf(kernel, Debit(1000.00m, endToEndId: "PM-1")));
    }

    [Fact]
    public void B28_a_debit_to_the_one_vendor_with_that_iban_in_effect_proposes_paying_its_one_invoice_of_that_amount()
    {
        // [SCENARIO] B28
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, PurchaseInvoice(1000.00m));

        var proposal = ProposalOf(kernel, Debit(1000.00m, iban: IbanA));

        Assert.Equal(
            Json(new BankEntryProposal(BankProposalKind.RecordMade, BankProposalRules.VendorIban, V, null, [new PaymentApplication("PI-1", 1000.00m)])),
            Json(proposal));
    }

    [Fact]
    public void B28_a_pending_iban_never_proposes_a_vendor()
    {
        // [SCENARIO] B28, B96: V's B is only pending.
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, PurchaseInvoice(1000.00m));
        Given(kernel, AgentForP, new RequestVendorBankAccountChange(Id(), VendorV, [new VendorBankAccount(IbanB)]));

        Assert.Null(ProposalOf(kernel, Debit(1000.00m, iban: IbanB)));
    }

    [Fact]
    public void B28_no_proposal_when_no_or_two_open_invoices_have_that_amount()
    {
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, PurchaseInvoice(1000.00m), PurchaseInvoice(1000.00m, "A-1002"));

        Assert.Null(ProposalOf(kernel, Debit(1000.00m, iban: IbanA)));
        Assert.Null(ProposalOf(kernel, Debit(400.00m, iban: IbanA)));
    }

    [Fact]
    public void B28_the_end_to_end_id_wins_over_the_vendor_iban()
    {
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, PurchaseInvoice(1000.00m), Pay(1000.00m));

        var proposal = ProposalOf(kernel, Debit(1000.00m, endToEndId: "PM-1", iban: IbanA));

        Assert.Equal(BankProposalKind.LinkPayment, proposal!.Kind);
    }

    [Fact]
    public void B29_a_credit_without_reference_and_a_fee_line_get_no_proposal()
    {
        // [SCENARIO] B29
        var kernel = WithInvoices();

        Assert.Null(ProposalOf(kernel, Credit(434.00m)));
        Assert.Null(ProposalOf(kernel, Debit(2.50m)));
    }
}
