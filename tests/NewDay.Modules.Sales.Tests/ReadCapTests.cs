using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// slice-1-hardening review M3: a list read in memory (<see cref="ReadScope.AllStatesWithinCapAsync"/>) with more rows than
/// its cap fails loudly instead of answering a list with rows silently missing; the read surface turns the
/// exception into the typed error <c>read.too-many-rows</c>.
/// </summary>
public sealed class ReadCapTests
{
    private static ReadScope ScopeWithThreeCustomers()
    {
        var kernel = NewKernel(null, NewCustomer(Guid.NewGuid(), name: "A"), NewCustomer(Guid.NewGuid(), name: "B"), NewCustomer(Guid.NewGuid(), name: "C"));
        return new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, new ExplainService(kernel.Catalog, kernel));
    }

    [Fact]
    public async Task More_rows_than_the_cap_is_an_error_not_a_shorter_list()
    {
        var scope = ScopeWithThreeCustomers();

        var error = await Assert.ThrowsAsync<ReadLimitExceededException>(() =>
            scope.AllStatesWithinCapAsync(SalesStreams.CustomerCategory, scope.CompanyPrefix, 2, TestContext.Current.CancellationToken));

        Assert.Equal(SalesStreams.CustomerCategory, error.Category);
        Assert.Equal(2, error.Max);
    }

    [Fact]
    public async Task Exactly_the_cap_is_read_whole()
    {
        var scope = ScopeWithThreeCustomers();

        var rows = await scope.AllStatesWithinCapAsync(SalesStreams.CustomerCategory, scope.CompanyPrefix, 3, TestContext.Current.CancellationToken);

        Assert.Equal(3, rows.Count);
    }
}
