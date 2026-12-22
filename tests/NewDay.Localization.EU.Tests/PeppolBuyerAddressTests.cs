using System.Text;
using System.Xml.Linq;
using NewDay.Modules.Documents;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EU.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> BA23 and BA26b (#503) in Peppol BIS Billing 3.0: from the documents
/// module's model of a posted invoice, whose buyer has its address by parts, to the XML.
/// </summary>
public sealed class PeppolBuyerAddressTests
{
    private static readonly PeppolBisBillingFormat Format = PeppolBisBillingFormat.Instance;

    private static readonly XNamespace Cbc = PeppolBisBillingFormat.CbcNamespace;

    private static readonly XNamespace Cac = PeppolBisBillingFormat.CacNamespace;

    /// <summary>SI-1, 100.00 at 24%, from a seller in EE to a buyer with this printed address and these parts.</summary>
    private static EInvoice Model(string? printed, DocumentAddress parts)
    {
        var date = new DateOnly(2026, 11, 5);
        var document = new SalesInvoiceDocument(
            DocumentContract.Version, "SI-1", date, date, date, null, new DateOnly(2026, 11, 19), "EUR", "EUR", 1m, null, null,
            new DocumentCompany("Demo OÜ", "12345678", "EE123456780", "Narva mnt 5, 10117 Tallinn", null, null, null, [new DocumentBankAccount("EE382200221020145685", "LHV Pank", "LHVBEE22")]),
            new DocumentParty(new Guid("00000000-0000-4000-8000-0000005030e2"), "Acme OÜ", "10000001", "EE100000001", printed, 1, parts),
            [new DocumentLine(1, "Consulting", 1m, 100.00m, 100.00m, "STANDARD", 24m, 24.00m)],
            [new DocumentTaxLine("STANDARD", "Standard", TaxTreatment.Normal, 24m, 100.00m, 24.00m, 24.00m, null)],
            new DocumentTotals(100.00m, 24.00m, 124.00m, 24.00m, 124.00m),
            []);
        return EInvoiceBuilder.FromInvoice(document, new EInvoiceBuildContext(
            "EE", new Dictionary<string, EInvoiceVatCode>(StringComparer.Ordinal) { ["STANDARD"] = new("S", null) }, new EInvoiceElectronicAddress("0191", "12345678"), new EInvoiceElectronicAddress("0191", "10000001")));
    }

    /// <summary>The buyer's postal address in the XML, element by element; the country by its code.</summary>
    private static (string Name, string Value)[] BuyerAddress(EInvoice model)
    {
        var xml = XDocument.Parse(Encoding.UTF8.GetString(Format.Serialize(model, new EInvoiceSerializeContext("F1", new DateOnly(2026, 11, 5)))));
        var address = Assert.Single(xml.Root!.Element(Cac + "AccountingCustomerParty")!.Element(Cac + "Party")!.Elements(Cac + "PostalAddress"));
        return [.. address.Elements().Select(e => (e.Name.LocalName, e.Element(Cbc + "IdentificationCode")?.Value ?? e.Value))];
    }

    [Fact]
    public void BA23_the_buyers_city_and_postal_code_are_CityName_and_PostalZone()
    {
        // [SCENARIO] BA23 in Peppol, in the order of the syntax; the region has no place in the model.
        var model = Model(
            "Näite tee 1, Korpus B, 10111 Näidise küla, Näidise vald, Harju maakond",
            new DocumentAddress("Näite tee 1", "Korpus B", "10111", "Näidise küla, Näidise vald", "Harju maakond", "EE"));

        Assert.Equal(
            [("StreetName", "Näite tee 1, Korpus B"), ("CityName", "Näidise küla, Näidise vald"), ("PostalZone", "10111"), ("Country", "EE")],
            BuyerAddress(model));
    }

    [Fact]
    public void BA26b_a_buyer_without_a_street_has_no_address_line_element()
    {
        // [SCENARIO] BA26b in Peppol: the printed text "10111 Tallinn" is no street, so there is no StreetName, empty or not.
        var model = Model("10111 Tallinn", new DocumentAddress(null, null, "10111", "Tallinn", null, null));

        Assert.Equal([("CityName", "Tallinn"), ("PostalZone", "10111"), ("Country", "EE")], BuyerAddress(model));
        Assert.Empty(EInvoiceRules.Check(model));
        Assert.Empty(Format.Validate(model));
    }
}
