using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Reporting;

namespace NewDay.Architecture.Tests;

/// <summary>
/// docs/specs/annual-report.md decision 2 (#89): every annual report definition the shipped modules offer, for a company of
/// any country, has totals the server and the browser can compute. The definitions are asked from the slot, so a new
/// localization is covered without being listed; none ships one yet.
/// </summary>
public sealed class AnnualReportDefinitionTests
{
    [Fact]
    public async Task Decision2_every_shipped_definition_can_be_computed()
    {
        var kernel = new InMemoryKernel(global::NewDay.Server.Distribution.Modules().ToArray());
        var company = new CompanyId(new Guid("00000000-0000-4000-8000-000000000089"));
        var context = new CommandContext(TestContexts.Default.Tenant, company, new Actor("test", ActorKind.System));

        var offered = await kernel.ReadCommittedAsync(
            context,
            reads => AnyCountry().SelectMany(country => reads.Provide(AnnualReportSlots.Definitions, new AnnualReportDefinitionRequest(company, country)) ?? []).ToList(),
            TestContext.Current.CancellationToken);

        var problems = offered.SelectMany(AnnualReportDefinitionCheck.Check).Select(e => $"{e.Code} {e.Field}: {e.Message}").Distinct(StringComparer.Ordinal).ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>Every two-letter country code there can be.</summary>
    private static IEnumerable<string> AnyCountry() =>
        from first in Enumerable.Range('A', 26) from second in Enumerable.Range('A', 26) select $"{(char)first}{(char)second}";
}
