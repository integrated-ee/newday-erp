using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>Spec <c>docs/specs/slice-4/parties.md</c> section 8 (#903): the list of country codes, what modules may add, and P65.</summary>
public sealed class CountryCodesTests
{
    [Fact]
    public void The_list_has_the_249_codes_of_iso_3166_and_the_one_in_common_use()
    {
        Assert.Equal(250, CountryCodes.All.Count);
        Assert.Equal(CountryCodes.All.Distinct().Order(StringComparer.Ordinal), CountryCodes.All);
        Assert.All(CountryCodes.All, c => Assert.Matches("^[A-Z]{2}$", c));
        Assert.All(["GB", "GR", "US", "NZ", "XK"], c => Assert.True(CountryCodes.Contains(c), c));
        Assert.All(["UK", "EL", "XX", "EU", "gb", "", "GBR"], c => Assert.False(CountryCodes.Contains(c), c));
    }

    [Theory]
    [InlineData("UK", "GB")]
    [InlineData("el", "GR")]
    [InlineData("gb", "GB")]
    [InlineData("GB", null)]
    [InlineData("XX", null)]
    public void The_code_meant_by_another_spelling_is_known(string given, string? instead) =>
        Assert.Equal(instead, CountryCodes.Instead(given));

    [Theory]
    [InlineData("UK", "GB")]
    [InlineData("nz", "NZ")]
    [InlineData("XX", null)]
    [InlineData("", null)]
    public void P65_a_company_in_no_known_country_is_refused_with_the_right_code_when_there_is_one(string country, string? instead)
    {
        var result = Scenario.For(new FinanceModule()).When(NewCompany(country)).ThenRefused(FinanceErrors.CompanyCountryInvalid, "country");

        var error = Error(result, FinanceErrors.CompanyCountryInvalid);
        Assert.Equal(("country-code", instead), (error.Rule, error.Args?.GetValueOrDefault("instead")));
    }

    [Fact]
    public void P65_a_company_in_a_country_a_module_adds_is_created()
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries("XX"), new More("YY"));

        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(NewCompany("XX"))).Committed);
        Assert.Equal("XX", kernel.State<CompanyState>(FinanceStreams.Company(Company))!.Country);
    }

    [Fact]
    public void A_module_can_only_add_to_the_codes_before_it()
    {
        var one = new MadeUpCountries.Adding("XX").Provide(new CountryCodesRequest(Company), Nothing(), null!);
        var two = new MadeUpCountries.Adding("YY").Provide(new CountryCodesRequest(Company), one, null!);

        Assert.True(two.Contains("XX") && two.Contains("YY"));
        Assert.False(one.Contains("YY"));
        // Nothing outside the core makes one that lacks the codes before it: no public constructor, empty value or removal.
        Assert.Empty(typeof(AddedCountryCodes).GetConstructors());
        Assert.Empty(typeof(AddedCountryCodes).GetProperties());
        Assert.Throws<ArgumentException>(() => two.With("ZZ", "xy"));
        Assert.Throws<ArgumentException>(() => two.With("XYZ"));
    }

    private static AddedCountryCodes Nothing() => CountryCodes.Added.Initial(new CountryCodesRequest(Company));

    private sealed class More(string code) : IModule
    {
        public string Name => "testcountries-more";

        public void Register(IModuleBuilder builder) => builder.Provide(CountryCodes.Added, new MadeUpCountries.Adding(code));
    }
}
