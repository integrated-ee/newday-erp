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
        Assert.All(["UK", "EL", "XI", "XX", "EU", "gb", "", "GBR"], c => Assert.False(CountryCodes.Contains(c), c));
    }

    [Theory]
    [InlineData("UK", "GB")]
    [InlineData("el", "GR")]
    [InlineData("XI", "GB")]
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
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries("XX"));

        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(NewCompany("XX"))).Committed);
        Assert.Equal("XX", kernel.State<CompanyState>(FinanceStreams.Company(Company))!.Country);
    }

    [Fact]
    public void The_codes_of_every_module_count_whatever_another_module_returns()
    {
        // The core unites them: null, or a module that returns only its own, takes nothing away; what is no code is ignored.
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries("XX"), new Other(["YY", "xq", "XYZ"]), new Other(null, "testcountries-none"));

        Assert.True(Refusal("XX") is null && Refusal("YY") is null && Refusal("NZ") is null);
        Assert.All(["XQ", "xq", "XYZ", "ZZ"], c => Assert.Equal(FinanceErrors.CompanyCountryInvalid, Refusal(c)));

        string? Refusal(string country) => kernel.Simulate(TestContexts.Default, CommandPlan.Of(NewCompany(country))).Errors.SingleOrDefault()?.Code;
    }

    [Fact]
    public async Task P66_the_country_lookup_gives_every_code_once_with_those_modules_add_and_no_names()
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries("XX", "NZ"));
        var lookup = Assert.Single(kernel.Catalog.Lookups, l => l.Entity == FinanceReadNames.Country);
        var scope = new ReadScope(TestContexts.Default.Tenant, new CompanyId(Guid.Empty), kernel, kernel, null!) { Committed = kernel };

        var all = await lookup.Search(scope, "", int.MaxValue, TestContext.Current.CancellationToken);
        var found = await lookup.Search(scope, "x", 100, TestContext.Current.CancellationToken);

        Assert.Equal("region", lookup.CodesOf);
        Assert.Equal(CountryCodes.All.Append("XX").Order(StringComparer.Ordinal), all.Select(o => o.Id));
        Assert.All(all, o => Assert.Equal((o.Id, null), (o.Label, o.Detail)));
        Assert.Equal(["XK", "XX"], found.Select(o => o.Id));
    }

    private sealed class Other(IReadOnlyCollection<string>? codes, string name = "testcountries-other") : IModule, ICountryCodeProvider
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => builder.AddCountryCodes(this);

        public IReadOnlyCollection<string>? Codes(CountryCodesRequest request, IReadContext reads) => codes;
    }
}
