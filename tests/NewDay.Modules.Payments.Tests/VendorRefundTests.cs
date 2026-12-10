using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Payments.Tests.FxPaymentTestData;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;
using static NewDay.Modules.Payments.Tests.RefundTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec docs/specs/refunds.md §1 (RF1–RF14): <c>payment.record-vendor-refund</c> records money a vendor paid back. It is
/// money in (series PR, bank debit, payables credit naming the vendor), opens an item of kind <c>vendor-refund</c> (role
/// payment, a credit on the vendor) and applies to the vendor's debit items: an over-payment (a payment made still open)
/// or a purchase credit memo still open. In a foreign currency with the EUR amount the bank credited, it realises the
/// exchange difference against the over-payment's booked base amount. Every scenario is simulated first (the Scenario
/// DSL fails when simulate and execute disagree or the simulation writes anything).
/// </summary>
public sealed class VendorRefundTests
{
    private static PaymentRecorded Pr1(decimal amount, DateOnly? date = null) =>
        Recorded("PR-1", PaymentDirection.Received, V, VendorName, Payables, date ?? Nov20, amount);

    // --- RF1 ------------------------------------------------------------------------------------------

    [Fact]
    public void RF1_a_refund_of_the_over_payment_posts_bank_debit_and_payables_credit_and_closes_PM_1()
    {
        // [SCENARIO] RF1: Dr bank, Cr payables (party V); PR-1 from series PR; item PR-1 vendor-refund -200.00; one
        // settlement PR-1 -200.00 / PM-1 200.00; no exchange entry, no tax line.
        var command = VendorRefund(200.00m, applications: Apply("PM-1"));
        var settlement = new SettlementApplied(command.CommandId, "PR-1", V, Payables, Eur, Nov20, [new("PR-1", -200.00m, -200.00m), new("PM-1", 200.00m, 200.00m)], 0m, null);

        var result = WithOverpaidPm1()
            .When(command)
            .ThenNumbers("PR-1")
            .ThenEvents(
                Pr1(200.00m),
                RefundItem("PR-1", VendorRefundKind, V, VendorName, Payables, Nov20, -200.00m),
                settlement,
                new OpenItemSettled("PR-1", command.CommandId, Nov20, -200.00m, -200.00m, ["PM-1"]),
                new OpenItemSettled("PM-1", command.CommandId, Nov20, 200.00m, 200.00m, ["PR-1"]))
            .ThenEventsIn(PaymentStreams.Payment(Company, "PR-1"), Pr1(200.00m))
            .ThenLines((Bank, 200.00m), (Payables, -200.00m))
            .ThenState(PaymentStreams.Settlement(Company, command.CommandId), new SettlementState(settlement, null))
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal((Nov20, "PR-1"), (entry.PostingDate, entry.DocumentNo));
        Assert.Null(entry.Lines[0].Party);
        Assert.Equal(V, entry.Lines[1].Party);
        Assert.All(entry.Lines, l => Assert.Equal("PR-1", l.Description));
        Assert.All(entry.Lines, l => Assert.Null(l.SourceAmount));
        Assert.Equal((0m, 0m), (Item(result, "PM-1").Remaining, Item(result, "PR-1").Remaining));
        Assert.Equal(0m, Balance(result.Kernel, Payables, V));
        Assert.Equal(OpenItemKinds.VendorRefund, Item(result, "PR-1").Item.Kind);
        Assert.Equal(1L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Received));
        Assert.Equal(1L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Made)); // only PM-1 of the givens
    }

    [Fact]
    public void RF1_the_refund_posts_no_tax_line_and_touches_no_VAT_account()
    {
        // A refund is a payment, not a tax document: the VAT of the returned purchase is on the credit memo or the bank posting.
        var result = WithOverpaidPm1().When(VendorRefund(200.00m, applications: Apply("PM-1")));

        var accounts = result.Executed.JournalEntries.SelectMany(e => e.Lines).Select(l => l.Account).Distinct().Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { Bank, Payables }, accounts);
    }

    // --- RF2 purchase credit memo of a paid invoice --------------------------------------------------

    [Fact]
    public void RF2_a_refund_applies_to_the_open_purchase_credit_memo_of_a_paid_invoice()
    {
        // [SCENARIO] RF2: PI-1 paid in full, then credited: PC-1 stays open +1000.00 (the vendor owes it back); the refund
        // closes it.
        var command = VendorRefund(1000.00m, applications: Apply("PC-1"));

        var result = WithRefundParties()
            .GivenExecuted(PurchaseInvoice("PI-1", 1000.00m), Pay(1000.00m, applications: Apply("PI-1")), PurchaseCreditMemo("PI-1", Nov12))
            .When(command)
            .ThenLines((Bank, 1000.00m), (Payables, -1000.00m))
            .ThenLedgerBalances();

        Assert.Equal(
            Json(new SettlementLine[] { new("PR-1", -1000.00m, -1000.00m), new("PC-1", 1000.00m, 1000.00m) }),
            Json(Settlement(result.Kernel, command.CommandId).Lines));
        Assert.Equal((0m, 0m), (Item(result, "PC-1").Remaining, Item(result, "PR-1").Remaining));
        Assert.Equal(0m, Balance(result.Kernel, Payables, V));
    }

    // --- RF3–RF5 unapplied, applied later, partial and over --------------------------------------------

    [Fact]
    public void RF3_an_unapplied_refund_stays_open_as_a_credit_on_the_vendor()
    {
        // [SCENARIO] RF3, first part.
        var command = VendorRefund(50.00m);

        var result = WithOverpaidPm1()
            .When(command)
            .ThenEvents(Pr1(50.00m), RefundItem("PR-1", VendorRefundKind, V, VendorName, Payables, Nov20, -50.00m))
            .ThenLines((Bank, 50.00m), (Payables, -50.00m));

        Assert.Equal((-50.00m, -50.00m), (Item(result, "PR-1").Remaining, Item(result, "PR-1").RemainingAccounting));
        Assert.Equal(200.00m, Item(result, "PM-1").Remaining);
        Assert.Equal(150.00m, Balance(result.Kernel, Payables, V));
        Assert.Null(result.Kernel.State<SettlementState>(PaymentStreams.Settlement(Company, command.CommandId)));
    }

    [Fact]
    public void RF3_an_unapplied_refund_is_applied_later_to_the_over_payment()
    {
        // [SCENARIO] RF3: settlement.apply-payment with the refund as the payment.
        var command = ApplyPaymentTo("PR-1", Nov21, Apply("PM-1"));

        var result = WithOverpaidPm1().GivenExecuted(VendorRefund(50.00m)).When(command).ThenLedgerBalances();

        Assert.Equal(Json(new SettlementLine[] { new("PR-1", -50.00m, -50.00m), new("PM-1", 50.00m, 50.00m) }), Json(Settlement(result.Kernel, command.CommandId).Lines));
        Assert.Equal((150.00m, 0m), (Item(result, "PM-1").Remaining, Item(result, "PR-1").Remaining));
        Assert.Empty(result.Executed.JournalEntries);
    }

    [Fact]
    public void RF4_the_over_payment_is_applied_to_the_refund()
    {
        // [SCENARIO] RF4: settlement.apply-payment with the over-payment as the payment and the refund as the item.
        var command = ApplyPaymentTo("PM-1", Nov21, Apply("PR-1"));

        var result = WithOverpaidPm1().GivenExecuted(VendorRefund(50.00m)).When(command).ThenLedgerBalances();

        Assert.Equal(Json(new SettlementLine[] { new("PM-1", 50.00m, 50.00m), new("PR-1", -50.00m, -50.00m) }), Json(Settlement(result.Kernel, command.CommandId).Lines));
        Assert.Equal((150.00m, 0m), (Item(result, "PM-1").Remaining, Item(result, "PR-1").Remaining));
    }

    [Fact]
    public void RF5_a_partial_refund_leaves_the_rest_of_the_over_payment_open()
    {
        var result = WithOverpaidPm1().When(VendorRefund(150.00m, applications: Apply("PM-1")));

        Assert.Equal((50.00m, 0m), (Item(result, "PM-1").Remaining, Item(result, "PR-1").Remaining));
        Assert.Equal(50.00m, Balance(result.Kernel, Payables, V));
    }

    [Fact]
    public void RF5_a_refund_larger_than_the_over_payment_closes_it_and_stays_open_as_a_credit_on_the_vendor()
    {
        var result = WithOverpaidPm1().When(VendorRefund(250.00m, applications: Apply("PM-1")));

        Assert.Equal((0m, -50.00m), (Item(result, "PM-1").Remaining, Item(result, "PR-1").Remaining));
        Assert.Equal(-50.00m, Balance(result.Kernel, Payables, V));
    }

    // --- RF6–RF8 foreign currency ------------------------------------------------------------------------

    /// <summary>RF6's givens: PI-1 1116.43 USD (1027.12), PM-1 1200.00 USD with bank amount 1080.00 on 20 Nov applying PI-1 (PM-1 open +83.57 USD / +75.21).</summary>
    private static Scenario WithUsdOverpayment() =>
        WithUsdPi1().GivenExecuted(PayUsd(1200.00m, 1080.00m, applications: Apply("PI-1")));

    private static RecordVendorRefund Rf6(Guid? commandId = null) =>
        VendorRefund(83.57m, Nov25, Usd, 76.00m, commandId: commandId, applications: Apply("PM-1"));

    [Fact]
    public void RF6_a_USD_refund_with_the_EUR_bank_amount_settles_the_USD_over_payment_and_realises_the_gain()
    {
        // [SCENARIO] RF6 (a US vendor): the bank line is exactly the statement's 76.00; the over-payment was booked at 75.21,
        // so 0.79 is a realised gain on 3510.
        var command = Rf6();

        var result = WithUsdOverpayment().When(command).ThenNumbers("PR-1").ThenLedgerBalances();

        var payment = Assert.Single(result.Executed.Events.Select(e => e.Event).OfType<PaymentRecorded>());
        Assert.Equal(
            ("PR-1", PaymentDirection.Received, V, VendorName, Bank, Payables, Nov25),
            (payment.No, payment.Direction, payment.Party, payment.PartyName, payment.BankAccount, payment.ControlAccount, payment.PostingDate));
        Assert.Equal(
            (Usd, 0.9094172550m, 83.57m, 76.00m, (decimal?)76.00m),
            (payment.Currency, payment.ExchangeRate, payment.Amount, payment.AmountAccounting, payment.BankAmount));

        var entries = result.Executed.JournalEntries;
        Assert.Equal(2, entries.Count);
        var paid = entries[0];
        Assert.Equal(("PR-1", Nov25), (paid.DocumentNo, paid.PostingDate));
        Assert.Equal(new[] { (Bank, 76.00m), (Payables, -76.00m) }, AccountsAndAmounts(paid));
        Assert.Null(paid.Lines[0].SourceAmount);
        Assert.Equal(new Money(-83.57m, UsdCurrency), paid.Lines[1].SourceAmount);
        Assert.Equal(V, paid.Lines[1].Party);

        var exchange = entries[1];
        Assert.Equal(("PR-1", Nov25), (exchange.DocumentNo, exchange.PostingDate));
        Assert.Equal(new[] { (Payables, 0.79m), (Gains, -0.79m) }, AccountsAndAmounts(exchange));
        Assert.Equal((V, new Money(0.00m, UsdCurrency)), (exchange.Lines[0].Party, exchange.Lines[0].SourceAmount));
        Assert.All(exchange.Lines, l => Assert.Equal("PR-1 PM-1", l.Description));

        var settlement = Settlement(result.Kernel, command.CommandId);
        Assert.Equal(Json(new SettlementLine[] { new("PR-1", -83.57m, -76.00m), new("PM-1", 83.57m, 75.21m) }), Json(settlement.Lines));
        Assert.Equal((0.79m, Gains), (settlement.RealizedGainLoss, settlement.GainLossAccount));

        var pr1 = Item(result, "PR-1");
        Assert.Equal((OpenItemKinds.VendorRefund, OpenItemRole.Payment, Usd, -83.57m, -76.00m), (pr1.Item.Kind, pr1.Item.Role, pr1.Item.Currency, pr1.Item.Amount, pr1.Item.AmountAccounting));
        Assert.Equal((0m, 0m), (pr1.Remaining, pr1.RemainingAccounting));
        Assert.Equal((0m, 0m), (Item(result, "PM-1").Remaining, Item(result, "PM-1").RemainingAccounting));
        Assert.Equal(0m, Balance(result.Kernel, Payables, V));
        Assert.Equal(0m, UsdBalance(result.Kernel, Payables, V));
        Assert.Equal(-1080.00m + 76.00m, AccountBalance(result.Kernel, Bank));
        Assert.Equal(-22.33m - 0.79m, AccountBalance(result.Kernel, Gains)); // FX6's gain, then RF6's
    }

    [Fact]
    public void RF7_refunds_card_charge_by_card_charge_release_exactly_the_booked_over_payment()
    {
        // [SCENARIO] RF7: 40.00 USD (36.40) then 43.57 USD (39.60): PM-1's parts 36.00 (round(75.21 x 40 / 83.57)) and
        // the remaining 39.21; gains 0.40 and 0.39, 0.79 in total, as one refund of 76.00 would give.
        var first = VendorRefund(40.00m, Nov25, Usd, 36.40m, applications: Apply("PM-1"));
        var second = VendorRefund(43.57m, Nov26, Usd, 39.60m, applications: Apply("PM-1"));

        var afterFirst = WithUsdOverpayment().When(first).ThenLedgerBalances();
        Assert.Equal(Json(new SettlementLine[] { new("PR-1", -40.00m, -36.40m), new("PM-1", 40.00m, 36.00m) }), Json(Settlement(afterFirst.Kernel, first.CommandId).Lines));
        Assert.Equal(0.40m, Settlement(afterFirst.Kernel, first.CommandId).RealizedGainLoss);
        Assert.Equal((43.57m, 39.21m), (Item(afterFirst, "PM-1").Remaining, Item(afterFirst, "PM-1").RemainingAccounting));

        var result = WithUsdOverpayment().GivenExecuted(first).When(second).ThenNumbers("PR-2").ThenLedgerBalances();
        Assert.Equal(Json(new SettlementLine[] { new("PR-2", -43.57m, -39.60m), new("PM-1", 43.57m, 39.21m) }), Json(Settlement(result.Kernel, second.CommandId).Lines));
        Assert.Equal(0.39m, Settlement(result.Kernel, second.CommandId).RealizedGainLoss);
        Assert.Equal((0m, 0m), (Item(result, "PM-1").Remaining, Item(result, "PM-1").RemainingAccounting));
        Assert.Equal(-22.33m - 0.79m, AccountBalance(result.Kernel, Gains)); // FX6's gain on the over-payment, then the refunds'
        Assert.Equal(0m, Balance(result.Kernel, Payables, V));
        Assert.Equal(0m, UsdBalance(result.Kernel, Payables, V));
    }

    [Fact]
    public void RF8_simulating_the_USD_refund_shows_both_entries_and_the_number_preview_and_writes_nothing()
    {
        // [SCENARIO] RF8
        var kernel = UsdKernel(PurchaseInvoice("PI-1", 1116.43m, currency: Usd), PayUsd(1200.00m, 1080.00m, applications: Apply("PI-1")));
        var journal = kernel.Journal.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Rf6()));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal("PR-1", Assert.Single(simulated.Numbers).Value);
        Assert.Contains(simulated.JournalEntries.SelectMany(e => e.Lines), l => l.Account == Gains && l.Amount.Amount == -0.79m);
        Assert.Equal(journal, kernel.Journal.Count);
        Assert.Equal(0L, kernel.LastSequence(Company, PaymentNumberSeries.Received));
    }

    // --- RF9–RF10 reversal ----------------------------------------------------------------------------

    [Fact]
    public void RF9_an_unapplied_refund_is_reversed_by_payment_reverse()
    {
        // [SCENARIO] RF9: the compensating command of the refund is the payments' own.
        var result = WithOverpaidPm1()
            .GivenExecuted(VendorRefund(50.00m))
            .When(new ReversePayment(Id(), "PR-1", Nov21))
            .ThenEvents(new PaymentReversed("PR-1", Nov21), new OpenItemReversed("PR-1", Nov21))
            .ThenLines((Bank, -50.00m), (Payables, 50.00m))
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal((Nov21, "PR-1"), (entry.PostingDate, entry.DocumentNo));
        Assert.Equal(V, entry.Lines[1].Party);
        Assert.Equal(Nov21, Item(result, "PR-1").ReversedOn);
        Assert.Equal(200.00m, Balance(result.Kernel, Payables, V));
        Assert.Equal(-1200.00m, AccountBalance(result.Kernel, Bank));
    }

    [Fact]
    public void RF10_an_applied_refund_is_unapplied_before_it_is_reversed()
    {
        // [SCENARIO] RF10 (payments Y48 for refunds).
        var kernel = RefundKernel(PurchaseInvoice("PI-1", 1000.00m), Pay(1200.00m, applications: Apply("PI-1")));
        var refund = VendorRefund(200.00m, applications: Apply("PM-1"));
        Run(kernel, refund);

        var refused = Try(kernel, new ReversePayment(Id(), "PR-1", Nov21));
        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors, e => e.Code == PaymentErrors.PaymentApplied);
        Assert.Equal("paymentNo", error.Field);

        Run(kernel, Unapply(refund.CommandId, Nov21));
        Assert.Equal((200.00m, -200.00m), (Item(kernel, "PM-1").Remaining, Item(kernel, "PR-1").Remaining));
        Run(kernel, new ReversePayment(Id(), "PR-1", Nov21));

        Assert.Equal(Nov21, Item(kernel, "PR-1").ReversedOn);
        Assert.Equal(200.00m, Balance(kernel, Payables, V));
        Assert.Equal(-1200.00m, AccountBalance(kernel, Bank));
        LedgerAssert.Balanced(kernel);
        ReplayAssert.RebuildsIdenticalState(kernel);
    }

    // --- RF11–RF14 refusals, retries, blocked vendors -----------------------------------------------------

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("10.001")]
    public void RF11_an_amount_that_is_not_positive_or_too_precise_is_refused(string amount) =>
        WithOverpaidPm1().When(VendorRefund(Dec(amount))).ThenRefused(PaymentErrors.AmountInvalid, "amount");

    [Fact]
    public void RF11_an_unknown_currency_is_refused() =>
        WithOverpaidPm1().When(VendorRefund(10.00m, currency: "XYZ")).ThenRefused(FinanceErrors.CurrencyNotFound, "currency");

    [Fact]
    public void RF11_a_control_account_is_not_a_bank_account() =>
        WithOverpaidPm1().When(VendorRefund(10.00m, bankAccount: Receivables)).ThenRefused(PaymentErrors.AccountNotDirect, "bankAccount");

    [Fact]
    public void RF11_an_unknown_bank_account_is_refused() =>
        WithOverpaidPm1().When(VendorRefund(10.00m, bankAccount: "1999")).ThenRefused(FinanceErrors.AccountNotFound, "bankAccount");

    [Fact]
    public void RF11_a_refund_dated_in_a_closed_period_is_refused()
    {
        var result = WithOverpaidPm1().GivenExecuted(new ClosePeriod(Id(), Nov1)).When(VendorRefund(200.00m, applications: Apply("PM-1"))).ThenRefused(PeriodErrorCodes.Closed);

        Assert.Equal(0L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Received));
        Assert.Equal(200.00m, Item(result, "PM-1").Remaining);
    }

    [Fact]
    public void RF11_a_bank_amount_on_a_EUR_refund_is_refused() =>
        WithOverpaidPm1().When(VendorRefund(200.00m, bankAmount: 200.00m)).ThenRefused(PaymentErrors.BankAmountSameCurrency, "bankAmount");

    [Fact]
    public void RF11_a_bank_amount_of_0_on_a_USD_refund_is_refused()
    {
        var result = WithUsdOverpayment().When(VendorRefund(83.57m, Nov25, Usd, 0m)).ThenRefused(PaymentErrors.BankAmountInvalid, "bankAmount");

        Assert.Equal(0L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Received));
    }

    [Fact]
    public void RF12_a_vendor_no_module_knows_is_refused() =>
        WithOverpaidPm1().When(VendorRefund(10.00m, vendorId: Guid.NewGuid())).ThenRefused(PaymentErrors.PartyNotFound, "vendorId");

    [Fact]
    public void RF12_a_customer_is_not_a_vendor()
    {
        // [SCENARIO] RF12: C exists, but as a customer; a vendor refund from it is refused, never booked on 1200.
        var result = WithOverpaidPm1().When(VendorRefund(10.00m, vendorId: CustomerC)).ThenRefused(PaymentErrors.PartyNotFound, "vendorId");

        Assert.Equal(0L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Received));
    }

    [Fact]
    public void RF13_a_retried_refund_with_the_same_command_id_is_recorded_once()
    {
        // [SCENARIO] RF13
        var kernel = RefundKernel(PurchaseInvoice("PI-1", 1000.00m), Pay(1200.00m, applications: Apply("PI-1")));
        var command = VendorRefund(200.00m, applications: Apply("PM-1"));

        var first = Run(kernel, command);
        var again = Try(kernel, command);

        Assert.True(again.Duplicate);
        Assert.Equal(Json(first.Numbers), Json(again.Numbers));
        Assert.Single(Entries(kernel, "PR-1"));
        Assert.Equal(1L, kernel.LastSequence(Company, PaymentNumberSeries.Received));
        // PM-1 holds the givens' settlement with PI-1 and the refund's, once: the retry settled nothing again.
        Assert.Equal(2, Item(kernel, "PM-1").Settlements.Count);
        Assert.Single(Item(kernel, "PM-1").Settlements, s => s.SettlementId == command.CommandId);
    }

    [Fact]
    public void RF14_a_refund_from_a_blocked_vendor_is_recorded_and_applied()
    {
        // [SCENARIO] RF14 (parties P42): blocking stops new invoices only.
        var result = WithOverpaidPm1()
            .GivenExecuted(new UpdateVendor(Id(), VendorV, Blocked: true))
            .When(VendorRefund(200.00m, applications: Apply("PM-1")))
            .ThenNumbers("PR-1")
            .ThenLedgerBalances();

        Assert.Equal(0m, Item(result, "PM-1").Remaining);
    }
}
