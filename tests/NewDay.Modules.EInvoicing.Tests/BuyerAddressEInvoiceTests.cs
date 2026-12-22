using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> decision 10, BA23 to BA27a (#503): the buyer's postal address of an
/// e-invoice comes from the parts of the posted snapshot. How the formats write it is in the localization tests, how the
/// document carries the parts in NewDay.Modules.Documents.Tests.
/// </summary>
public sealed class BuyerAddressEInvoiceTests
{
    /// <summary>The company's country.</summary>
    private static readonly string Home = NewCompany().Country;

    private const string Abroad = "FI";
    private const string VatAbroad = "FI12345678";
    private const string OneText = "Harju maakond, 10111, Näidise küla, Näite tee 1";

    /// <summary>The customer of BA8: C-full with a second address line.</summary>
    private static CreateCustomer Full() => NewCustomerB() with { Address = "Näite tee 1", Street2 = "Korpus B", PostalCode = "10111", City = "Näidise küla, Näidise vald", Region = "Harju maakond", CountryCode = Home };

    /// <summary>SI-1 is posted to <paramref name="customer"/> and sent.</summary>
    private static ScenarioResult Send1(CreateCustomer customer) =>
        WithCompany().GivenExecuted(SetUp(), customer, new PostSalesInvoice(Id(), CustomerB, Nov5, [Line(1m, 100.00m)])).When(Send());

    private static EInvoiceParty Buyer(CreateCustomer customer) => OneEvent<EInvoiceSendRequested>(Send1(customer).Executed).Invoice.Buyer;

    // --- BA23 to BA26c, through the send command -----------------------------------------------------------------------------

    [Fact]
    public void BA23_the_buyers_address_has_the_street_lines_the_city_the_postal_code_and_the_country()
    {
        // [SCENARIO] BA23.
        Assert.Equal(new EInvoiceAddress("Näite tee 1, Korpus B", "Näidise küla, Näidise vald", "10111", Home), Buyer(Full()).Address);
    }

    [Fact]
    public void BA23_a_credit_note_has_the_address_of_the_invoice_it_credits_after_the_customer_moved()
    {
        // [SCENARIO] BA15 and BA23 together: SC-1 carries SI-1's snapshot, so its e-invoice says the same.
        var moved = new UpdateCustomer(Id(), CustomerB, Address: Optional.Of("Uus tee 2"), Street2: Optional.Clear<string?>(), PostalCode: Optional.Of("50090"), City: Optional.Of("Rakvere"));

        var result = WithCompany().GivenExecuted(SetUp(), Full(), new PostSalesInvoice(Id(), CustomerB, Nov5, [Line(1m, 100.00m)]), moved, CreditSi1()).When(Send("SC-1", Sc));

        var note = OneEvent<EInvoiceSendRequested>(result.Executed).Invoice;
        Assert.Equal(EInvoiceKind.CreditNote, note.Kind);
        Assert.Equal(new EInvoiceAddress("Näite tee 1, Korpus B", "Näidise küla, Näidise vald", "10111", Home), note.Buyer.Address);
    }

    [Theory]
    [InlineData("BA25 one text, foreign by its VAT number", OneText, null, null, null, VatAbroad, OneText, null, null, Abroad)]
    [InlineData("BA26c one text, foreign by its country", OneText, null, null, Abroad, null, OneText, null, null, Abroad)]
    [InlineData("BA26b no street", null, "10111", "Tallinn", null, null, null, "Tallinn", "10111", null)]
    [InlineData("a city only", null, null, "Tallinn", null, null, null, "Tallinn", null, null)]
    [InlineData("BA14g complete on paper: the parts as they are", "Mannerheimintie 1, 00100 Helsinki, Finland", "00100", "Helsinki", Abroad, null, "Mannerheimintie 1, 00100 Helsinki, Finland", "Helsinki", "00100", Abroad)]
    public void The_buyers_address_is_what_the_snapshot_holds_and_nothing_is_empty_text(
        string scenario, string? address, string? postalCode, string? city, string? country, string? vat, string? line1, string? expectedCity, string? expectedPostalCode, string? expectedCountry)
    {
        // [SCENARIO] BA25, BA26b, BA26c; expectedCountry null is the seller's country.
        var result = Send1(NewCustomerB() with { VatNumber = vat, Address = address, PostalCode = postalCode, City = city, CountryCode = country });

        Assert.True(result.Executed.Committed, $"{scenario}: must be sent without a broken rule, got {Json(result.Executed.Errors)}");
        var expected = new EInvoiceAddress(line1, expectedCity, expectedPostalCode, expectedCountry ?? Home);
        var actual = OneEvent<EInvoiceSendRequested>(result.Executed).Invoice.Buyer.Address;
        Assert.True(expected == actual, $"{scenario}: expected {expected}, got {actual}.");
    }

    [Fact]
    public void BA26_the_country_of_the_address_wins_over_the_vat_numbers_prefix()
    {
        // [SCENARIO] BA26: a foreign VAT number, an address at home.
        var buyer = Buyer(Full() with { VatNumber = VatAbroad });

        Assert.Equal((Home, VatAbroad), (buyer.Address?.CountryCode, buyer.VatNumber));
    }

    [Theory]
    [InlineData("BA26a", Abroad, null)]
    [InlineData("a region alone", null, "Harju maakond")]
    [InlineData("a country and a region", Abroad, "Harju maakond")]
    public void BA26a_a_country_or_region_alone_is_no_address_so_the_invoice_is_refused_by_BR_10(string scenario, string? country, string? region)
    {
        // [SCENARIO] BA26a; simulate refuses it too, and nothing is written (as N13).
        var result = Send1(NewCustomerB() with { CountryCode = country, Region = region });

        result.ThenRefused(EInvoiceErrors.BusinessRule, "invoice.buyer.address");
        Assert.True(result.Executed.Errors.Any(e => e.Rule == "BR-10"), $"{scenario}: {Json(result.Executed.Errors)}");
        Assert.Null(result.Kernel.State<OutboundEInvoiceState>(Outbound()));
    }

    [Theory]
    [InlineData(Abroad, "10000003", null)]
    [InlineData(null, "10000003", VatAbroad)]
    [InlineData("home", "10000003", VatAbroad)]
    public void The_buyers_electronic_address_is_as_before(string? country, string registrationNumber, string? vat)
    {
        // Decision 10, last sentence: the rule for the electronic address does not change, so it does not follow the country
        // of the postal address. The same customer without the new facts has the same electronic address.
        var before = NewCustomerB() with { RegistrationNumber = registrationNumber, VatNumber = vat, Address = OneText };

        Assert.Equal(Buyer(before).ElectronicAddress, Buyer(before with { CountryCode = country == "home" ? Home : country, City = "Tallinn" }).ElectronicAddress);
    }

    // --- The pure path: documents posted before this change, and after an erasure ------------------------------------------------

    /// <summary>The e-invoice of SI-1 = V1 with this snapshot, through the documents module's model.</summary>
    private static EInvoice Built(PartySnapshot snapshot)
    {
        var kernel = NewKernel(null, Si1());
        var posted = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice with { Customer = snapshot };
        var issued = Logged<DocumentIssued>(kernel).Single(d => d.DocumentNo == "SI-1");
        var document = SalesDocumentModels.Invoice(posted, issued, kernel.State<CompanyState>(FinanceStreams.Company(Company))!, null);
        return EInvoiceBuilder.FromInvoice(document, EInvoiceModelTests.Context());
    }

    [Fact]
    public void BA24_an_invoice_posted_before_this_change_has_the_city_its_snapshot_kept()
    {
        // [SCENARIO] BA24: BA16's snapshot as stored, without the new members; the document still prints the street only.
        const string Stored = """
            {"name":"Acme OÜ","registrationNumber":"10000001","vatNumber":null,"address":"Tartu mnt 1","version":1,"postalCode":null,"city":"Tallinn","countryCode":null,"naturalPerson":null}
            """;

        var model = Built(JsonSerializer.Deserialize<PartySnapshot>(Stored, KernelJson.Options)!);

        Assert.Equal(new EInvoiceAddress("Tartu mnt 1", "Tallinn", null, Home), model.Buyer.Address);
        Assert.DoesNotContain(EInvoiceRules.Check(model), e => e.Rule == "BR-10");
    }

    [Theory]
    [InlineData("FI", "DE123456789", "FI")]
    [InlineData("fi", "DE123456789", "DE")]
    [InlineData("FIN", "DE123456789", "DE")]
    [InlineData("F1", "DE123456789", "DE")]
    [InlineData(" ", "DE123456789", "DE")]
    [InlineData(null, null, null)]
    public void The_snapshots_country_counts_when_it_is_two_capital_letters_else_todays_rule(string? country, string? vat, string? expected)
    {
        // Decision 10: today's rule is the VAT number's prefix, else the seller's country (null here).
        var model = Built(new PartySnapshot(CustomerName, null, vat, "Main street 5", 1, null, "Capital", country));

        Assert.Equal(new EInvoiceAddress("Main street 5", "Capital", null, expected ?? Home), model.Buyer.Address);
    }

    [Theory]
    [InlineData("the second line alone", null, "Korpus B", null, null, "Korpus B")]
    [InlineData("a blank street", "  ", "Korpus B", "10111", "Tallinn", "Korpus B")]
    [InlineData("two blank street lines", "", " ", "10111", "Tallinn", null)]
    public void The_first_line_joins_the_street_lines_that_have_a_value(string scenario, string? street, string? street2, string? postalCode, string? city, string? line1)
    {
        // Decision 10: never empty text and no stray separator.
        var address = Built(new PartySnapshot(CustomerName, null, null, street, 1, postalCode, city, Street2: street2)).Buyer.Address;

        Assert.True(new EInvoiceAddress(line1, city, postalCode, Home) == address, $"{scenario}: got {address}.");
    }

    [Fact]
    public void Four_blank_parts_are_no_address()
    {
        var model = Built(new PartySnapshot(CustomerName, null, null, " ", 1, "", " ", Abroad, Street2: "", Region: "Harju maakond"));

        Assert.Null(model.Buyer.Address);
        Assert.Contains(EInvoiceRules.Check(model), e => e.Rule == "BR-10" && e.Field == "invoice.buyer.address");
    }

    [Theory]
    [InlineData(2027)] // the invoice's data is kept for the accounting duty, but reads show it erased
    [InlineData(2034)] // after retention: shredded
    public void BA27a_after_the_buyers_erasure_the_e_invoice_has_erased_once_and_neither_city_nor_postal_code(int year)
    {
        // [SCENARIO] BA27a: a private customer with every part, abroad and without a VAT number, so that today's rule (the
        // seller's country) differs from the country of its address. SI-1 is credited: nothing is owed.
        var clock = new TestClock(Start);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
        Given(kernel, Person, Basics(SetUp(), Full() with { Name = "Mari Maasikas", CountryCode = Abroad }, new PostSalesInvoice(Id(), CustomerB, Nov5, [Line(1m, 100.00m)]), CreditSi1()));
        Assert.Equal(new EInvoiceAddress("Näite tee 1, Korpus B", "Näidise küla, Näidise vald", "10111", Abroad), Model(kernel).Buyer.Address); // guards the setup
        clock.Now = new DateTimeOffset(year, 2, 1, 9, 0, 0, TimeSpan.Zero);

        var erased = kernel.Execute(
            Person with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = clock.Now },
            CommandPlan.Of(new ErasePersonalData(Id(), [new PersonalDataSubjectRef(SalesStreams.CustomerPartyKind, CustomerB)])));

        Assert.True(erased.Committed, Json(erased.Errors));
        Assert.Equal(new EInvoiceAddress("[erased]", null, null, Home), Model(kernel).Buyer.Address);

        static EInvoice Model(InMemoryKernel kernel) => EInvoiceBuilder.FromInvoice(
            SalesDocumentModels.Invoice(
                kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice,
                Logged<DocumentIssued>(kernel).Single(d => d.DocumentNo == "SI-1"),
                kernel.State<CompanyState>(FinanceStreams.Company(Company))!,
                null),
            EInvoiceModelTests.Context());
    }
}
