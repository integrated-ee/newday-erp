using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec e-invoice-channel-seams decision 30 and ES74 (rule E-ARVE-02 only), #339, through the builder, the send command
/// and the outbound worker, with the company sending e-arve 1.2 through the Estonian operator: a credit note carries the
/// seller's accounts like an invoice; with no account at all <c>e-invoice.send</c> is refused with E-ARVE-02 on
/// <c>invoice.paymentAccounts</c> (simulated alike, nothing written), and an automatic send records that refusal.
/// </summary>
public sealed class EArveAccountSendTests
{
    private const string Nordea = "FI2112345600000785";

    /// <summary>E-invoicing through the Estonian operator in e-arve 1.2.</summary>
    private static SetUpEInvoicing SetUpEArve(bool autoSend = false) => new(Id(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, autoSend);

    /// <summary>
    /// <see cref="Basics"/> without a bank account: no bank account exists and the company details list none, so the
    /// posted documents' seller has no account to pay to. Then <paramref name="more"/>.
    /// </summary>
    private static Command[] WithoutAccount(params Command[] more) =>
    [
        NewCompany(), ApplyPack(), DocumentProfile(),
        new SetCompanyDetails(Id(), CompanyName, CompanyRegNo, CompanyVatNo, new PostalAddress("Narva mnt 5", PostalCode: "10117", City: "Tallinn"), "arved@demo.ee", "+372 600 0000", "demo.ee"),
        NewCustomer(), NewVendorV(), .. more,
    ];

    [Fact]
    public void Decision_30_the_builder_gives_a_credit_memo_the_accounts_an_invoice_of_the_same_seller_gets()
    {
        // [SCENARIO] Decision 30 / ES72 "build": the same seller with two accounts (the second without a BIC); the credit
        // note's accounts are the invoice's, in the same order. N8 had none on a credit note.
        var company = EInvoiceModelTests.V1Document().Company with
        {
            BankAccounts = [new DocumentBankAccount(Iban, "LHV Pank", Bic), new DocumentBankAccount(Nordea, "Nordea", null)],
        };
        var invoice = EInvoiceModelTests.V1Document() with { Company = company };
        var creditMemo = new SalesCreditMemoDocument(
            DocumentContract.Version, "SC-1", Nov6, Nov6, Nov6, "SI-1", Nov5, "EUR", "EUR", 1m, company, invoice.Customer,
            [
                new DocumentLine(1, "Consulting", -3m, 100.00m, -300.00m, EstonianTaxCategories.Standard, 24m, -72.00m),
                new DocumentLine(2, "Travel", -1m, 50.00m, -50.00m, EstonianTaxCategories.Standard, 24m, -12.00m),
            ],
            [new DocumentTaxLine(EstonianTaxCategories.Standard, "Standardmäär", TaxTreatment.Normal, 24m, -350.00m, -84.00m, -84.00m, null)],
            new DocumentTotals(-350.00m, -84.00m, -434.00m, -84.00m, -434.00m),
            []);

        var invoiceAccounts = EInvoiceBuilder.FromInvoice(invoice, EInvoiceModelTests.Context()).PaymentAccounts;
        var credit = EInvoiceBuilder.FromCreditMemo(creditMemo, EInvoiceModelTests.Context());

        Assert.Equal(EInvoiceKind.CreditNote, credit.Kind);
        Assert.NotEmpty(credit.PaymentAccounts);
        Assert.Equal(Json(new EInvoicePaymentAccount(Iban, Bic, null)), Json(credit.PaymentAccounts[0]));
        Assert.Equal(Json(invoiceAccounts), Json(credit.PaymentAccounts));
    }

    [Fact]
    public void Decision_30_SC_1_sent_in_e_arve_carries_the_sellers_account_like_SI_1()
    {
        // [SCENARIO] Decision 30 / ES72 "build" through e-invoice.send in e-arve: SC-1's request has the seller's account
        // (EE382200221020145685, LHVBEE22), the same as SI-1's; with it e-arve accepts the credit note (no E-ARVE-02).
        var invoice = WithCompany().GivenExecuted(SetUpEArve(), Si1()).When(Send());
        var credit = WithCompany().GivenExecuted(SetUpEArve(), Si1(), CreditSi1()).When(Send("SC-1", Sc));

        Assert.True(credit.Executed.Succeeded, Json(credit.Executed.Errors));
        var model = OneEvent<EInvoiceSendRequested>(credit.Executed).Invoice;
        Assert.Equal(EInvoiceKind.CreditNote, model.Kind);
        Assert.Equal(Json(new[] { new EInvoicePaymentAccount(Iban, Bic, null) }), Json(model.PaymentAccounts));
        Assert.Equal(Json(OneEvent<EInvoiceSendRequested>(invoice.Executed).Invoice.PaymentAccounts), Json(model.PaymentAccounts));
    }

    public static TheoryData<string> Documents => ["SI-1", "SC-1"];

    [Theory]
    [MemberData(nameof(Documents))]
    public void ES74_E_ARVE_02_without_any_account_e_invoice_send_is_refused_and_nothing_is_written(string number)
    {
        // [SCENARIO] ES74 / decision 30: the seller has no account, so the e-arve file could carry no PayToAccount; the
        // send of the invoice and of its credit note is refused with exactly E-ARVE-02, e-invoice.business-rule on
        // invoice.paymentAccounts, in simulate and commit alike (the scenario compares them), and nothing is requested.
        var type = number == "SC-1" ? Sc : Si;
        var givens = number == "SC-1" ? WithoutAccount(SetUpEArve(), Si1(), CreditSi1()) : WithoutAccount(SetUpEArve(), Si1());

        var result = Scenario.For(AllModules()).GivenExecutedAs(TestContexts.SignedInNow, givens).When(Send(number, type));

        result.ThenRefused(EInvoiceErrors.BusinessRule, "invoice.paymentAccounts");
        var error = Assert.Single(result.Executed.Errors);
        Assert.Equal((EInvoiceErrors.BusinessRule, "E-ARVE-02", "invoice.paymentAccounts"), (error.Code, error.Rule, error.Field));
        Assert.Equal(Json(result.Executed.Errors), Json(result.Simulated.Errors));
        Assert.DoesNotContain(result.Kernel.Log, e => e.Event is EInvoiceSendRequested);
        Assert.Null(OutboundState(result.Kernel, number, type));
    }

    [Fact]
    public async Task Decision_30_an_automatic_send_without_any_account_records_the_E_ARVE_02_refusal()
    {
        // [SCENARIO] Decision 30 (scope of #339: "recorded when an automatic send is refused"), as N35: auto-send on, the
        // buyer is a receiver, SI-1 posted by a seller without an account. The worker's e-invoice.send is refused, so it
        // records e-invoice.auto-send-refused with the E-ARVE-02 problem; the document shows Refused with no attempt,
        // and the channel is never asked to send.
        var clock = new TestClock(Start);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        Given(kernel, Person, WithoutAccount(SetUpEArve(autoSend: true), Si1()));
        var channel = new OperatorChannel();
        var worker = new EInvoiceOutboundWorker(kernel, kernel, new ContentStore(new MemoryBlobStore()), EInvoiceProviders.Of(AllModules()), [channel], Tenant);

        var outcome = await worker.HandleAsync(LoggedEvent<SalesInvoicePosted>(kernel), Ct);

        Assert.Equal(EInvoiceOutcomeKind.AutoSendRefused, outcome.Kind);
        var refused = Assert.Single(Logged<EInvoiceAutoSendRefused>(kernel));
        Assert.Equal((Si, "SI-1"), (refused.DocumentType, refused.DocumentNo));
        var problem = Assert.Single(refused.Problems);
        Assert.Equal((EInvoiceErrors.BusinessRule, "E-ARVE-02", "invoice.paymentAccounts"), (problem.Code, problem.Rule, problem.Field));
        var state = OutboundState(kernel)!;
        Assert.Equal(OutboundEInvoiceStatus.Refused, state.Status);
        Assert.Empty(state.Attempts);
        Assert.Equal(Json(refused.Problems), Json(state.Refusal));
        Assert.Empty(Logged<EInvoiceSendRequested>(kernel));
        Assert.Equal(0, channel.Sends);
    }

    /// <summary>
    /// The Estonian operator's code with every buyer a receiver and no receiver register of its own, counting sends. A
    /// stand-in for the real connection, so the worker reaches <c>e-invoice.send</c>.
    /// </summary>
    private sealed class OperatorChannel : IEInvoiceChannel
    {
        private int _sends;

        public int Sends => _sends;

        public string Code => EstonianOperator.ChannelCode;

        public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _sends);
            return Task.FromResult(EInvoiceSendResult.Ok("op-1"));
        }

        public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default) =>
            Task.FromResult<EInvoiceDeliveryReport?>(null);

        public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<EInvoiceInboundMessage>>([]);
    }
}
