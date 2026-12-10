using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec Y30–Y48: applying a recorded payment or a credit memo later, unapplying by compensation (the items get
/// back exactly what was taken), the refusals of a settlement, and reversing a payment.
/// </summary>
public sealed class SettlementTests
{
    /// <summary>SI-1 open and PR-1 434.00 recorded unapplied on 10 Nov.</summary>
    private static Scenario WithUnappliedPr1() => WithSi1().GivenExecuted(Receive(434.00m));

    // --- Y30–Y33 ---------------------------------------------------------------------------------

    [Fact]
    public void Y30_applying_300_of_PR_1_to_SI_1_leaves_134_open_on_both()
    {
        // [SCENARIO] Y30: a settlement on its own, dated 12 Nov, with this command's id.
        var command = ApplyPaymentTo("PR-1", Nov12, Apply("SI-1", 300.00m));
        var settlement = new SettlementApplied(command.CommandId, "PR-1", C, Receivables, Eur, Nov12, [new("PR-1", -300.00m, -300.00m), new("SI-1", 300.00m, 300.00m)], 0m, null);

        var result = WithUnappliedPr1()
            .When(command)
            .ThenEvents(
                settlement,
                new OpenItemSettled("PR-1", command.CommandId, Nov12, -300.00m, -300.00m, ["SI-1"]),
                new OpenItemSettled("SI-1", command.CommandId, Nov12, 300.00m, 300.00m, ["PR-1"]))
            .ThenJournal();

        Assert.Equal((134.00m, 134.00m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
        Assert.Equal((-134.00m, -134.00m), (Item(result, "PR-1").Remaining, Item(result, "PR-1").RemainingAccounting));
    }

    [Fact]
    public void Y31_unapplying_restores_both_items_exactly_and_posts_nothing()
    {
        // [SCENARIO] Y31: the compensating command. Remaining amounts return to what they were before Y30; the
        // settlement is kept and marked unapplied on the settlement and on each item (append-only history).
        var apply = ApplyPaymentTo("PR-1", Nov12, Apply("SI-1", 300.00m));
        var unapply = Unapply(apply.CommandId, Nov13);

        var result = WithUnappliedPr1()
            .GivenExecuted(apply)
            .When(unapply)
            .ThenEvents(
                new SettlementUnapplied(apply.CommandId, Nov13),
                new OpenItemUnsettled("PR-1", apply.CommandId, Nov13, -300.00m, -300.00m),
                new OpenItemUnsettled("SI-1", apply.CommandId, Nov13, 300.00m, 300.00m))
            .ThenJournal();

        Assert.Equal(
            Json(new OpenItemState(Si1Opened(), 434.00m, 434.00m, [new ItemSettlement(apply.CommandId, Nov12, 300.00m, 300.00m, ["PR-1"], Nov13)], null)),
            Json(Item(result, "SI-1")));
        Assert.Equal((-434.00m, -434.00m), (Item(result, "PR-1").Remaining, Item(result, "PR-1").RemainingAccounting));
        var settlement = result.Kernel.State<SettlementState>(PaymentStreams.Settlement(Company, apply.CommandId));
        Assert.Equal(Nov13, settlement?.UnappliedOn);
    }

    [Fact]
    public void Y31_after_unapplying_the_payment_can_be_applied_again()
    {
        var apply = ApplyPaymentTo("PR-1", Nov12, Apply("SI-1"));

        var result = WithUnappliedPr1()
            .GivenExecuted(apply, Unapply(apply.CommandId, Nov13))
            .When(ApplyPaymentTo("PR-1", Nov13, Apply("SI-1")));

        Assert.Equal(0m, Item(result, "SI-1").Remaining);
        Assert.Equal(2, Item(result, "SI-1").Settlements.Count);
    }

    [Fact]
    public void Y31_unapplying_a_payment_recorded_with_its_application_reopens_both_items()
    {
        var record = ReceiveFor(434.00m, Apply("SI-1"));

        var result = WithSi1().GivenExecuted(record).When(Unapply(record.CommandId, Nov12));

        Assert.Equal(434.00m, Item(result, "SI-1").Remaining);
        Assert.Equal(-434.00m, Item(result, "PR-1").Remaining);
    }

    [Fact]
    public void Y32_unapplying_twice_is_refused()
    {
        var apply = ApplyPaymentTo("PR-1", Nov12, Apply("SI-1"));

        WithUnappliedPr1()
            .GivenExecuted(apply, Unapply(apply.CommandId, Nov13))
            .When(Unapply(apply.CommandId, Nov13))
            .ThenRefused(PaymentErrors.AlreadyUnapplied, "settlementId");
    }

    [Fact]
    public void Y32_an_unknown_settlement_is_refused() =>
        WithUnappliedPr1().When(Unapply(Guid.NewGuid(), Nov13)).ThenRefused(PaymentErrors.SettlementNotFound, "settlementId");

    [Fact]
    public void Y33_an_unapplication_dated_before_the_settlement_is_refused()
    {
        var apply = ApplyPaymentTo("PR-1", Nov12, Apply("SI-1"));

        WithUnappliedPr1()
            .GivenExecuted(apply)
            .When(Unapply(apply.CommandId, Nov11))
            .ThenRefused(PaymentErrors.UnapplyBeforeApply, "postingDate");
    }

    // --- Y34–Y35 credit memos and kinds ------------------------------------------------------------

    [Fact]
    public void Y34_what_is_left_of_a_credit_memo_is_applied_to_another_invoice()
    {
        // [SCENARIO] Y34: SC-1 keeps -200.00 after crediting a partly paid SI-1 (Y3); applied to SI-2 (124.00) it
        // closes SI-2 and keeps -76.00.
        var command = new ApplyCreditMemo(Id(), "SC-1", Nov21, [Apply("SI-2")]);

        var result = WithSi1()
            .GivenExecuted(ReceiveFor(200.00m, Apply("SI-1")), CreditMemo("SI-1", Nov20), Invoice124())
            .When(command)
            .ThenJournal();

        Assert.Equal(0m, Item(result, "SI-2").Remaining);
        Assert.Equal(-76.00m, Item(result, "SC-1").Remaining);
        var settlement = result.Kernel.State<SettlementState>(PaymentStreams.Settlement(Company, command.CommandId));
        Assert.Equal("SC-1", settlement?.Settlement.DocumentNo);
        Assert.Equal(-76.00m, Balance(result.Kernel, Receivables, C) - 0m);
    }

    [Fact]
    public void Y35_apply_payment_refuses_an_invoice_as_the_payment() =>
        WithUnappliedPr1()
            .GivenExecuted(Invoice124())
            .When(ApplyPaymentTo("SI-1", Nov12, Apply("SI-2")))
            .ThenRefused(PaymentErrors.WrongDocumentKind, "paymentNo");

    [Fact]
    public void Y35_apply_credit_memo_refuses_a_payment_as_the_credit_memo() =>
        WithUnappliedPr1()
            .When(new ApplyCreditMemo(Id(), "PR-1", Nov12, [Apply("SI-1")]))
            .ThenRefused(PaymentErrors.WrongDocumentKind, "creditMemoNo");

    [Fact]
    public void Y35_an_unknown_payment_is_refused() =>
        WithUnappliedPr1().When(ApplyPaymentTo("PR-9", Nov12, Apply("SI-1"))).ThenRefused(PaymentErrors.DocumentNotFound, "paymentNo");

    // --- Y36–Y46 refusals --------------------------------------------------------------------------

    [Fact]
    public void Y36_an_application_to_an_item_that_does_not_exist_is_refused() =>
        WithUnappliedPr1().When(ApplyPaymentTo("PR-1", Nov12, Apply("SI-9"))).ThenRefused(PaymentErrors.DocumentNotFound, "applications[0].documentNo");

    [Fact]
    public void Y37_an_invoice_of_another_customer_is_refused() =>
        WithUnappliedPr1()
            .GivenExecuted(V1Invoice(CustomerD))
            .When(ApplyPaymentTo("PR-1", Nov12, Apply("SI-2")))
            .ThenRefused(PaymentErrors.PartyMismatch, "applications[0].documentNo");

    [Fact]
    public void Y37_a_customer_payment_cannot_settle_a_purchase_invoice() =>
        WithUnappliedPr1()
            .GivenExecuted(PurchaseInvoice("PI-1", 100.00m))
            .When(ApplyPaymentTo("PR-1", Nov12, Apply("PI-1")))
            .ThenRefused(PaymentErrors.PartyMismatch, "applications[0].documentNo");

    [Fact]
    public void Y38_more_than_the_item_has_open_is_refused() =>
        WithSi1()
            .GivenExecuted(Receive(600.00m))
            .When(ApplyPaymentTo("PR-1", Nov12, Apply("SI-1", 500.00m)))
            .ThenRefused(PaymentErrors.AmountExceedsOpen, "applications[0].amount");

    [Fact]
    public void Y38_more_than_is_open_is_refused_when_recording_too() =>
        WithSi1().When(ReceiveFor(600.00m, Apply("SI-1", 500.00m))).ThenRefused(PaymentErrors.AmountExceedsOpen, "applications[0].amount");

    [Fact]
    public void Y39_applications_beyond_what_the_payment_has_are_refused_on_the_first_that_does_not_fit() =>
        WithSi1()
            .GivenExecuted(Invoice124(), Receive(200.00m))
            .When(ApplyPaymentTo("PR-1", Nov12, Apply("SI-1", 150.00m), Apply("SI-2", 100.00m)))
            .ThenRefused(PaymentErrors.AmountExceedsAvailable, "applications[1].amount");

    [Fact]
    public void Y39_an_application_left_without_amount_that_would_get_nothing_is_refused() =>
        // [SCENARIO] Y15's rule has a limit: once the payment is used up, a further item would get 0.
        WithSi1()
            .GivenExecuted(Invoice124())
            .When(ReceiveFor(434.00m, Apply("SI-1"), Apply("SI-2")))
            .ThenRefused(PaymentErrors.AmountExceedsAvailable, "applications[1].amount");

    [Fact]
    public void Y40_the_same_item_twice_is_refused() =>
        WithUnappliedPr1()
            .When(ApplyPaymentTo("PR-1", Nov12, Apply("SI-1", 100.00m), Apply("SI-1", 100.00m)))
            .ThenRefused(PaymentErrors.DuplicateDocument, "applications[1].documentNo");

    [Fact]
    public void Y41_a_payment_applied_to_a_payment_is_refused() =>
        WithUnappliedPr1()
            .GivenExecuted(Receive(10.00m))
            .When(ApplyPaymentTo("PR-1", Nov12, Apply("PR-2")))
            .ThenRefused(PaymentErrors.NotOpposite, "applications[0].documentNo");

    [Fact]
    public void Y42_a_closed_item_is_refused() =>
        WithSi1()
            .GivenExecuted(ReceiveFor(434.00m, Apply("SI-1")), Receive(10.00m))
            .When(ApplyPaymentTo("PR-2", Nov12, Apply("SI-1")))
            .ThenRefused(PaymentErrors.ItemClosed, "applications[0].documentNo");

    [Fact]
    public void Y42_a_payment_with_nothing_left_is_refused() =>
        WithSi1()
            .GivenExecuted(ReceiveFor(434.00m, Apply("SI-1")), Invoice124())
            .When(ApplyPaymentTo("PR-1", Nov12, Apply("SI-2")))
            .ThenRefused(PaymentErrors.ItemClosed, "paymentNo");

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.001")]
    public void Y43_an_application_amount_that_is_not_positive_or_too_precise_is_refused(string amount) =>
        WithUnappliedPr1()
            .When(ApplyPaymentTo("PR-1", Nov12, Apply("SI-1", Dec(amount))))
            .ThenRefused(PaymentErrors.ApplicationAmountInvalid, "applications[0].amount");

    [Fact]
    public void Y43_no_applications_is_refused() =>
        WithUnappliedPr1().When(ApplyPaymentTo("PR-1", Nov12)).ThenRefused(PaymentErrors.NoApplications, "applications");

    [Fact]
    public void Y44_a_prepayment_cannot_be_applied_before_the_invoice_exists()
    {
        // [SCENARIO] Y44: a payment dated 3 Nov applied at once to SI-1 posted 5 Nov would date the settlement before
        // the invoice; the settlement date must be on or after every item's posting date.
        WithSi1().When(Receive(434.00m, postingDate: Nov3, applications: [Apply("SI-1")])).ThenRefused(PaymentErrors.BeforeItem, "postingDate");
    }

    [Fact]
    public void Y44_a_prepayment_is_applied_once_the_invoice_is_posted()
    {
        var result = WithSi1()
            .GivenExecuted(Receive(434.00m, postingDate: Nov3))
            .When(ApplyPaymentTo("PR-1", Nov5, Apply("SI-1")));

        Assert.Equal(0m, Item(result, "SI-1").Remaining);
    }

    [Fact]
    public void Y44_a_later_application_dated_before_the_payment_is_refused() =>
        WithSi1()
            .GivenExecuted(Receive(434.00m, postingDate: Nov12))
            .When(ApplyPaymentTo("PR-1", Nov10, Apply("SI-1")))
            .ThenRefused(PaymentErrors.BeforeItem, "postingDate");

    [Fact]
    public void Y45_a_settlement_dated_in_a_closed_period_is_refused_even_without_journal_lines() =>
        // [SCENARIO] Y45: aged balances as of a closed date must not change, so an EUR settlement (no lines) is
        // refused like a posting.
        WithUnappliedPr1()
            .GivenExecuted(new ClosePeriod(Id(), Nov1))
            .When(ApplyPaymentTo("PR-1", Nov12, Apply("SI-1")))
            .ThenRefused(PeriodErrorCodes.Closed);

    [Fact]
    public void Y45_an_unapplication_dated_in_a_closed_period_is_refused()
    {
        var apply = ApplyPaymentTo("PR-1", Nov12, Apply("SI-1"));

        WithUnappliedPr1()
            .GivenExecuted(apply, new ClosePeriod(Id(), Nov1))
            .When(Unapply(apply.CommandId, Nov13))
            .ThenRefused(PeriodErrorCodes.Closed);
    }

    [Fact]
    public void Y46_a_payment_in_another_currency_than_the_invoice_is_refused() =>
        WithUsd()
            .GivenExecuted(Invoice124(currency: Usd), Receive(124.00m))
            .When(ApplyPaymentTo("PR-1", Nov12, Apply("SI-1")))
            .ThenRefused(PaymentErrors.CurrencyMismatch, "applications[0].documentNo");

    [Fact]
    public void Y46_an_item_on_another_control_account_is_refused()
    {
        // [SCENARIO] Y46 / open question 5: C moved to a posting group with receivables 1250 after SI-1 (on 1200) was
        // posted; PR-1 posts to 1250. Settling them would leave 434.00 on 1200 and -434.00 on 1250 while both items
        // say "closed", so it is refused, not converted.
        var result = WithSi1()
            .GivenExecuted(
                new Finance.CreateAccount(Id(), "1250", "Nõuded ostjate vastu (muu)", Finance.AccountCategory.Asset, false),
                new Finance.CreateCustomerPostingGroup(Id(), "OTHER", "Other customers", "1250"),
                new Sales.UpdateCustomer(Id(), CustomerC, PostingGroup: "OTHER"),
                Receive(434.00m))
            .When(ApplyPaymentTo("PR-1", Nov12, Apply("SI-1")))
            .ThenRefused(PaymentErrors.AccountMismatch, "applications[0].documentNo");

        Assert.Equal(("1250", -434.00m), (Item(result, "PR-1").Item.Account, Item(result, "PR-1").Remaining));
        Assert.Equal(434.00m, Item(result, "SI-1").Remaining);
    }

    // --- Y49 retries ----------------------------------------------------------------------------------

    [Fact]
    public void Y49_a_retried_application_settles_once()
    {
        // [SCENARIO] Y49 / K2: the settlement's id is the command's id; the retry is a duplicate and takes nothing more.
        var kernel = NewKernel(NewCustomer(), V1Invoice(), Receive(434.00m));
        var apply = ApplyPaymentTo("PR-1", Nov12, Apply("SI-1", 300.00m));

        _ = Run(kernel, apply);
        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(apply));

        Assert.True(again.Duplicate);
        Assert.Equal(134.00m, Item(kernel, "SI-1").Remaining);
        Assert.Equal(-134.00m, Item(kernel, "PR-1").Remaining);
        Assert.Single(Item(kernel, "SI-1").Settlements);
        Assert.Single(kernel.Log, e => e.Event is SettlementApplied);
    }

    [Fact]
    public void Y49_a_retried_unapplication_gives_back_once()
    {
        var kernel = NewKernel(NewCustomer(), V1Invoice(), Receive(434.00m));
        var apply = ApplyPaymentTo("PR-1", Nov12, Apply("SI-1", 300.00m));
        var unapply = Unapply(apply.CommandId, Nov13);
        _ = Run(kernel, apply);

        _ = Run(kernel, unapply);
        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(unapply));

        Assert.True(again.Duplicate);
        Assert.Empty(again.Errors);
        Assert.Equal(434.00m, Item(kernel, "SI-1").Remaining);
        Assert.Equal(-434.00m, Item(kernel, "PR-1").Remaining);
        Assert.Equal(2, kernel.Log.Count(e => e.Event is OpenItemUnsettled));
    }

    [Fact]
    public void Y49_a_retried_exchange_settlement_posts_its_difference_once()
    {
        var kernel = NewKernel(NewCustomer(), CreateUsd(), UsdRate(Nov1, 0.92m), UsdRate(Nov20, 0.95m), Invoice124(currency: Usd));
        var record = Receive(124.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]);

        _ = Run(kernel, record);
        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(record));

        Assert.True(again.Duplicate);
        Assert.Equal(-3.72m, kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account == Gains).Sum(l => l.Amount.Amount));
        Assert.Equal(2, Entries(kernel, "PR-1").Length);
    }

    // --- Y47–Y48 reversing a payment ---------------------------------------------------------------

    [Fact]
    public void Y47_an_unapplied_payment_is_reversed_by_the_negated_entry_and_closes_as_reversed()
    {
        // [SCENARIO] Y47: corrections by reversal: PR-1's entry is negated line by line on 11 Nov.
        var result = WithUnappliedPr1()
            .When(new ReversePayment(Id(), "PR-1", Nov11))
            .ThenEvents(new PaymentReversed("PR-1", Nov11), new OpenItemReversed("PR-1", Nov11))
            .ThenLines((Bank, -434.00m), (Receivables, 434.00m))
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal((Nov11, "PR-1"), (entry.PostingDate, entry.DocumentNo));
        Assert.Equal(C, entry.Lines[1].Party);
        var pr1 = Item(result, "PR-1");
        Assert.Equal((0m, 0m, Nov11), (pr1.Remaining, pr1.RemainingAccounting, pr1.ReversedOn));
        Assert.Equal(Nov11, result.Kernel.State<PaymentState>(PaymentStreams.Payment(Company, "PR-1"))?.ReversedOn);
        Assert.Equal(434.00m, Balance(result.Kernel, Receivables, C));
        Assert.Equal(0m, Entries(result.Kernel, "PR-1").SelectMany(e => e.Entry.Lines).Where(l => l.Account == Bank).Sum(l => l.Amount.Amount));
    }

    [Fact]
    public void Y48_an_applied_payment_cannot_be_reversed_until_it_is_unapplied()
    {
        var result = WithSi1()
            .GivenExecuted(ReceiveFor(434.00m, Apply("SI-1")))
            .When(new ReversePayment(Id(), "PR-1", Nov11))
            .ThenRefused(PaymentErrors.PaymentApplied, "paymentNo");

        Assert.Equal("settlement.unapply", Error(result, PaymentErrors.PaymentApplied).Suggestion?.Command);
    }

    [Fact]
    public void Y48_a_payment_whose_settlements_are_all_unapplied_can_be_reversed()
    {
        var record = ReceiveFor(434.00m, Apply("SI-1"));

        var result = WithSi1().GivenExecuted(record, Unapply(record.CommandId, Nov11)).When(new ReversePayment(Id(), "PR-1", Nov11));

        Assert.Equal(Nov11, Item(result, "PR-1").ReversedOn);
        Assert.Equal(434.00m, Item(result, "SI-1").Remaining);
    }

    [Fact]
    public void Y48_reversing_twice_is_refused() =>
        WithUnappliedPr1()
            .GivenExecuted(new ReversePayment(Id(), "PR-1", Nov11))
            .When(new ReversePayment(Id(), "PR-1", Nov12))
            .ThenRefused(PaymentErrors.PaymentAlreadyReversed, "paymentNo");

    [Fact]
    public void Y48_an_unknown_payment_cannot_be_reversed() =>
        WithUnappliedPr1().When(new ReversePayment(Id(), "PR-7", Nov11)).ThenRefused(PaymentErrors.PaymentNotFound, "paymentNo");

    [Fact]
    public void Y48_a_reversal_dated_before_the_payment_is_refused() =>
        WithUnappliedPr1().When(new ReversePayment(Id(), "PR-1", Nov5)).ThenRefused(PaymentErrors.ReverseBeforePayment, "postingDate");

    [Fact]
    public void Y48_a_reversal_dated_in_a_closed_period_is_refused() =>
        // [SCENARIO] Y48 / open question 14: the reversal posts in the period of its own date, which must be open.
        WithUnappliedPr1()
            .GivenExecuted(new ClosePeriod(Id(), Nov1))
            .When(new ReversePayment(Id(), "PR-1", Nov11))
            .ThenRefused(PeriodErrorCodes.Closed);

    [Fact]
    public void Y48_a_reversed_payment_made_restores_the_vendors_payables()
    {
        // Y47 on the payables side: PM-1's entry negated (bank +400.00, 2100 -400.00 for V).
        WithParties()
            .GivenExecuted(Pay(400.00m))
            .When(new ReversePayment(Id(), "PM-1", Nov11))
            .ThenEvents(new PaymentReversed("PM-1", Nov11), new OpenItemReversed("PM-1", Nov11))
            .ThenLines((Payables, -400.00m), (Bank, 400.00m))
            .ThenLedgerBalances();
    }

    [Fact]
    public void A_reversed_payment_cannot_be_applied() =>
        WithUnappliedPr1()
            .GivenExecuted(new ReversePayment(Id(), "PR-1", Nov11))
            .When(ApplyPaymentTo("PR-1", Nov12, Apply("SI-1")))
            .ThenRefused(PaymentErrors.ItemClosed, "paymentNo");
}
