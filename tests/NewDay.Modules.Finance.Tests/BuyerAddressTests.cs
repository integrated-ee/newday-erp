using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> increment A (#503), the finance part: the line a document prints
/// for a buyer (<see cref="BuyerAddresses.Printed"/>, decisions 3, 6 and 7), the seller's line, which does not change
/// (BA20), and the address explain cites (BA32). The scenarios are the spec's, with the fictional country and places of
/// these tests: the finance core knows no country.
/// </summary>
public sealed class BuyerAddressTests
{
    /// <summary>A country that is not the company's.</summary>
    private const string Abroad = "YY";

    private static readonly StreamId Document = StreamId.For("test-document", "SI-1");

    private static string? Printed(BuyerParts b) => BuyerAddresses.Printed(b.Address, b.Street2, b.PostalCode, b.City, b.Region, b.CountryCode, Country);

    // --- The composed line ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("BA6 every part, at home", "Main street 5", null, "10117", "Riverside, Hill Parish", "North County", Country, "Main street 5, 10117 Riverside, Hill Parish, North County")]
    [InlineData("BA8 with a second line", "Main street 5", "Unit B", "10117", "Riverside, Hill Parish", "North County", Country, "Main street 5, Unit B, 10117 Riverside, Hill Parish, North County")]
    [InlineData("BA9 street and city", "Main street 5", null, null, "Capital", null, null, "Main street 5, Capital")]
    [InlineData("BA10 no street", null, null, "10117", "Capital", null, null, "10117 Capital")]
    [InlineData("BA11 abroad", "Main street 5", null, "10117", "Capital", null, Abroad, "Main street 5, 10117 Capital, YY")]
    [InlineData("BA14a the city inside the street's name", "Capital road 5", null, null, "Capital", null, null, "Capital road 5, Capital")]
    [InlineData("BA14d one piece of the city is missing", "Main street 5, Riverside", null, "10117", "Riverside, Hill Parish", "North County", Country, "Main street 5, Riverside, 10117 Riverside, Hill Parish, North County")]
    [InlineData("BA14e the second line is missing", "Main street 5, Capital", "Unit B", null, "Capital", null, null, "Main street 5, Capital, Unit B, Capital")]
    [InlineData("BA14f no comma before the city", "Main street 5 Capital", null, null, "Capital", null, null, "Main street 5 Capital, Capital")]
    [InlineData("a postal code alone", "Main street 5", null, "10117", null, null, null, "Main street 5, 10117")]
    [InlineData("a region alone", "Main street 5", null, null, null, "North County", null, "Main street 5, North County")]
    [InlineData("a region and no street, abroad", null, null, null, null, "North County", Abroad, "North County, YY")]
    [InlineData("blank parts are left out", "Main street 5", " ", "", "Capital", "  ", null, "Main street 5, Capital")]
    [InlineData("another postal code than the text's", "Main street 5, 10117 Capital", null, "10118", "Capital", null, null, "Main street 5, 10117 Capital, 10118 Capital")]
    [InlineData("the text's piece holds more than the city", "Main street 5, Old Capital", null, null, "Capital", null, null, "Main street 5, Old Capital, Capital")]
    [InlineData("one piece of the second line is missing", "Main street 5, Unit B", "Unit B, Door 7", null, null, null, null, "Main street 5, Unit B, Unit B, Door 7")]
    public void Printed_joins_the_parts_in_the_one_order(string scenario, string? address, string? street2, string? postalCode, string? city, string? region, string? country, string expected)
    {
        var actual = Printed(new BuyerParts(address, street2, postalCode, city, region, country));

        Assert.True(expected == actual, $"{scenario}: expected '{expected}', got '{actual}'.");
    }

    // --- Decision 6: an address that is already complete, and an old address in one text -----------------------------------

    [Theory]
    [InlineData("BA12 one text", "North County, 10117, Riverside, Main street 5", null, null, null, null, null)]
    [InlineData("BA12 one text, abroad: no country is added", "North County, 10117, Riverside, Main street 5", null, null, null, null, Abroad)]
    [InlineData("BA13 a name only", null, null, null, null, null, null)]
    [InlineData("BA26a a country only", null, null, null, null, null, Abroad)]
    [InlineData("BA14 the city, in another letter case", "Main street 5, Capital", null, null, "capital", null, null)]
    [InlineData("BA14b the parts in today's order, postal code and city together", "Main street 5, 10117 Riverside, Hill Parish, North County", null, "10117", "Riverside, Hill Parish", "North County", Country)]
    [InlineData("BA14c the parts in the old order, postal code and city apart", "North County, 10117, Riverside, Hill Parish, Main street 5", null, "10117", "Riverside, Hill Parish", "North County", Country)]
    [InlineData("BA14g abroad: complete, so no country is added", "Main street 5, 10117 Capital, Far Country", null, "10117", "Capital", null, Abroad)]
    [InlineData("the second line stands there too", "Main street 5, Unit B, Door 7, Capital", "unit b, door 7", null, "Capital", null, null)]
    [InlineData("spaces around the commas do not matter", "Main street 5 ,Capital  ,  North County", null, null, "Capital", "North County", null)]
    [InlineData("letters outside ASCII", "Main street 5, ÕSTERBY", null, null, "Õsterby", null, null)]
    public void Printed_is_null_when_the_address_text_alone_is_printed(string scenario, string? address, string? street2, string? postalCode, string? city, string? region, string? country)
    {
        var actual = Printed(new BuyerParts(address, street2, postalCode, city, region, country));

        Assert.True(actual is null, $"{scenario}: the text prints as it was entered, so there is no composed line; got '{actual}'.");
    }

    [Fact]
    public void Printed_compares_letters_the_same_way_whatever_the_servers_culture_is()
    {
        // Decision 6: OrdinalIgnoreCase. In Turkish, "I" is not the capital of "i": a comparison by the current culture
        // would call this address incomplete on such a server and print the city twice.
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");

            Assert.Null(Printed(new BuyerParts("Main street 5, RIVERSIDE", City: "Riverside")));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Property_the_printed_line_is_the_tests_own_and_every_part_can_be_read_on_the_document()
    {
        // [INVARIANT] A: the expected line is the model's own join; and, whatever the rule decided, the text the document
        // prints (the line, or the address as entered) holds every piece of every part, ignoring case.
        var (composed, complete, oneText) = (0, 0, 0);

        BuyerAddressModel.AnyBuyer(Country, Abroad).Sample(
            buyer =>
            {
                var printed = Printed(buyer);

                Assert.Equal(BuyerAddressModel.Printed(buyer, Country), printed);
                var document = printed ?? buyer.Address ?? "";
                Assert.All(BuyerAddressModel.AllPieces(buyer), piece => Assert.Contains(piece, document, StringComparison.OrdinalIgnoreCase));
                if (buyer.OneText)
                {
                    oneText++;
                    Assert.Null(printed);
                }
                else if (printed is null)
                {
                    complete++;
                }
                else
                {
                    composed++;
                }
            },
            iter: 5_000,
            threads: 1);

        Assert.True(composed > 1_500 && complete > 1_000 && oneText > 500, $"The samples must reach every case; got {composed} composed, {complete} complete, {oneText} in one text.");
    }

    // --- BA20: the seller's line does not change ------------------------------------------------------------------------------

    private static CompanySeller ReadSeller(PostalAddress address)
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries(), new TestBankAccountsModule(), new SellerProbeModule());
        foreach (var given in new Command[] { NewCompany(), new SetCompanyDetails(Id(), "Demo Ltd", "12345678", null, address, null, null, null, []) })
        {
            var result = kernel.Execute(TestContexts.SignedIn(kernel.UtcNow), CommandPlan.Of(given));
            Assert.True(result.Committed, Json(result.Errors));
        }

        var read = kernel.Execute(TestContexts.SignedIn(kernel.UtcNow), CommandPlan.Of(new ReadSellerProbe(Id())));
        return Assert.IsType<SellerRead>(Assert.Single(read.Events).Event).Seller!;
    }

    [Theory]
    [InlineData("Main street 5", "Floor 3", "10117", "Riverside, Hill Parish", "North County", "Main street 5, Floor 3, 10117 Riverside, Hill Parish, North County")]
    [InlineData("Main street 5", null, null, null, null, "Main street 5")]
    [InlineData("Main street 5, Capital", null, null, "Capital", null, "Main street 5, Capital, Capital")]
    public void BA20_the_sellers_line_is_as_before_also_when_the_street_already_holds_the_city(string street, string? street2, string? postalCode, string? city, string? region, string expected)
    {
        // [SCENARIO] BA20 (guards SM12): decision 6 is for buyers only, so the third seller repeats its city, and the
        // company's country is never printed.
        Assert.Equal(expected, ReadSeller(new PostalAddress(street, street2, postalCode, city, region)).AddressLine);
    }

    [Fact]
    public void Property_the_sellers_line_is_the_tests_own_join_without_a_country()
    {
        // [INVARIANT] A, for any company details (their street is required).
        BuyerAddressModel.AnyBuyer(Country, Abroad).Where(b => b.Address is not null).Sample(
            b => Assert.Equal(
                BuyerAddressModel.Join(b.Address, b.Street2, b.PostalCode, b.City, b.Region),
                ReadSeller(new PostalAddress(b.Address!, b.Street2, b.PostalCode, b.City, b.Region)).AddressLine),
            iter: 200);
    }

    // --- BA32: explain cites the address the document prints --------------------------------------------------------------------

    [Theory]
    [InlineData("Main street 5", "Main street 5, 10117 Capital", "Main street 5, 10117 Capital")]
    [InlineData("Main street 5, Capital", null, "Main street 5, Capital")]
    [InlineData(null, "10117 Capital", "10117 Capital")]
    public void BA32_the_address_fact_is_the_printed_line_or_the_address_as_entered(string? address, string? printed, string expected)
    {
        // [SCENARIO] BA32, on the facts themselves. The third is BA10's buyer: it has no address text, only a line.
        var snapshot = new PartySnapshot("Acme Ltd", "10000001", null, address, 3, "10117", "Capital", Country, PrintedAddress: printed);

        var fact = Assert.Single(PartySnapshotFacts.Of(snapshot, Document), f => f.Code == PartySnapshotFacts.Address);

        Assert.Equal((expected, Document.ToString(), 1), (fact.Value, fact.Source.ToString(), PartySnapshotFacts.Of(snapshot, Document).Count(f => f.Value == expected)));
    }

    [Fact]
    public void BA32_a_snapshot_without_any_address_gives_no_address_fact() =>
        Assert.DoesNotContain(PartySnapshotFacts.Of(new PartySnapshot("Acme Ltd", null, null, null, 1), Document), f => f.Code == PartySnapshotFacts.Address);
}
