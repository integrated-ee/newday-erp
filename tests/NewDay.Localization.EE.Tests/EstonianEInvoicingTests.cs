using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Platform;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec e-invoicing N72 and N76 with the real Estonian pieces: the purchase tax category suggestions of the pack, and
/// the round trip between two companies through the local operator in e-arve 1.2 (#162's done-when, #84, #85). Spec
/// e-invoice-channel-seams ES80 (#339) with posted documents: the files sent for an invoice and its credit memo meet the
/// official schema.
/// </summary>
public sealed class EstonianEInvoicingTests
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    /// <summary>Demo OÜ, the seller.</summary>
    private static readonly CommandContext Seller = TestContexts.Default;

    /// <summary>Acme OÜ, the buyer, a second company of the same tenant.</summary>
    private static readonly CommandContext Buyer = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")) };

    private static readonly Guid AcmeAtDemo = new("00000000-0000-4000-8000-0000000ee0c1");

    private static readonly Guid DemoAtAcme = new("00000000-0000-4000-8000-0000000ee0f1");

    private static readonly DateOnly Nov5 = new(2026, 11, 5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Demo OÜ's bank account, the account its e-arve pays to (spec e-invoice-channel-seams decision 30, E-ARVE-02).</summary>
    private const string Iban = "EE382200221020145685";

    private static IModule[] Modules() =>
        [new FinanceModule(), new SalesModule(), new PaymentsModule(), new PurchasingModule(), new BankModule(), new DocumentsModule(), new EInvoicingModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    private static Guid Id() => Guid.NewGuid();

    private static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }
    }

    [Fact]
    public void N72_received_lines_get_the_packs_purchase_tax_category_suggestions()
    {
        // [SCENARIO] N72: S 24 → STANDARD, S 13 → ACCOMMODATION, S 9 → REDUCED-9, Z → ZERO, E → EXEMPT, AE → RC-PURCHASE,
        // K → RC-EU-GOODS; S 20 has no Estonian category.
        (string Code, decimal Rate)[] vats = [("S", 24m), ("S", 13m), ("S", 9m), ("Z", 0m), ("E", 0m), ("AE", 0m), ("K", 0m), ("S", 20m)];
        var lines = vats.Select((v, i) => new EInvoiceLine((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "Item", 1m, "C62", 10m, 10m, new EInvoiceVatCategory(v.Code, v.Rate))).ToArray();
        var invoice = EArveFixtures.D1Model() with { Lines = lines };
        var kernel = new InMemoryKernel(Modules());
        Given(kernel, Seller, new CreateCompany(Id(), Seller.Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)), new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode));

        var result = kernel.Execute(Seller, CommandPlan.Of(new ReceiveEInvoice(Id(), Id(), EstonianOperator.ChannelCode, "x-1", new string('c', 64), 100, EArveFormat.FormatCode, invoice, [])));

        Assert.True(result.Succeeded, KernelJson.Canonical(result.Errors));
        var received = Assert.Single(result.Events.Select(e => e.Event).OfType<EInvoiceReceived>());
        Assert.Equal(
            new string?[]
            {
                EstonianTaxCategories.Standard, EstonianTaxCategories.Accommodation, EstonianTaxCategories.Reduced9, EstonianTaxCategories.Zero,
                EstonianTaxCategories.Exempt, EstonianTaxCategories.ReverseChargePurchase, EstonianTaxCategories.ReverseChargeEuGoods, null,
            },
            received.SuggestedTaxCategories);
    }

    [Fact]
    public async Task N76_an_invoice_sent_by_one_company_in_e_arve_is_received_matched_and_booked_by_the_other()
    {
        // [SCENARIO] N76: Demo OÜ posts SI-1 to Acme OÜ and sends it through the local operator; Acme polls, receives
        // e-arve 1.2, matches its vendor Demo OÜ by registry code, and a person at Acme books it as PI-1 with the link.
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 5, 9, 0, 0, TimeSpan.Zero));
        var kernel = new InMemoryKernel(ModuleCatalog.Build(Modules()), clock);
        Given(
            kernel,
            Seller,
            new CreateCompany(Id(), Seller.Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode),
            new SetCompanyDocumentProfile(Id(), DocumentLanguages.Et),
            new CreateCustomer(Id(), AcmeAtDemo, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
            new SetUpEInvoicing(Id(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, AutoSend: false));
        // #282: the seller's VAT number is set by a person signed in just now (step-up, #282 review). Its bank account is
        // the one e-arve pays to: without it e-invoice.send is refused (e-invoice-channel-seams decision 30, E-ARVE-02).
        Given(
            kernel,
            Seller with { SignedInAt = clock.GetUtcNow() },
            new CreateBankAccount(Id(), "LHV", "LHV Pank", Iban, EstonianAccounts.Bank, null, "LHVBEE22"),
            new SetCompanyDetails(Id(), "Demo OÜ", "12345678", "EE123456780", new PostalAddress("Narva mnt 5", PostalCode: "10117", City: "Tallinn"), BankAccounts: [Iban]));
        Given(
            kernel,
            Buyer,
            new CreateCompany(Id(), Buyer.Company.Value, "Acme OÜ", "10000001", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode),
            new CreateVendor(Id(), DemoAtAcme, "Demo OÜ", EstonianPostingGroups.Domestic, 14, "12345678", "EE123456780", "Narva mnt 5, 10117 Tallinn", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
            new SetUpEInvoicing(Id(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, AutoSend: false));
        var op = new LocalOperatorChannel();
        op.RegisterReceiver("10000001");
        op.RegisterReceiver("12345678");
        var content = new ContentStore(new Blobs());
        var providers = EInvoiceProviders.Of(Modules());
        var render = new DocumentRenderWorker(kernel, kernel, new Renderer(), content, TemplateSelector.SystemTemplatesOf(Modules()), Tenant);
        var outbound = new EInvoiceOutboundWorker(kernel, kernel, content, providers, [op], Tenant);
        var inbound = new EInvoiceInboundWorker(kernel, kernel, content, providers, [op], Tenant, clock);

        Given(kernel, Seller, new PostSalesInvoice(Id(), AcmeAtDemo, Nov5, [new SalesLine("Consulting", 3m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard), new SalesLine("Travel", 1m, 50.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)]));
        foreach (var recorded in kernel.Log.ToArray())
        {
            await render.HandleAsync(recorded, Ct);
        }

        Given(kernel, Seller, new SendEInvoice(Id(), EInvoiceDocumentTypes.SalesInvoice, "SI-1"));
        var request = Assert.Single(kernel.Log, e => e.Event is EInvoiceSendRequested);
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await outbound.HandleAsync(request, Ct)).Kind);
        var accepted = Assert.Single(op.Accepted);
        Assert.Equal(EArveFormat.FormatCode, accepted.Format);
        Assert.True(EArveFormat.Instance.Recognizes(accepted.Content.Span));
        Assert.NotNull(accepted.Pdf);

        var outcome = Assert.Single(await inbound.PollAsync(Buyer.Company, Ct));

        // Received with the two address problems below, so it needs attention (until #503).
        Assert.Equal(EInvoiceOutcomeKind.NeedsAttention, outcome.Kind);
        var received = (EInvoiceReceived)Assert.Single(kernel.Log, e => e.Event is EInvoiceReceived).Event;
        Assert.Equal(EArveFormat.FormatCode, received.Format);
        Assert.Equal(("12345678", "SI-1", 434.00m), (received.Invoice!.Seller.RegistrationNumber, received.Invoice.Number, received.Invoice.Totals.Payable));
        Assert.Equal(DemoAtAcme, received.VendorId);

        // Until #503 gives the parties a city, e-arve leaves both one-line addresses out of the file (e-invoice-channel-seams
        // decision 25), so the received invoice breaks exactly BR-08 and BR-10: the seller's and the buyer's postal address.
        Assert.Equal(
            new (string, string?, string?)[] { (EInvoiceErrors.BusinessRule, "BR-08", "invoice.seller.address"), (EInvoiceErrors.BusinessRule, "BR-10", "invoice.buyer.address") },
            received.Problems.Select(p => (p.Code, p.Rule, p.Field)));
        Assert.NotNull(received.PdfSha256);

        var book = new PostPurchaseInvoice(
            Id(),
            DemoAtAcme,
            "SI-1",
            Nov5,
            Nov5,
            [new PurchaseLine("Consulting", 3m, 100.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard), new PurchaseLine("Travel", 1m, 50.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard)],
            DueDate: new DateOnly(2026, 11, 19),
            InboundEInvoiceId: received.InboundId);
        var booked = kernel.Execute(Buyer, CommandPlan.Of(book));

        Assert.True(booked.Succeeded, KernelJson.Canonical(booked.Errors));
        Assert.Equal("PI-1", Assert.Single(booked.Numbers).Value);
        Assert.Equal(434.00m, Assert.Single(booked.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>()).Total);
        Assert.Equal(
            InboundEInvoiceStatus.Converted,
            kernel.State<InboundEInvoiceState>(EInvoicingStreams.Inbound(Buyer.Company, received.InboundId))!.Status);
        Assert.Null(kernel.State<InboundEInvoiceState>(EInvoicingStreams.Inbound(Seller.Company, received.InboundId)));
    }

    [Fact]
    public async Task ES80_the_e_arve_files_sent_for_a_posted_invoice_and_its_credit_memo_are_valid_against_the_official_schema()
    {
        // [SCENARIO] ES80 with posted documents (review of #842): the files the operator accepts for SI-1 and its credit
        // memo, built from what was posted rather than from a model made by hand, have no problem anywhere against the
        // official e-arve 1.2 schema. Skipped without NEWDAY_EARVE_XSD, like the other ES80 tests.
        var schemas = EArveSchema.Official();
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 6, 9, 0, 0, TimeSpan.Zero));
        var kernel = new InMemoryKernel(ModuleCatalog.Build(Modules()), clock);
        Given(
            kernel,
            Seller,
            new CreateCompany(Id(), Seller.Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode),
            new SetCompanyDocumentProfile(Id(), DocumentLanguages.Et),
            new CreateCustomer(Id(), AcmeAtDemo, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
            new SetUpEInvoicing(Id(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, AutoSend: false));
        Given(
            kernel,
            Seller with { SignedInAt = clock.GetUtcNow() },
            new CreateBankAccount(Id(), "LHV", "LHV Pank", Iban, EstonianAccounts.Bank, null, "LHVBEE22"),
            new SetCompanyDetails(Id(), "Demo OÜ", "12345678", "EE123456780", new PostalAddress("Narva mnt 5", PostalCode: "10117", City: "Tallinn"), BankAccounts: [Iban]));
        var op = new LocalOperatorChannel();
        op.RegisterReceiver("10000001");
        var content = new ContentStore(new Blobs());
        var render = new DocumentRenderWorker(kernel, kernel, new Renderer(), content, TemplateSelector.SystemTemplatesOf(Modules()), Tenant);
        var outbound = new EInvoiceOutboundWorker(kernel, kernel, content, EInvoiceProviders.Of(Modules()), [op], Tenant);

        Given(kernel, Seller, new PostSalesInvoice(Id(), AcmeAtDemo, Nov5, [new SalesLine("Consulting", 3m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard), new SalesLine("Travel", 1m, 50.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)]));
        var credited = kernel.Execute(Seller, CommandPlan.Of(new PostSalesCreditMemo(Id(), "SI-1", new DateOnly(2026, 11, 6), Reason: "Travel was not billable")));
        Assert.True(credited.Succeeded, KernelJson.Canonical(credited.Errors));
        var creditMemoNo = Assert.Single(credited.Numbers).Value;
        foreach (var recorded in kernel.Log.ToArray())
        {
            await render.HandleAsync(recorded, Ct);
        }

        Given(kernel, Seller, new SendEInvoice(Id(), EInvoiceDocumentTypes.SalesInvoice, "SI-1"), new SendEInvoice(Id(), EInvoiceDocumentTypes.SalesCreditMemo, creditMemoNo));
        foreach (var request in kernel.Log.Where(e => e.Event is EInvoiceSendRequested).ToArray())
        {
            Assert.Equal(EInvoiceOutcomeKind.Sent, (await outbound.HandleAsync(request, Ct)).Kind);
        }

        Assert.Equal(
            new[] { ("SI-1", EInvoiceKind.Invoice), (creditMemoNo, EInvoiceKind.CreditNote) },
            op.Accepted.Select(m => (m.DocumentNo, m.Kind)));
        foreach (var accepted in op.Accepted)
        {
            Assert.Equal(EArveFormat.FormatCode, accepted.Format);
            var file = accepted.Content.ToArray();
            var problems = EArveSchema.Problems(schemas, file);
            Assert.True(problems.Count == 0, $"{accepted.DocumentNo}:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}{Environment.NewLine}{Encoding.UTF8.GetString(file)}");
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Renderer : IPdfRenderer
    {
        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RenderedPdf(Encoding.ASCII.GetBytes("%PDF-1.7 " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html.Html)))), "fake"));
    }

    private sealed class Blobs : IBlobStore
    {
        private readonly ConcurrentDictionary<BlobKey, byte[]> _blobs = new();

        public async Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            _blobs[key] = buffer.ToArray();
        }

        public Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream?>(_blobs.TryGetValue(key, out var bytes) ? new MemoryStream(bytes, writable: false) : null);

        public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => Task.FromResult(_blobs.ContainsKey(key));

        public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default)
        {
            _blobs.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }
}
