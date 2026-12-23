using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>Spec <c>docs/specs/slice-4/parties.md</c> section 8 (#903), customers: P59-P63.</summary>
public sealed class CustomerCountryCodeTests
{
    private static InMemoryKernel Books(params IModule[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), .. more]));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack());
        return kernel;
    }

    private static CreateCustomer New(Guid id, string name, string? country = null) => Customer(id, name, countryCode: country);

    /// <summary>A kernel with customer C and the country it was stored with before the check, version 2.</summary>
    private static InMemoryKernel StoredWith(string country, params IModule[] more)
    {
        var kernel = Books(more);
        Ok(kernel, New(CustomerC, "Alfa"));
        return kernel.SeedRecord(C, StateOf(kernel, C) with { CountryCode = country, Version = 2 });
    }

    private static async Task<CustomerListRow[]> ListAsync(InMemoryKernel kernel, string? unknown = null)
    {
        var filters = unknown is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["unknownCountry"] = unknown };
        var page = await Assert.Single(kernel.Catalog.Queries, q => q.Name == SalesReadNames.CustomerList)
            .Read(PagedReadProbe.Scope(kernel, kernel), new QueryRequest(filters, null, 10), TestContext.Current.CancellationToken);
        return [.. page.Rows.Cast<CustomerListRow>()];
    }

    [Theory]
    [InlineData("UK", "GB")]
    [InlineData("el", "GR")]
    [InlineData("XI", "GB")]
    [InlineData("XX", null)]
    public void P59_a_code_no_country_has_is_refused_with_the_right_one_when_it_is_known(string country, string? instead)
    {
        var error = Refused(Books(), SalesErrors.CustomerInvalidCountryCode, "countryCode", New(CustomerC, "Alfa", country));

        Assert.Equal(("iso-3166-alpha-2", instead), (error.Rule, error.Args?.GetValueOrDefault("instead")));
    }

    [Theory]
    [InlineData("gb", "GB")]
    [InlineData("XK", "XK")]
    public void P59_a_known_code_is_saved_in_upper_case(string country, string stored)
    {
        var kernel = Books();

        Ok(kernel, New(CustomerC, "Alfa", country));

        Assert.Equal(stored, StateOf(kernel, C).CountryCode);
    }

    [Fact]
    public void P60_a_stored_code_may_be_saved_again_but_not_entered_anew()
    {
        var kernel = StoredWith("UK");

        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Name: "Alfa Ltd"));
        Ok(kernel, new UpdateCustomer(Id(), CustomerC, City: Optional.Of("London"), CountryCode: Optional.Of("uk")));
        Assert.Equal(("Alfa Ltd", "London", "UK"), (StateOf(kernel, C).Name, StateOf(kernel, C).City, StateOf(kernel, C).CountryCode));

        Refused(kernel, SalesErrors.CustomerInvalidCountryCode, "countryCode", new UpdateCustomer(Id(), CustomerC, CountryCode: Optional.Of("EL")));
        Ok(kernel, new UpdateCustomer(Id(), CustomerC, CountryCode: Optional.Of("GB")));
        Refused(kernel, SalesErrors.CustomerInvalidCountryCode, "countryCode", new UpdateCustomer(Id(), CustomerC, CountryCode: Optional.Of("UK")));
        Assert.Equal("GB", StateOf(kernel, C).CountryCode);
    }

    [Fact]
    public void P61_an_old_version_is_restored_with_its_code()
    {
        var kernel = StoredWith("UK");
        Ok(kernel, new UpdateCustomer(Id(), CustomerC, CountryCode: Optional.Of("GB")));

        Ok(kernel, new RestoreCustomerVersion(Id(), CustomerC, 2));

        Assert.Equal("UK", StateOf(kernel, C).CountryCode);
    }

    [Fact]
    public async Task P62_the_list_shows_and_finds_the_codes_that_are_not_known()
    {
        var kernel = StoredWith("UK");
        Ok(kernel, New(CustomerD, "Beta", "GB"));
        Ok(kernel, New(CustomerE, "Gamma"));

        Assert.Equal([("Alfa", "UK", true), ("Beta", "GB", false), ("Gamma", null, false)], (await ListAsync(kernel)).Select(r => (r.Name, r.CountryCode, r.UnknownCountry)));
        Assert.Equal(["Alfa"], (await ListAsync(kernel, "true")).Select(r => r.Name));
        Assert.Equal(["Beta", "Gamma"], (await ListAsync(kernel, "false")).Select(r => r.Name));
    }

    [Fact]
    public async Task P63_a_code_a_module_adds_is_known()
    {
        var kernel = Books(new MadeUpCountries("XX"));

        Ok(kernel, New(CustomerC, "Alfa", "xx"));

        Assert.Equal([("XX", false)], (await ListAsync(kernel)).Select(r => (r.CountryCode, r.UnknownCountry)));
    }

    [Fact]
    public async Task The_list_asks_the_modules_only_when_a_code_is_not_on_the_list()
    {
        var kernel = Books(new MadeUpCountries("XX"));
        Ok(kernel, New(CustomerC, "Alfa", "GB"));
        Ok(kernel, New(CustomerD, "Beta"));
        var reads = new CountingReads(kernel);

        await ReadAsync(kernel, reads);
        Assert.Equal(0, reads.Count);

        Ok(kernel, New(CustomerE, "Gamma", "XX"));
        Assert.All(await ReadAsync(kernel, reads), r => Assert.False(r.UnknownCountry));
        Assert.Equal(1, reads.Count);
    }

    private static async Task<CustomerListRow[]> ReadAsync(InMemoryKernel kernel, ICommittedReads reads)
    {
        var page = await Assert.Single(kernel.Catalog.Queries, q => q.Name == SalesReadNames.CustomerList)
            .Read(PagedReadProbe.Scope(kernel, kernel) with { Committed = reads }, new QueryRequest(new Dictionary<string, string>(), null, 10), TestContext.Current.CancellationToken);
        return [.. page.Rows.Cast<CustomerListRow>()];
    }

    private sealed class CountingReads(ICommittedReads inner) : ICommittedReads
    {
        public int Count { get; private set; }

        public Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default)
        {
            Count++;
            return inner.ReadCommittedAsync(context, read, cancellationToken);
        }
    }
}
