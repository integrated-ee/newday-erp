using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.FxPaymentTestData;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;
using static NewDay.Modules.Payments.Tests.RefundTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec docs/specs/refunds.md §2 (RF20–RF26): <c>payment.record-customer-refund</c> pays money back to a customer. It is
/// money out (series PM, receivables debit naming the customer, bank credit), opens an item of kind <c>customer-refund</c>
/// (role payment, a debit on the customer) and applies to the customer's credit items: an over-payment (a payment
/// received still open) or a sales credit memo still open.
/// </summary>
public sealed class CustomerRefundTests
{
    [Fact]
    public void RF20_a_refund_of_the_customers_over_payment_posts_receivables_debit_and_bank_credit_and_closes_PR_1()
    {
        // [SCENARIO] RF20: PM-1 from series PM; the receivables line names C; settlement PM-1 66.00 / PR-1 -66.00.
        var command = CustomerRefund(66.00m, applications: Apply("PR-1"));
        var recorded = Recorded("PM-1", PaymentDirection.Made, C, CustomerName, Receivables, Nov20, 66.00m);
        var settlement = new SettlementApplied(command.CommandId, "PM-1", C, Receivables, Eur, Nov20, [new("PM-1", 66.00m, 66.00m), new("PR-1", -66.00m, -66.00m)], 0m, null);

        var result = WithOverpaidPr1()
            .When(command)
            .ThenNumbers("PM-1")
            .ThenEvents(
                recorded,
                RefundItem("PM-1", CustomerRefundKind, C, CustomerName, Receivables, Nov20, 66.00m),
                settlement,
                new OpenItemSettled("PM-1", command.CommandId, Nov20, 66.00m, 66.00m, ["PR-1"]),
                new OpenItemSettled("PR-1", command.CommandId, Nov20, -66.00m, -66.00m, ["PM-1"]))
            .ThenEventsIn(PaymentStreams.Payment(Company, "PM-1"), recorded)
            .ThenLines((Receivables, 66.00m), (Bank, -66.00m))
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal((Nov20, "PM-1"), (entry.PostingDate, entry.DocumentNo));
        Assert.Equal(C, entry.Lines[0].Party);
        Assert.Null(entry.Lines[1].Party);
        Assert.All(entry.Lines, l => Assert.Equal("PM-1", l.Description));
        Assert.Equal((0m, 0m), (Item(result, "PM-1").Remaining, Item(result, "PR-1").Remaining));
        Assert.Equal(OpenItemKinds.CustomerRefund, Item(result, "PM-1").Item.Kind);
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
        Assert.Equal(500.00m - 66.00m, AccountBalance(result.Kernel, Bank));
        Assert.Equal(1L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Made));
        Assert.Equal(1L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Received));
    }

    [Fact]
    public void RF21_a_refund_applies_to_the_open_sales_credit_memo_of_a_paid_invoice()
    {
        // [SCENARIO] RF21
        var command = CustomerRefund(434.00m, applications: Apply("SC-1"));

        var result = WithRefundParties()
            .GivenExecuted(V1Invoice(), ReceiveFor(434.00m, Apply("SI-1")), CreditMemo("SI-1", Nov12))
            .When(command)
            .ThenLines((Receivables, 434.00m), (Bank, -434.00m))
            .ThenLedgerBalances();

        Assert.Equal(Json(new SettlementLine[] { new("PM-1", 434.00m, 434.00m), new("SC-1", -434.00m, -434.00m) }), Json(Settlement(result.Kernel, command.CommandId).Lines));
        Assert.Equal((0m, 0m), (Item(result, "SC-1").Remaining, Item(result, "PM-1").Remaining));
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void RF22_an_unapplied_customer_refund_is_a_debit_on_the_customer()
    {
        // [SCENARIO] RF22
        var result = WithRefundParties()
            .When(CustomerRefund(100.00m))
            .ThenEvents(
                Recorded("PM-1", PaymentDirection.Made, C, CustomerName, Receivables, Nov20, 100.00m),
                RefundItem("PM-1", CustomerRefundKind, C, CustomerName, Receivables, Nov20, 100.00m))
            .ThenLines((Receivables, 100.00m), (Bank, -100.00m));

        Assert.Equal((100.00m, 100.00m), (Item(result, "PM-1").Remaining, Item(result, "PM-1").RemainingAccounting));
        Assert.Equal(100.00m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void RF23_a_USD_refund_with_the_EUR_bank_amount_settles_the_USD_over_payment_and_realises_the_loss()
    {
        // [SCENARIO] RF23: SI-1 124.00 USD (114.08); PR-1 150.00 USD as 141.00 applying SI-1 (part 116.56, gain 2.48,
        // PR-1 open -26.00 USD / -24.44); the refund 26.00 USD as 25.00 realises a loss of 0.56.
        var command = CustomerRefund(26.00m, Nov21, Usd, 25.00m, applications: Apply("PR-1"));

        var result = WithUsdSi1()
            .GivenExecuted(ReceiveUsd(150.00m, 141.00m, applications: Apply("SI-1")))
            .When(command)
            .ThenNumbers("PM-1")
            .ThenLedgerBalances();

        var recorded = Assert.Single(result.Executed.Events.Select(e => e.Event).OfType<PaymentRecorded>());
        Assert.Equal(
            ("PM-1", PaymentDirection.Made, C, Receivables, Usd, 0.9615384615m, 26.00m, 25.00m, (decimal?)25.00m),
            (recorded.No, recorded.Direction, recorded.Party, recorded.ControlAccount, recorded.Currency, recorded.ExchangeRate, recorded.Amount, recorded.AmountAccounting, recorded.BankAmount));

        var entries = result.Executed.JournalEntries;
        Assert.Equal(2, entries.Count);
        Assert.Equal(new[] { (Receivables, 25.00m), (Bank, -25.00m) }, AccountsAndAmounts(entries[0]));
        Assert.Equal((C, new Money(26.00m, UsdCurrency)), (entries[0].Lines[0].Party, entries[0].Lines[0].SourceAmount));
        Assert.Null(entries[0].Lines[1].SourceAmount);
        Assert.Equal(new[] { (Receivables, -0.56m), (Losses, 0.56m) }, AccountsAndAmounts(entries[1]));
        Assert.Equal((C, new Money(0.00m, UsdCurrency)), (entries[1].Lines[0].Party, entries[1].Lines[0].SourceAmount));
        Assert.Equal(("PM-1", Nov21), (entries[1].DocumentNo, entries[1].PostingDate));
        Assert.All(entries[1].Lines, l => Assert.Equal("PM-1 PR-1", l.Description));

        var settlement = Settlement(result.Kernel, command.CommandId);
        Assert.Equal(Json(new SettlementLine[] { new("PM-1", 26.00m, 25.00m), new("PR-1", -26.00m, -24.44m) }), Json(settlement.Lines));
        Assert.Equal((-0.56m, Losses), (settlement.RealizedGainLoss, settlement.GainLossAccount));
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
        Assert.Equal(0m, UsdBalance(result.Kernel, Receivables, C));
        Assert.Equal(141.00m - 25.00m, AccountBalance(result.Kernel, Bank));
    }

    [Fact]
    public void RF24_an_unknown_customer_is_refused() =>
        WithRefundParties().When(CustomerRefund(10.00m, customerId: Guid.NewGuid())).ThenRefused(SalesErrors.CustomerNotFound, "customerId");

    [Fact]
    public void RF24_a_vendor_is_not_a_customer()
    {
        // [SCENARIO] RF24: V exists, but as a vendor; a customer refund to it is refused, never booked on 2100.
        var result = WithRefundParties().When(CustomerRefund(10.00m, customerId: VendorV)).ThenRefused(SalesErrors.CustomerNotFound, "customerId");

        Assert.Equal(0L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Made));
    }

    [Fact]
    public void RF24_an_amount_of_0_is_refused_and_draws_no_number()
    {
        var result = WithOverpaidPr1().When(CustomerRefund(0m, applications: Apply("PR-1"))).ThenRefused(PaymentErrors.AmountInvalid, "amount");

        Assert.Equal(0L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Made));
        Assert.Equal(-66.00m, Item(result, "PR-1").Remaining);
    }

    [Fact]
    public void RF25_an_unapplied_customer_refund_is_reversed_by_payment_reverse()
    {
        // [SCENARIO] RF25
        var result = WithRefundParties()
            .GivenExecuted(CustomerRefund(100.00m))
            .When(new ReversePayment(Id(), "PM-1", Nov21))
            .ThenEvents(new PaymentReversed("PM-1", Nov21), new OpenItemReversed("PM-1", Nov21))
            .ThenLines((Receivables, -100.00m), (Bank, 100.00m))
            .ThenLedgerBalances();

        Assert.Equal(C, result.Executed.JournalEntries[0].Lines[0].Party);
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
        Assert.Equal(0m, AccountBalance(result.Kernel, Bank));
    }

    [Fact]
    public void RF26_a_retried_customer_refund_is_recorded_once()
    {
        // [SCENARIO] RF26
        var kernel = RefundKernel(V1Invoice(), ReceiveFor(500.00m, Apply("SI-1")));
        var command = CustomerRefund(66.00m, applications: Apply("PR-1"));

        Run(kernel, command);
        var again = Try(kernel, command);

        Assert.True(again.Duplicate);
        Assert.Single(Entries(kernel, "PM-1"));
        Assert.Equal(1L, kernel.LastSequence(Company, PaymentNumberSeries.Made));
    }
}
