using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec Y60–Y67: the payment setup a country pack gives, the payment reference every sales invoice gets from the
/// company's scheme (EE-731 after the Estonian pack, RF otherwise), and the suggestion a received payment with a
/// reference makes (never an application).
/// </summary>
public sealed class PaymentReferenceTests
{
    private static string? ReferenceOf(ScenarioResult result, string no) => Item(result, no).Item.PaymentReference;

    // --- Y60 payment setup from the pack -----------------------------------------------------------

    [Fact]
    public void Y60_applying_the_Estonian_pack_gives_the_company_EE_731_and_the_exchange_accounts_3510_and_4510()
    {
        // [SCENARIO] Y60: the payments module saves the pack's payment defaults (slot payments.pack-setup) in the
        // same plan as the pack, as a versioned record a person can see and change.
        var result = Scenario.For(AllModules()).GivenExecuted(NewCompany()).When(ApplyPack());

        Assert.Equal(
            Json(new PaymentSetupState(EstonianReferenceNumber.SchemeCode, Gains, Losses)),
            Json(result.Kernel.State<PaymentSetupState>(PaymentStreams.Setup(Company))));
        Assert.Contains(result.Executed.Steps, s => s.Command is SetPaymentSetup);
    }

    [Fact]
    public void Y60_the_Estonian_pack_defines_the_payment_number_series_PR_and_PM()
    {
        var result = Scenario.For(AllModules()).GivenExecuted(NewCompany()).When(ApplyPack());

        Assert.Equal("PR-", result.Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, PaymentNumberSeries.Received))?.Prefix);
        Assert.Equal("PM-", result.Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, PaymentNumberSeries.Made))?.Prefix);
    }

    [Fact]
    public void Y60_a_pack_applied_to_a_company_that_has_a_payment_setup_keeps_it()
    {
        // [SCENARIO] Y60: the company chose RF before the Estonian pack was applied; the pack must not overrule it.
        var result = Scenario.For(AllModules())
            .GivenExecuted(NewCompany(), ApplyPack(pack: TestPackModule.PackCode), new SetPaymentSetup(Id(), PaymentReferences.Rf, Gains, Losses))
            .When(ApplyPack());

        Assert.DoesNotContain(result.Executed.Steps, s => s.Command is SetPaymentSetup);
        Assert.Equal(PaymentReferences.Rf, result.Kernel.State<PaymentSetupState>(PaymentStreams.Setup(Company))?.ReferenceScheme);
    }

    // --- Y61–Y63 references on invoices -----------------------------------------------------------

    [Fact]
    public void Y61_under_EE_731_SI_1_SI_2_and_SI_10_get_13_26_and_107()
    {
        // [SCENARIO] Y61: the number's digits plus the 7-3-1 check digit from the right.
        var invoices = Enumerable.Range(0, 9).Select(_ => (Command)Invoice124()).ToArray();

        var result = WithParties().GivenExecuted(invoices).When(Invoice124());

        Assert.Equal("13", ReferenceOf(result, "SI-1"));
        Assert.Equal("26", ReferenceOf(result, "SI-2"));
        Assert.Equal("107", ReferenceOf(result, "SI-10"));
    }

    [Fact]
    public void Y62_after_switching_to_RF_SI_1_and_SI_2_get_RF82SI1_and_RF55SI2()
    {
        // [SCENARIO] Y62: ISO 11649 from the invoice number's letters and digits; references already issued stay.
        var result = WithParties()
            .GivenExecuted(V1Invoice(), new SetPaymentSetup(Id(), ReferenceScheme: PaymentReferences.Rf))
            .When(Invoice124());

        Assert.Equal("13", ReferenceOf(result, "SI-1"));
        Assert.Equal("RF55SI2", ReferenceOf(result, "SI-2"));
        Assert.Equal(PaymentReferences.Rf, result.Kernel.State<PaymentSetupState>(PaymentStreams.Setup(Company))?.ReferenceScheme);
    }

    [Fact]
    public void Y62_under_RF_SI_1_gets_RF82SI1()
    {
        var result = WithParties()
            .GivenExecuted(new SetPaymentSetup(Id(), ReferenceScheme: PaymentReferences.Rf))
            .When(V1Invoice());

        Assert.Equal("RF82SI1", ReferenceOf(result, "SI-1"));
    }

    [Fact]
    public void Y63_a_company_without_payment_setup_uses_RF()
    {
        // [SCENARIO] Y63: a pack without payment defaults leaves no setup; the core's default scheme is RF.
        var result = Scenario.For(AllModules())
            .GivenExecuted(NewCompany(), ApplyPack(pack: TestPackModule.PackCode), NewCustomer())
            .When(V1Invoice());

        Assert.Null(result.Kernel.State<PaymentSetupState>(PaymentStreams.Setup(Company)));
        Assert.Equal("RF82SI1", ReferenceOf(result, "SI-1"));
    }

    [Fact]
    public void Credit_memos_and_payments_get_no_reference_of_their_own()
    {
        var result = WithSi1().GivenExecuted(Receive(10.00m)).When(CreditMemo("SI-1", Nov20));

        Assert.Null(ReferenceOf(result, "SC-1"));
        Assert.Null(ReferenceOf(result, "PR-1"));
    }

    // --- Y64 setup refusals ------------------------------------------------------------------------

    [Fact]
    public void Y64_an_unknown_scheme_is_refused() =>
        WithParties().When(new SetPaymentSetup(Id(), ReferenceScheme: "XX")).ThenRefused(PaymentErrors.UnknownScheme, "referenceScheme");

    [Fact]
    public void Y64_an_unknown_gains_account_is_refused() =>
        WithParties().When(new SetPaymentSetup(Id(), RealizedGainsAccount: "9999")).ThenRefused(FinanceErrors.AccountNotFound, "realizedGainsAccount");

    [Fact]
    public void Y64_an_unknown_losses_account_is_refused() =>
        WithParties().When(new SetPaymentSetup(Id(), RealizedLossesAccount: "9998")).ThenRefused(FinanceErrors.AccountNotFound, "realizedLossesAccount");

    [Fact]
    public void Y64_a_setup_that_changes_nothing_saves_nothing()
    {
        var result = WithParties().When(new SetPaymentSetup(Id(), EstonianReferenceNumber.SchemeCode, Gains, Losses));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Empty(result.Executed.Records);
        Assert.Equal(EstonianReferenceNumber.SchemeCode, result.Kernel.State<PaymentSetupState>(PaymentStreams.Setup(Company))?.ReferenceScheme);
    }

    // --- Y65–Y67 suggestions -----------------------------------------------------------------------

    [Fact]
    public void Y65_a_payment_quoting_13_proposes_SI_1_and_applies_nothing()
    {
        // [SCENARIO] Y65: the suggestion is in the recorded event (so the simulation shows it to the form), not a settlement.
        var result = WithSi1().When(Receive(434.00m, reference: "13"));

        var recorded = Assert.Single(PaymentEvents(result.Executed).OfType<PaymentRecorded>());
        Assert.Equal("13", recorded.Reference);
        Assert.Equal(Json(new[] { new PaymentSuggestion("SI-1", 434.00m) }), Json(recorded.Suggestions));
        Assert.Equal(Json(recorded.Suggestions), Json(Assert.Single(PaymentEvents(result.Simulated).OfType<PaymentRecorded>()).Suggestions));
        Assert.DoesNotContain(PaymentEvents(result.Executed), e => e is SettlementApplied or OpenItemSettled);
        Assert.Equal(434.00m, Item(result, "SI-1").Remaining);
    }

    [Fact]
    public void Y65_the_suggestion_shows_what_is_still_open()
    {
        var result = WithSi1().GivenExecuted(ReceiveFor(200.00m, Apply("SI-1"))).When(Receive(234.00m, reference: "13"));

        Assert.Equal(Json(new[] { new PaymentSuggestion("SI-1", 234.00m) }), Json(Assert.Single(PaymentEvents(result.Executed).OfType<PaymentRecorded>()).Suggestions));
    }

    [Fact]
    public void Y65_an_item_the_command_applies_is_not_suggested_again()
    {
        var result = WithSi1().When(Receive(434.00m, reference: "13", applications: [Apply("SI-1")]));

        Assert.Empty(Assert.Single(PaymentEvents(result.Executed).OfType<PaymentRecorded>()).Suggestions);
    }

    [Theory]
    [InlineData(" 1 3 ", "1 3")]
    [InlineData("13 ", "13")]
    public void Y66_spaces_in_the_quoted_reference_do_not_prevent_the_suggestion(string quoted, string kept)
    {
        var result = WithSi1().When(Receive(434.00m, reference: quoted));

        var recorded = Assert.Single(PaymentEvents(result.Executed).OfType<PaymentRecorded>());
        Assert.Equal(kept, recorded.Reference);
        Assert.Equal("SI-1", Assert.Single(recorded.Suggestions).DocumentNo);
    }

    [Fact]
    public void Y66_an_RF_reference_is_matched_in_any_case_and_with_spaces()
    {
        var result = WithParties()
            .GivenExecuted(new SetPaymentSetup(Id(), ReferenceScheme: PaymentReferences.Rf), V1Invoice())
            .When(Receive(434.00m, reference: "rf82 si1"));

        Assert.Equal("SI-1", Assert.Single(Assert.Single(PaymentEvents(result.Executed).OfType<PaymentRecorded>()).Suggestions).DocumentNo);
    }

    [Fact]
    public void Y67_a_closed_invoice_is_not_suggested()
    {
        var result = WithSi1().GivenExecuted(ReceiveFor(434.00m, Apply("SI-1"))).When(Receive(434.00m, reference: "13"));

        Assert.Empty(Assert.Single(PaymentEvents(result.Executed).OfType<PaymentRecorded>()).Suggestions);
    }

    [Fact]
    public void Y67_another_customers_invoice_is_not_suggested()
    {
        var result = WithSi1().When(Receive(434.00m, reference: "13", customerId: CustomerD));

        Assert.Empty(Assert.Single(PaymentEvents(result.Executed).OfType<PaymentRecorded>()).Suggestions);
    }

    [Theory]
    [InlineData("14")]
    [InlineData("SI-1")]
    [InlineData("13/2026")]
    [InlineData("")]
    public void Y67_a_reference_no_open_item_carries_suggests_nothing(string quoted)
    {
        var result = WithSi1().When(Receive(434.00m, reference: quoted));

        Assert.Empty(Assert.Single(PaymentEvents(result.Executed).OfType<PaymentRecorded>()).Suggestions);
    }

    [Fact]
    public void A_payment_made_quoting_the_reference_of_a_payable_item_suggests_it()
    {
        // The same matching on the payables side, for any item opened with a reference through OpenItems.Open (purchase
        // invoices have none in this slice: open question 17). Only the vendor's own items are proposed.
        var result = WithParties()
            .GivenExecuted(OtherModuleVendorCreated(), OtherModuleBill("B-1", 1000.00m, reference: "1234561"))
            .When(new RecordMadePayment(Id(), OtherModuleVendor, Nov10, Bank, 1000.00m, Reference: "1234561"));

        Assert.Equal(Json(new[] { new PaymentSuggestion("B-1", 1000.00m) }), Json(Assert.Single(PaymentEvents(result.Executed).OfType<PaymentRecorded>()).Suggestions));
    }

    [Fact]
    public void A_payment_made_to_another_vendor_quoting_the_same_reference_suggests_nothing()
    {
        var result = WithParties()
            .GivenExecuted(OtherModuleVendorCreated(), OtherModuleBill("B-1", 1000.00m, reference: "1234561"))
            .When(new RecordMadePayment(Id(), VendorV, Nov10, Bank, 1000.00m, Reference: "1234561"));

        Assert.Empty(Assert.Single(PaymentEvents(result.Executed).OfType<PaymentRecorded>()).Suggestions);
    }

    [Fact]
    public void FindByReference_lists_the_items_issued_with_a_reference()
    {
        // OpenItems.FindByReference is what bank matching (#68) builds on.
        var kernel = NewKernel(NewCustomer(), V1Invoice());
        var reads = new ProbeReads(kernel);

        Assert.Equal(new[] { "SI-1" }, OpenItems.FindByReference(Company, " 13", reads));
        Assert.Empty(OpenItems.FindByReference(Company, "26", reads));
        Assert.Empty(OpenItems.FindByReference(Company, "1/3", reads));
        Assert.Equal(434.00m, OpenItems.Find(Company, "SI-1", reads)?.Remaining);
        Assert.Null(OpenItems.Find(Company, "SI-9", reads));
    }
}

/// <summary>A read context over an in-memory kernel's committed state, for calling the pure payments helpers directly.</summary>
internal sealed class ProbeReads(InMemoryKernel kernel) : IReadContext
{
    public CommandContext Context => TestContexts.Default;

    public TState? Get<TState>(StreamId stream)
        where TState : class => kernel.State<TState>(stream);

    public TState? GetVersion<TState>(StreamId record, long version)
        where TState : class => throw new NotSupportedException();

    public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
        where TState : class => select(kernel.State<TState>(stream));

    public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) => throw new NotSupportedException();
}
