using NewDay.Kernel;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Adds country codes that no country has to the known ones (<see cref="CountryCodes.AddCountryCodes"/>), as a country module may: the
/// core must work for any country, so its tests name none (#903). XX, YY, XQ and ZZ, or <paramref name="codes"/>.
/// </summary>
/// <param name="codes">The codes; none for the four.</param>
public sealed class MadeUpCountries(params string[] codes) : IModule
{
    public string Name => "testcountries";

    public void Register(IModuleBuilder builder) => builder.AddCountryCodes(new Adding(codes is [] ? ["XX", "YY", "XQ", "ZZ"] : codes));

    /// <summary>The codes, for a test module that adds its own.</summary>
    /// <param name="codes">The codes.</param>
    public sealed class Adding(params string[] codes) : ICountryCodeProvider
    {
        public IReadOnlyCollection<string> Codes(CountryCodesRequest request, IReadContext reads) => codes;
    }
}
