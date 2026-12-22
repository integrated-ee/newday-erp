namespace NewDay.Modules.Finance;

/// <summary>
/// The address line a document prints for a buyer (spec docs/specs/invoice-logo-and-address.md decisions A3, A6 and A7).
/// The posting composes it once and keeps it in <see cref="PartySnapshot.PrintedAddress"/>, so neither a later change of
/// the customer nor of this rule changes an issued document. Pure.
/// </summary>
public static class BuyerAddresses
{
    /// <summary>
    /// The line a document prints for a buyer, or null when <paramref name="address"/> alone is printed: it is the only
    /// address value, or it already holds the others. The order is the seller's (<see cref="CompanySellers.AddressLine"/>),
    /// followed by the country code of an address abroad.
    /// </summary>
    /// <param name="address">The customer's address: the street line, or an old address in one text.</param>
    /// <param name="street2">The second address line, or null.</param>
    /// <param name="postalCode">The postal code, or null.</param>
    /// <param name="city">The city, or null.</param>
    /// <param name="region">The region, or null.</param>
    /// <param name="countryCode">The customer's country, or null.</param>
    /// <param name="companyCountry">The company's country: decides whether the address is foreign.</param>
    public static string? Printed(
        string? address, string? street2, string? postalCode, string? city, string? region, string? countryCode, string companyCountry)
    {
        if (IsComplete(address, street2, postalCode, city, region))
        {
            return null;
        }

        var line = CompanySellers.AddressLine(new PostalAddress(address ?? string.Empty, street2, postalCode, city, region));
        return string.IsNullOrWhiteSpace(countryCode) || string.Equals(countryCode, companyCountry, StringComparison.Ordinal)
            ? line
            : $"{line}, {countryCode}";
    }

    /// <summary>
    /// True when every part that has a value stands in <paramref name="address"/> as whole pieces between commas, ignoring
    /// case; the postal code and the city also count together, as "postal code city" (decision A6). So it is true when there
    /// is no other part. A comparison only: nothing is parsed out of the text.
    /// </summary>
    private static bool IsComplete(string? address, string? street2, string? postalCode, string? city, string? region)
    {
        var there = Pieces(address).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Stands(street2)
            && Stands(region)
            && ((Stands(postalCode) && Stands(city)) || Stands($"{postalCode?.Trim()} {city?.Trim()}"));

        bool Stands(string? value) => Pieces(value).All(there.Contains);
    }

    /// <summary>The pieces of a text between commas, trimmed; empty ones are left out.</summary>
    private static string[] Pieces(string? text) =>
        (text ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}
