using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Payments.Tests.FxPaymentTestData;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec fx-payments-write-off WO20–WO25: payment-time tolerance. An application with <c>writeOffRemainder</c> writes off
/// what is left of that item in the same settlement (same tolerance and accounts as <c>settlement.write-off</c>), so
/// "pay 433.98 for 434.00" closes the invoice in one command; unapplying the settlement gives everything back.
/// </summary>
public sealed class PaymentToleranceTests
{
    private static Scenario WithSi1AndSetup() => WithParties().GivenExecuted(WriteOffSetup(), V1Invoice());

    [Fact]
    public void WO20_a_payment_0_02_short_closes_the_invoice_and_writes_off_the_rest_in_one_settlement()
    {
        // [SCENARIO] WO20: lines PR-1 -433.98 and SI-1 434.00 (its whole part), write-off SI-1 0.02 to 4900. Entries: the
        // payment, then the write-off (document PR-1, lines "PR-1 SI-1").
        var command = Receive(433.98m, applications: [ApplyAndWriteOff("SI-1")]);

        var result = WithSi1AndSetup()
            .When(command)
            .ThenNumbers("PR-1")
            .ThenLines((Bank, 433.98m), (Receivables, -433.98m), (Receivables, -0.02m), (WriteOffLosses, 0.02m))
            .ThenLedgerBalances();

        Assert.Equal(
            Json(new SettlementApplied(command.CommandId, "PR-1", C, Receivables, Eur, Nov10, [new("PR-1", -433.98m, -433.98m), new("SI-1", 434.00m, 434.00m)], 0m, null, [new SettlementWriteOff("SI-1", 0.02m, 0.02m, WriteOffLosses)], null)),
            Json(SettlementOf(result.Kernel, command.CommandId)));
        var writeOff = result.Executed.JournalEntries[1];
        Assert.Equal((Nov10, "PR-1", C), (writeOff.PostingDate, writeOff.DocumentNo, writeOff.Lines[0].Party));
        Assert.All(writeOff.Lines, l => Assert.Equal("PR-1 SI-1", l.Description));
        Assert.Equal((0m, 0m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
        Assert.Equal((0m, 0m), (Item(result, "PR-1").Remaining, Item(result, "PR-1").RemainingAccounting));
        Assert.Equal(434.00m, Assert.Single(Item(result, "SI-1").Settlements).Amount);
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void WO21_a_card_payment_3_cents_short_realises_the_exchange_gain_and_writes_off_the_rest()
    {
        // [SCENARIO] WO21: PI-1 1116.43 USD (1027.12) paid 1116.40 USD as 1003.88 EUR. The paid part of PI-1 is
        // round(1027.12 x 1116.40 / 1116.43) = 1027.09, so the gain is 1027.09 - 1003.88 = 23.21; the rest, 0.03 USD /
        // 0.03 EUR still owed, is a credit remainder written off to 3100.
        var command = PayUsd(1116.40m, 1003.88m, applications: [ApplyAndWriteOff("PI-1")]);

        var result = WithUsdPi1()
            .GivenExecuted(WriteOffSetup())
            .When(command)
            .ThenLines(
                (Payables, 1003.88m), (Bank, -1003.88m),
                (Payables, 23.21m), (Gains, -23.21m),
                (Payables, 0.03m), (WriteOffGains, -0.03m))
            .ThenLedgerBalances();

        Assert.Equal(
            Json(new SettlementApplied(command.CommandId, "PM-1", V, Payables, Usd, Nov20, [new("PM-1", 1116.40m, 1003.88m), new("PI-1", -1116.43m, -1027.12m)], 23.21m, Gains, [new SettlementWriteOff("PI-1", -0.03m, -0.03m, WriteOffGains)], null)),
            Json(SettlementOf(result.Kernel, command.CommandId)));
        var writeOff = result.Executed.JournalEntries[2];
        Assert.Equal((V, new Money(0.03m, UsdCurrency)), (writeOff.Lines[0].Party, writeOff.Lines[0].SourceAmount));
        Assert.Equal((0m, 0m), (Item(result, "PI-1").Remaining, Item(result, "PI-1").RemainingAccounting));
        Assert.Equal(0m, Balance(result.Kernel, Payables, V));
        Assert.Equal(0m, UsdBalance(result.Kernel, Payables, V));
    }

    [Fact]
    public void WO22_a_rest_above_the_tolerance_refuses_the_whole_payment_and_draws_no_number()
    {
        // [SCENARIO] WO22: 4.00 left is not a rounding; nothing is posted.
        var result = WithSi1AndSetup()
            .When(Receive(430.00m, applications: [ApplyAndWriteOff("SI-1")]))
            .ThenRefused(PaymentErrors.WriteOffOverTolerance, "applications[0].writeOffRemainder");

        Assert.Equal(0L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Received));
        Assert.Equal((434.00m, 434.00m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
    }

    [Fact]
    public void WO23_when_nothing_remains_the_flag_changes_nothing()
    {
        // [SCENARIO] WO23: as payments Y11; no write-off entry, no write-offs on the settlement.
        var command = Receive(434.00m, applications: [ApplyAndWriteOff("SI-1")]);

        var result = WithSi1AndSetup()
            .When(command)
            .ThenLines((Bank, 434.00m), (Receivables, -434.00m));

        Assert.Null(SettlementOf(result.Kernel, command.CommandId).WriteOffs);
    }

    [Fact]
    public void WO24_unapplying_the_payments_settlement_also_reverses_its_write_off()
    {
        // [SCENARIO] WO24
        var command = Receive(433.98m, applications: [ApplyAndWriteOff("SI-1")]);

        var result = WithSi1AndSetup()
            .GivenExecuted(command)
            .When(Unapply(command.CommandId, Nov11))
            .ThenLines((Receivables, 0.02m), (WriteOffLosses, -0.02m))
            .ThenLedgerBalances();

        Assert.Equal((434.00m, 434.00m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
        Assert.Equal((-433.98m, -433.98m), (Item(result, "PR-1").Remaining, Item(result, "PR-1").RemainingAccounting));
        Assert.Equal(0m, AccountBalance(result.Kernel, WriteOffLosses));
        Assert.Equal(434.00m - 433.98m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void WO25_applying_a_recorded_payment_can_write_off_the_rest_too()
    {
        // [SCENARIO] WO25: the same on settlement.apply-payment, dated the application, without a payment entry.
        var apply = ApplyPaymentTo("PR-1", Nov12, ApplyAndWriteOff("SI-1"));

        var result = WithSi1AndSetup()
            .GivenExecuted(Receive(433.98m))
            .When(apply)
            .ThenLines((Receivables, -0.02m), (WriteOffLosses, 0.02m))
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal((Nov12, "PR-1"), (entry.PostingDate, entry.DocumentNo));
        Assert.Equal(0m, Item(result, "SI-1").Remaining);
        Assert.Single(SettlementOf(result.Kernel, apply.CommandId).WriteOffs ?? []);
    }
}
