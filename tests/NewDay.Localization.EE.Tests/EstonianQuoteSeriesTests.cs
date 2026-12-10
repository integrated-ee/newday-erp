using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// CRM spec "Where it lives": quote numbers come from series SQ, which the Estonian pack defines per
/// company with prefix "SQ-" (like SI- and SC-), so a quote issued in an Estonian company is SQ-1. No Docker.
/// </summary>
public sealed class EstonianQuoteSeriesTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;

    [Fact]
    public void The_pack_defines_the_quote_number_series()
    {
        var result = Scenario.For(new FinanceModule(), new SalesModule(), new EuLocalizationModule(), new EstonianLocalizationModule())
            .GivenExecuted(new CreateCompany(Guid.NewGuid(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)))
            .When(new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode));

        Assert.True(result.Executed.Succeeded, KernelJson.Canonical(result.Executed.Errors));
        var series = result.Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, "SQ"));
        Assert.NotNull(series);
        Assert.Equal(("SQ", "SQ-", 0), (series.Code, series.Prefix, series.Width));
    }
}
