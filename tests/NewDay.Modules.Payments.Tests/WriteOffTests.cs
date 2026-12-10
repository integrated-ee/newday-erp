using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.FxPaymentTestData;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec fx-payments-write-off WO1–WO13: <c>settlement.write-off</c> closes what is still open of one item, within the
/// company's write-off tolerance, to the write-off losses account (a debit remainder: the company was owed it) or gains
/// account (a credit remainder: the company owed it), with a reason. It is a settlement of its own, so
/// <c>settlement.unapply</c> undoes it. In this section SI-1 is the EUR invoice of 434.00 and PI-1 a EUR purchase invoice of
/// 1000.00, unless a test says USD.
/// </summary>
public sealed class WriteOffTests
{
    /// <summary>The parties, the write-off setup, SI-1 434.00 and PR-1 of <paramref name="paid"/> applied to it on 10 Nov.</summary>
    private static Scenario Si1PaidWith(decimal paid) =>
        WithParties().GivenExecuted(WriteOffSetup(), V1Invoice(), ReceiveFor(paid, Apply("SI-1")));

    // --- WO1 setup -----------------------------------------------------------------------------------

    [Fact]
    public void WO1_the_payment_setup_keeps_a_tolerance_and_an_account_per_direction()
    {
        // [SCENARIO] WO1: the three new members are saved; the scheme and exchange accounts the pack set are kept.
        var result = WithParties().When(WriteOffSetup());

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Equal(
            Json(new PaymentSetupState(EstonianReferenceNumber.SchemeCode, Gains, Losses, 1.00m, WriteOffGains, WriteOffLosses)),
            Json(result.Kernel.State<PaymentSetupState>(PaymentStreams.Setup(Company))));
    }

    [Fact]
    public void WO1_null_keeps_the_write_off_members_and_empty_clears_an_account()
    {
        var result = WithParties()
            .GivenExecuted(WriteOffSetup())
            .When(new SetPaymentSetup(Id(), WriteOffGainsAccount: ""));

        var setup = result.Kernel.State<PaymentSetupState>(PaymentStreams.Setup(Company));
        Assert.Equal(((decimal?)1.00m, (string?)null, (string?)WriteOffLosses), (setup?.WriteOffTolerance, setup?.WriteOffGainsAccount, setup?.WriteOffLossesAccount));
    }

    [Theory]
    [InlineData("-1.00")]
    [InlineData("0.001")]
    public void WO1_a_negative_or_too_fine_tolerance_is_refused(string tolerance) =>
        WithParties()
            .When(new SetPaymentSetup(Id(), WriteOffTolerance: Dec(tolerance)))
            .ThenRefused(PaymentErrors.ToleranceInvalid, "writeOffTolerance");

    [Fact]
    public void WO1_an_unknown_gains_account_is_refused() =>
        WithParties()
            .When(new SetPaymentSetup(Id(), WriteOffGainsAccount: "9999"))
            .ThenRefused(FinanceErrors.AccountNotFound, "writeOffGainsAccount");

    [Fact]
    public void WO1_a_control_account_as_losses_account_is_refused() =>
        // A write-off to 1200 would leave the remainder in receivables under another name.
        WithParties()
            .When(new SetPaymentSetup(Id(), WriteOffLossesAccount: Receivables))
            .ThenRefused(PaymentErrors.AccountNotDirect, "writeOffLossesAccount");

    // --- WO2–WO5 posting ---------------------------------------------------------------------------------

    [Fact]
    public void WO2_a_0_02_rest_of_a_sales_invoice_is_written_off_to_the_losses_account_with_its_reason()
    {
        // [SCENARIO] WO2: SI-1 434.00 paid 433.98. The write-off is a settlement with one line and one write-off; it posts
        // 1200 -0.02 for C and 4900 +0.02 on its date, document SI-1, every line with the reason.
        var command = WriteOff("SI-1", Nov12);

        var result = Si1PaidWith(433.98m)
            .When(command)
            .ThenEventsIn(
                PaymentStreams.Settlement(Company, command.CommandId),
                new SettlementApplied(command.CommandId, "SI-1", C, Receivables, Eur, Nov12, [new("SI-1", 0.02m, 0.02m)], 0m, null, [new SettlementWriteOff("SI-1", 0.02m, 0.02m, WriteOffLosses)], Reason))
            .ThenEventsIn(PaymentStreams.OpenItem(Company, "SI-1"), new OpenItemSettled("SI-1", command.CommandId, Nov12, 0.02m, 0.02m, []))
            .ThenLines((Receivables, -0.02m), (WriteOffLosses, 0.02m))
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal((Nov12, "SI-1"), (entry.PostingDate, entry.DocumentNo));
        Assert.Equal(C, entry.Lines[0].Party);
        Assert.Null(entry.Lines[1].Party);
        Assert.All(entry.Lines, l => Assert.Equal(Reason, l.Description));
        Assert.All(entry.Lines, l => Assert.Null(l.SourceAmount));
        Assert.Equal((0m, 0m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void WO3_a_0_01_rest_of_a_purchase_invoice_is_a_credit_remainder_and_goes_to_the_gains_account()
    {
        // [SCENARIO] WO3: PI-1 1000.00 paid 999.99: the company still owes 0.01; writing it off credits 3100.
        var result = WithParties()
            .GivenExecuted(WriteOffSetup(), PurchaseInvoice("PI-1", 1000.00m), Pay(999.99m, applications: [Apply("PI-1")]))
            .When(WriteOff("PI-1", Nov12))
            .ThenLines((Payables, 0.01m), (WriteOffGains, -0.01m))
            .ThenLedgerBalances();

        Assert.Equal(V, Assert.Single(result.Executed.JournalEntries).Lines[0].Party);
        Assert.Equal(0m, Item(result, "PI-1").Remaining);
        Assert.Equal(0m, Balance(result.Kernel, Payables, V));
    }

    [Fact]
    public void WO4_a_customers_over_payment_of_0_50_is_a_gain()
    {
        // [SCENARIO] WO4: PR-1 434.50 for SI-1 434.00 leaves -0.50 on the payment item (the company owes it).
        var result = Si1PaidWith(434.50m)
            .When(WriteOff("PR-1", Nov12))
            .ThenLines((Receivables, 0.50m), (WriteOffGains, -0.50m))
            .ThenLedgerBalances();

        Assert.Equal((0m, 0m), (Item(result, "PR-1").Remaining, Item(result, "PR-1").RemainingAccounting));
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void WO4_an_over_payment_to_a_vendor_of_0_30_is_a_loss()
    {
        // [SCENARIO] WO4: PM-1 1000.30 for PI-1 1000.00 leaves +0.30 on the payment item (the company is owed it).
        var result = WithParties()
            .GivenExecuted(WriteOffSetup(), PurchaseInvoice("PI-1", 1000.00m), Pay(1000.30m, applications: [Apply("PI-1")]))
            .When(WriteOff("PM-1", Nov12))
            .ThenLines((Payables, -0.30m), (WriteOffLosses, 0.30m))
            .ThenLedgerBalances();

        Assert.Equal(0m, Balance(result.Kernel, Payables, V));
    }

    [Fact]
    public void WO5_a_USD_rest_is_written_off_with_its_USD_source_amount_so_the_items_currency_balance_closes()
    {
        // [SCENARIO] WO5: SI-1 124.00 USD (114.08); 123.99 USD received as 117.00 EUR takes 114.07, leaving 0.01 USD / 0.01.
        var result = WithUsdSi1()
            .GivenExecuted(WriteOffSetup(), ReceiveUsd(123.99m, 117.00m, applications: [Apply("SI-1")]))
            .When(WriteOff("SI-1", Nov21))
            .ThenLines((Receivables, -0.01m), (WriteOffLosses, 0.01m))
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(new Money(-0.01m, UsdCurrency), entry.Lines[0].SourceAmount);
        Assert.Null(entry.Lines[1].SourceAmount);
        Assert.Equal((0m, 0m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
        Assert.Equal(0m, UsdBalance(result.Kernel, Receivables, C));
        // The receipt itself realised 117.00 - 114.07 = 2.93 (fx-payments FX2 arithmetic), untouched by the write-off.
        Assert.Equal(-2.93m, AccountBalance(result.Kernel, Gains));
    }

    // --- WO6–WO9 refusals --------------------------------------------------------------------------------

    [Fact]
    public void WO6_a_rest_above_the_tolerance_is_refused_with_the_amounts()
    {
        // [SCENARIO] WO6: 34.00 open is not a rounding; it is refused, naming both amounts.
        var result = Si1PaidWith(400.00m)
            .When(WriteOff("SI-1", Nov12))
            .ThenRefused(PaymentErrors.WriteOffOverTolerance, "documentNo");

        var error = Error(result, PaymentErrors.WriteOffOverTolerance);
        Assert.Equal(("34.00", "1.00"), (error.Args?["remaining"], error.Args?["tolerance"]));
    }

    [Fact]
    public void WO6_a_rest_of_exactly_the_tolerance_is_written_off() =>
        Si1PaidWith(433.00m)
            .When(WriteOff("SI-1", Nov12))
            .ThenLines((Receivables, -1.00m), (WriteOffLosses, 1.00m));

    [Fact]
    public void WO6_a_rest_one_cent_above_the_tolerance_is_refused() =>
        Si1PaidWith(432.99m)
            .When(WriteOff("SI-1", Nov12))
            .ThenRefused(PaymentErrors.WriteOffOverTolerance, "documentNo");

    [Fact]
    public void WO7_without_a_tolerance_nothing_can_be_written_off_and_the_error_names_the_setup()
    {
        // [SCENARIO] WO7
        var result = WithParties()
            .GivenExecuted(V1Invoice(), ReceiveFor(433.98m, Apply("SI-1")))
            .When(WriteOff("SI-1", Nov12))
            .ThenRefused(PaymentErrors.WriteOffOverTolerance, "documentNo");

        var error = Error(result, PaymentErrors.WriteOffOverTolerance);
        Assert.Equal("0.00", error.Args?["tolerance"]);
        Assert.Equal("payment-setup.set", error.Suggestion?.Command);
    }

    [Fact]
    public void WO7_a_tolerance_without_a_losses_account_is_refused_rather_than_posted_elsewhere()
    {
        // [SCENARIO] WO7
        var result = WithParties()
            .GivenExecuted(new SetPaymentSetup(Id(), WriteOffTolerance: 1.00m, WriteOffGainsAccount: WriteOffGains), V1Invoice(), ReceiveFor(433.98m, Apply("SI-1")))
            .When(WriteOff("SI-1", Nov12))
            .ThenRefused(FinanceErrors.SetupMissingAccount);

        Assert.Equal("payment-setup.set", Error(result, FinanceErrors.SetupMissingAccount).Suggestion?.Command);
    }

    [Fact]
    public void WO8_a_closed_item_is_refused() =>
        // [SCENARIO] WO8
        Si1PaidWith(434.00m)
            .When(WriteOff("SI-1", Nov12))
            .ThenRefused(PaymentErrors.ItemClosed, "documentNo");

    [Fact]
    public void WO8_an_unknown_item_is_refused() =>
        Si1PaidWith(433.98m)
            .When(WriteOff("SI-9", Nov12))
            .ThenRefused(PaymentErrors.DocumentNotFound, "documentNo");

    [Fact]
    public void WO8_a_reversed_payment_is_closed() =>
        WithParties()
            .GivenExecuted(WriteOffSetup(), Receive(0.50m), new ReversePayment(Id(), "PR-1", Nov11))
            .When(WriteOff("PR-1", Nov12))
            .ThenRefused(PaymentErrors.ItemClosed, "documentNo");

    [Fact]
    public void WO9_a_write_off_in_a_closed_period_is_refused() =>
        // [SCENARIO] WO9
        Si1PaidWith(433.98m)
            .GivenExecuted(new ClosePeriod(Id(), Nov1))
            .When(WriteOff("SI-1", Nov12))
            .ThenRefused(PeriodErrorCodes.Closed);

    [Fact]
    public void WO9_a_write_off_before_the_item_is_refused() =>
        Si1PaidWith(433.98m)
            .When(WriteOff("SI-1", Nov4))
            .ThenRefused(PaymentErrors.BeforeItem, "postingDate");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void WO9_a_write_off_needs_a_reason(string reason) =>
        Si1PaidWith(433.98m)
            .When(WriteOff("SI-1", Nov12, reason))
            .ThenRefused(PaymentErrors.ReasonRequired, "reason");

    // --- WO10–WO11 compensation and retries ------------------------------------------------------------

    [Fact]
    public void WO10_unapplying_a_write_off_reverses_its_entry_and_opens_the_rest_again()
    {
        // [SCENARIO] WO10: settlement.unapply is the compensating command (design rule 4).
        var writeOff = WriteOff("SI-1", Nov12);

        var result = Si1PaidWith(433.98m)
            .GivenExecuted(writeOff)
            .When(Unapply(writeOff.CommandId, Nov13))
            .ThenEvents(
                new SettlementUnapplied(writeOff.CommandId, Nov13),
                new OpenItemUnsettled("SI-1", writeOff.CommandId, Nov13, 0.02m, 0.02m))
            .ThenLines((Receivables, 0.02m), (WriteOffLosses, -0.02m))
            .ThenLedgerBalances();

        var reversal = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal((Nov13, "SI-1", C), (reversal.PostingDate, reversal.DocumentNo, reversal.Lines[0].Party));
        Assert.Equal((0.02m, 0.02m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
        Assert.Equal(0m, AccountBalance(result.Kernel, WriteOffLosses));
    }

    [Fact]
    public void WO10_a_write_off_is_unapplied_once()
    {
        var writeOff = WriteOff("SI-1", Nov12);

        Si1PaidWith(433.98m)
            .GivenExecuted(writeOff, Unapply(writeOff.CommandId, Nov13))
            .When(Unapply(writeOff.CommandId, Nov13))
            .ThenRefused(PaymentErrors.AlreadyUnapplied, "settlementId");
    }

    [Fact]
    public void WO11_retrying_a_write_off_with_its_id_is_a_duplicate()
    {
        // [SCENARIO] WO11
        var kernel = NewKernel(NewCustomer(), WriteOffSetup(), V1Invoice(), ReceiveFor(433.98m, Apply("SI-1")));
        var writeOff = WriteOff("SI-1", Nov12);
        _ = Run(kernel, writeOff);
        var journal = kernel.Journal.Count;
        Assert.Equal(0.02m, AccountBalance(kernel, WriteOffLosses));

        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(writeOff));

        Assert.True(again.Duplicate);
        Assert.Equal(journal, kernel.Journal.Count);
        Assert.Equal(0.02m, AccountBalance(kernel, WriteOffLosses));
    }

    [Fact]
    public void WO11_the_simulation_shows_the_write_off_lines()
    {
        var result = Si1PaidWith(433.98m).When(WriteOff("SI-1", Nov12));

        Assert.True(result.Simulated.Succeeded, Json(result.Simulated.Errors));
        Assert.Equal(
            new[] { (Receivables, -0.02m), (WriteOffLosses, 0.02m) },
            result.Simulated.JournalEntries.SelectMany(e => e.Lines).Select(l => (l.Account, l.Amount.Amount)).ToArray());
    }

    // --- WO12–WO13 explain and screens -----------------------------------------------------------------

    [Fact]
    public async Task WO12_the_write_off_line_explains_to_its_settlement_the_item_the_amount_and_the_reason()
    {
        // [SCENARIO] WO12
        var kernel = NewKernel(NewCustomer(), WriteOffSetup(), V1Invoice(), ReceiveFor(433.98m, Apply("SI-1")));
        var writeOff = WriteOff("SI-1", Nov12);
        _ = Run(kernel, writeOff);
        var entry = Assert.Single(Entries(kernel, "SI-1"), e => e.Entry.Lines.Any(l => l.Account == WriteOffLosses));
        var index = entry.Entry.Lines.ToList().FindIndex(l => l.Account == WriteOffLosses);

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(entry.Sequence, index)), Ct);

        Assert.NotNull(explanation);
        Assert.Equal("settlement.write-off", Assert.Single(explanation.Entries).Command.CommandName);
        var line = Assert.Single(Assert.Single(explanation.Entries).Lines);
        var id = Assert.Single(line.Facts, f => f.Code == SettlementFacts.Id);
        Assert.Equal((writeOff.CommandId.ToString("D"), (StreamId?)PaymentStreams.Settlement(Company, writeOff.CommandId)), (id.Value, id.Source));
        var item = Assert.Single(line.Facts, f => f.Code == SettlementFacts.Item);
        Assert.Equal(("SI-1: 0.02 EUR, 0.02 EUR", (StreamId?)PaymentStreams.OpenItem(Company, "SI-1")), (item.Value, item.Source));
        Assert.Equal("0.02", Assert.Single(line.Facts, f => f.Code == SettlementFacts.WrittenOff).Value);
        Assert.Equal(Reason, Assert.Single(line.Facts, f => f.Code == SettlementFacts.Reason).Value);
        Assert.All(line.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label), $"Fact {f.Code} needs a label."));
    }

    [Fact]
    public void WO13_the_open_item_record_offers_write_off_prefilled_with_the_item_and_today()
    {
        // [SCENARIO] WO13
        var read = Assert.Single(ModuleCatalog.Build(AllModules()).RecordReads, r => r.Entity == PaymentReadNames.OpenItem);

        var action = Assert.Single(read.Actions, a => a.Command == "settlement.write-off");
        Assert.Equal("$self", action.Prefill["documentNo"]);
        Assert.Equal("$today", action.Prefill["postingDate"]);
    }
}
