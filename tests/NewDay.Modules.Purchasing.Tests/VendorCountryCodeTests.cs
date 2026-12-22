using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using NewDay.Localization.EE;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>Spec <c>docs/specs/slice-4/parties.md</c> section 8 (#903), vendors: P59-P63 as P64.</summary>
public sealed class VendorCountryCodeTests
{
    private static readonly Guid VendorX = new("00000000-0000-4000-8000-00000000f0f3");

    private static readonly StreamId C = PurchaseStreams.Vendor(Company, VendorV);

    private static InMemoryKernel Books(params IModule[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), .. more]));
        Ok(kernel, NewCompany());
        Ok(kernel, ApplyPack());
        return kernel;
    }

    private static CreateVendor New(Guid id, string name, string? country = null) =>
        new(Id(), id, name, EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic, CountryCode: country);

    private static VendorState StateOf(InMemoryKernel kernel, StreamId stream) => kernel.State<VendorState>(stream)!;

    private static void Ok(InMemoryKernel kernel, Command command)
    {
        var plan = CommandPlan.Of(command);
        Assert.Empty(kernel.Simulate(TestContexts.Default, plan).Errors);
        var result = kernel.Execute(TestContexts.Default, plan);
        Assert.True(result.Committed, $"Must commit, but got {Json(result.Errors)}");
    }

    private static TypedError Refused(InMemoryKernel kernel, string code, string field, Command command)
    {
        var (versions, numbers) = (kernel.RecordVersions.Count, Json(kernel.NumberSeries()));
        var plan = CommandPlan.Of(command);
        var simulated = Assert.Single(kernel.Simulate(TestContexts.Default, plan).Errors);
        var error = Assert.Single(kernel.Execute(TestContexts.Default, plan).Errors);
        Assert.Equal((code, field), (error.Code, error.Field));
        Assert.Equal(simulated, error);
        Assert.Equal((versions, numbers), (kernel.RecordVersions.Count, Json(kernel.NumberSeries())));
        return error;
    }

    /// <summary>A kernel with vendor C and the country it was stored with before the check, version 2.</summary>
    private static InMemoryKernel StoredWith(string country, params IModule[] more)
    {
        var kernel = Books(more);
        Ok(kernel, New(VendorV, "Alfa"));
        return kernel.SeedRecord(C, StateOf(kernel, C) with { CountryCode = country, Version = 2 });
    }

    private static async Task<VendorListRow[]> ListAsync(InMemoryKernel kernel, string? unknown = null)
    {
        var filters = unknown is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["unknownCountry"] = unknown };
        var page = await Assert.Single(kernel.Catalog.Queries, q => q.Name == PurchaseReadNames.VendorList)
            .Read(PagedReadProbe.Scope(kernel, kernel), new QueryRequest(filters, null, 10), TestContext.Current.CancellationToken);
        return [.. page.Rows.Cast<VendorListRow>()];
    }

    [Theory]
    [InlineData("UK", "GB")]
    [InlineData("el", "GR")]
    [InlineData("XI", "GB")]
    [InlineData("XX", null)]
    public void P59_a_code_no_country_has_is_refused_with_the_right_one_when_it_is_known(string country, string? instead)
    {
        var error = Refused(Books(), PurchaseErrors.VendorInvalidCountryCode, "countryCode", New(VendorV, "Alfa", country));

        Assert.Equal(("iso-3166-alpha-2", instead), (error.Rule, error.Args?.GetValueOrDefault("instead")));
    }

    [Theory]
    [InlineData("gb", "GB")]
    [InlineData("XK", "XK")]
    public void P59_a_known_code_is_saved_in_upper_case(string country, string stored)
    {
        var kernel = Books();

        Ok(kernel, New(VendorV, "Alfa", country));

        Assert.Equal(stored, StateOf(kernel, C).CountryCode);
    }

    [Fact]
    public void P60_a_stored_code_may_be_saved_again_but_not_entered_anew()
    {
        var kernel = StoredWith("UK");

        Ok(kernel, new UpdateVendor(Id(), VendorV, Name: "Alfa Ltd"));
        Ok(kernel, new UpdateVendor(Id(), VendorV, City: Optional.Of("London"), CountryCode: Optional.Of("uk")));
        Assert.Equal(("Alfa Ltd", "London", "UK"), (StateOf(kernel, C).Name, StateOf(kernel, C).City, StateOf(kernel, C).CountryCode));

        Refused(kernel, PurchaseErrors.VendorInvalidCountryCode, "countryCode", new UpdateVendor(Id(), VendorV, CountryCode: Optional.Of("EL")));
        Ok(kernel, new UpdateVendor(Id(), VendorV, CountryCode: Optional.Of("GB")));
        Refused(kernel, PurchaseErrors.VendorInvalidCountryCode, "countryCode", new UpdateVendor(Id(), VendorV, CountryCode: Optional.Of("UK")));
        Assert.Equal("GB", StateOf(kernel, C).CountryCode);
    }

    [Fact]
    public void P61_an_old_version_is_restored_with_its_code()
    {
        var kernel = StoredWith("UK");
        Ok(kernel, new UpdateVendor(Id(), VendorV, CountryCode: Optional.Of("GB")));

        Ok(kernel, new RestoreVendorVersion(Id(), VendorV, 2));

        Assert.Equal("UK", StateOf(kernel, C).CountryCode);
    }

    [Fact]
    public async Task P62_the_list_shows_and_finds_the_codes_that_are_not_known()
    {
        var kernel = StoredWith("UK");
        Ok(kernel, New(VendorW, "Beta", "GB"));
        Ok(kernel, New(VendorX, "Gamma"));

        Assert.Equal([("Alfa", "UK", true), ("Beta", "GB", false), ("Gamma", null, false)], (await ListAsync(kernel)).Select(r => (r.Name, r.CountryCode, r.UnknownCountry)));
        Assert.Equal(["Alfa"], (await ListAsync(kernel, "true")).Select(r => r.Name));
        Assert.Equal(["Beta", "Gamma"], (await ListAsync(kernel, "false")).Select(r => r.Name));
    }

    [Fact]
    public async Task P63_a_code_a_module_adds_is_known()
    {
        var kernel = Books(new MadeUpCountries("XX"));

        Ok(kernel, New(VendorV, "Alfa", "xx"));

        Assert.Equal([("XX", false)], (await ListAsync(kernel)).Select(r => (r.CountryCode, r.UnknownCountry)));
    }
}
