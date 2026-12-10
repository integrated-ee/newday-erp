using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec bank §5 (B50–B66): payment files are built from payments made, one bank account and execution date, each to a
/// vendor bank account in effect when the file is generated; a person with a recent sign-in generates them; a file is
/// regenerated only with a reason, marked sent, or cancelled; payments in an unsent file cannot be reversed.
/// </summary>
public sealed class PaymentFileTests
{
    private static readonly Guid F = new("6f1e0000-0000-4000-8000-0000000000f1");

    private static readonly Guid F2 = new("6f1e0000-0000-4000-8000-0000000000f2");

    private static CreatePaymentFile Create(Guid? fileId = null, DateOnly? date = null, params PaymentFileLine[] lines) =>
        new(Id(), fileId ?? F, Lhv, date ?? Nov20, lines.Length == 0 ? [new PaymentFileLine("PM-1")] : lines);

    /// <summary>B50's givens: V with A (BIC HABAEE2X) in effect, PI-1 1000.00 (A-1001), PM-1 1000.00 on 20 Nov from 1020 applying PI-1.</summary>
    private static InMemoryKernel WithPm1(string? reference = null)
    {
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, PurchaseInvoice(1000.00m), Pay(1000.00m, reference: reference, applications: Apply("PI-1")));
        return kernel;
    }

    private static PaymentFileState File(InMemoryKernel kernel, Guid? fileId = null) =>
        kernel.State<PaymentFileState>(BankStreams.PaymentFile(Company, fileId ?? F)) ?? throw new InvalidOperationException("No such file.");

    private static PaymentFileTransaction Pm1Transaction(string? reference = null, string? remittance = "A-1001", string iban = IbanA, string? bic = BicA) =>
        new("PM-1", "PM-1", VendorV, VendorName, iban, bic, 1000.00m, Eur, reference, remittance);

    [Fact]
    public void B50_a_person_creates_a_payment_file_from_a_payment_made_to_the_vendor_account_in_effect()
    {
        // [SCENARIO] B50
        var kernel = WithPm1();

        var result = Ok(kernel, P, Create());

        var expected = new PaymentFileCreated(F, Lhv, CompanyName, LhvIban, LhvBic, Eur, Nov20, F.ToString("N"), 1, 1, 1000.00m, [Pm1Transaction()]);
        Assert.Equal(Json(new Event[] { expected }), Json(result.Events.Select(e => e.Event).ToArray()));
        Assert.Equal(BankStreams.PaymentFile(Company, F), Assert.Single(result.Events).Stream);
        Assert.Empty(result.JournalEntries);
        Assert.Equal(Json(new PaymentFileState(expected, 1, F.ToString("N"), PaymentFileStatus.Created)), Json(File(kernel)));
    }

    [Fact]
    public void B50_the_message_id_is_at_most_35_characters_and_the_end_to_end_id_is_the_payment_number()
    {
        var kernel = WithPm1();

        var created = One<PaymentFileCreated>(Ok(kernel, P, Create()));

        Assert.True(created.MessageId.Length <= 35);
        Assert.Equal("PM-1", Assert.Single(created.Transactions).EndToEndId);
    }

    [Fact]
    public void B50_several_payments_keep_the_order_given_and_sum_to_the_control_sum()
    {
        var kernel = WithPm1();
        Given(kernel, P, new CreateVendor(Id(), VendorW, VendorWName, Localization.EE.EstonianPostingGroups.Domestic, 30, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic));
        ConfirmAccounts(kernel, VendorW, new VendorBankAccount(IbanC));
        Given(kernel, P, PurchaseInvoice(250.25m, "W-7", VendorW), PurchaseInvoice(100.00m, "W-8", VendorW), Pay(350.25m, vendorId: VendorW, applications: [Apply("PI-2"), Apply("PI-3")]));

        var created = One<PaymentFileCreated>(Ok(kernel, P, Create(lines: [new PaymentFileLine("PM-2"), new PaymentFileLine("PM-1")])));

        Assert.Equal(new[] { "PM-2", "PM-1" }, created.Transactions.Select(t => t.PaymentNo).ToArray());
        Assert.Equal((2, 1350.25m), (created.NumberOfTransactions, created.ControlSum));
        var w = created.Transactions[0];
        Assert.Equal((VendorW, VendorWName, IbanC, (string?)null, 350.25m, "W-7, W-8"), (w.VendorId, w.VendorName, w.Iban, w.Bic, w.Amount, w.RemittanceText));
    }

    [Fact]
    public void B50_a_payment_applied_to_nothing_carries_its_own_number_as_remittance_text()
    {
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, Pay(10.00m));

        var created = One<PaymentFileCreated>(Ok(kernel, P, Create()));

        Assert.Equal("PM-1", Assert.Single(created.Transactions).RemittanceText);
    }

    [Fact]
    public void B50_the_remittance_text_is_cut_to_140_characters()
    {
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        var invoices = Enumerable.Range(1, 12).Select(i => PurchaseInvoice(1.00m, FormattableString.Invariant($"INVOICE-NUMBER-{i:D4}"))).ToArray();
        Given(kernel, P, invoices);
        Given(kernel, P, Pay(12.00m, applications: [.. Enumerable.Range(1, 12).Select(i => Apply(FormattableString.Invariant($"PI-{i}")))]));

        var text = Assert.Single(One<PaymentFileCreated>(Ok(kernel, P, Create())).Transactions).RemittanceText!;

        Assert.Equal(140, text.Length);
        Assert.StartsWith("INVOICE-NUMBER-0001, INVOICE-NUMBER-0002", text, StringComparison.Ordinal);
    }

    [Fact]
    public void B51_a_payment_with_a_reference_carries_it_as_structured_reference_and_no_text()
    {
        // [SCENARIO] B51
        var kernel = WithPm1(reference: "RF18539007547034");

        var created = One<PaymentFileCreated>(Ok(kernel, P, Create()));

        Assert.Equal(Json(Pm1Transaction(reference: "RF18539007547034", remittance: null)), Json(Assert.Single(created.Transactions)));
    }

    [Fact]
    public void B52_the_document_of_a_file_carries_what_the_event_says_and_the_given_creation_time()
    {
        // [SCENARIO] B52 (the typed document; the XML is tested in Localization.EU's Pain001FormatTests).
        var kernel = WithPm1();
        Given(kernel, P, Create());
        var at = new DateTimeOffset(2026, 11, 20, 8, 30, 0, TimeSpan.Zero);

        var document = PaymentFiles.Document(File(kernel), at);

        Assert.Equal(
            Json(new PaymentFileDocument(F.ToString("N"), at, CompanyName, CompanyName, LhvIban, LhvBic, Nov20, Eur, [Pm1Transaction()])),
            Json(document));
    }

    [Fact]
    public void B53_a_pending_iban_is_refused_and_without_an_iban_the_account_in_effect_is_used()
    {
        // [SCENARIO] B53, B96
        var kernel = WithPm1();
        Given(kernel, AgentForP, new RequestVendorBankAccountChange(Id(), VendorV, [new VendorBankAccount(IbanB)]));

        Refused(kernel, P, Create(lines: new PaymentFileLine("PM-1", IbanB)), BankErrors.FileIbanNotConfirmed, "lines[0].iban");

        var created = One<PaymentFileCreated>(Ok(kernel, P, Create()));
        Assert.Equal(IbanA, Assert.Single(created.Transactions).Iban);
    }

    [Fact]
    public void B53_an_iban_the_vendor_never_had_is_refused_and_one_in_effect_is_accepted_written_differently()
    {
        var kernel = WithPm1();

        Refused(kernel, P, Create(lines: new PaymentFileLine("PM-1", IbanC)), BankErrors.FileIbanNotConfirmed, "lines[0].iban");
        var created = One<PaymentFileCreated>(Ok(kernel, P, Create(lines: new PaymentFileLine("PM-1", "ee38 2200 2210 2014 5685"))));
        Assert.Equal(IbanA, Assert.Single(created.Transactions).Iban);
    }

    [Fact]
    public void B54_a_vendor_with_two_accounts_in_effect_needs_the_iban_named()
    {
        // [SCENARIO] B54
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA), new VendorBankAccount(IbanB));
        Given(kernel, P, Pay(10.00m));

        Refused(kernel, P, Create(), BankErrors.FileIbanRequired, "lines[0].iban");
        var created = One<PaymentFileCreated>(Ok(kernel, P, Create(lines: new PaymentFileLine("PM-1", IbanB))));
        Assert.Equal((IbanB, (string?)null), (created.Transactions[0].Iban, created.Transactions[0].Bic));
    }

    [Fact]
    public void B55_a_vendor_with_only_a_pending_account_cannot_be_paid_by_file()
    {
        // [SCENARIO] B55: the account requested at creation was never confirmed.
        var kernel = WithParties();
        Given(kernel, P, NewVendor(VendorW, VendorWName, [new VendorBankAccount(IbanC)]), Pay(10.00m, vendorId: VendorW));

        var error = Refused(kernel, P, Create(), BankErrors.FileVendorHasNoBankAccount, "lines[0].paymentNo");

        Assert.Equal("vendor.request-bank-account-change", error.Suggestion?.Command);
    }

    [Fact]
    public void B56_payments_that_cannot_be_in_this_file_are_refused_on_their_line()
    {
        // [SCENARIO] B56
        var kernel = WithPm1();
        Given(kernel, P, new CreateCurrency(Id(), Usd, "US dollar", 2), new SetExchangeRate(Id(), Usd, Nov1, 0.92m));
        Given(kernel, P,
            BankTestData.Receive(5.00m, Nov20),                  // PR-1
            Pay(6.00m), new ReversePayment(Id(), "PM-2", Nov20), // PM-2 reversed
            Pay(7.00m, bankAccount: Cash),                       // PM-3 from cash
            Pay(8.00m, currency: Usd),                           // PM-4 in USD
            Pay(9.00m, Nov19));                                  // PM-5 on 19 Nov

        Refused(kernel, P, Create(lines: [new PaymentFileLine("PM-1"), new PaymentFileLine("PR-1")]), BankErrors.FileNotAPaymentMade, "lines[1].paymentNo");
        Refused(kernel, P, Create(lines: new PaymentFileLine("PM-2")), BankErrors.FilePaymentReversed, "lines[0].paymentNo");
        Refused(kernel, P, Create(lines: new PaymentFileLine("PM-3")), BankErrors.FileBankAccountMismatch, "lines[0].paymentNo");
        Refused(kernel, P, Create(lines: new PaymentFileLine("PM-4")), BankErrors.FileCurrencyMismatch, "lines[0].paymentNo");
        Refused(kernel, P, Create(lines: new PaymentFileLine("PM-5")), BankErrors.FileDateMismatch, "lines[0].paymentNo");
        Refused(kernel, P, Create(lines: [new PaymentFileLine("PM-1"), new PaymentFileLine("PM-1")]), BankErrors.FileDuplicatePayment, "lines[1].paymentNo");
        Refused(kernel, P, Create(lines: new PaymentFileLine("PM-9")), PaymentErrors.PaymentNotFound, "lines[0].paymentNo");
        Refused(kernel, P, new CreatePaymentFile(Id(), F, Lhv, Nov20, []), BankErrors.FileNoLines, "lines");
        Assert.Null(kernel.State<PaymentFileState>(BankStreams.PaymentFile(Company, F)));
    }

    [Fact]
    public void B57_a_payment_in_a_file_that_is_not_cancelled_cannot_go_in_another_until_that_file_is_cancelled()
    {
        // [SCENARIO] B57
        var kernel = WithPm1();
        Given(kernel, P, Create());

        var error = Refused(kernel, P, Create(F2), BankErrors.FilePaymentInFile, "lines[0].paymentNo");
        Assert.Contains(F.ToString("D"), error.Message, StringComparison.OrdinalIgnoreCase);

        Given(kernel, P, new CancelPaymentFile(Id(), F, "wrong date"));
        Ok(kernel, P, Create(F2));
    }

    [Fact]
    public void B58_a_file_id_used_before_is_refused_and_a_retry_of_the_first_command_is_a_duplicate()
    {
        // [SCENARIO] B58
        var kernel = WithPm1();
        Given(kernel, P, Pay(5.00m));
        var create = Create();
        var first = Ok(kernel, P, create);

        Refused(kernel, P, Create(lines: new PaymentFileLine("PM-2")), BankErrors.FileExists, "fileId");

        var retry = kernel.Execute(P, CommandPlan.Of(create));
        Assert.True(retry.Duplicate && retry.Committed);
        Assert.Equal(Json(first.Events), Json(retry.Events));
    }

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Plugin)]
    [InlineData(ActorKind.System)]
    public void B59_only_a_person_creates_a_payment_file(ActorKind kind)
    {
        // [SCENARIO] B59
        var kernel = WithPm1();

        Refused(kernel, As(kind), Create(), BankErrors.FileNeedsPerson);
    }

    [Fact]
    public void B59_an_agent_acting_for_a_person_does_not_create_a_payment_file() =>
        Refused(WithPm1(), AgentForP, Create(), BankErrors.FileNeedsPerson);

    [Fact]
    public void B60_a_person_signed_in_more_than_15_minutes_ago_is_refused_and_exactly_15_minutes_is_accepted()
    {
        // [SCENARIO] B60: step-up, measured by the kernel's clock.
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var kernel = NewKernel(clock, NewLhv(), NewVendor());
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, Pay(1000.00m));
        CommandContext SignedIn(TimeSpan ago) => P with { SignedInAt = clock.Now - ago };

        var error = Refused(kernel, SignedIn(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1)), Create(), KernelErrorCodes.RecentSignInRequired);
        Assert.Equal("recent-sign-in", error.Rule);
        Refused(kernel, P with { SignedInAt = null }, Create(), KernelErrorCodes.RecentSignInRequired);

        Ok(kernel, SignedIn(TimeSpan.FromMinutes(15)), Create());
    }

    [Fact]
    public void B61_regenerating_with_a_reason_makes_version_2_with_a_new_message_id_and_the_same_lines()
    {
        // [SCENARIO] B61
        var kernel = WithPm1();
        Given(kernel, P, Create());

        var result = Ok(kernel, P, new RegeneratePaymentFile(Id(), F, "bank rejected the upload"));

        Assert.Equal(new PaymentFileRegenerated(F, 2, F.ToString("N") + "-2", "bank rejected the upload"), One<PaymentFileRegenerated>(result));
        var state = File(kernel);
        Assert.Equal((2, F.ToString("N") + "-2", PaymentFileStatus.Created), (state.Version, state.MessageId, state.Status));
        Assert.Equal(Json(new[] { Pm1Transaction() }), Json(state.File.Transactions));
        Assert.Equal(F.ToString("N") + "-2", PaymentFiles.Document(state, DateTimeOffset.UnixEpoch).MessageId);
    }

    [Fact]
    public void B61_a_third_generation_is_version_3()
    {
        var kernel = WithPm1();
        Given(kernel, P, Create(), new RegeneratePaymentFile(Id(), F, "one"));

        var result = Ok(kernel, P, new RegeneratePaymentFile(Id(), F, "two"));

        Assert.Equal(F.ToString("N") + "-3", One<PaymentFileRegenerated>(result).MessageId);
    }

    [Fact]
    public void B61_regeneration_needs_a_reason_an_existing_file_and_a_person_with_a_recent_sign_in()
    {
        var kernel = WithPm1();
        Given(kernel, P, Create());

        Refused(kernel, P, new RegeneratePaymentFile(Id(), F, " "), BankErrors.FileReasonRequired, "reason");
        Refused(kernel, P, new RegeneratePaymentFile(Id(), F2, "x"), BankErrors.FileNotFound, "fileId");
        Refused(kernel, AgentForP, new RegeneratePaymentFile(Id(), F, "x"), BankErrors.FileNeedsPerson);
        Refused(kernel, Person("test-user", minutesAgo: 30), new RegeneratePaymentFile(Id(), F, "x"), KernelErrorCodes.RecentSignInRequired);
    }

    [Fact]
    public void B62_a_regeneration_never_pays_an_account_that_is_no_longer_in_effect()
    {
        // [SCENARIO] B62: A was replaced by B (confirmed by two people) after F was created.
        var kernel = WithPm1();
        Given(kernel, P, Create());
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanB));

        Refused(kernel, P, new RegeneratePaymentFile(Id(), F, "bank rejected"), BankErrors.FileIbanNotConfirmed, "lines[0].iban");
        Assert.Equal(1, File(kernel).Version);
    }

    [Fact]
    public void B63_marking_a_file_sent_once()
    {
        // [SCENARIO] B63
        var kernel = WithPm1();
        Given(kernel, P, Create());

        var result = Ok(kernel, P, new MarkPaymentFileSent(Id(), F));

        Assert.Equal(new PaymentFileSent(F), One<PaymentFileSent>(result));
        Assert.Equal(PaymentFileStatus.Sent, File(kernel).Status);
        Refused(kernel, P, new MarkPaymentFileSent(Id(), F), BankErrors.FileAlreadySent, "fileId");
        Refused(kernel, P, new RegeneratePaymentFile(Id(), F, "again"), BankErrors.FileAlreadySent, "fileId");
        Refused(kernel, P, new CancelPaymentFile(Id(), F, "too late"), BankErrors.FileAlreadySent, "fileId");
    }

    [Fact]
    public void B64_a_cancelled_file_frees_its_payments_and_can_do_nothing_more()
    {
        // [SCENARIO] B64
        var kernel = WithPm1();
        Given(kernel, P, Create());

        var result = Ok(kernel, P, new CancelPaymentFile(Id(), F, "wrong date"));

        Assert.Equal(new PaymentFileCancelled(F, "wrong date"), One<PaymentFileCancelled>(result));
        Assert.Equal(PaymentFileStatus.Cancelled, File(kernel).Status);
        Refused(kernel, P, new CancelPaymentFile(Id(), F, "again"), BankErrors.FileCancelled, "fileId");
        Refused(kernel, P, new RegeneratePaymentFile(Id(), F, "again"), BankErrors.FileCancelled, "fileId");
        Refused(kernel, P, new MarkPaymentFileSent(Id(), F), BankErrors.FileCancelled, "fileId");
        Refused(kernel, P, new CancelPaymentFile(Id(), F2, "x"), BankErrors.FileNotFound, "fileId");
        Refused(kernel, P, new CancelPaymentFile(Id(), F, " "), BankErrors.FileReasonRequired, "reason");
    }

    [Fact]
    public void B65_a_payment_in_an_unsent_file_cannot_be_reversed_until_the_file_is_cancelled_or_sent()
    {
        // [SCENARIO] B65
        var kernel = WithPm1();
        var settlement = kernel.Log.Single(e => e.Event is SettlementApplied s && s.DocumentNo == "PM-1").CommandId;
        Given(kernel, P, Create(), new UnapplySettlement(Id(), settlement, Nov21));

        var error = Refused(kernel, P, new ReversePayment(Id(), "PM-1", Nov21), BankErrors.FilePaymentInFile, "paymentNo");
        Assert.Equal("payment-file.cancel", error.Suggestion?.Command);

        Given(kernel, P, new MarkPaymentFileSent(Id(), F));
        Ok(kernel, P, new ReversePayment(Id(), "PM-1", Nov21));
        Assert.Equal(Nov21, kernel.State<PaymentState>(PaymentStreams.Payment(Company, "PM-1"))!.ReversedOn);
    }

    [Fact]
    public void B65_after_the_file_is_cancelled_the_payment_can_be_reversed()
    {
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, Pay(10.00m), Create(), new CancelPaymentFile(Id(), F, "not needed"));

        Ok(kernel, P, new ReversePayment(Id(), "PM-1", Nov21));
    }

    [Fact]
    public void B66_the_banks_statement_line_with_the_payment_number_as_end_to_end_id_proposes_linking_it()
    {
        // [SCENARIO] B66
        var kernel = WithPm1();
        Given(kernel, P, Create(), new MarkPaymentFileSent(Id(), F));

        var result = Ok(kernel, P, Statement(S1Id, 2000.00m, Debit(1000.00m, endToEndId: "PM-1", iban: IbanA, bankRef: "A3")));

        Assert.Equal(
            Json(new BankEntryProposal(BankProposalKind.LinkPayment, BankProposalRules.EndToEndId, null, "PM-1", [])),
            Json(One<BankEntryImported>(result).Proposal));
    }

    [Fact]
    public void Creating_a_file_posts_nothing_and_changes_no_payment()
    {
        var kernel = WithPm1();
        var journal = kernel.Journal.Count;
        var pm1 = Json(kernel.State<PaymentState>(PaymentStreams.Payment(Company, "PM-1")));

        Ok(kernel, P, Create());

        Assert.Equal(journal, kernel.Journal.Count);
        Assert.Equal(pm1, Json(kernel.State<PaymentState>(PaymentStreams.Payment(Company, "PM-1"))));
    }
}
