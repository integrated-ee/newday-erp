using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.FxPaymentTestData;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec fx-payments-write-off, amendments after the code review of #372 (orchestrator decisions): the write-off tolerance
/// is cumulative per item (WO14), a 0.00 base remainder of a weak currency is written off by the sign of its own
/// remainder (WO15), a write-off account blocked after the setup (WO16), the flag on a credit memo (WO26), explain of a
/// payment-time write-off (WO27), the rate-deviation warning (FX14), and write-off reasons as unattributed personal data.
/// </summary>
public sealed class WriteOffReviewTests
{
    private const string Idr = "IDR";

    /// <summary>The warning a bank amount far from the table rate gives (FX14).</summary>
    private const string BankRateDeviates = "payment.bank-rate-deviates";

    // --- WO14 cumulative tolerance ----------------------------------------------------------------------

    /// <summary>
    /// WO14 round 1: PR-1 433.00 applied to SI-1, SI-1's 1.00 written off, then PR-1's settlement unapplied and PR-1
    /// reversed. No money arrived; SI-1 is open 433.00 and 4900 holds 1.00.
    /// </summary>
    private static (Scenario Scenario, WriteOffOpenItem FirstWriteOff) AfterRoundOne()
    {
        var pay = Receive(433.00m, applications: [Apply("SI-1")]);
        var writeOff = WriteOff("SI-1", Nov11);
        var scenario = WithParties().GivenExecuted(
            WriteOffSetup(),
            V1Invoice(),
            pay,
            writeOff,
            Unapply(pay.CommandId, Nov12),
            new ReversePayment(Id(), "PR-1", Nov12));
        return (scenario, writeOff);
    }

    [Fact]
    public void WO14_round_one_of_the_repeat_commits_and_leaves_SI_1_open_433_with_1_00_written_off()
    {
        // The givens of WO14 are possible today; this pins them, so the refusal below is about the second write-off.
        var result = AfterRoundOne().Scenario.When(Receive(432.00m, postingDate: Nov13, applications: [Apply("SI-1")]));

        Assert.Equal((1.00m, 1.00m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
        Assert.Equal(1.00m, AccountBalance(result.Kernel, WriteOffLosses));
        Assert.Equal(432.00m, AccountBalance(result.Kernel, Bank));
    }

    [Fact]
    public void WO14_a_second_write_off_past_the_cumulative_tolerance_is_refused_with_what_was_already_written_off()
    {
        // [SCENARIO] WO14: pay short, write off, unapply, reverse, repeat: the second 1.00 would make 2.00 on one item.
        var result = AfterRoundOne().Scenario
            .GivenExecuted(Receive(432.00m, postingDate: Nov13, applications: [Apply("SI-1")]))
            .When(WriteOff("SI-1", Nov13))
            .ThenRefused(PaymentErrors.WriteOffOverTolerance, "documentNo");

        var error = Error(result, PaymentErrors.WriteOffOverTolerance);
        Assert.Equal(("1.00", "1.00", "1.00"), (error.Args?["remaining"], error.Args?["tolerance"], error.Args?["writtenOff"]));
        Assert.Equal(1.00m, AccountBalance(result.Kernel, WriteOffLosses));
    }

    [Fact]
    public void WO14_the_payment_time_flag_counts_the_earlier_write_off_too()
    {
        // [SCENARIO] WO14 with writeOffRemainder: the whole payment is refused.
        var result = AfterRoundOne().Scenario
            .When(Receive(432.00m, postingDate: Nov13, applications: [ApplyAndWriteOff("SI-1")]))
            .ThenRefused(PaymentErrors.WriteOffOverTolerance, "applications[0].writeOffRemainder");

        Assert.Equal("1.00", Error(result, PaymentErrors.WriteOffOverTolerance).Args?["writtenOff"]);
        Assert.Equal(1L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Received));
    }

    [Fact]
    public void WO14_unapplying_the_earlier_write_off_gives_its_amount_back_to_the_allowance()
    {
        // [SCENARIO] WO14: only write-offs in force count. Unapplying round 1's write-off opens SI-1 at 434.00 again;
        // 433.00 paid leaves 1.00, which may be written off.
        var (scenario, first) = AfterRoundOne();

        var result = scenario
            .GivenExecuted(Unapply(first.CommandId, Nov13), Receive(433.00m, postingDate: Nov13, applications: [Apply("SI-1")]))
            .When(WriteOff("SI-1", Nov13))
            .ThenLines((Receivables, -1.00m), (WriteOffLosses, 1.00m));

        Assert.Equal(1.00m, AccountBalance(result.Kernel, WriteOffLosses));
    }

    [Fact]
    public void WO14_two_write_offs_on_one_item_may_share_the_tolerance()
    {
        // 0.40 written off, the settlement that paid the rest unapplied, then 0.60 more: 1.00 in total is within 1.00.
        var pay = Receive(433.60m, applications: [Apply("SI-1")]);
        var result = WithParties()
            .GivenExecuted(WriteOffSetup(), V1Invoice(), pay, WriteOff("SI-1", Nov11), Unapply(pay.CommandId, Nov12), Receive(433.00m, postingDate: Nov12, applications: [Apply("SI-1")]))
            .When(WriteOff("SI-1", Nov13))
            .ThenLines((Receivables, -0.60m), (WriteOffLosses, 0.60m));

        Assert.Equal(1.00m, AccountBalance(result.Kernel, WriteOffLosses));
    }

    // --- WO15 a 0.00 base remainder of a weak currency ----------------------------------------------------

    [Fact]
    public void WO15_one_IDR_left_at_0_00_EUR_is_written_off_by_its_own_sign_without_the_other_account()
    {
        // [SCENARIO] WO15: PI-1 100000 IDR = 5.80; 99999 IDR paid as 5.80 EUR takes all 5.80, leaving -1 IDR / 0.00. The
        // remainder is a credit (the company owes 1 IDR), so it goes to the gains account; the losses account is cleared
        // and not needed.
        var command = WriteOff("PI-1", Nov21);

        var result = WithParties()
            .GivenExecuted(
                new CreateCurrency(Id(), Idr, "Indonesian rupiah", 0),
                new SetExchangeRate(Id(), Idr, Nov1, 0.000058m),
                new SetPaymentSetup(Id(), WriteOffTolerance: 1.00m, WriteOffGainsAccount: WriteOffGains, WriteOffLossesAccount: ""),
                PurchaseInvoice("PI-1", 100000m, currency: Idr),
                new RecordMadePayment(Id(), VendorV, Nov20, Bank, 99999m, Idr, null, [Apply("PI-1")], null, 5.80m))
            .When(command)
            .ThenLedgerBalances();

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        var writeOff = Assert.Single(SettlementOf(result.Kernel, command.CommandId).WriteOffs ?? []);
        Assert.Equal(("PI-1", -1m, 0.00m, WriteOffGains), (writeOff.DocumentNo, writeOff.Amount, writeOff.AmountAccounting, writeOff.Account));
        Assert.Equal((0m, 0m), (Item(result, "PI-1").Remaining, Item(result, "PI-1").RemainingAccounting));
        var idrOnPayables = result.Kernel.Journal.SelectMany(e => e.Entry.Lines)
            .Where(l => l.Account == Payables && l.Party == V && l.SourceAmount?.Currency.Code == Idr)
            .Sum(l => l.SourceAmount!.Value.Amount);
        Assert.Equal(0m, idrOnPayables);
        Assert.Equal(0m, Balance(result.Kernel, Payables, V));
        Assert.Equal(0m, AccountBalance(result.Kernel, WriteOffGains));
    }

    // --- WO16 blocked account ----------------------------------------------------------------------------

    [Fact]
    public void WO16_a_write_off_account_blocked_after_the_setup_is_refused_when_posting() =>
        // [SCENARIO] WO16
        WithParties()
            .GivenExecuted(WriteOffSetup(), V1Invoice(), ReceiveFor(433.98m, Apply("SI-1")), new UpdateAccount(Id(), WriteOffLosses, Blocked: true))
            .When(WriteOff("SI-1", Nov12))
            .ThenRefused(FinanceErrors.AccountBlocked);

    // --- WO26 credit memo --------------------------------------------------------------------------------

    [Fact]
    public void WO26_a_credit_memo_applied_with_the_flag_writes_off_what_it_does_not_cover()
    {
        // [SCENARIO] WO26: SC-1 is open -123.50 (SI-1 434.00 was paid 123.50, the memo took the other 310.50); applied to
        // SI-2 124.00 it covers 123.50 and the 0.50 left is written off.
        var apply = new ApplyCreditMemo(Id(), "SC-1", Nov21, [ApplyAndWriteOff("SI-2")]);

        var result = WithParties()
            .GivenExecuted(WriteOffSetup(), V1Invoice(), Invoice124(), ReceiveFor(123.50m, Apply("SI-1")), CreditMemo("SI-1", Nov20))
            .When(apply)
            .ThenLines((Receivables, -0.50m), (WriteOffLosses, 0.50m))
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal((Nov21, "SC-1", C), (entry.PostingDate, entry.DocumentNo, entry.Lines[0].Party));
        Assert.Equal((0m, 0m), (Item(result, "SI-2").Remaining, Item(result, "SI-2").RemainingAccounting));
        Assert.Equal(0m, Item(result, "SC-1").Remaining);
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
    }

    // --- WO27 explain ------------------------------------------------------------------------------------

    [Fact]
    public async Task WO27_a_payment_time_write_off_line_explains_to_the_payments_settlement_without_a_reason()
    {
        // [SCENARIO] WO27
        var kernel = NewKernel(NewCustomer(), WriteOffSetup(), V1Invoice());
        var pay = Receive(433.98m, applications: [ApplyAndWriteOff("SI-1")]);
        _ = Run(kernel, pay);
        var entry = Assert.Single(Entries(kernel, "PR-1"), e => e.Entry.Lines.Any(l => l.Account == WriteOffLosses));
        var index = entry.Entry.Lines.ToList().FindIndex(l => l.Account == WriteOffLosses);

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(entry.Sequence, index)), Ct);

        Assert.NotNull(explanation);
        Assert.Equal(0.02m, explanation.Amount);
        Assert.Equal("payment.record-received", Assert.Single(explanation.Entries).Command.CommandName);
        var line = Assert.Single(Assert.Single(explanation.Entries).Lines);
        Assert.Equal(pay.CommandId.ToString("D"), Assert.Single(line.Facts, f => f.Code == SettlementFacts.Id).Value);
        Assert.Equal("0.02", Assert.Single(line.Facts, f => f.Code == SettlementFacts.WrittenOff).Value);
        Assert.Contains(line.Facts, f => f.Code == SettlementFacts.Item && f.Source == PaymentStreams.OpenItem(Company, "SI-1"));
        Assert.DoesNotContain(line.Facts, f => f.Code == SettlementFacts.Reason);
        Assert.All(line.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label), $"Fact {f.Code} needs a label."));
    }

    // --- FX14 rate-deviation warning ---------------------------------------------------------------------

    [Fact]
    public void FX14_a_bank_amount_more_than_10_percent_from_the_table_rate_commits_with_a_warning()
    {
        // [SCENARIO] FX14: 937.80 for 1116.43 USD is 0.84 against 0.95 in the table (11.6 % off): a warning, not a refusal.
        var result = WithUsdPi1().When(PayUsd(1116.43m, 937.80m, applications: [Apply("PI-1")]));

        Assert.True(result.Executed.Committed && result.Executed.Succeeded, Json(result.Executed.Errors));
        var warning = Assert.Single(result.Executed.Warnings, w => w.Code == BankRateDeviates);
        Assert.Equal("bankAmount", warning.Field);
        Assert.Equal("0.95", warning.Args?["tableRate"]);
        Assert.True(warning.Args?.ContainsKey("rate") == true, "The warning names the implied rate.");
        Assert.Contains(result.Simulated.Warnings, w => w.Code == BankRateDeviates);
        Assert.Equal(-937.80m, AccountBalance(result.Kernel, Bank));
    }

    [Theory]
    [InlineData("960.13")] // 0.86: 9.5 % off
    [InlineData("1003.91")] // FX1: 5.3 % off
    public void FX14_a_bank_amount_within_10_percent_of_the_table_rate_gives_no_warning(string bankAmount)
    {
        var result = WithUsdPi1().When(PayUsd(1116.43m, Dec(bankAmount), applications: [Apply("PI-1")]));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.DoesNotContain(result.Executed.Warnings, w => w.Code == BankRateDeviates);
    }

    [Fact]
    public void FX14_a_bank_amount_needs_no_rate_and_without_one_there_is_nothing_to_compare()
    {
        // IDR exists without any rate: a conversion would be refused, the bank amount is the base amount.
        var result = WithParties()
            .GivenExecuted(new CreateCurrency(Id(), Idr, "Indonesian rupiah", 0))
            .When(new RecordMadePayment(Id(), VendorV, Nov20, Bank, 99999m, Idr, null, null, null, 5.80m));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Empty(result.Executed.Warnings);
        Assert.Equal((99999m, 5.80m), (Item(result, "PM-1").Item.Amount, Item(result, "PM-1").Item.AmountAccounting));
    }

    // --- personal data -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(typeof(WriteOffOpenItem))]
    [InlineData(typeof(SettlementApplied))]
    public void A_write_off_reason_is_unattributed_personal_data(Type type)
    {
        // Free text that may name a person and cannot name its subject (ADR 0024, known limits).
        var parameter = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters().Single(p => p.Name == "Reason");
        var attribute = parameter.GetCustomAttribute<UnattributedPersonalDataAttribute>();

        Assert.True(attribute is not null, $"{type.Name}.Reason must be [UnattributedPersonalData].");
        Assert.False(string.IsNullOrWhiteSpace(attribute!.Reason));
    }
}
