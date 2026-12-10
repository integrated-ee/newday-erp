using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EU;

/// <summary>
/// A party's VAT treatment from its VAT number's prefix (spec slice-3/tax-returns K57): the company's own country →
/// domestic; another EU member state (Greece writes <c>EL</c>) → eu; any other two-letter prefix → non-eu; no number →
/// none. Case and surrounding spaces are ignored. The EU localization answers <see cref="TaxSlots.PartyTreatment"/> with it.
/// </summary>
public static class EuVatNumbers
{
    /// <summary>The VAT number prefixes of the member states of the union: the ISO country code, except Greece's <c>EL</c>.</summary>
    public static IReadOnlySet<string> MemberStatePrefixes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "AT", "BE", "BG", "CY", "CZ", "DE", "DK", "EE", "EL", "ES", "FI", "FR", "HR", "HU", "IE", "IT", "LT", "LU", "LV", "MT", "NL", "PL", "PT",
        "RO", "SE", "SI", "SK",
    };

    /// <summary>The treatment of a party with this VAT number for a company in <paramref name="companyCountry"/>.</summary>
    /// <param name="companyCountry">The company's ISO 3166-1 alpha-2 country code.</param>
    /// <param name="vatNumber">The party's VAT number, or null.</param>
    public static PartyVatTreatment? Treatment(string? companyCountry, string? vatNumber)
    {
        var number = vatNumber?.Trim();
        if (number is not { Length: >= 2 } || !char.IsAsciiLetter(number[0]) || !char.IsAsciiLetter(number[1]))
        {
            return null;
        }

        var prefix = number[..2].ToUpperInvariant();
        if (prefix == OwnPrefix(companyCountry))
        {
            return PartyVatTreatment.Domestic;
        }

        return MemberStatePrefixes.Contains(prefix) ? PartyVatTreatment.Eu : PartyVatTreatment.NonEu;
    }

    /// <summary>The VAT number prefix of a country: its code, Greece's <c>EL</c>.</summary>
    private static string? OwnPrefix(string? country) => country?.Trim().ToUpperInvariant() switch
    {
        null or "" => null,
        "GR" => "EL",
        var code => code,
    };

    /// <summary>Answers <see cref="TaxSlots.PartyTreatment"/> from the VAT number, when no earlier provider did.</summary>
    internal sealed class Provider : IChainedProvider<PartyTreatmentRequest, PartyVatTreatment?>
    {
        public PartyVatTreatment? Provide(PartyTreatmentRequest request, PartyVatTreatment? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return previous ?? Treatment(request.CompanyCountry, request.VatNumber);
        }
    }
}
