using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// docs/specs/list-usability-2.md section 7 (#327), LV97 and LV98 on a list read in memory: the resource list sorts by the
/// whole name with the company's collation (company EE with the Estonian pack), exactly as an index-backed list would,
/// and searches accent-insensitively. The givens add Tiit Tamm, Õie Org, Ülo Uus, Zoja Zeman and Saara Saar to the
/// shared Mari Maasikas and Jaan Tamm.
/// </summary>
public sealed class LanguageAwareResourceListTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static InMemoryKernel Kernel() => NewKernel(
        new CreateResource(Id(), Guid.NewGuid(), "Tiit Tamm", 20m, 50m, Standard),
        new CreateResource(Id(), Guid.NewGuid(), "Õie Org", 20m, 50m, Standard),
        new CreateResource(Id(), Guid.NewGuid(), "Ülo Uus", 20m, 50m, Standard),
        new CreateResource(Id(), Guid.NewGuid(), "Zoja Zeman", 20m, 50m, Standard),
        new CreateResource(Id(), Guid.NewGuid(), "Saara Saar", 20m, 50m, Standard));

    private static string[] Names(InMemoryKernel kernel, string? sort = null, string? q = null, int limit = 2)
    {
        var definition = Assert.Single(kernel.Catalog.Queries, x => x.Name == ProjectReadNames.ResourceList);
        var request = new QueryRequest(new Dictionary<string, string>(), null, limit)
        {
            Search = q,
            Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
        };
        var names = new List<string>();
        for (var guard = 0; guard < 100; guard++)
        {
            var page = definition.Read(PagedReadProbe.Scope(kernel, kernel), request, Ct).GetAwaiter().GetResult();
            names.AddRange(page.Rows.Cast<ResourceListRow>().Select(r => r.Name));
            if (page.Next is null)
            {
                return [.. names];
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException("resource.list did not end.");
    }

    [Fact]
    public void LV97_resources_sort_by_name_in_the_Estonian_alphabet_and_the_exact_reverse()
    {
        // [SCENARIO] LV97: Saara Saar, Zoja Zeman, Tiit Tamm, Õie Org, Ülo Uus (with the shared Jaan Tamm and Mari
        // Maasikas before them). Today's order puts Tiit before Zoja.
        var kernel = Kernel();
        string[] estonian = ["Jaan Tamm", "Mari Maasikas", "Saara Saar", "Zoja Zeman", "Tiit Tamm", "Õie Org", "Ülo Uus"];

        Assert.Equal(estonian, Names(kernel));
        Assert.Equal(estonian, Names(kernel, sort: "name"));
        Assert.Equal(estonian.Reverse(), Names(kernel, sort: "-name"));
    }

    [Fact]
    public void LV98_resources_are_found_without_their_accents()
    {
        // [SCENARIO] LV98 on a list read in memory: oie finds Õie Org, ulo Ülo Uus, ÕIE Õie Org; tamm both Tamms in order.
        var kernel = Kernel();

        Assert.Equal(["Õie Org"], Names(kernel, q: "oie"));
        Assert.Equal(["Õie Org"], Names(kernel, q: "ÕIE"));
        Assert.Equal(["Ülo Uus"], Names(kernel, q: "ulo"));
        Assert.Equal(["Jaan Tamm", "Tiit Tamm"], Names(kernel, q: "tamm"));
        Assert.Empty(Names(kernel, q: "ie"));
    }
}
