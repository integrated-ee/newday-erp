namespace NewDay.Modules.Finance;

/// <summary>The address line a document prints for a buyer (spec docs/specs/invoice-logo-and-address.md decisions A3, A6 and A7). Pure.</summary>
public static class BuyerAddresses // stub for tests (#503)
{
    /// <summary>
    /// The line a document prints for a buyer, or null when <paramref name="address"/> alone is printed: it is the only
    /// address value, or it already holds the others.
    /// </summary>
    /// <param name="address">The customer's address: the street line, or an old address in one text.</param>
    /// <param name="street2">The second address line, or null.</param>
    /// <param name="postalCode">The postal code, or null.</param>
    /// <param name="city">The city, or null.</param>
    /// <param name="region">The region, or null.</param>
    /// <param name="countryCode">The customer's country, or null.</param>
    /// <param name="companyCountry">The company's country: decides whether the address is foreign.</param>
    public static string? Printed(
        string? address, string? street2, string? postalCode, string? city, string? region, string? countryCode, string companyCountry) =>
        throw new NotImplementedException();
}
