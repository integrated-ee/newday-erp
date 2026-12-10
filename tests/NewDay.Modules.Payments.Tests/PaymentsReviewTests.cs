using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Review of PR #224 (ADR 0011): the reference index keeps companies apart, payments installs without purchasing,
/// the distribution's module order the pack's payment setup relies on, the exchange accounts must allow direct posting
/// and not be blocked, and a credit memo's own application with a rounding difference needs the exchange accounts.
/// </summary>
public sealed class PaymentsReviewTests
{
    private static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    private static readonly CommandContext InB = TestContexts.Default with { Company = CompanyB };

    [Fact]
    public void A_reference_issued_in_another_company_is_never_suggested_and_each_company_has_its_own_index_row()
    {
        // ADR 0011 item 1: the index row is keyed by the item's company. Company B's SI-1 gets reference 13, as company
        // A's would; a payment in A quoting 13 must not propose B's invoice, which A cannot even settle.
        var kernel = NewKernel(NewCustomer());
        Given(
            kernel,
            InB,
            new CreateCompany(Id(), CompanyB.Value, "Teine OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)),
            ApplyPack(),
            NewCustomer(),
            V1Invoice());

        var paid = Run(kernel, Receive(434.00m, reference: "13"));

        Assert.Empty(Assert.Single(PaymentEvents(paid).OfType<PaymentRecorded>()).Suggestions);
        Assert.Null(kernel.State<PaymentReferenceIndex>(PaymentStreams.Reference(Company, "13")));
        Assert.Equal(["SI-1"], kernel.State<PaymentReferenceIndex>(PaymentStreams.Reference(CompanyB, "13"))?.DocumentNos ?? []);

        Run(kernel, V1Invoice());
        Assert.Equal(["SI-1"], kernel.State<PaymentReferenceIndex>(PaymentStreams.Reference(Company, "13"))?.DocumentNos ?? []);
        Assert.Equal(["SI-1"], kernel.State<PaymentReferenceIndex>(PaymentStreams.Reference(CompanyB, "13"))?.DocumentNos ?? []);
    }

    [Fact]
    public void Payments_installs_and_works_without_purchasing()
    {
        // ADR 0011 items 2 and 10: payments' wiring to purchasing is a module of its own (payments.purchasing), so a
        // distribution without purchasing ships payments alone: customers are paid as usual and a vendor no module
        // knows is refused.
        IModule[] modules = [new FinanceModule(), new SalesModule(), new PaymentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];
        Assert.DoesNotContain(PurchasePaymentsModule.ModuleName, ModuleCatalog.Build(modules).Modules);

        var scenario = Scenario.For(modules).GivenExecuted(NewCompany(), ApplyPack(), NewCustomer(), V1Invoice());
        var received = scenario.When(ReceiveFor(434.00m, Apply("SI-1")));
        Assert.Equal(0m, Item(received, "SI-1").Remaining);
        scenario.When(Pay(10.00m)).ThenRefused(PaymentErrors.PartyNotFound, "vendorId");
    }

    [Fact]
    public void An_extension_of_a_record_whose_module_is_not_installed_is_skipped_with_a_notice()
    {
        // ADR 0011 item 2: the catalog does not fail on a record it does not have; the host logs the notice.
        IModule[] modules = [new FinanceModule(), new SalesModule(), new PaymentsModule(), new PurchasePaymentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

        Assert.Contains(ModuleCatalog.Build(modules).Notices, n => n.Contains("'vendor'", StringComparison.Ordinal));
    }

    [Fact]
    public void The_distribution_registers_finance_sales_and_purchasing_before_payments()
    {
        // ADR 0011 item 7: payments' pack setup step runs after finance's pack steps (the accounts it names exist by
        // then), and its contributors and party answers run after the modules whose commands they add to.
        var modules = Server.Distribution.Modules().Select(m => m.Name).ToList();
        var payments = modules.IndexOf(PaymentsModule.ModuleName);

        Assert.True(payments > modules.IndexOf(FinanceModule.ModuleName));
        Assert.True(payments > modules.IndexOf(SalesModule.ModuleName));
        Assert.True(modules.IndexOf(PurchasePaymentsModule.ModuleName) > modules.IndexOf(Purchasing.PurchasingModule.ModuleName));
        Assert.True(modules.IndexOf(PurchasePaymentsModule.ModuleName) > payments);
    }

    [Fact]
    public void The_exchange_accounts_must_allow_direct_posting()
    {
        // ADR 0011 item 8a: a control account would hide the difference in receivables or payables.
        WithParties()
            .When(new SetPaymentSetup(Id(), RealizedGainsAccount: Receivables))
            .ThenRefused(PaymentErrors.AccountNotDirect, "realizedGainsAccount");
    }

    [Fact]
    public void A_blocked_exchange_account_is_refused_in_the_setup()
    {
        WithParties()
            .GivenExecuted(new UpdateAccount(Id(), Losses, Blocked: true))
            .When(new SetPaymentSetup(Id(), RealizedLossesAccount: Losses))
            .ThenRefused(FinanceErrors.AccountBlocked, "realizedLossesAccount");
    }

    [Fact]
    public void A_settlement_does_not_post_to_an_exchange_account_blocked_since_the_setup()
    {
        WithUsd(UsdRate(Nov20, 0.95m))
            .GivenExecuted(Invoice124(currency: Usd), new UpdateAccount(Id(), Gains, Blocked: true))
            .When(Receive(124.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]))
            .ThenRefused(FinanceErrors.AccountBlocked);
    }

    [Fact]
    public void A_credit_memos_own_application_with_a_rounding_difference_needs_the_exchange_accounts()
    {
        // ADR 0011 item 8a, consistent with Y55: SI-1 is 124.00 USD booked 114.70 EUR at 0.925; 1.00 USD paid at 1.00
        // leaves 123.00 / 113.77. Crediting SI-1 applies 123.00 of SC-1 (-124.00 / -114.70): its part rounds to -113.78
        // against SI-1's 113.77, a gain of 0.01. Without a gains account the credit memo is refused, never dropped.
        var scenario = WithUsd(UsdRate(Nov5, 0.925m), UsdRate(Nov20, 1m))
            .GivenExecuted(Invoice124(currency: Usd), Receive(1.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]));

        var result = scenario
            .GivenExecuted(new SetPaymentSetup(Id(), RealizedGainsAccount: "", RealizedLossesAccount: ""))
            .When(CreditMemo("SI-1", Nov21))
            .ThenRefused(FinanceErrors.SetupMissingAccount);
        Assert.Equal("payment-setup.set", Error(result, FinanceErrors.SetupMissingAccount).Suggestion?.Command);
    }

    [Fact]
    public void With_the_exchange_accounts_the_credit_memo_posts_its_rounding_difference()
    {
        var result = WithUsd(UsdRate(Nov5, 0.925m), UsdRate(Nov20, 1m))
            .GivenExecuted(Invoice124(currency: Usd), Receive(1.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]))
            .When(CreditMemo("SI-1", Nov21))
            .ThenLedgerBalances();

        Assert.Equal(-0.01m, result.Executed.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Account == Gains).Sum(l => l.Amount.Amount));
        Assert.Equal((0m, 0m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
        Assert.Equal((-1.00m, -0.92m), (Item(result, "SC-1").Remaining, Item(result, "SC-1").RemainingAccounting));
    }
}
