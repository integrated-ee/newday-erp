using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// The customers of <c>docs/specs/invoice-logo-and-address.md</c> increment A (#503): the spec's values, and customer C
/// created with or moved to any <see cref="BuyerParts"/>. What a document must print comes from the spec's text or from
/// <see cref="BuyerAddressModel"/>, never from the product.
/// </summary>
internal static class BuyerAddressKit
{
    /// <summary>The country of the company of these tests (<see cref="NewCompany"/>): never printed.</summary>
    public const string Home = "EE";

    /// <summary>Another country.</summary>
    public const string Abroad = "FI";

    /// <summary>The spec's C-full.</summary>
    public static readonly BuyerParts CFull = new("Näite tee 1", null, "10111", "Näidise küla, Näidise vald", "Harju maakond", Home);

    /// <summary>What a document prints for <see cref="CFull"/> (BA6).</summary>
    public const string CFullLine = "Näite tee 1, 10111 Näidise küla, Näidise vald, Harju maakond";

    /// <summary>C-full with a second address line (BA8).</summary>
    public static readonly BuyerParts CFullStreet2 = CFull with { Street2 = "Korpus B" };

    /// <summary>What a document prints for <see cref="CFullStreet2"/>.</summary>
    public const string CFullStreet2Line = "Näite tee 1, Korpus B, 10111 Näidise küla, Näidise vald, Harju maakond";

    /// <summary>Another address, with every part.</summary>
    public static readonly BuyerParts Moved = new("Uus tee 7", "Korrus 2", "50090", "Tartu", "Tartu maakond", Home);

    /// <summary>What a document prints for <see cref="Moved"/>.</summary>
    public const string MovedLine = "Uus tee 7, Korrus 2, 50090 Tartu, Tartu maakond";

    /// <summary>The numbers of customer C; a customer abroad has none here, as the pack checks numbers by country.</summary>
    private static (string? Registration, string? Vat) Numbers(BuyerParts b) =>
        b.CountryCode is null or Home ? ("10000001", "EE100000001") : (null, null);

    /// <summary>Creates customer C (unless given) with these address values.</summary>
    public static CreateCustomer Create(BuyerParts b, Guid? id = null) =>
        Customer(id ?? CustomerC, CustomerName, Numbers(b).Registration, Numbers(b).Vat, b.Address, postalCode: b.PostalCode, city: b.City, countryCode: b.CountryCode)
            with { Street2 = b.Street2, Region = b.Region };

    /// <summary>Gives customer C (unless given) exactly these address values: a part that is null is cleared.</summary>
    public static UpdateCustomer Move(BuyerParts to, Guid? id = null) => new(
        Id(),
        id ?? CustomerC,
        Address: Set(to.Address),
        PostalCode: Set(to.PostalCode),
        City: Set(to.City),
        CountryCode: Set(to.CountryCode),
        Street2: Set(to.Street2),
        Region: Set(to.Region));

    /// <summary>The address values the customer's record holds.</summary>
    public static BuyerParts PartsOf(CustomerState c) => new(c.Address, c.Street2, c.PostalCode, c.City, c.Region, c.CountryCode);

    /// <summary>The snapshot a posting must take from customer C holding <paramref name="b"/> at <paramref name="version"/>.</summary>
    public static PartySnapshot Snapshot(BuyerParts b, long version, string? printedAddress) => new(
        CustomerName, Numbers(b).Registration, Numbers(b).Vat, b.Address, version, b.PostalCode, b.City, b.CountryCode, null, b.Street2, b.Region, printedAddress);

    /// <summary>The one event of this type the commands posted.</summary>
    public static TEvent Posted<TEvent>(ExecutionResult result)
        where TEvent : Event =>
        Assert.Single(result.Events.Select(e => e.Event).OfType<TEvent>());

    private static Optional<string?> Set(string? value) => value is null ? Optional.Clear<string?>() : Optional.Of(value);
}
