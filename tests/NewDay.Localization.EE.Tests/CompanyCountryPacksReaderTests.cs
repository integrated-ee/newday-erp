using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// docs/specs/system-modules.md §1 and §4 (#408, review m5): finance registers the company country pack reader; it reads
/// the company's country from its record and the applied packs in the order they were first applied (the order
/// <c>SystemOverview.Build</c> lists packs no installed module declares in, SM16), not alphabetically. In memory.
/// </summary>
public sealed class CompanyCountryPacksReaderTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;

    private static InMemoryKernel Kernel() =>
        new(new FinanceModule(), new SalesModule(), new EuLocalizationModule(), new EstonianLocalizationModule());

    private static void Given(InMemoryKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
        }
    }

    private static CreateCompany EstonianCompany() =>
        new(Guid.NewGuid(), Company.Value, "Uus OÜ", "12345678", "EUR", EstonianLocalizationModule.PackCode, new DateOnly(2026, 1, 1));

    private static Task<CompanyCountryPacks?> ReadAsync(InMemoryKernel kernel)
    {
        var reader = kernel.Catalog.CompanyCountryPacks;
        Assert.NotNull(reader);
        return reader.ReadAsync(new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer()), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_applied_packs_are_read_in_the_order_first_applied_EU_then_EE()
    {
        var kernel = Kernel();
        Given(kernel, EstonianCompany(), new ApplyCountryPack(Guid.NewGuid(), EuLocalizationModule.PackCode), new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode));

        var read = await ReadAsync(kernel);

        Assert.NotNull(read);
        Assert.Equal("EE", read.Country);
        Assert.Equal(
            [new AppliedCountryPack(EuLocalizationModule.PackCode, EuLocalizationModule.PackVersion), new AppliedCountryPack(EstonianLocalizationModule.PackCode, EstonianSetup.Version)],
            read.Applied);
    }

    [Fact]
    public async Task The_applied_packs_are_read_in_the_order_first_applied_EE_then_EU()
    {
        var kernel = Kernel();
        Given(kernel, EstonianCompany(), new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode), new ApplyCountryPack(Guid.NewGuid(), EuLocalizationModule.PackCode));

        var read = await ReadAsync(kernel);

        Assert.NotNull(read);
        Assert.Equal([EstonianLocalizationModule.PackCode, EuLocalizationModule.PackCode], read.Applied.Select(p => p.Code).ToArray());
    }

    [Fact]
    public async Task A_company_with_nothing_applied_reads_its_country_and_no_packs_and_no_record_reads_null()
    {
        var kernel = Kernel();
        Assert.Null(await ReadAsync(kernel));

        Given(kernel, EstonianCompany());
        var read = await ReadAsync(kernel);

        Assert.NotNull(read);
        Assert.Equal(("EE", 0), (read.Country, read.Applied.Count));
    }
}
