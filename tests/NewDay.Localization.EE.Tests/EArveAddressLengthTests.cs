using System.Text;
using System.Xml.Linq;
using CsCheck;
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
using static NewDay.Localization.EE.Tests.EArveFixtures;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec e-invoice-channel-seams, decision 32 and ES76b (#900): in the e-arve file an address's street and city are cut to 100
/// characters and its post code to 10, because the schema allows no more, and a cut never leaves half a character. The model
/// and the printed invoice keep the full text.
/// </summary>
public sealed class EArveAddressLengthTests
{
    /// <summary>One character for a reader, two UTF-16 units in a string.</summary>
    private const string Wide = "\U0001F3E0";

    private static readonly EInvoiceSerializeContext Context = new("F1", new DateOnly(2026, 11, 5));

    /// <summary>Text of <paramref name="length"/> characters, each place its own, so a cut in the wrong place shows.</summary>
    private static string Text(int length) => string.Concat(Enumerable.Range(0, length).Select(i => (char)('a' + (i % 26))));

    private static (string? Line, string? City, string? Code) Written(EInvoiceAddress address, string party)
    {
        var model = Si1Model();
        model = party == "BuyerParty" ? model with { Buyer = model.Buyer with { Address = address } } : model with { Seller = model.Seller with { Address = address } };
        var bytes = EArveFormat.Instance.Serialize(model, Context);
        var legal = Assert.Single(XDocument.Parse(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes)).Root!.Element("Invoice")!.Element("InvoiceParties")!.Element(party)!.Descendants("LegalAddress"));
        return (legal.Element("PostalAddress1")?.Value, legal.Element("City")?.Value, legal.Element("PostalCode")?.Value);
    }

    [Theory]
    [InlineData("BuyerParty")]
    [InlineData("SellerParty")]
    public void ES76b_street_and_city_are_cut_to_100_characters_and_the_post_code_to_10(string party)
    {
        // [SCENARIO] ES76b: one character too many in each; then exactly what fits, which stays as it is.
        Assert.Equal(
            (Text(100), Text(100), Text(10)),
            Written(new EInvoiceAddress(Text(101), Text(140), Text(11), "EE"), party));
        Assert.Equal(
            (Text(100), Text(100), Text(10)),
            Written(new EInvoiceAddress(Text(100), Text(100), Text(10), "EE"), party));
    }

    [Fact]
    public void ES76b_a_cut_leaves_out_a_character_it_would_split()
    {
        // [SCENARIO] ES76b: the character that begins at the last place has two halves; the file has neither. One that ends there stays.
        Assert.Equal(
            (Text(99), Text(99), Text(9)),
            Written(new EInvoiceAddress(Text(99) + Wide + "x", Text(99) + Wide, Text(9) + Wide, "EE"), "BuyerParty"));
        Assert.Equal(
            (Text(98) + Wide, Text(98) + Wide, Text(8) + Wide),
            Written(new EInvoiceAddress(Text(98) + Wide + "x", Text(98) + Wide + "x", Text(8) + Wide + "x", "EE"), "BuyerParty"));
    }

    private static Gen<string> AnyText(int longest) =>
        Gen.OneOf("a", "Õ", "7", "<", "&", Wide).Array[1, longest].Select(string.Concat);

    [Fact]
    public void ES76b_whatever_the_address_the_file_has_as_much_of_it_as_fits()
    {
        // [INVARIANT] ES76b: a beginning of the text, within the limit, short of it by at most the character that would be split.
        Gen.Select(AnyText(130), AnyText(130), AnyText(16)).Sample(
            (line, city, code) =>
            {
                var written = Written(new EInvoiceAddress(line, city, code, "EE"), "BuyerParty");
                AssertCut(line, written.Line, 100);
                AssertCut(city, written.City, 100);
                AssertCut(code, written.Code, 10);
            },
            iter: 300);

        static void AssertCut(string full, string? written, int most)
        {
            Assert.NotNull(written);
            Assert.StartsWith(written, full, StringComparison.Ordinal);
            Assert.True(written.Length <= most, $"{written.Length} characters, at most {most}.");
            Assert.False(char.IsHighSurrogate(written[^1]), "The text ends in half a character.");
            Assert.True(written.Length == full.Length || written.Length >= most - 1, $"Cut to {written.Length} of {full.Length} characters.");
        }
    }

    [Fact]
    public async Task ES76b_the_printed_invoice_and_the_e_invoices_model_keep_the_full_address()
    {
        // [SCENARIO] ES76b: only the file is cut. The buyer's street, city and post code are each longer than the file takes.
        var street = "Pikk tänav " + Text(105);
        var city = "Kaugküla " + Text(100);
        const string Code = "EE-10111-0042";
        var kernel = new InMemoryKernel(
            ModuleCatalog.Build(
            [
                new FinanceModule(), new SalesModule(), new PaymentsModule(), new PurchasingModule(), new BankModule(), new DocumentsModule(),
                new EInvoicingModule(), new EuLocalizationModule(), new EstonianLocalizationModule(),
            ]),
            new FixedClock());
        var customer = Guid.NewGuid();
        Command[] given =
        [
            new CreateCompany(Guid.NewGuid(), TestContexts.Default.Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new CreateBankAccount(Guid.NewGuid(), "LHV", "LHV Pank", "EE382200221020145685", EstonianAccounts.Bank, null, "LHVBEE22"),
            new SetCompanyDetails(Guid.NewGuid(), "Demo OÜ", "12345678", "EE123456780", new PostalAddress("Narva mnt 5", PostalCode: "10117", City: "Tallinn"), BankAccounts: ["EE382200221020145685"]),
            new CreateCustomer(Guid.NewGuid(), customer, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", Address: street, VatTreatment: PartyVatTreatment.Domestic, PostalCode: Code, City: city, CountryCode: "EE"),
            new SetUpEInvoicing(Guid.NewGuid(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, AutoSend: false),
            new PostSalesInvoice(Guid.NewGuid(), customer, new DateOnly(2026, 11, 5), [new SalesLine("Consulting", 3m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)]),
            new SendEInvoice(Guid.NewGuid(), EInvoiceDocumentTypes.SalesInvoice, "SI-1"),
        ];
        foreach (var command in given)
        {
            var result = kernel.Execute(TestContexts.Default with { SignedInAt = new FixedClock().GetUtcNow() }, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }

        var renderer = new Printer();
        var render = new DocumentRenderWorker(kernel, kernel, renderer, new ContentStore(new NoBlobs()), TemplateSelector.SystemTemplatesOf([new DocumentsModule(), new EstonianLocalizationModule()]), TestContexts.Default.Tenant);
        await render.HandleAsync(Assert.Single(kernel.Log, e => e.Event is SalesInvoicePosted), TestContext.Current.CancellationToken);

        var printed = System.Net.WebUtility.HtmlDecode(Assert.Single(renderer.Printed));
        Assert.All([street, city, Code], text => Assert.Contains(text, printed, StringComparison.Ordinal));
        var model = Assert.Single(kernel.Log.Select(e => e.Event).OfType<EInvoiceSendRequested>()).Invoice;
        Assert.Equal(new EInvoiceAddress(street, city, Code, "EE"), model.Buyer.Address);
        Assert.Equal((street[..100], city[..100], Code[..10]), Written(model.Buyer.Address!, "BuyerParty"));
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);
    }

    /// <summary>Keeps what it was asked to print.</summary>
    private sealed class Printer : IPdfRenderer
    {
        public List<string> Printed { get; } = [];

        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(html);
            Printed.Add(html.Html);
            return Task.FromResult(new RenderedPdf(Encoding.ASCII.GetBytes("%PDF-1.7"), "fake"));
        }
    }

    private sealed class NoBlobs : IBlobStore
    {
        public Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default) => Task.FromResult<Stream?>(null);

        public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
