using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance.Tests;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> P62 (#903) over REST, on PostgreSQL (needs Docker): a customer stored with a country
/// code that is no longer accepted is found by the list's filter.
/// </summary>
public sealed class UnknownCountryListHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    [Fact]
    public async Task P62_the_customer_list_filters_by_an_unknown_country()
    {
        var database = await postgres.CreateDatabaseAsync();
        var old = new Guid("00000000-0000-4000-8000-000000903001");
        var known = new Guid("00000000-0000-4000-8000-000000903002");

        // While a module adds UK it is accepted; without the module the same database holds a value from before the check.
        await using (var before = await IdentityTestHost.StartOnDatabaseAsync(database, modules: [.. SalesModules(), new MadeUpCountries("UK")]))
        {
            var kernel = KernelOf(before);
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, Customer(old, "Old Ltd", "10090301") with { CountryCode = "UK" }, Customer(known, "Known Ltd", "10090302") with { CountryCode = "GB" });
        }

        await using var host = await IdentityTestHost.StartOnDatabaseAsync(database, modules: SalesModules());
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, "openid")).RequireAccessToken();

        var unknown = await OkAsync(host, "/queries/customer.list?unknownCountry=true", token);
        Assert.Equal([old.ToString("D")], Column(unknown, "id"));
        Assert.Equal(["UK"], Column(unknown, "countryCode"));
        var others = Column(await OkAsync(host, "/queries/customer.list?unknownCountry=false&limit=200", token), "id");
        Assert.Contains(known.ToString("D"), others);
        Assert.DoesNotContain(old.ToString("D"), others);
    }
}
