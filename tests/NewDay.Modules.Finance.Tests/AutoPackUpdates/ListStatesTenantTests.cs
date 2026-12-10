using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.XlCompany;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Review of PR #511 (m3): the worker lists a tenant's applied packs with <see cref="IStateStore.ListStatesAsync"/>. On
/// the in-memory kernel, after two tenants have both committed, each tenant's list holds only its own streams. (The
/// in-memory kernel refuses the same company id in a second tenant, company.exists, so the tenants use different ids.)
/// </summary>
public sealed class ListStatesTenantTests
{
    private static readonly TenantId Other = new(new Guid("00000000-0000-4000-8000-0000000000b2"));

    [Fact]
    public async Task Each_tenant_lists_only_its_own_pack_streams_after_both_committed()
    {
        var (kernel, toy) = OnV1();
        var c2 = new CompanyId(new Guid("00000000-0000-4000-8000-0000000000c2"));
        var other = Xl.Person with { Tenant = Other, Company = c2 };
        toy.Content = 2;
        Given(kernel, other, NewCompany(c2.Value), new ApplyCountryPack(Guid.NewGuid(), Xl.Code));
        var category = FinanceStreams.SetupPack(C1, Xl.Code).Category;
        var ct = TestContext.Current.CancellationToken;

        var mine = await kernel.ListStatesAsync(Xl.Person.Tenant, category, string.Empty, null, 100, ct);
        var theirs = await kernel.ListStatesAsync(Other, category, string.Empty, null, 100, ct);

        var row = Assert.Single(mine);
        Assert.Equal((FinanceStreams.SetupPack(C1, Xl.Code), 1), (row.Stream, Assert.IsType<AppliedSetupPackState>(row.State).Version));
        var theirRow = Assert.Single(theirs);
        Assert.Equal((FinanceStreams.SetupPack(c2, Xl.Code), 2), (theirRow.Stream, Assert.IsType<AppliedSetupPackState>(theirRow.State).Version));
        Assert.Empty(await kernel.ListStatesAsync(new TenantId(Guid.NewGuid()), category, string.Empty, null, 100, ct));
    }
}
