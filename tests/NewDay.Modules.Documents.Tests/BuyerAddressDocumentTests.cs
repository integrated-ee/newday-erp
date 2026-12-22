using System.Text.Json;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.AsPostedTestData;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> increment A (#503), the documents part: what a sales document prints
/// as the buyer's address (the line of the posted snapshot, else the address as entered; never composed when rendering),
/// and the parts it carries beside that text. The templates do not change (decision 9), so the expected document is the
/// one the same template gives when the buyer's address is simply the expected text.
/// </summary>
public sealed class BuyerAddressDocumentTests
{
    /// <summary>The company's country, which is never printed.</summary>
    private static readonly string Home = NewCompany().Country;

    private const string Abroad = "FI";

    /// <summary>C-full of the spec.</summary>
    private static readonly BuyerParts CFull = new("Näite tee 1", null, "10111", "Näidise küla, Näidise vald", "Harju maakond", Home);

    private const string CFullLine = "Näite tee 1, 10111 Näidise küla, Näidise vald, Harju maakond";

    private static readonly BuyerParts Moved = new("Uus tee 2", "Korpus C", "50090", "Rakvere", null, Home);

    private const string MovedLine = "Uus tee 2, Korpus C, 50090 Rakvere";

    /// <summary>A customer with these address values and no registration or VAT number.</summary>
    private static CreateCustomer Customer(BuyerParts b) => NewCustomer(CustomerD) with
    {
        RegistrationNumber = null, VatNumber = null, Address = b.Address, Street2 = b.Street2, PostalCode = b.PostalCode, City = b.City, Region = b.Region, CountryCode = b.CountryCode,
    };

    private static UpdateCustomer Move(BuyerParts b) => new(
        Id(), CustomerD, Address: Optional.Of(b.Address), Street2: Optional.Of(b.Street2), PostalCode: Optional.Of(b.PostalCode), City: Optional.Of(b.City), Region: Optional.Of(b.Region), CountryCode: Optional.Of(b.CountryCode));

    private static PostSalesInvoice Invoice() => V1Invoice() with { CustomerId = CustomerD };

    /// <summary>SI-1 posted to a customer with these address values.</summary>
    private static InMemoryKernel Posted(BuyerParts b) => NewKernel(null, Customer(b), Invoice());

    private static SalesInvoicePosted Event(InMemoryKernel kernel, string no = "SI-1") => kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, no))!.Invoice;

    private static SalesInvoiceDocument InvoiceModel(InMemoryKernel kernel, SalesInvoicePosted? posted = null) => SalesDocumentModels.Invoice(
        posted ?? Event(kernel), IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1"), kernel.State<CompanyState>(FinanceStreams.Company(Company))!, PaymentReferenceOf(kernel, "SI-1"));

    private static SalesCreditMemoDocument CreditMemoModel(InMemoryKernel kernel) => SalesDocumentModels.CreditMemo(
        kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, "SC-1"))!.CreditMemo, Event(kernel), IssuedOf(kernel, DocumentTypes.SalesCreditMemo, "SC-1"), kernel.State<CompanyState>(FinanceStreams.Company(Company))!);

    /// <summary>Every template a module ships for a document type: the neutral one and the country packs'.</summary>
    private static SystemTemplate[] Shipped(string documentType) => [.. TemplateSelector.SystemTemplatesOf(AllModules()).Where(t => t.DocumentType == documentType)];

    public static TheoryData<string> InvoiceTemplates => [.. Shipped(DocumentTypes.SalesInvoice).Select(t => t.Code)];

    public static TheoryData<string> CreditMemoTemplates => [.. Shipped(DocumentTypes.SalesCreditMemo).Select(t => t.Code)];

    private static string Html(SystemTemplate template, IDocumentModel model) =>
        RenderOk(template.Content, model, new RenderSettings(template.Language, RenderTime, false, new TemplateRef(TemplateSource.System, template.Code, template.Version, template.Language))).Html;

    private static string AddressLabel(string language) => language == DocumentLanguages.Et ? "Aadress" : "Address";

    private static int Occurrences(string text, string part) => text.Split(part).Length - 1;

    /// <summary>With every shipped template, the invoice is the document of a buyer whose address is this one text.</summary>
    private static void AssertPrints(string? expected, SalesInvoiceDocument model)
    {
        var asText = model with { Customer = model.Customer with { Address = expected, AddressParts = null } };
        foreach (var template in Shipped(DocumentTypes.SalesInvoice))
        {
            var html = Html(template, model);
            Assert.Contains($" {AddressLabel(template.Language)} {expected ?? "—"} ", Text(html), StringComparison.Ordinal);
            Assert.Equal(Html(template, asText), html);
        }
    }

    // --- BA7 to BA14: what the document prints ---------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(InvoiceTemplates))]
    public void BA7_each_shipped_invoice_template_prints_the_line_once_after_its_address_label(string code)
    {
        // [SCENARIO] BA6 posted, then BA7.
        var template = Shipped(DocumentTypes.SalesInvoice).Single(t => t.Code == code);

        var text = Text(Html(template, InvoiceModel(Posted(CFull))));

        Assert.Contains($" {AddressLabel(template.Language)} {CFullLine} ", text, StringComparison.Ordinal);
        Assert.All(["Näite tee 1", "10111", "Näidise küla", "Harju maakond"], part => Assert.Equal(1, Occurrences(text, part)));
    }

    [Theory]
    [MemberData(nameof(CreditMemoTemplates))]
    public void BA15_each_shipped_credit_memo_template_prints_the_invoices_line_after_the_customer_moved(string code)
    {
        // [SCENARIO] BA15: SC-1 carries SI-1's snapshot, printed line included, although C lives elsewhere by then.
        var kernel = Posted(CFull);
        Given(kernel, Move(Moved), CreditMemo("SI-1", Nov6));
        var template = Shipped(DocumentTypes.SalesCreditMemo).Single(t => t.Code == code);

        var text = Text(Html(template, CreditMemoModel(kernel)));

        Assert.Contains($" {AddressLabel(template.Language)} {CFullLine} ", text, StringComparison.Ordinal);
        Assert.All(["Näite tee 1", "10111", "Harju maakond"], part => Assert.Equal(1, Occurrences(text, part)));
        Assert.DoesNotContain("Uus tee 2", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("BA8", "Näite tee 1", "Korpus B", "10111", "Näidise küla, Näidise vald", "Harju maakond", null, "Näite tee 1, Korpus B, 10111 Näidise küla, Näidise vald, Harju maakond")]
    [InlineData("BA9", "Tartu mnt 1", null, null, "Tallinn", null, null, "Tartu mnt 1, Tallinn")]
    [InlineData("BA10: the line, not a dash", null, null, "10111", "Tallinn", null, null, "10111 Tallinn")]
    [InlineData("BA11", "Mannerheimintie 1", null, "00100", "Helsinki", null, Abroad, "Mannerheimintie 1, 00100 Helsinki, FI")]
    [InlineData("BA12", "Harju maakond, 10111, Näidise küla, Näite tee 1", null, null, null, null, null, "Harju maakond, 10111, Näidise küla, Näite tee 1")]
    [InlineData("BA12 abroad: no country is added", "Harju maakond, 10111, Näidise küla, Näite tee 1", null, null, null, null, Abroad, "Harju maakond, 10111, Näidise küla, Näite tee 1")]
    [InlineData("BA13: a name only", null, null, null, null, null, null, null)]
    [InlineData("BA14: complete, as entered", "Tartu mnt 1, Tallinn", null, null, "tallinn", null, null, "Tartu mnt 1, Tallinn")]
    [InlineData("BA14e: the second line is never lost", "Tartu mnt 1, Tallinn", "Korpus B", null, "Tallinn", null, null, "Tartu mnt 1, Tallinn, Korpus B, Tallinn")]
    [InlineData("BA14g: complete, abroad", "Mannerheimintie 1, 00100 Helsinki, Finland", null, "00100", "Helsinki", null, Abroad, "Mannerheimintie 1, 00100 Helsinki, Finland")]
    public void The_document_prints_the_line_of_the_posting_or_the_address_as_entered(
        string scenario, string? address, string? street2, string? postalCode, string? city, string? region, string? country, string? expected)
    {
        // [SCENARIO] The renders of BA8 to BA14g.
        var model = InvoiceModel(Posted(new BuyerParts(address, street2, postalCode, city, region, country)));

        Assert.True(expected == model.Customer.Address, $"{scenario}: expected '{expected}', got '{model.Customer.Address}'.");
        AssertPrints(expected, model);
    }

    [Fact]
    public void Property_any_buyers_document_prints_the_expected_line_or_the_address_as_entered_and_every_part_can_be_read_on_it()
    {
        // [INVARIANT] A, first and second, on the printed document.
        var kernel = NewKernel();
        BuyerAddressModel.AnyBuyer(Home, Abroad).Sample(
            buyer =>
            {
                var id = Guid.NewGuid();
                Given(kernel, Customer(buyer) with { CustomerId = id });
                var posted = Assert.IsType<SalesInvoicePosted>(Run(kernel, Invoice() with { CustomerId = id }).Events.Select(e => e.Event).Single(e => e is SalesInvoicePosted));
                var model = SalesDocumentModels.Invoice(posted, IssuedOf(kernel, DocumentTypes.SalesInvoice, posted.No), kernel.State<CompanyState>(FinanceStreams.Company(Company))!, null);

                AssertPrints(BuyerAddressModel.Printed(buyer, Home) ?? buyer.Address, model);
                Assert.All(BuyerAddressModel.AllPieces(buyer), piece => Assert.Contains(piece, model.Customer.Address!, StringComparison.OrdinalIgnoreCase));
            },
            iter: 120,
            threads: 1);
    }

    [Fact]
    public void The_document_prints_the_stored_line_even_where_the_rule_would_compose_another()
    {
        // Decision 5: the line is composed at posting and kept, so that a later change of the order never changes an issued
        // document. This stored line has an order no rule gives today.
        var kernel = Posted(CFull);
        const string Stored = "Harju maakond / Näidise küla / Näite tee 1";
        var posted = Event(kernel);

        AssertPrints(Stored, InvoiceModel(kernel, posted with { Customer = posted.Customer! with { PrintedAddress = Stored } }));
    }

    // --- BA15: later changes ---------------------------------------------------------------------------------------------------

    private static async Task<string> RenderAgainAsync(WorkerRig rig, string documentType, string no)
    {
        var from = rig.Kernel.Log.Count;
        Given(rig.Kernel, new RequestDocumentRender(Id(), documentType, no, "Customer asked for a copy"));
        return HtmlOf(rig, Assert.Single(await rig.DeliverFromAsync(from), o => o.Kind == RenderOutcomeKind.Rendered));
    }

    [Fact]
    public async Task BA15_a_document_rendered_again_after_the_customer_moved_is_unchanged_and_a_new_one_has_the_new_line()
    {
        // [SCENARIO] BA15, as the product renders: the worker, with the template it chooses.
        var kernel = Posted(CFull);
        var rig = new WorkerRig(kernel);
        var first = HtmlOf(rig, Assert.Single(await rig.DeliverAllAsync(), o => o.Kind == RenderOutcomeKind.Rendered));
        Assert.Contains($" {CFullLine} ", Text(first), StringComparison.Ordinal);

        var delivered = kernel.Log.Count;
        Given(kernel, Move(Moved), CreditMemo("SI-1", Nov6), Invoice());
        var outcomes = await rig.DeliverFromAsync(delivered);

        Assert.Equal(first, await RenderAgainAsync(rig, DocumentTypes.SalesInvoice, "SI-1"));
        Assert.Contains($" {CFullLine} ", TextOf(rig, outcomes, DocumentTypes.SalesCreditMemo, "SC-1"), StringComparison.Ordinal);
        var second = TextOf(rig, outcomes, DocumentTypes.SalesInvoice, "SI-2");
        Assert.Contains($" {MovedLine} ", second, StringComparison.Ordinal);
        Assert.DoesNotContain("Näite tee 1", second, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Property_no_sequence_of_customer_changes_after_the_posting_changes_the_rendered_html()
    {
        // [INVARIANT] A, fourth: moves, single fields and restored versions, each followed by a new render of SI-1.
        var buyers = BuyerAddressModel.AnyBuyer(Home, Abroad);
        var changes = Gen.Select(Gen.Int[0, 3], buyers, (kind, b) => (UpdateCustomer?)(kind switch
        {
            0 => null, // the version the customer had at the posting comes back
            1 => new UpdateCustomer(Id(), CustomerD, Region: Optional.Of(b.Region), Street2: Optional.Of(b.Street2)),
            2 => new UpdateCustomer(Id(), CustomerD, Name: "Moved " + b.City, City: Optional.Of(b.City)),
            _ => Move(b),
        }));

        await Gen.Select(buyers, changes.Array[1, 5]).SampleAsync(
            async t =>
            {
                var (buyer, moves) = t;
                var kernel = Posted(buyer);
                var rig = new WorkerRig(kernel);
                var first = HtmlOf(rig, Assert.Single(await rig.DeliverAllAsync(), o => o.Kind == RenderOutcomeKind.Rendered));
                Assert.Contains($" {BuyerAddressModel.Printed(buyer, Home) ?? buyer.Address ?? "—"} ", Text(first), StringComparison.Ordinal);

                foreach (var move in moves)
                {
                    Command change = move is null ? new RestoreCustomerVersion(Id(), CustomerD, 1) : move;
                    Run(kernel, change); // a change that gives the values the customer has already saves nothing
                    Assert.Equal(first, await RenderAgainAsync(rig, DocumentTypes.SalesInvoice, "SI-1"));
                }
            },
            iter: 40);
    }

    // --- BA16: documents posted before this change ------------------------------------------------------------------------------

    /// <summary>A buyer's snapshot as it was stored before this change: a postal code and city were kept but never printed.</summary>
    private const string OldSnapshot = """
        {"name":"Acme OÜ","registrationNumber":"10000001","vatNumber":"EE100000001","address":"Tartu mnt 1","version":1,"postalCode":null,"city":"Tallinn","countryCode":null,"naturalPerson":null}
        """;

    /// <summary>SI-1 = V1, the invoice of the golden files, with the old snapshot.</summary>
    private static SalesInvoiceDocument OldModel()
    {
        var kernel = NewKernel(null, V1Invoice());
        return InvoiceModel(kernel, Event(kernel) with { Customer = JsonSerializer.Deserialize<PartySnapshot>(OldSnapshot, KernelJson.Options) });
    }

    [Fact]
    public void BA16_an_invoice_posted_before_this_change_renders_byte_for_byte_as_before()
    {
        // [SCENARIO] BA16. The approved golden file is the output before this change, for the address "Tartu mnt 1, Tallinn"
        // in one text; the old document prints its street line only, so the only difference is that text.
        var golden = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", "system.sales-invoice.en.html"));
        Assert.Equal(1, Occurrences(golden, CustomerAddress)); // guards the setup

        Assert.Equal(golden.Replace(CustomerAddress, "Tartu mnt 1", StringComparison.Ordinal), Html(Neutral(DocumentTypes.SalesInvoice), OldModel()));
        AssertPrints("Tartu mnt 1", OldModel());
    }

    // --- The parts beside the text ----------------------------------------------------------------------------------------------

    [Fact]
    public void The_document_carries_the_address_parts_of_the_posted_snapshot()
    {
        // Decision 9, the public signatures' DocumentAddress, on SI-1 of BA8 and its credit memo; the contract version stays.
        var kernel = Posted(CFull with { Street2 = "Korpus B" });
        Given(kernel, Move(Moved), CreditMemo("SI-1", Nov6));
        var parts = new DocumentAddress("Näite tee 1", "Korpus B", "10111", "Näidise küla, Näidise vald", "Harju maakond", Home);

        Assert.Equal(parts, InvoiceModel(kernel).Customer.AddressParts);
        Assert.Equal(parts, CreditMemoModel(kernel).Customer.AddressParts);
        Assert.Equal("1.0.0", InvoiceModel(kernel).ContractVersion);
    }

    [Theory]
    [InlineData("BA10 no street", null, null, "10111", "Tallinn", null, null, true)]
    [InlineData("a second line only", "Tartu mnt 1", "Korpus B", null, null, null, null, true)]
    [InlineData("a region only", "Tartu mnt 1", null, null, null, "Harju maakond", null, true)]
    [InlineData("BA14 also when the text is complete", "Tartu mnt 1, Tallinn", null, null, "tallinn", null, null, true)]
    [InlineData("BA26c the country is a part too", "Näite tee 1, Näidise küla", null, null, null, null, Abroad, true)]
    [InlineData("BA12 one text", "Harju maakond, 10111, Näidise küla, Näite tee 1", null, null, null, null, null, false)]
    [InlineData("BA13 a name only", null, null, null, null, null, null, false)]
    public void The_parts_are_there_when_the_snapshot_has_an_address_value_besides_the_street(
        string scenario, string? address, string? street2, string? postalCode, string? city, string? region, string? country, bool there)
    {
        var parts = InvoiceModel(Posted(new BuyerParts(address, street2, postalCode, city, region, country))).Customer.AddressParts;

        var expected = there ? new DocumentAddress(address, street2, postalCode, city, region, country) : null;
        Assert.True(expected == parts, $"{scenario}: expected {expected?.ToString() ?? "none"}, got {parts?.ToString() ?? "none"}.");
    }

    [Fact]
    public void The_parts_of_an_older_document_are_those_its_snapshot_has()
    {
        // Decision 10, third part: BA24's city comes from here. Without a snapshot there is neither a text nor a part.
        Assert.Equal(new DocumentAddress("Tartu mnt 1", null, null, "Tallinn", null, null), OldModel().Customer.AddressParts);

        var kernel = NewKernel(null, V1Invoice());
        var before247 = InvoiceModel(kernel, Event(kernel) with { Customer = null }).Customer;
        Assert.Equal((null, null), (before247.Address, before247.AddressParts));
    }

    [Theory]
    [InlineData("the street", "[erased]", "Korpus B", "10111", "Tallinn", "Harju maakond")]
    [InlineData("the second line", "Tartu mnt 1", "[erased]", "10111", "Tallinn", "Harju maakond")]
    [InlineData("the postal code", "Tartu mnt 1", "Korpus B", "[erased]", "Tallinn", "Harju maakond")]
    [InlineData("the city", "Tartu mnt 1", "Korpus B", "10111", "[erased]", "Harju maakond")]
    [InlineData("the region", "Tartu mnt 1", "Korpus B", "10111", "Tallinn", "[erased]")]
    public void There_are_no_parts_when_any_text_of_the_address_reads_erased(string which, string street, string street2, string postalCode, string city, string region)
    {
        // Decision 11: never "[erased], [erased]" in what is built from the parts.
        var kernel = Posted(CFull);
        var posted = Event(kernel);

        var model = InvoiceModel(kernel, posted with { Customer = posted.Customer! with { Address = street, Street2 = street2, PostalCode = postalCode, City = city, Region = region, PrintedAddress = "[erased]" } });

        Assert.True(model.Customer.AddressParts is null, $"With {which} erased there must be no parts; got {model.Customer.AddressParts}.");
        Assert.Equal("[erased]", model.Customer.Address);
    }

    [Fact]
    public void A_companys_own_template_gets_the_printed_line_and_can_name_each_part()
    {
        // Decision 9: `document.customer.address` stays the one text, so company templates get the right order too; the parts
        // are beside it as `document.customer.address_parts`. The definition is refused when a template names an unknown field.
        const string Body = """
            <p>{{ document.customer.address }}</p><p>{{ document.customer.address_parts.street }}|{{ document.customer.address_parts.street2 }}|{{ document.customer.address_parts.postal_code }}|{{ document.customer.address_parts.city }}|{{ document.customer.address_parts.region }}|{{ document.customer.address_parts.country_code }}</p>
            """;
        var kernel = Posted(CFull with { Street2 = "Korpus B" });
        var defined = Run(kernel, Template("inv-parts", Body));
        Assert.True(defined.Committed, Json(defined.Errors));

        var text = Text(RenderOk(new TemplateContent(Body), InvoiceModel(kernel), Settings()).Html);

        Assert.Contains("Näite tee 1, Korpus B, 10111 Näidise küla, Näidise vald, Harju maakond", text, StringComparison.Ordinal);
        Assert.Contains("Näite tee 1|Korpus B|10111|Näidise küla, Näidise vald|Harju maakond|" + Home, text, StringComparison.Ordinal);
    }

    // --- BA27: after an erasure -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(2027)] // the invoice's data is kept for the accounting duty, but reads show it erased
    [InlineData(2034)] // after retention: shredded
    public async Task BA27_after_the_buyers_erasure_the_document_prints_erased_once_as_the_address(int year)
    {
        // [SCENARIO] BA27: M is a private customer with every part; SI-1 is credited, so nothing is owed. As the product
        // renders, and with every shipped template.
        var clock = new TestClock(new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero));
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
        Given(kernel, [NewCompany(), ApplyPack(), .. SellerSetup(), Customer(CFull with { Street2 = "Korpus B" }) with { Name = "Mari Maasikas" }, Invoice(), CreditMemo("SI-1", Nov6)]);
        Assert.Contains("Näite tee 1, Korpus B, 10111 Näidise küla", InvoiceModel(kernel).Customer.Address, StringComparison.Ordinal); // guards the setup
        clock.Now = new DateTimeOffset(year, 2, 1, 9, 0, 0, TimeSpan.Zero);

        var erased = kernel.Execute(
            TestContexts.Default with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = clock.Now },
            CommandPlan.Of(new ErasePersonalData(Id(), [new PersonalDataSubjectRef(SalesStreams.CustomerPartyKind, CustomerD)])));

        Assert.True(erased.Committed, Json(erased.Errors));
        var model = InvoiceModel(kernel);
        Assert.Equal(new DocumentParty(CustomerD, "[erased]", null, null, "[erased]", 1, null), model.Customer);
        AssertPrints("[erased]", model);
        var rendered = Text(await RenderAgainAsync(new WorkerRig(kernel), DocumentTypes.SalesInvoice, "SI-1"));
        Assert.Contains(" Aadress [erased] ", rendered, StringComparison.Ordinal);
        Assert.Equal(2, Occurrences(rendered, "[erased]")); // the name and the address, once each
        Assert.DoesNotContain("Näi", rendered, StringComparison.Ordinal);
    }
}
