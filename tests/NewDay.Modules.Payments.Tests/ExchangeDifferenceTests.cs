using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec Y50–Y55: a foreign-currency item settled at another rate posts the realised exchange difference to the
/// company's gain or loss account; repeated partial settlements release exactly the booked base amount;
/// unapplying reverses the difference; a missing account refuses rather than drops the difference.
/// USD 0.92 from 1 Nov; SI-1 = 124.00 USD = 114.08 EUR.
/// </summary>
public sealed class ExchangeDifferenceTests
{
    private static readonly Currency UsdCurrency = new(Usd, 2);

    private static Scenario WithUsdSi1(decimal rateFromNov20) =>
        WithUsd(UsdRate(Nov20, rateFromNov20)).GivenExecuted(Invoice124(currency: Usd));

    [Fact]
    public void Y50_124_USD_received_at_0_95_against_an_invoice_booked_at_0_92_posts_a_gain_of_3_72()
    {
        // [SCENARIO] Y50: payment 124.00 x 0.95 = 117.80 EUR; the invoice was booked at 114.08. The settlement takes
        // 117.80 off PR-1 and 114.08 off SI-1; the 3.72 left on 1200 for C is cleared by the exchange entry, so C's
        // balance is 0 and 3510 shows the gain.
        var command = Receive(124.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]);
        var settlement = new SettlementApplied(command.CommandId, "PR-1", C, Receivables, Usd, Nov20, [new("PR-1", -124.00m, -117.80m), new("SI-1", 124.00m, 114.08m)], 3.72m, Gains);

        var result = WithUsdSi1(0.95m)
            .When(command)
            .ThenLines((Bank, 117.80m), (Receivables, -117.80m), (Receivables, 3.72m), (Gains, -3.72m))
            .ThenState(PaymentStreams.Settlement(Company, command.CommandId), new SettlementState(settlement, null))
            .ThenLedgerBalances();

        var recorded = Assert.Single(PaymentEvents(result.Executed).OfType<PaymentRecorded>());
        Assert.Equal((Usd, 0.95m, 124.00m, 117.80m), (recorded.Currency, recorded.ExchangeRate, recorded.Amount, recorded.AmountAccounting));

        var entries = result.Executed.JournalEntries;
        Assert.Equal(2, entries.Count);
        Assert.Equal(new decimal?[] { 124.00m, -124.00m }, entries[0].Lines.Select(l => l.SourceAmount?.Amount).ToArray());
        Assert.All(entries[0].Lines, l => Assert.Equal(UsdCurrency, l.SourceAmount?.Currency));

        var exchange = entries[1];
        Assert.Equal((Nov20, "PR-1"), (exchange.PostingDate, exchange.DocumentNo));
        Assert.Equal(C, exchange.Lines[0].Party);
        Assert.Null(exchange.Lines[1].Party);
        Assert.Equal(new Money(0.00m, UsdCurrency), exchange.Lines[0].SourceAmount);
        Assert.All(exchange.Lines, l => Assert.Equal("PR-1 SI-1", l.Description));

        Assert.Equal((0m, 0m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
        Assert.Equal((0m, 0m), (Item(result, "PR-1").Remaining, Item(result, "PR-1").RemainingAccounting));
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
        Assert.Equal(-3.72m, result.Kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account == Gains).Sum(l => l.Amount.Amount));
    }

    [Fact]
    public void Y51_the_same_payment_at_0_90_posts_a_loss_of_2_48()
    {
        // [SCENARIO] Y51: 124.00 x 0.90 = 111.60 EUR received for 114.08 booked: 2.48 is a loss, debited to 4510.
        var command = Receive(124.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]);

        var result = WithUsdSi1(0.90m)
            .When(command)
            .ThenLines((Bank, 111.60m), (Receivables, -111.60m), (Receivables, -2.48m), (Losses, 2.48m))
            .ThenLedgerBalances();

        var settlement = result.Kernel.State<SettlementState>(PaymentStreams.Settlement(Company, command.CommandId));
        Assert.Equal((-2.48m, Losses), (settlement?.Settlement.RealizedGainLoss, settlement?.Settlement.GainLossAccount));
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void Y52_two_partial_payments_release_57_04_each_and_gain_1_86_each()
    {
        // [SCENARIO] Y52: the base-currency part rule: 62 of 124 USD takes round(114.08 x 62 / 124) = 57.04 the first
        // time and all that is left (57.04) the second, so the invoice's 114.08 is released exactly.
        var first = Receive(62.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]);
        var second = Receive(62.00m, postingDate: Nov21, currency: Usd, applications: [Apply("SI-1")]);

        var afterFirst = WithUsdSi1(0.95m)
            .When(first)
            .ThenLines((Bank, 58.90m), (Receivables, -58.90m), (Receivables, 1.86m), (Gains, -1.86m));
        Assert.Equal((62.00m, 57.04m), (Item(afterFirst, "SI-1").Remaining, Item(afterFirst, "SI-1").RemainingAccounting));

        var afterSecond = WithUsdSi1(0.95m)
            .GivenExecuted(first)
            .When(second)
            .ThenLines((Bank, 58.90m), (Receivables, -58.90m), (Receivables, 1.86m), (Gains, -1.86m))
            .ThenLedgerBalances();
        Assert.Equal((0m, 0m), (Item(afterSecond, "SI-1").Remaining, Item(afterSecond, "SI-1").RemainingAccounting));
        Assert.Equal(new[] { 57.04m, 57.04m }, Item(afterSecond, "SI-1").Settlements.Select(s => s.AmountAccounting).ToArray());
        Assert.Equal(0m, Balance(afterSecond.Kernel, Receivables, C));
    }

    [Fact]
    public void Y52_a_partial_part_is_rounded_half_away_from_zero()
    {
        // At 0.925 the invoice books 92.50 + 22.20 = 114.70 EUR for 124.00 USD. 1.00 USD of it is
        // 114.70 x 1 / 124 = 0.925 exactly: half away from zero gives 0.93 (banker's rounding would give 0.92).
        var result = WithUsd(UsdRate(Nov5, 0.925m), UsdRate(Nov20, 1m))
            .GivenExecuted(Invoice124(currency: Usd))
            .When(Receive(1.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]));

        Assert.Equal(114.70m, Item(result, "SI-1").Item.AmountAccounting);
        Assert.Equal(0.93m, Assert.Single(Item(result, "SI-1").Settlements).AmountAccounting);
        Assert.Equal((123.00m, 113.77m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
    }

    [Fact]
    public void Y53_1000_USD_paid_at_0_95_for_a_purchase_invoice_booked_at_0_92_posts_a_loss_of_30()
    {
        // [SCENARIO] Y53: the payables side: 950.00 EUR paid for 920.00 booked is a loss of 30.00; the exchange entry
        // credits 2100 for V and debits 4510, so V's balance is 0.
        var command = Pay(1000.00m, postingDate: Nov20, currency: Usd, applications: [Apply("PI-1")]);

        var result = WithUsd(UsdRate(Nov20, 0.95m))
            .GivenExecuted(PurchaseInvoice("PI-1", 1000.00m, currency: Usd))
            .When(command)
            .ThenLines((Payables, 950.00m), (Bank, -950.00m), (Payables, -30.00m), (Losses, 30.00m))
            .ThenLedgerBalances();

        var settlement = result.Kernel.State<SettlementState>(PaymentStreams.Settlement(Company, command.CommandId));
        Assert.Equal(
            Json(new SettlementApplied(command.CommandId, "PM-1", V, Payables, Usd, Nov20, [new("PM-1", 1000.00m, 950.00m), new("PI-1", -1000.00m, -920.00m)], -30.00m, Losses)),
            Json(settlement?.Settlement));
        Assert.Equal(V, result.Executed.JournalEntries[1].Lines[0].Party);
        Assert.Equal(0m, Balance(result.Kernel, Payables, V));
    }

    [Fact]
    public void Y54_unapplying_reverses_the_exchange_entry_and_restores_both_items_in_both_currencies()
    {
        // [SCENARIO] Y54: the compensating command reverses the 3.72 gain on its own date and gives SI-1 and PR-1
        // back exactly what the settlement took.
        var record = Receive(124.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]);

        var result = WithUsdSi1(0.95m)
            .GivenExecuted(record)
            .When(Unapply(record.CommandId, Nov21))
            .ThenEvents(
                new SettlementUnapplied(record.CommandId, Nov21),
                new OpenItemUnsettled("PR-1", record.CommandId, Nov21, -124.00m, -117.80m),
                new OpenItemUnsettled("SI-1", record.CommandId, Nov21, 124.00m, 114.08m))
            .ThenLines((Receivables, -3.72m), (Gains, 3.72m))
            .ThenLedgerBalances();

        var reversal = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal((Nov21, "PR-1"), (reversal.PostingDate, reversal.DocumentNo));
        Assert.Equal(C, reversal.Lines[0].Party);
        Assert.Equal((124.00m, 114.08m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
        Assert.Equal((-124.00m, -117.80m), (Item(result, "PR-1").Remaining, Item(result, "PR-1").RemainingAccounting));
        Assert.Equal(0m, result.Kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account == Gains).Sum(l => l.Amount.Amount));
        Assert.Equal(114.08m - 117.80m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void Y55_without_a_gains_account_an_exchange_gain_is_refused_with_the_fix()
    {
        // [SCENARIO] Y55: a difference is never dropped or posted elsewhere; the setup error names the command that fixes it.
        var result = WithUsdSi1(0.95m)
            .GivenExecuted(new SetPaymentSetup(Id(), RealizedGainsAccount: ""))
            .When(Receive(124.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]))
            .ThenRefused(FinanceErrors.SetupMissingAccount);

        Assert.Equal("payment-setup.set", Error(result, FinanceErrors.SetupMissingAccount).Suggestion?.Command);
    }

    [Fact]
    public void Y55_without_a_losses_account_an_exchange_loss_is_refused() =>
        WithUsdSi1(0.90m)
            .GivenExecuted(new SetPaymentSetup(Id(), RealizedLossesAccount: ""))
            .When(Receive(124.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]))
            .ThenRefused(FinanceErrors.SetupMissingAccount);

    [Fact]
    public void Y55_a_settlement_without_a_difference_needs_no_exchange_account()
    {
        // At the invoice's own rate the parts match, so no account is needed and no entry is posted.
        var result = WithUsd()
            .GivenExecuted(Invoice124(currency: Usd), new SetPaymentSetup(Id(), RealizedGainsAccount: "", RealizedLossesAccount: ""))
            .When(Receive(124.00m, postingDate: Nov12, currency: Usd, applications: [Apply("SI-1")]));

        Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(0m, Item(result, "SI-1").Remaining);
    }
}
