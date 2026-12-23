using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>Spec <c>docs/specs/slice-4/parties.md</c> P67 (#1014): the forms learn from the contracts that a country is picked, and from which lookup.</summary>
public sealed class CountryLookupContractTests
{
    private static readonly Lazy<ContractSet> Shipped = new(() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())));

    [Theory]
    [InlineData("company.create", "country")]
    [InlineData("company.set-country", "country")]
    [InlineData("customer.create", "countryCode")]
    [InlineData("customer.update", "countryCode")]
    [InlineData("vendor.create", "countryCode")]
    [InlineData("vendor.update", "countryCode")]
    public void P67_the_country_is_a_reference_to_the_country_lookup(string command, string member)
    {
        var fields = Arr(Arr(Shipped.Value.ToUiMetadata()["commands"]).Select(Obj).Single(c => Str(c["name"]) == command)["fields"]).Select(Obj);

        Assert.Equal("country", Str(fields.Single(f => Str(f["path"]) == member)["reference"]));
    }

    [Fact]
    public void P67_only_the_country_lookup_says_that_its_options_are_region_codes()
    {
        var lookups = Arr(Shipped.Value.ToUiMetadata()["lookups"]).Select(Obj).Where(l => l.ContainsKey("codesOf"));

        var country = Assert.Single(lookups);
        Assert.Equal(("country", "region"), (Str(country["entity"]), Str(country["codesOf"])));
    }

    [Fact]
    public void P66_only_the_country_lookup_says_that_it_holds_no_company_data()
    {
        // A lookup is answered without a company only by its own word; a new one that says so is added here on purpose.
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());

        Assert.Equal(["country"], catalog.Lookups.Where(l => l.HoldsNoCompanyData).Select(l => l.Entity));
        Assert.False(new LookupDefinition("other", (_, _, _, _) => Task.FromResult<IReadOnlyList<LookupOption>>([])) { CodesOf = "region" }.HoldsNoCompanyData);
    }
}
