using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.FxPaymentTestData;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec fx-payments-write-off FX1–FX13: a foreign-currency item paid from (or into) a base-currency account. The payment
/// stays in the item's currency and carries the amount the bank actually moved in EUR (<c>bankAmount</c>): the bank line
/// is exactly that amount with no USD source amount, the item settles in USD, and the difference against the booked base
/// amount is the realised exchange result. The rate table is not used for such a payment (USD is 0.95 from 20 Nov in
/// every given, so a conversion at the table would show up as other amounts).
/// </summary>
public sealed class ForeignCurrencyPaymentTests
{
    [Fact]
    public void FX1_a_USD_invoice_paid_by_card_from_the_EUR_account_posts_the_bank_amount_and_realises_23_21()
    {
        // [SCENARIO] FX1: PI-1 1116.43 USD booked 1027.12; the card payment took 1003.91 EUR from LHV. The bank line is
        // exactly 1003.91 (no USD on it), the payables line carries the USD, and 1027.12 - 1003.91 = 23.21 is a gain.
        var command = PayUsd(1116.43m, 1003.91m, applications: [Apply("PI-1")]);

        var result = WithUsdPi1()
            .When(command)
            .ThenNumbers("PM-1")
            .ThenLines((Payables, 1003.91m), (Bank, -1003.91m), (Payables, 23.21m), (Gains, -23.21m))
            .ThenLedgerBalances();

        var payment = result.Executed.JournalEntries[0];
        Assert.Equal((Nov20, "PM-1"), (payment.PostingDate, payment.DocumentNo));
        Assert.Equal((V, new Money(1116.43m, UsdCurrency)), (payment.Lines[0].Party, payment.Lines[0].SourceAmount));
        Assert.Null(payment.Lines[1].SourceAmount);
        Assert.Null(payment.Lines[1].Party);

        var recorded = Assert.Single(PaymentEvents(result.Executed).OfType<PaymentRecorded>());
        Assert.Equal(
            (Usd, 0.8992144604m, 1116.43m, 1003.91m, (decimal?)1003.91m),
            (recorded.Currency, recorded.ExchangeRate, recorded.Amount, recorded.AmountAccounting, recorded.BankAmount));

        var opened = Item(result, "PM-1").Item;
        Assert.Equal((Usd, 0.8992144604m, 1116.43m, 1003.91m), (opened.Currency, opened.ExchangeRate, opened.Amount, opened.AmountAccounting));

        Assert.Equal(
            Json(new SettlementApplied(command.CommandId, "PM-1", V, Payables, Usd, Nov20, [new("PM-1", 1116.43m, 1003.91m), new("PI-1", -1116.43m, -1027.12m)], 23.21m, Gains)),
            Json(SettlementOf(result.Kernel, command.CommandId)));

        var exchange = result.Executed.JournalEntries[1];
        Assert.Equal((Nov20, "PM-1"), (exchange.PostingDate, exchange.DocumentNo));
        Assert.Equal((V, new Money(0.00m, UsdCurrency)), (exchange.Lines[0].Party, exchange.Lines[0].SourceAmount));
        Assert.All(exchange.Lines, l => Assert.Equal("PM-1 PI-1", l.Description));

        Assert.Equal((0m, 0m), (Item(result, "PI-1").Remaining, Item(result, "PI-1").RemainingAccounting));
        Assert.Equal((0m, 0m), (Item(result, "PM-1").Remaining, Item(result, "PM-1").RemainingAccounting));
        Assert.Equal(0m, Balance(result.Kernel, Payables, V));
        Assert.Equal(0m, UsdBalance(result.Kernel, Payables, V));
        Assert.Equal(-1003.91m, AccountBalance(result.Kernel, Bank));
    }

    [Fact]
    public void FX2_a_USD_receipt_credited_as_116_50_EUR_realises_a_gain_of_2_42()
    {
        // [SCENARIO] FX2: the mirror for money received: 116.50 EUR for an invoice booked at 114.08.
        var command = ReceiveUsd(124.00m, 116.50m, applications: [Apply("SI-1")]);

        var result = WithUsdSi1()
            .When(command)
            .ThenLines((Bank, 116.50m), (Receivables, -116.50m), (Receivables, 2.42m), (Gains, -2.42m))
            .ThenLedgerBalances();

        var payment = result.Executed.JournalEntries[0];
        Assert.Null(payment.Lines[0].SourceAmount);
        Assert.Equal((C, new Money(-124.00m, UsdCurrency)), (payment.Lines[1].Party, payment.Lines[1].SourceAmount));
        var recorded = Assert.Single(PaymentEvents(result.Executed).OfType<PaymentRecorded>());
        Assert.Equal((0.9395161290m, 116.50m, (decimal?)116.50m), (recorded.ExchangeRate, recorded.AmountAccounting, recorded.BankAmount));
        Assert.Equal(
            Json(new SettlementApplied(command.CommandId, "PR-1", C, Receivables, Usd, Nov20, [new("PR-1", -124.00m, -116.50m), new("SI-1", 124.00m, 114.08m)], 2.42m, Gains)),
            Json(SettlementOf(result.Kernel, command.CommandId)));
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
        Assert.Equal(116.50m, AccountBalance(result.Kernel, Bank));
    }

    [Fact]
    public void FX3_a_USD_receipt_credited_as_110_EUR_realises_a_loss_of_4_08()
    {
        // [SCENARIO] FX3
        var command = ReceiveUsd(124.00m, 110.00m, applications: [Apply("SI-1")]);

        var result = WithUsdSi1()
            .When(command)
            .ThenLines((Bank, 110.00m), (Receivables, -110.00m), (Receivables, -4.08m), (Losses, 4.08m))
            .ThenLedgerBalances();

        Assert.Equal((-4.08m, Losses), (SettlementOf(result.Kernel, command.CommandId).RealizedGainLoss, SettlementOf(result.Kernel, command.CommandId).GainLossAccount));
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void FX4_two_partial_card_payments_release_exactly_the_booked_1027_12_and_realise_22_12()
    {
        // [SCENARIO] FX4: 500.00 USD for 450.00 EUR takes round(1027.12 x 500 / 1116.43) = 460.00 of PI-1 (gain 10.00);
        // the rest, 616.43 USD for 555.00 EUR, takes what is left, 567.12 (gain 12.12). 1027.12 - 1005.00 = 22.12.
        var first = PayUsd(500.00m, 450.00m, applications: [Apply("PI-1")]);
        var second = PayUsd(616.43m, 555.00m, postingDate: Nov21, applications: [Apply("PI-1")]);

        var afterFirst = WithUsdPi1()
            .When(first)
            .ThenLines((Payables, 450.00m), (Bank, -450.00m), (Payables, 10.00m), (Gains, -10.00m));
        Assert.Equal((-616.43m, -567.12m), (Item(afterFirst, "PI-1").Remaining, Item(afterFirst, "PI-1").RemainingAccounting));

        var afterSecond = WithUsdPi1()
            .GivenExecuted(first)
            .When(second)
            .ThenLines((Payables, 555.00m), (Bank, -555.00m), (Payables, 12.12m), (Gains, -12.12m))
            .ThenLedgerBalances();
        Assert.Equal((0m, 0m), (Item(afterSecond, "PI-1").Remaining, Item(afterSecond, "PI-1").RemainingAccounting));
        Assert.Equal(new[] { -460.00m, -567.12m }, Item(afterSecond, "PI-1").Settlements.Select(s => s.AmountAccounting).ToArray());
        Assert.Equal(-22.12m, AccountBalance(afterSecond.Kernel, Gains));
        Assert.Equal(-1005.00m, AccountBalance(afterSecond.Kernel, Bank));
        Assert.Equal(0m, Balance(afterSecond.Kernel, Payables, V));
    }

    [Fact]
    public void FX5_an_unapplied_card_payment_keeps_its_bank_amount_and_realises_the_difference_when_applied_later()
    {
        // [SCENARIO] FX5: recording posts no exchange entry; applying PM-1 on 21 Nov realises 23.21 then.
        var record = PayUsd(1116.43m, 1003.91m);

        var recorded = WithUsdPi1()
            .When(record)
            .ThenLines((Payables, 1003.91m), (Bank, -1003.91m));
        Assert.Equal((1116.43m, 1003.91m), (Item(recorded, "PM-1").Remaining, Item(recorded, "PM-1").RemainingAccounting));

        var apply = ApplyPaymentTo("PM-1", Nov21, Apply("PI-1"));
        var applied = WithUsdPi1()
            .GivenExecuted(record)
            .When(apply)
            .ThenLines((Payables, 23.21m), (Gains, -23.21m))
            .ThenLedgerBalances();
        var exchange = Assert.Single(applied.Executed.JournalEntries);
        Assert.Equal((Nov21, "PM-1"), (exchange.PostingDate, exchange.DocumentNo));
        Assert.Equal(0m, Balance(applied.Kernel, Payables, V));
    }

    [Fact]
    public void FX6_an_over_payment_leaves_the_rest_of_the_payment_open_at_its_own_bank_rate()
    {
        // [SCENARIO] FX6: 1200.00 USD for 1080.00 EUR; PM-1's part for 1116.43 USD is round(1080.00 x 1116.43 / 1200) =
        // 1004.79, so the gain is 1027.12 - 1004.79 = 22.33 and PM-1 keeps 83.57 USD / 75.21 EUR open.
        var command = PayUsd(1200.00m, 1080.00m, applications: [Apply("PI-1")]);

        var result = WithUsdPi1()
            .When(command)
            .ThenLines((Payables, 1080.00m), (Bank, -1080.00m), (Payables, 22.33m), (Gains, -22.33m))
            .ThenLedgerBalances();

        Assert.Equal((0m, 0m), (Item(result, "PI-1").Remaining, Item(result, "PI-1").RemainingAccounting));
        Assert.Equal((83.57m, 75.21m), (Item(result, "PM-1").Remaining, Item(result, "PM-1").RemainingAccounting));
        Assert.Equal(75.21m, Balance(result.Kernel, Payables, V));
        Assert.Equal(83.57m, UsdBalance(result.Kernel, Payables, V));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1.00")]
    [InlineData("1003.915")]
    public void FX7_a_bank_amount_not_above_zero_or_finer_than_cents_is_refused_and_draws_no_number(string bankAmount)
    {
        // [SCENARIO] FX7: the bank amount is in the base currency, so its precision is the base currency's.
        var result = WithUsdPi1()
            .When(PayUsd(1116.43m, Dec(bankAmount), applications: [Apply("PI-1")]))
            .ThenRefused(PaymentErrors.BankAmountInvalid, "bankAmount");

        Assert.Equal(0L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Made));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Eur)]
    public void FX7_a_bank_amount_on_a_base_currency_payment_is_refused(string? currency) =>
        // [SCENARIO] FX7: one meaning only: the base amount of a foreign-currency payment.
        WithSi1()
            .When(new RecordReceivedPayment(Id(), CustomerC, Nov10, Bank, 434.00m, currency, null, [Apply("SI-1")], null, 434.00m))
            .ThenRefused(PaymentErrors.BankAmountSameCurrency, "bankAmount");

    [Fact]
    public void FX8_the_simulation_shows_the_exchange_line_and_the_number_preview_and_writes_nothing()
    {
        // [SCENARIO] FX8: the harness also proves simulate writes nothing and equals execute.
        var result = WithUsdPi1().When(PayUsd(1116.43m, 1003.91m, applications: [Apply("PI-1")]));

        Assert.True(result.Simulated.Succeeded, Json(result.Simulated.Errors));
        Assert.Equal("PM-1", Assert.Single(result.Simulated.Numbers).Value);
        var lines = result.Simulated.JournalEntries.SelectMany(e => e.Lines).Select(l => (l.Account, l.Amount.Amount)).ToArray();
        Assert.Equal(new[] { (Payables, 1003.91m), (Bank, -1003.91m), (Payables, 23.21m), (Gains, -23.21m) }, lines);
    }

    [Fact]
    public void FX9_unapplying_reverses_the_exchange_line_and_gives_PI_1_back()
    {
        // [SCENARIO] FX9, first step: the 23.21 is reversed on the unapply date; both items are open again in both currencies.
        var record = PayUsd(1116.43m, 1003.91m, applications: [Apply("PI-1")]);

        var result = WithUsdPi1()
            .GivenExecuted(record)
            .When(Unapply(record.CommandId, Nov21))
            .ThenLines((Payables, -23.21m), (Gains, 23.21m))
            .ThenLedgerBalances();

        Assert.Equal((-1116.43m, -1027.12m), (Item(result, "PI-1").Remaining, Item(result, "PI-1").RemainingAccounting));
        Assert.Equal((1116.43m, 1003.91m), (Item(result, "PM-1").Remaining, Item(result, "PM-1").RemainingAccounting));
        Assert.Equal(0m, AccountBalance(result.Kernel, Gains));
    }

    [Fact]
    public void FX9_reversing_the_unapplied_card_payment_puts_the_bank_and_payables_back_exactly()
    {
        // [SCENARIO] FX9, second step: the payment entry is reversed at its own amounts: 1020 +1003.91 without USD, 2100
        // -1003.91 with -1116.43 USD. Bank, exchange and V's payables are as before FX1.
        var record = PayUsd(1116.43m, 1003.91m, applications: [Apply("PI-1")]);

        var result = WithUsdPi1()
            .GivenExecuted(record, Unapply(record.CommandId, Nov21))
            .When(new ReversePayment(Id(), "PM-1", Nov21))
            .ThenLines((Payables, -1003.91m), (Bank, 1003.91m))
            .ThenLedgerBalances();

        var reversal = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal((V, new Money(-1116.43m, UsdCurrency)), (reversal.Lines[0].Party, reversal.Lines[0].SourceAmount));
        Assert.Null(reversal.Lines[1].SourceAmount);
        Assert.Equal(0m, AccountBalance(result.Kernel, Bank));
        Assert.Equal(0m, AccountBalance(result.Kernel, Gains));
        Assert.Equal(-1027.12m, Balance(result.Kernel, Payables, V));
        Assert.Equal(-1116.43m, UsdBalance(result.Kernel, Payables, V));
        Assert.Equal((-1116.43m, -1027.12m), (Item(result, "PI-1").Remaining, Item(result, "PI-1").RemainingAccounting));
    }

    [Fact]
    public void FX9_an_applied_card_payment_is_not_reversed_before_its_settlement_is_unapplied()
    {
        // [SCENARIO] FX9 / payments Y48 unchanged.
        var result = WithUsdPi1()
            .GivenExecuted(PayUsd(1116.43m, 1003.91m, applications: [Apply("PI-1")]))
            .When(new ReversePayment(Id(), "PM-1", Nov21))
            .ThenRefused(PaymentErrors.PaymentApplied, "paymentNo");

        Assert.Equal("settlement.unapply", Error(result, PaymentErrors.PaymentApplied).Suggestion?.Command);
    }

    [Fact]
    public void FX10_retrying_the_card_payment_with_its_id_is_a_duplicate()
    {
        // [SCENARIO] FX10
        var command = PayUsd(1116.43m, 1003.91m, applications: [Apply("PI-1")]);
        var kernel = UsdKernel(PurchaseInvoice("PI-1", 1116.43m, currency: Usd));
        var first = Run(kernel, command);
        Assert.Equal(1003.91m, Assert.Single(PaymentEvents(first).OfType<PaymentRecorded>()).AmountAccounting);
        var journal = kernel.Journal.Count;

        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(again.Duplicate);
        Assert.Equal(journal, kernel.Journal.Count);
        Assert.Equal(1L, kernel.LastSequence(Company, PaymentNumberSeries.Made));
        Assert.Equal(2, Entries(kernel, "PM-1").Length);
    }

    [Fact]
    public void FX11_a_card_payment_dated_in_a_closed_period_is_refused() =>
        // [SCENARIO] FX11
        WithUsdPi1()
            .GivenExecuted(new ClosePeriod(Id(), Nov1))
            .When(PayUsd(1116.43m, 1003.91m, applications: [Apply("PI-1")]))
            .ThenRefused(PeriodErrorCodes.Closed);

    [Fact]
    public void FX13_a_realised_gain_from_a_bank_amount_without_a_gains_account_is_refused_with_the_fix()
    {
        // [SCENARIO] FX13 / payments Y55: the difference is never dropped. (At the table's 0.95 the payment would be a
        // 33.49 loss and need no gains account; the bank amount makes it a gain.)
        var result = WithUsdPi1()
            .GivenExecuted(new SetPaymentSetup(Id(), RealizedGainsAccount: ""))
            .When(PayUsd(1116.43m, 1003.91m, applications: [Apply("PI-1")]))
            .ThenRefused(FinanceErrors.SetupMissingAccount);

        Assert.Equal("payment-setup.set", Error(result, FinanceErrors.SetupMissingAccount).Suggestion?.Command);
    }
}
