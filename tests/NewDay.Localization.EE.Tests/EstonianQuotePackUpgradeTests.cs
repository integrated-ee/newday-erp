using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// CRM spec "Where it lives" with ADR 0009 item 5: the quote series SQ comes with Estonian pack version 5, so a company
/// that applied version 4 (before CRM) re-applies the pack and gets exactly the SQ series, and nothing else runs again.
/// </summary>
public sealed class EstonianQuotePackUpgradeTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;

    private static bool IsQuoteStep(SetupStep step) => step.Key == "number-series:" + EstonianNumberSeries.SalesQuote;

    [Fact]
    public void The_pack_that_adds_the_quote_series_is_version_5_or_later()
    {
        Assert.InRange(EstonianSetup.Version, 5, int.MaxValue);
        Assert.Single(EstonianSetup.Pack.Steps, IsQuoteStep);
    }

    [Fact]
    public void A_company_on_version_4_gets_exactly_the_quote_series()
    {
        // [SCENARIO] Setup packs add only what is new: version 4 had everything but SQ.
        var version4 = new SetupPack(EstonianLocalizationModule.PackCode, 4, "EE", [.. EstonianSetup.Pack.Steps.Where(s => !IsQuoteStep(s))]);
        var onVersion4 = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new PackModule(version4))
            .GivenExecuted(EstonianPackTests.NewCompany())
            .When(EstonianPackTests.ApplyPack());
        Assert.True(onVersion4.Executed.Committed, "Test setup: version 4 must apply; got " + KernelJson.Canonical(onVersion4.Executed.Errors));
        Assert.Null(onVersion4.Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, EstonianNumberSeries.SalesQuote)));

        var upgrade = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        foreach (var recorded in onVersion4.Kernel.Log)
        {
            upgrade.Given(recorded.Stream, recorded.Event);
        }

        var pack = EstonianSetup.Pack;
        var result = upgrade.When(EstonianPackTests.ApplyPack());

        var expected = pack.Steps
            .Where(IsQuoteStep)
            .Select(s => s.Create(SetupPacks.StepCommandId(TestContexts.Default.Tenant, Company, pack.Code, pack.Version, s.Key)))
            .ToArray();
        Assert.Single(expected);
        Assert.Equal(KernelJson.Canonical(expected), KernelJson.Canonical(result.Simulated.Steps.Skip(1).Select(s => s.Command).ToArray()));
        result.ThenState(FinanceStreams.SetupPack(Company, EstonianLocalizationModule.PackCode), new AppliedSetupPackState(EstonianLocalizationModule.PackCode, pack.Version));
        var series = result.Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, EstonianNumberSeries.SalesQuote));
        Assert.NotNull(series);
        Assert.Equal(("SQ", "SQ-"), (series.Code, series.Prefix));
    }

    /// <summary>Supplies the Estonian pack code with older content, standing in for the pack before CRM.</summary>
    private sealed class PackModule(SetupPack pack) : IModule
    {
        public string Name => "ee-version-4";

        public void Register(IModuleBuilder builder) => builder.Provide(SetupPacks.Content, new Supplier(pack));

        private sealed class Supplier(SetupPack pack) : IChainedProvider<SetupPackRequest, SetupPack?>
        {
            public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) =>
                request.PackCode == pack.Code ? pack : previous;
        }
    }
}
