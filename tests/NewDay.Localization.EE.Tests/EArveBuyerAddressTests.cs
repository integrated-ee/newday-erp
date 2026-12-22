using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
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
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> BA23 and BA26b (#503) in the Estonian e-arve, from the customer's
/// record to the invoice the buyer's own company receives through the local operator (as N76 in
/// <see cref="EstonianEInvoicingTests"/>). When the file has a <c>LegalAddress</c> is e-invoice-channel-seams decision 25
/// (<see cref="EArveAddressTests"/>); this is the buyer's half of its ES70, and the buyer of its ES71a. The seller's address
/// is still one line (that spec's own part), so what is said here about the received invoice is about the buyer only.
/// </summary>
public sealed class EArveBuyerAddressTests
{
    private static readonly CommandContext Seller = TestContexts.Default;

    private static readonly CommandContext Buyer = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")) };

    private static readonly Guid AcmeAtDemo = new("00000000-0000-4000-8000-0000005030e1");

    private static readonly DateOnly Nov5 = new(2026, 11, 5);

    private const string Iban = "EE382200221020145685";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IModule[] Modules() =>
        [new FinanceModule(), new SalesModule(), new PaymentsModule(), new PurchasingModule(), new BankModule(), new DocumentsModule(), new EInvoicingModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    private static Guid Id() => Guid.NewGuid();

    private static CreateCustomer Acme() =>
        new(Id(), AcmeAtDemo, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", VatTreatment: PartyVatTreatment.Domestic);

    private static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }
    }

    /// <summary>Demo OÜ posts SI-1 to <paramref name="acme"/> and sends it; Acme OÜ's company polls. The file as sent, and what was received.</summary>
    private static async Task<(XElement Invoice, EInvoiceReceived Received)> SendAsync(CreateCustomer acme)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 5, 9, 0, 0, TimeSpan.Zero));
        var kernel = new InMemoryKernel(ModuleCatalog.Build(Modules()), clock);
        Given(
            kernel,
            Seller with { SignedInAt = clock.GetUtcNow() },
            new CreateCompany(Id(), Seller.Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode),
            new CreateBankAccount(Id(), "LHV", "LHV Pank", Iban, EstonianAccounts.Bank, null, "LHVBEE22"),
            new SetCompanyDetails(Id(), "Demo OÜ", "12345678", "EE123456780", new PostalAddress("Narva mnt 5", PostalCode: "10117", City: "Tallinn"), BankAccounts: [Iban]),
            acme,
            new SetUpEInvoicing(Id(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, AutoSend: false));
        Given(
            kernel,
            Buyer,
            new CreateCompany(Id(), Buyer.Company.Value, "Acme OÜ", "10000001", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode),
            new SetUpEInvoicing(Id(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, AutoSend: false));
        var op = new LocalOperatorChannel();
        op.RegisterReceiver("10000001");
        var content = new ContentStore(new Blobs());
        var providers = EInvoiceProviders.Of(Modules());
        var render = new DocumentRenderWorker(kernel, kernel, new Renderer(), content, TemplateSelector.SystemTemplatesOf(Modules()), TestContexts.Default.Tenant);

        Given(kernel, Seller, new PostSalesInvoice(Id(), AcmeAtDemo, Nov5, [new SalesLine("Consulting", 3m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)]));
        foreach (var recorded in kernel.Log.ToArray())
        {
            await render.HandleAsync(recorded, Ct);
        }

        Given(kernel, Seller, new SendEInvoice(Id(), EInvoiceDocumentTypes.SalesInvoice, "SI-1"));
        var outbound = new EInvoiceOutboundWorker(kernel, kernel, content, providers, [op], TestContexts.Default.Tenant);
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await outbound.HandleAsync(Assert.Single(kernel.Log, e => e.Event is EInvoiceSendRequested), Ct)).Kind);
        await new EInvoiceInboundWorker(kernel, kernel, content, providers, [op], TestContexts.Default.Tenant, clock).PollAsync(Buyer.Company, Ct);

        var file = Encoding.UTF8.GetString(Assert.Single(op.Accepted).Content.Span);
        return (XDocument.Parse(file).Root!.Element("Invoice")!, Assert.Single(kernel.Log.Select(e => e.Event).OfType<EInvoiceReceived>()));
    }

    private static XElement BuyerParty(XElement invoice) => invoice.Element("InvoiceParties")!.Element("BuyerParty")!;

    [Fact]
    public async Task BA23_the_file_has_the_buyers_address_and_the_buyers_company_receives_it()
    {
        // [SCENARIO] BA23 in the e-arve: City and PostalCode from the snapshot, both street lines in PostalAddress1, in the
        // schema's order; the region has no place in an e-invoice. The receiving company reads the same address back, so
        // BR-10, one of the two reasons N76's invoice needs attention, is gone.
        var (invoice, received) = await SendAsync(Acme() with { Address = "Näite tee 1", Street2 = "Korpus B", PostalCode = "10111", City = "Näidise küla, Näidise vald", Region = "Harju maakond", CountryCode = "EE" });

        var address = Assert.Single(BuyerParty(invoice).Descendants("LegalAddress"));
        Assert.Equal(
            [("PostalAddress1", "Näite tee 1, Korpus B"), ("City", "Näidise küla, Näidise vald"), ("PostalCode", "10111"), ("Country", "EE")],
            address.Elements().Select(e => (e.Name.LocalName, e.Value)));
        Assert.DoesNotContain("Harju maakond", invoice.Value, StringComparison.Ordinal);
        Assert.Equal(new EInvoiceAddress("Näite tee 1, Korpus B", "Näidise küla, Näidise vald", "10111", "EE"), received.Invoice!.Buyer.Address);
        Assert.DoesNotContain(received.Problems, p => p.Rule == "BR-10");
    }

    [Fact]
    public async Task BA26b_a_buyer_without_a_street_has_no_empty_address_line_in_the_file()
    {
        // [SCENARIO] BA26b in the e-arve: the invoice is no longer refused (BR-10) when it is sent. The schema needs a street
        // line with the city, so decision 25 (ES71a) leaves the element out; an empty one would be false.
        var (invoice, _) = await SendAsync(Acme() with { PostalCode = "10111", City = "Tallinn" });

        var buyer = BuyerParty(invoice);
        Assert.Empty(buyer.Descendants("PostalAddress1"));
        Assert.Empty(buyer.Descendants("LegalAddress"));
        Assert.DoesNotContain(buyer.Descendants(), e => !e.HasElements && string.IsNullOrWhiteSpace(e.Value));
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
