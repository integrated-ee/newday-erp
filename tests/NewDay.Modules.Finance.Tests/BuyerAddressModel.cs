using CsCheck;

namespace NewDay.Modules.Finance.Tests;

/// <summary>The address values of a buyer, as its record and its posted snapshot hold them.</summary>
/// <param name="Address">The street line, or an old address in one text.</param>
/// <param name="Street2">The second address line.</param>
/// <param name="PostalCode">The postal code.</param>
/// <param name="City">The city.</param>
/// <param name="Region">The region.</param>
/// <param name="CountryCode">The country.</param>
internal sealed record BuyerParts(string? Address, string? Street2 = null, string? PostalCode = null, string? City = null, string? Region = null, string? CountryCode = null)
{
    /// <summary>True for a buyer whose only address value is <see cref="Address"/> ("one-text customer" of the spec), or that has none.</summary>
    public bool OneText => (Street2, PostalCode, City, Region, CountryCode) == (null, null, null, null, null);
}

/// <summary>
/// The tests' own statement of the address line a document prints for a buyer, written from
/// docs/specs/invoice-logo-and-address.md increment A, decisions 3, 6 and 7. An expected value in a test comes from here
/// or is written out; it never comes from the product's <c>CompanySellers.AddressLine</c> or <c>BuyerAddresses</c>
/// (the spec's <i>Invariants (A)</i>). The sales and documents tests link this file.
/// </summary>
internal static class BuyerAddressModel
{
    /// <summary>Decision 3: street, street 2, "postal code city", region; blank parts left out; joined by a comma and a space.</summary>
    public static string Join(string? street, string? street2, string? postalCode, string? city, string? region) =>
        string.Join(", ", NonBlank(street, street2, Town(postalCode, city), region));

    /// <summary>
    /// Decision 6: the address text is complete when every part that has a value stands in it as whole pieces between
    /// commas, ignoring case; the postal code and the city also count together, as the pieces of "postal code city".
    /// With no parts there is nothing to look for, so it is complete.
    /// </summary>
    public static bool IsComplete(BuyerParts b)
    {
        var there = Pieces(b.Address);
        bool Stands(string? value) => Pieces(value).All(piece => there.Contains(piece, StringComparer.OrdinalIgnoreCase));
        return Stands(b.Street2) && Stands(b.Region) && ((Stands(b.PostalCode) && Stands(b.City)) || Stands(Town(b.PostalCode, b.City)));
    }

    /// <summary>The composed line, or null when the address text alone is printed. Decision 7: a foreign country's code comes last.</summary>
    /// <param name="b">The buyer's values.</param>
    /// <param name="companyCountry">The company's country.</param>
    public static string? Printed(BuyerParts b, string companyCountry)
    {
        if (IsComplete(b))
        {
            return null;
        }

        var line = Join(b.Address, b.Street2, b.PostalCode, b.City, b.Region);
        return b.CountryCode is null || b.CountryCode == companyCountry ? line : line + ", " + b.CountryCode;
    }

    /// <summary>The non-blank pieces of a text between commas, trimmed.</summary>
    public static IReadOnlyList<string> Pieces(string? text) => [.. (text ?? "").Split(',').Select(p => p.Trim()).Where(p => p.Length > 0)];

    /// <summary>The pieces of every part besides the country: what a reader must find in the printed text, whatever the rule decided.</summary>
    public static IReadOnlyList<string> AllPieces(BuyerParts b) => [.. new[] { b.Address, b.Street2, b.PostalCode, b.City, b.Region }.SelectMany(Pieces)];

    /// <summary>
    /// Buyers of every kind: each part there or not, and an address text that repeats none, some or all of the other
    /// parts, together or apart, in either order, in any letter case, with or without commas between them; one in five has
    /// its address text only.
    /// </summary>
    /// <param name="home">The company's country, which is never printed.</param>
    /// <param name="abroad">Another country.</param>
    public static Gen<BuyerParts> AnyBuyer(string home, string abroad)
    {
        var withParts =
            from street in Gen.OneOf<string?>(null, "Main street 5", "Capital road 5", "Main street 5 Capital")
            from street2 in Gen.OneOf<string?>(null, null, "Unit B", "Unit B, Door 7")
            from postalCode in Gen.OneOf<string?>(null, "10117")
            from city in Gen.OneOf<string?>(null, "Capital", "Riverside, Hill Parish")
            from region in Gen.OneOf<string?>(null, "North County")
            from country in Gen.OneOf<string?>(null, home, abroad)
            from repeated in Gen.OneOf(Gen.Const(0), Gen.Const(0b1111), Gen.Int[0, 0b11111])
            from townApart in Gen.Bool
            from casing in Gen.Int[0, 2]
            from separator in Gen.OneOf(", ", ",", " , ")
            from streetLast in Gen.Bool
            select new BuyerParts(OldText(street, street2, postalCode, city, region, repeated, townApart, casing, separator, streetLast), street2, postalCode, city, region, country);
        return Gen.Frequency((4, withParts), (1, withParts.Select(b => new BuyerParts(b.Address))));
    }

    private static string? Town(string? postalCode, string? city)
    {
        var town = string.Join(' ', NonBlank(postalCode, city));
        return town.Length == 0 ? null : town;
    }

    private static IEnumerable<string> NonBlank(params string?[] parts) => parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!);

    /// <summary>An address text holding the street and the parts whose bit is set (1 street 2, 2 postal code, 4 city, 8 region, 16 only the city's first piece).</summary>
    private static string? OldText(string? street, string? street2, string? postalCode, string? city, string? region, int repeated, bool townApart, int casing, string separator, bool streetLast)
    {
        string? If(int bit, string? value) => (repeated & bit) == 0 ? null : value;
        var code = If(2, postalCode);
        var town = (repeated & 16) == 0 ? If(4, city) : city?.Split(',')[0];
        IEnumerable<string> old = NonBlank([If(1, street2), .. townApart ? new[] { code, town } : [Town(code, town)], If(8, region)]);
        old = streetLast ? old.Concat(NonBlank(street)) : NonBlank(street).Concat(old);
        var text = string.Join(separator, old);
        text = casing switch { 1 => text.ToUpperInvariant(), 2 => text.ToLowerInvariant(), _ => text };
        return text.Length == 0 ? null : text;
    }
}
