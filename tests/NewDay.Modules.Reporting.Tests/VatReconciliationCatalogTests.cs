using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.TaxReturns;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// Spec docs/specs/standard-reports.md SR70, SR73, SR115 and SRG1 (#95, increment G): the catalogue's VAT reconciliation,
/// which is there only when the tax returns module is installed. In memory.
/// </summary>
public sealed class VatReconciliationCatalogTests
{
    /// <summary>A company with the saved report <c>PL</c>, on a kernel with or without the tax returns module.</summary>
    private static InMemoryKernel Books(bool taxReturns)
    {
        IModule[] modules = taxReturns ? KeyFiguresTestData.AllModules() : [.. KeyFiguresTestData.AllModules().Where(m => m is not TaxReturnsModule)];
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), new TestClock(SetupAt));
        Given(kernel, Setup());
        Given(kernel, Pl(name: "Profit and loss"));
        return kernel;
    }

    private static Task<IReadOnlyList<ReportCatalogEntry>> Catalog(InMemoryKernel kernel) =>
        new ReportService(Scope(kernel), modules: kernel.Catalog).CatalogAsync(Ct);

    private static string[] Shapes(IEnumerable<ReportCatalogEntry> catalog) => [.. catalog.Select(e => $"{e.Kind}:{e.Code}:{e.Parameters}")];

    private static readonly string[] Standard =
    [
        "Statement:TB:Period", "Statement:BS:AsOf", "Statement:IS:Period", "GlDetail::Period", "AgedReceivables::AsOf", "AgedPayables::AsOf",
    ];

    [Fact]
    public async Task SR70_with_the_tax_returns_module_it_follows_aged_payables_and_comes_before_the_saved_reports()
    {
        // [SCENARIO] SR70, SR115: a period report between the standard reports and the company's own.
        var catalog = await Catalog(Books(taxReturns: true));

        Assert.Equal([.. Standard, "VatReconciliation::Period", "Statement:PL:Period"], Shapes(catalog));
        var entry = Assert.Single(catalog, e => e.Kind == ReportCatalogKind.VatReconciliation);
        Assert.Null(entry.Code);
        Assert.Equal("VAT reconciliation", entry.Name);
        Assert.Equal(new ReportText("et", "Käibemaksu võrdlus"), Assert.Single(entry.Translations));
    }

    [Fact]
    public async Task SR73_without_the_module_it_is_not_listed_and_the_rest_is_as_before()
    {
        // [SCENARIO] SR73: the catalogue never offers a report the server cannot read.
        var catalog = await Catalog(Books(taxReturns: false));

        Assert.Equal([.. Standard, "Statement:PL:Period"], Shapes(catalog));
    }
}
