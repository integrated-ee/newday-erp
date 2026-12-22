using NewDay.Kernel;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Adds country codes that no country has to the known ones (<see cref="CountryCodes.Added"/>), as a country module may: the
/// core must work for any country, so its tests name none (#903). XX, YY, XQ and ZZ, or <paramref name="codes"/>.
/// </summary>
/// <param name="codes">The codes; none for the four.</param>
public sealed class MadeUpCountries(params string[] codes) : IModule
{
    public string Name => "testcountries";

    public void Register(IModuleBuilder builder) => builder.Provide(CountryCodes.Added, new Adding(codes is [] ? ["XX", "YY", "XQ", "ZZ"] : codes));

    /// <summary>One step of the slot, for a test module that adds its own code.</summary>
    /// <param name="codes">The codes.</param>
    public sealed class Adding(params string[] codes) : IChainedProvider<CountryCodesRequest, AddedCountryCodes>
    {
        public AddedCountryCodes Provide(CountryCodesRequest request, AddedCountryCodes previous, IReadContext reads) => previous.With(codes);
    }
}
