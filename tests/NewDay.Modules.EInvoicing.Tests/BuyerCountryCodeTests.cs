using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> decision 10 and BA26d (#503): an e-invoice names a country by its
/// ISO 3166 code. Greece writes <c>EL</c> in its VAT numbers, and a customer's country may be entered so too; both are
/// written as <c>GR</c>. No other code is translated.
/// </summary>
public sealed class BuyerCountryCodeTests
{
    private const string GreekVat = "EL094259216";

    /// <summary>A customer whose country was entered as Greece writes it, with the whole address in its parts.</summary>
    private static CreateCustomer Greek() => NewCustomerB() with { Address = "Main street 5", PostalCode = "10557", City = "Athens", CountryCode = "EL" };

    [Fact]
    public void BA26d_a_customers_country_EL_is_GR_in_the_invoice_and_in_its_credit_note()
    {
        // [SCENARIO] BA26d, from the customer's record to the request; the electronic address is not touched by it.
        var expected = new EInvoiceAddress("Main street 5", "Athens", "10557", "GR");
        // EL can no longer be entered (#903), but customers have it from before: a module that adds it stands in for that.
        var books = Scenario.For([.. AllModules(), new MadeUpCountries("EL")]).GivenExecutedAs(TestContexts.SignedInNow, Basics()).GivenExecuted(SetUp(), Greek(), new PostSalesInvoice(Id(), CustomerB, Nov5, [Line(1m, 100.00m)]), CreditSi1());

        Assert.Equal(expected, OneEvent<EInvoiceSendRequested>(books.When(Send()).Executed).Invoice.Buyer.Address);
        Assert.Equal(expected, OneEvent<EInvoiceSendRequested>(books.When(Send("SC-1", Sc)).Executed).Invoice.Buyer.Address);
    }

    [Theory]
    [InlineData("EL", null, "GR")]
    [InlineData("EL", GreekVat, "GR")]
    [InlineData("EL", "DE123456789", "GR")] // the customer's own country still wins over the VAT number's
    [InlineData("GR", GreekVat, "GR")]
    [InlineData(null, GreekVat, "GR")] // as before #503
    [InlineData("DE", GreekVat, "DE")]
    [InlineData("GB", null, "GB")]
    public void The_country_of_the_address_is_an_ISO_code_wherever_it_comes_from(string? country, string? vat, string expected)
    {
        // The same with the parts and with one address text (decision 10).
        var parts = new PartySnapshot(CustomerName, null, vat, "Main street 5", 1, "10557", "Athens", country);

        Assert.Equal(new EInvoiceAddress("Main street 5", "Athens", "10557", expected), Built(parts));
        Assert.Equal(new EInvoiceAddress("Main street 5, 10557 Athens", null, null, expected), Built(parts with { Address = "Main street 5, 10557 Athens", PostalCode = null, City = null }));
    }

    [Fact]
    public void P60_documents_of_a_customer_stored_with_a_code_that_is_no_longer_accepted_still_post()
    {
        // Spec slice-4/parties P60 (#903): the invoice, its credit memo and both e-invoices keep the country as it is stored.
        var kernel = NewKernel(null, NewCustomerB() with { Address = "Main street 5", PostalCode = "10557", City = "London" });
        var stream = SalesStreams.Customer(Company, CustomerB);
        var stored = kernel.State<CustomerState>(stream)!;
        kernel.SeedRecord(stream, stored with { CountryCode = "UK", Version = stored.Version + 1 });

        RunOk(kernel, SetUp());
        RunOk(kernel, new PostSalesInvoice(Id(), CustomerB, Nov5, [Line(1m, 100.00m)]));
        RunOk(kernel, CreditSi1());

        Assert.Equal("UK", kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice.Customer!.CountryCode);
        var expected = new EInvoiceAddress("Main street 5", "London", "10557", "UK");
        Assert.Equal(expected, OneEvent<EInvoiceSendRequested>(RunOk(kernel, Send())).Invoice.Buyer.Address);
        Assert.Equal(expected, OneEvent<EInvoiceSendRequested>(RunOk(kernel, Send("SC-1", Sc))).Invoice.Buyer.Address);
    }

    /// <summary>The buyer's address in the e-invoice of SI-1 with this snapshot, through the documents module's model.</summary>
    private static EInvoiceAddress? Built(PartySnapshot snapshot)
    {
        var kernel = NewKernel(null, Si1());
        var posted = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice with { Customer = snapshot };
        var issued = Logged<DocumentIssued>(kernel).Single(d => d.DocumentNo == "SI-1");
        var document = SalesDocumentModels.Invoice(posted, issued, kernel.State<CompanyState>(FinanceStreams.Company(Company))!, null);
        return EInvoiceBuilder.FromInvoice(document, EInvoiceModelTests.Context()).Buyer.Address;
    }
}
