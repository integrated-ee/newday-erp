using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec Y10–Y21: payment.record-received and payment.record-made post the bank and control account lines,
/// open the payment as an item and, with applications, settle in the same transaction: in full, in part, with
/// an over-payment left on the party, over several invoices; and their refusals.
/// </summary>
public sealed class RecordPaymentTests
{
    private static PaymentRecorded Pr1(decimal amount, DateOnly? date = null, string? reference = null, params PaymentSuggestion[] suggestions) =>
        new("PR-1", PaymentDirection.Received, C, CustomerName, Bank, Receivables, date ?? Nov10, Eur, 1m, amount, amount, reference, suggestions);

    // --- Y10 -------------------------------------------------------------------------------------

    [Fact]
    public void Y10_an_unapplied_payment_of_434_posts_bank_debit_and_receivables_credit_and_opens_PR_1()
    {
        // [SCENARIO] Y10: PR-1 from series PR; the receivables line names the customer, so C's balance is 0 while
        // SI-1 and PR-1 both stay open until they are applied.
        var result = WithSi1()
            .When(Receive(434.00m))
            .ThenNumbers("PR-1")
            .ThenEvents(Pr1(434.00m), ReceivedItem("PR-1", 434.00m, Nov10))
            .ThenEventsIn(PaymentStreams.Payment(Company, "PR-1"), Pr1(434.00m))
            .ThenLines((Bank, 434.00m), (Receivables, -434.00m))
            .ThenState(PaymentStreams.Payment(Company, "PR-1"), new PaymentState(Pr1(434.00m), null))
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(Nov10, entry.PostingDate);
        Assert.Equal("PR-1", entry.DocumentNo);
        Assert.Null(entry.Lines[0].Party);
        Assert.Equal(C, entry.Lines[1].Party);
        Assert.All(entry.Lines, l => Assert.Equal("PR-1", l.Description)); // ADR 0024 consequence 1: the number only; C is the party
        Assert.All(entry.Lines, l => Assert.Null(l.SourceAmount));
        Assert.Equal(434.00m, Item(result, "SI-1").Remaining);
        Assert.Equal(-434.00m, Item(result, "PR-1").Remaining);
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void Y10_a_cash_payment_posts_to_the_cash_account()
    {
        WithSi1()
            .When(Receive(50.00m, bankAccount: Cash))
            .ThenLines((Cash, 50.00m), (Receivables, -50.00m));
    }

    [Fact]
    public void Y10_payment_numbers_follow_the_series_without_gaps()
    {
        var result = WithSi1()
            .GivenExecuted(Receive(1.00m), Receive(2.00m))
            .When(Receive(3.00m))
            .ThenNumbers("PR-3");

        Assert.Equal(-3.00m, Item(result, "PR-3").Remaining);
    }

    // --- Y11–Y15 ---------------------------------------------------------------------------------

    [Fact]
    public void Y11_a_payment_of_434_applying_SI_1_settles_both_in_the_same_plan_without_an_exchange_entry()
    {
        // [SCENARIO] Y11: the settlement's id is the command's id; lines PR-1 -434.00, SI-1 434.00.
        var command = ReceiveFor(434.00m, Apply("SI-1"));
        var settlement = new SettlementApplied(command.CommandId, "PR-1", C, Receivables, Eur, Nov10, [new("PR-1", -434.00m, -434.00m), new("SI-1", 434.00m, 434.00m)], 0m, null);

        var result = WithSi1()
            .When(command)
            .ThenEvents(
                Pr1(434.00m),
                ReceivedItem("PR-1", 434.00m, Nov10),
                settlement,
                new OpenItemSettled("PR-1", command.CommandId, Nov10, -434.00m, -434.00m, ["SI-1"]),
                new OpenItemSettled("SI-1", command.CommandId, Nov10, 434.00m, 434.00m, ["PR-1"]))
            .ThenLines((Bank, 434.00m), (Receivables, -434.00m))
            .ThenState(PaymentStreams.Settlement(Company, command.CommandId), new SettlementState(settlement, null))
            .ThenLedgerBalances();

        Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(
            Json(new OpenItemState(Si1Opened(), 0m, 0m, [new ItemSettlement(command.CommandId, Nov10, 434.00m, 434.00m, ["PR-1"], null)], null)),
            Json(Item(result, "SI-1")));
        Assert.Equal(
            Json(new OpenItemState(ReceivedItem("PR-1", 434.00m, Nov10), 0m, 0m, [new ItemSettlement(command.CommandId, Nov10, -434.00m, -434.00m, ["SI-1"], null)], null)),
            Json(Item(result, "PR-1")));
        Assert.False(Item(result, "SI-1").IsOpen);
    }

    [Fact]
    public void Y12_a_partial_payment_of_200_leaves_234_open_on_SI_1()
    {
        var result = WithSi1().When(ReceiveFor(200.00m, Apply("SI-1")));

        Assert.Equal((234.00m, 234.00m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
        Assert.Equal(0m, Item(result, "PR-1").Remaining);
        Assert.Equal(234.00m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void Y12_an_explicit_amount_applies_only_that_much()
    {
        var result = WithSi1().When(ReceiveFor(434.00m, Apply("SI-1", 100.00m)));

        Assert.Equal(334.00m, Item(result, "SI-1").Remaining);
        Assert.Equal(-334.00m, Item(result, "PR-1").Remaining);
    }

    [Fact]
    public void Y13_an_over_payment_of_500_closes_SI_1_and_leaves_66_unapplied_on_the_customer()
    {
        // [SCENARIO] Y13: the extra 66.00 stays open on PR-1, a credit on the customer, for a later invoice or a refund.
        var result = WithSi1().When(ReceiveFor(500.00m, Apply("SI-1")));

        Assert.Equal(0m, Item(result, "SI-1").Remaining);
        Assert.Equal((-66.00m, -66.00m), (Item(result, "PR-1").Remaining, Item(result, "PR-1").RemainingAccounting));
        Assert.Equal(-66.00m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void Y14_one_payment_of_558_closes_SI_1_and_SI_2_in_one_settlement()
    {
        var command = ReceiveFor(558.00m, Apply("SI-1"), Apply("SI-2"));

        var result = WithSi1().GivenExecuted(Invoice124()).When(command);

        var settlement = result.Kernel.State<SettlementState>(PaymentStreams.Settlement(Company, command.CommandId));
        Assert.NotNull(settlement);
        Assert.Equal(
            Json(new SettlementLine[] { new("PR-1", -558.00m, -558.00m), new("SI-1", 434.00m, 434.00m), new("SI-2", 124.00m, 124.00m) }),
            Json(settlement.Settlement.Lines));
        Assert.Equal(new[] { "SI-1", "SI-2" }, Assert.Single(Item(result, "PR-1").Settlements).CounterDocuments);
        Assert.Equal(new[] { "PR-1" }, Assert.Single(Item(result, "SI-2").Settlements).CounterDocuments);
        Assert.All(new[] { "PR-1", "SI-1", "SI-2" }, no => Assert.Equal(0m, Item(result, no).Remaining));
    }

    [Fact]
    public void Y15_amounts_left_out_are_applied_in_the_given_order_until_the_payment_is_used_up()
    {
        // [SCENARIO] Y15: 500.00 to SI-1 then SI-2: SI-1 434.00, SI-2 the remaining 66.00, so 58.00 of SI-2 stays open.
        var result = WithSi1().GivenExecuted(Invoice124()).When(ReceiveFor(500.00m, Apply("SI-1"), Apply("SI-2")));

        Assert.Equal(0m, Item(result, "SI-1").Remaining);
        Assert.Equal(58.00m, Item(result, "SI-2").Remaining);
        Assert.Equal(0m, Item(result, "PR-1").Remaining);
    }

    [Fact]
    public void Y15_the_order_given_decides_which_invoice_is_paid_first()
    {
        var result = WithSi1().GivenExecuted(Invoice124()).When(ReceiveFor(500.00m, Apply("SI-2"), Apply("SI-1")));

        Assert.Equal(0m, Item(result, "SI-2").Remaining);
        Assert.Equal(58.00m, Item(result, "SI-1").Remaining);
    }

    // --- Y16 payments made -----------------------------------------------------------------------

    [Fact]
    public void Y16_a_payment_of_1000_to_vendor_V_applying_PI_1_posts_payables_debit_and_bank_credit_and_closes_both()
    {
        // [SCENARIO] Y16: the same settlement rules on the payables side: the purchase invoice is -1000.00, the payment made
        // +1000.00; PM-1 from series PM.
        var command = Pay(1000.00m, applications: Apply("PI-1"));
        var paid = new PaymentRecorded("PM-1", PaymentDirection.Made, V, VendorName, Bank, Payables, Nov10, Eur, 1m, 1000.00m, 1000.00m, null, []);

        var result = WithParties()
            .GivenExecuted(PurchaseInvoice("PI-1", 1000.00m))
            .When(command)
            .ThenNumbers("PM-1")
            .ThenLines((Payables, 1000.00m), (Bank, -1000.00m))
            .ThenEventsIn(PaymentStreams.Payment(Company, "PM-1"), paid)
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(V, entry.Lines[0].Party);
        Assert.Null(entry.Lines[1].Party);
        Assert.All(entry.Lines, l => Assert.Equal("PM-1", l.Description)); // ADR 0024 consequence 1: the number only; V is the party
        var pm1 = Item(result, "PM-1");
        Assert.Equal((1000.00m, OpenItemRole.Payment, Payables), (pm1.Item.Amount, pm1.Item.Role, pm1.Item.Account));
        Assert.Equal(0m, pm1.Remaining);
        Assert.Equal(0m, Item(result, "PI-1").Remaining);
        var settlement = result.Kernel.State<SettlementState>(PaymentStreams.Settlement(Company, command.CommandId));
        Assert.NotNull(settlement);
        Assert.Equal(Json(new SettlementLine[] { new("PM-1", 1000.00m, 1000.00m), new("PI-1", -1000.00m, -1000.00m) }), Json(settlement.Settlement.Lines));
        Assert.Equal(0m, Balance(result.Kernel, Payables, V));
    }

    [Fact]
    public void Y16_a_partial_payment_made_leaves_the_rest_of_the_invoice_open()
    {
        var result = WithParties().GivenExecuted(PurchaseInvoice("PI-1", 1000.00m)).When(Pay(400.00m, applications: Apply("PI-1")));

        Assert.Equal(-600.00m, Item(result, "PI-1").Remaining);
        Assert.Equal(-600.00m, Balance(result.Kernel, Payables, V));
    }

    // --- Y17–Y21 refusals ------------------------------------------------------------------------

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("10.001")]
    public void Y17_an_amount_that_is_not_positive_or_has_more_decimals_than_the_currency_is_refused(string amount) =>
        WithSi1().When(Receive(Dec(amount))).ThenRefused(PaymentErrors.AmountInvalid, "amount");

    [Fact]
    public void Y17_a_payment_made_with_amount_0_is_refused() =>
        WithParties().When(Pay(0m)).ThenRefused(PaymentErrors.AmountInvalid, "amount");

    [Fact]
    public void Y17_an_unknown_currency_is_refused() =>
        // Finance's lookup error, passed on as is on the payment's field.
        WithSi1().When(Receive(10.00m, currency: "XYZ")).ThenRefused(FinanceErrors.CurrencyNotFound, "currency");

    [Fact]
    public void Y17_an_amount_with_more_decimals_than_the_payment_currency_is_refused() =>
        // The precision is the payment currency's, not the base currency's: 1000.50 is fine in EUR, not in yen (0 decimals).
        WithSi1()
            .GivenExecuted(new CreateCurrency(Id(), "JPY", "Japanese yen", 0), new SetExchangeRate(Id(), "JPY", Nov1, 0.0061m))
            .When(Receive(1000.50m, currency: "JPY"))
            .ThenRefused(PaymentErrors.AmountInvalid, "amount");

    [Fact]
    public void Y18_a_control_account_cannot_be_the_bank_account() =>
        // [SCENARIO] Y18: 1200 allows no direct posting; posting a payment "to" it would hide money in receivables.
        WithSi1().When(Receive(10.00m, bankAccount: Receivables)).ThenRefused(PaymentErrors.AccountNotDirect, "bankAccount");

    [Fact]
    public void Y18_an_unknown_bank_account_is_refused() =>
        WithSi1().When(Receive(10.00m, bankAccount: "1999")).ThenRefused(FinanceErrors.AccountNotFound, "bankAccount");

    [Fact]
    public void Y19_an_unknown_customer_is_refused() =>
        WithSi1().When(Receive(10.00m, customerId: Guid.NewGuid())).ThenRefused(Sales.SalesErrors.CustomerNotFound, "customerId");

    [Fact]
    public void Y19_a_vendor_no_module_knows_is_refused() =>
        WithParties().When(Pay(10.00m, vendorId: Guid.NewGuid())).ThenRefused(PaymentErrors.PartyNotFound, "vendorId");

    [Fact]
    public void Y20_a_payment_dated_in_a_closed_period_is_refused() =>
        WithSi1()
            .GivenExecuted(new ClosePeriod(Id(), Nov1))
            .When(Receive(10.00m))
            .ThenRefused(PeriodErrorCodes.Closed);

    [Fact]
    public void Y21_without_series_PR_a_received_payment_is_refused()
    {
        // [SCENARIO] Y21: like invoices without SI, the kernel refuses the draw. A company set up by hand, with
        // the accounts a payment needs but no PR series. Series C is defined by hand so the customer can be created (spec
        // slice-4/parties decision 1, P7: a customer draws its number).
        var result = Scenario.For(AllModules())
            .GivenNumberSeries(Sales.SalesNumberSeries.Customer, "C-", 4)
            .GivenExecuted(
                NewCompany(),
                new CreateAccount(Id(), "1020", "Bank", AccountCategory.Asset),
                new CreateAccount(Id(), "1200", "Receivables", AccountCategory.Asset, false),
                new CreateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic", "1200"),
                new Sales.CreateCustomer(Id(), CustomerC, CustomerName, "DOMESTIC", 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic))
            .When(Receive(10.00m))
            .ThenRefused(KernelErrorCodes.UnknownNumberSeries);

        Assert.Empty(result.Kernel.Journal);
    }

    [Fact]
    public void Y22_a_retried_payment_with_the_same_command_id_records_it_once()
    {
        // [SCENARIO] Y22 / K2 for payments: a bank import or a person clicking twice must not record the money twice.
        var kernel = NewKernel(NewCustomer(), V1Invoice());
        var command = ReceiveFor(434.00m, Apply("SI-1"));

        var first = Run(kernel, command);
        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(again.Duplicate);
        Assert.Equal(Json(first.Numbers), Json(again.Numbers));
        Assert.Single(Entries(kernel, "PR-1"));
        Assert.Equal(1L, kernel.LastSequence(Company, PaymentNumberSeries.Received));
    }
}
