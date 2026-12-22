using NewDay.Kernel;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Waits for the number series index (<c>NumberSeriesIndexService</c>, #549), which every host with a database runs. Shortly
/// after <c>company.create</c> commits, and at start-up for a company that is not indexed yet, it runs
/// <c>number-series.index-prefixes</c> in that company as the system actor <c>number-series.index</c>. On a slow runner that
/// was 2.4 seconds after the last seeded command (#956).
/// <para>
/// Some tests compare the whole activity log, count every row the kernel writes, or take the newest row of the log, before
/// and after the step they test. Those tests call this first. Then the comparison sees only that step, and it stays as strict
/// as before: any row the step writes still shows. Once a company is indexed the index writes nothing more there: the
/// service passes over an indexed company, and defining a series keeps the record indexed.
/// </para>
/// </summary>
internal static class NumberSeriesIndexWait
{
    /// <summary>How long the index may take: far longer than it does, so only an index that does not run fails the test.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    /// <summary>Waits until the <c>number-series.prefixes</c> record of each company is indexed; fails after a minute.</summary>
    /// <param name="kernel">The host's kernel.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="companies">The companies the test created.</param>
    public static async Task IndexedAsync(IStateStore kernel, TenantId tenant, params Guid[] companies)
    {
        var deadline = DateTimeOffset.UtcNow + Limit;
        foreach (var company in companies)
        {
            while ((await kernel.GetStateAsync(tenant, Numbering.Prefixes(new CompanyId(company)), Ct))?.State is not NumberSeriesPrefixesState { Indexed: true })
            {
                Assert.True(
                    DateTimeOffset.UtcNow < deadline,
                    $"The number series index did not index company {company} within {Limit.TotalSeconds:0} seconds (number-series.index-prefixes).");
                await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);
            }
        }
    }
}
