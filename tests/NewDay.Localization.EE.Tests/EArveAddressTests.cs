using System.Text;
using System.Xml.Linq;
using CsCheck;
using NewDay.Kernel;
using NewDay.Modules.EInvoicing;
using static NewDay.Localization.EE.Tests.EArveFixtures;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec e-invoice-channel-seams decision 25 (#339): the e-arve file has a party's <c>LegalAddress</c>, and the
/// <c>ContactData</c> around it, only when both <c>PostalAddress1</c> and <c>City</c> are known. Without a city the element
/// is left out (the schema requires <c>City</c>; an invented one would be false), and nothing is refused for it. Until
/// #503 gives the parties a city, the one-line addresses of today's documents are left out.
/// </summary>
public sealed class EArveAddressTests
{
    private static readonly EArveFormat Format = EArveFormat.Instance;

    private static readonly EInvoiceSerializeContext Context = new("F1", new DateOnly(2026, 11, 5));

    private static readonly EInvoiceAddress Full = new("Narva mnt 5", "Tallinn", "10117", "EE");

    private static string Json(object? value) => KernelJson.Canonical(value);

    private static XElement Invoice(EInvoice model) =>
        XDocument.Parse(Encoding.UTF8.GetString(Format.Serialize(model, Context))).Root!.Element("Invoice")!;

    private static XElement Party(XElement invoice, string party) => invoice.Element("InvoiceParties")!.Element(party)!;

    private static string Names(XElement? element) => element is null ? "(none)" : string.Join(", ", element.Elements().Select(e => e.Name.LocalName));

    /// <summary>A party's address is in the file at most once, as <c>ContactData/LegalAddress</c>, and no <c>ContactData</c> is empty.</summary>
    private static XElement? LegalAddressOf(XElement party)
    {
        Assert.DoesNotContain(party.Elements("ContactData"), c => !c.HasElements);
        var addresses = party.Descendants("LegalAddress").ToArray();
        Assert.True(addresses.Length <= 1, $"{party.Name}: {addresses.Length} LegalAddress elements.");
        var address = addresses.SingleOrDefault();
        if (address is not null)
        {
            Assert.Equal("ContactData", address.Parent?.Name.LocalName);
            Assert.Same(party, address.Parent!.Parent);
        }

        return address;
    }

    /// <summary>The elements decision 25 writes for <paramref name="address"/>, in the schema's order; null when it writes none.</summary>
    private static (string Name, string Value)[]? Expected(EInvoiceAddress? address)
    {
        if (address is not { Line1: { } line, City: { } city } || string.IsNullOrWhiteSpace(line) || string.IsNullOrWhiteSpace(city))
        {
            return null;
        }

        var elements = new List<(string Name, string Value)> { ("PostalAddress1", line), ("City", city) };
        if (address.PostalCode is { } code)
        {
            elements.Add(("PostalCode", code));
        }

        elements.Add(("Country", address.CountryCode));
        return [.. elements];
    }

    private static (string Name, string Value)[] Written(XElement? address, string party) =>
        address is null
            ? throw new InvalidOperationException($"{party} has no LegalAddress.")
            : [.. address.Elements().Select(e => (e.Name.LocalName, e.Value))];

    [Fact]
    public void Decision_25_SI_1s_one_line_addresses_are_left_out_and_no_ContactData_is_empty()
    {
        // [SCENARIO] Decision 25 / ES71 at the format: SI-1's seller "Narva mnt 5, 10117 Tallinn" and buyer "Tartu mnt 1,
        // Tallinn" are one line each, without a city, so neither party has a LegalAddress (today Country stands where the
        // schema requires City) and neither has an empty ContactData.
        var invoice = Invoice(Si1Model());

        foreach (var party in new[] { "SellerParty", "BuyerParty" })
        {
            Assert.Null(LegalAddressOf(Party(invoice, party)));
        }

        Assert.Empty(invoice.Descendants("LegalAddress"));
        Assert.Empty(invoice.Descendants("Country"));
    }

    [Fact]
    public void Decision_25_a_known_address_is_PostalAddress1_City_PostalCode_Country_in_this_order()
    {
        // [SCENARIO] Decision 25 / ES70 at the format (ES70 itself needs #503): D1's parties have street, city, post code
        // and country; both LegalAddress elements have exactly these four, in the schema's order, and no PostalAddress2.
        var invoice = Invoice(D1Model());

        Assert.Equal(
            new[] { ("PostalAddress1", "Pärnu mnt 10"), ("City", "Tallinn"), ("PostalCode", "10148"), ("Country", "EE") },
            Written(LegalAddressOf(Party(invoice, "SellerParty")), "The seller"));
        Assert.Equal(
            new[] { ("PostalAddress1", "Narva mnt 5"), ("City", "Tallinn"), ("PostalCode", "10117"), ("Country", "EE") },
            Written(LegalAddressOf(Party(invoice, "BuyerParty")), "The buyer"));
    }

    [Fact]
    public void Decision_25_without_a_post_code_the_address_is_PostalAddress1_City_Country()
    {
        // [SCENARIO] Decision 25: the post code is optional in the schema; without it nothing stands in its place.
        var model = Si1Model() with { Buyer = Si1Model().Buyer with { Address = new EInvoiceAddress("Tartu mnt 1", "Tallinn", null, "EE") } };

        var buyer = LegalAddressOf(Party(Invoice(model), "BuyerParty"));

        Assert.Equal(new[] { ("PostalAddress1", "Tartu mnt 1"), ("City", "Tallinn"), ("Country", "EE") }, Written(buyer, "The buyer"));
    }

    /// <summary>Addresses decision 25 does not write, by case.</summary>
    private static readonly Dictionary<string, EInvoiceAddress?> Unwritable = new(StringComparer.Ordinal)
    {
        ["one line, as a party keeps it today (ES71)"] = new EInvoiceAddress("Tartu mnt 1, Tallinn", null, null, "EE"),
        ["a street and a post code without a city"] = new EInvoiceAddress("Tartu mnt 1", null, "50090", "EE"),
        ["a city and a post code without a street (ES71a)"] = new EInvoiceAddress(null, "Tartu", "50090", "EE"),
        ["a country only"] = new EInvoiceAddress(null, null, null, "FI"),
        ["no address at all"] = null,
    };

    public static TheoryData<string> UnwritableCases => [.. Unwritable.Keys];

    [Theory]
    [MemberData(nameof(UnwritableCases))]
    public void Decision_25_an_address_without_a_line_or_a_city_is_left_out_for_that_party_only(string name)
    {
        // [SCENARIO] Decision 25 / ES71 / ES71a at the format: the buyer's address cannot be written, so the buyer has no
        // LegalAddress and no empty ContactData, while the seller's full address is written; and the other way round. The
        // decision is the party's own.
        var address = Unwritable[name];
        var model = Si1Model() with
        {
            Seller = Si1Model().Seller with { Address = Full },
            Buyer = Si1Model().Buyer with { Address = address },
        };

        var invoice = Invoice(model);

        Assert.True(LegalAddressOf(Party(invoice, "BuyerParty")) is null, $"{name}: the buyer must have no LegalAddress, but its ContactData has {Names(Party(invoice, "BuyerParty").Element("ContactData"))}.");
        Assert.Equal(Expected(Full), Written(LegalAddressOf(Party(invoice, "SellerParty")), "The seller"));

        var swapped = Invoice(model with { Seller = model.Seller with { Address = address }, Buyer = model.Buyer with { Address = Full } });
        Assert.True(LegalAddressOf(Party(swapped, "SellerParty")) is null, $"{name}: the seller must have no LegalAddress, but its ContactData has {Names(Party(swapped, "SellerParty").Element("ContactData"))}.");
        Assert.Equal(Expected(Full), Written(LegalAddressOf(Party(swapped, "BuyerParty")), "The buyer"));
    }

    [Theory]
    [InlineData("", "Tallinn")]
    [InlineData("   ", "Tallinn")]
    [InlineData("Tartu mnt 1", "")]
    [InlineData("Tartu mnt 1", " ")]
    public void Decision_25_a_blank_line_or_city_is_not_known(string line, string city)
    {
        // [SCENARIO] Decision 25 (an interpretation, see the report): "known" means some text; an empty or blank street or
        // city is no more known than a missing one, so the address is left out rather than written with an empty element.
        var model = Si1Model() with { Buyer = Si1Model().Buyer with { Address = new EInvoiceAddress(line, city, "50090", "EE") } };

        Assert.Null(LegalAddressOf(Party(Invoice(model), "BuyerParty")));
    }

    private static Gen<string?> Maybe(params string[] values) =>
        Gen.Frequency((1, Gen.Const<string?>(default(string))), (2, Gen.OneOf(values).Select(s => (string?)s)));

    /// <summary>An address of any shape the model allows: none, or each of street, city and post code there or not.</summary>
    private static readonly Gen<EInvoiceAddress?> AnyAddress = Gen.Frequency(
        (1, Gen.Const<EInvoiceAddress?>(default(EInvoiceAddress))),
        (4, Gen.Select(
            Maybe("Pärnu mnt 10", "Läänemere tee 2-5", "Main <Street> & 1"),
            Maybe("Tallinn", "Tartu", "Õismäe"),
            Maybe("10148", "50090"),
            Gen.OneOf("EE", "FI", "LV"),
            (line, city, code, country) => (EInvoiceAddress?)new EInvoiceAddress(line, city, code, country))));

    /// <summary>N70's models with the seller's and the buyer's address replaced by any address.</summary>
    private static readonly Gen<EInvoice> AnyAddresses =
        Gen.Select(Model, AnyAddress, AnyAddress, (model, seller, buyer) => model with
        {
            Seller = model.Seller with { Address = seller },
            Buyer = model.Buyer with { Address = buyer },
        });

    [Fact]
    public void Decision_25_an_address_without_a_line_or_a_city_is_never_written_and_the_rest_round_trips()
    {
        // [INVARIANT] Decision 25 for random invoices and credit notes with any address shapes: a party has exactly one
        // ContactData/LegalAddress when its address has a street and a city, then with street, city, the post code when
        // there is one, and the country, in that order; otherwise none, and no empty ContactData. Parsing the file gives the
        // model back with the left-out addresses as none (N70 on every other field, a credit note's accounts included).
        AnyAddresses.Sample(
            model =>
            {
                var bytes = Format.Serialize(model, Context);
                var invoice = XDocument.Parse(Encoding.UTF8.GetString(bytes)).Root!.Element("Invoice")!;

                foreach (var (name, address) in new[] { ("SellerParty", model.Seller.Address), ("BuyerParty", model.Buyer.Address) })
                {
                    var written = LegalAddressOf(Party(invoice, name));
                    var expected = Expected(address);
                    if (expected is null)
                    {
                        Assert.True(written is null, $"{name} {Json(address)} has no line or no city, but the file has a LegalAddress with {Names(written)}.");
                    }
                    else
                    {
                        Assert.Equal(expected, Written(written, $"{name} {Json(address)}"));
                    }
                }

                var parsed = Format.Parse(bytes);
                Assert.Empty(parsed.Problems);
                var kept = model with
                {
                    Seller = model.Seller with { Address = Expected(model.Seller.Address) is null ? null : model.Seller.Address },
                    Buyer = model.Buyer with { Address = Expected(model.Buyer.Address) is null ? null : model.Buyer.Address },
                };
                Assert.Equal(Json(kept), Json(parsed.Invoice));
            },
            iter: 300);
    }
}
