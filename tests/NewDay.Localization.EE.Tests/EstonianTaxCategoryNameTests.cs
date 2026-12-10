using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// ADR 0008 item 10: a tax line reads "{number} {category name} {rate}%" (ADR 0007 item 6), so a category
/// name that carries its rate prints it twice ("SI-1 Vähendatud määr 9% (raamatud, ravimid) 9%"). The
/// Estonian pack's names therefore never contain a rate, and the renamed REDUCED-9 ships as pack version 2.
/// </summary>
public sealed class EstonianTaxCategoryNameTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;

    /// <summary>Every category code the Estonian pack defines (the constants of <see cref="EstonianTaxCategories"/>).</summary>
    private static string[] CategoryCodes() =>
    [
        .. typeof(EstonianTaxCategories)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!),
    ];

    /// <summary>The state of every Estonian tax category after applying the pack to a new Estonian company.</summary>
    private static TaxCategoryState[] AppliedCategories()
    {
        var result = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule())
            .GivenExecuted(EstonianPackTests.NewCompany())
            .When(EstonianPackTests.ApplyPack());
        Assert.True(result.Executed.Committed, "Test setup: the Estonian pack must apply.");
        return
        [
            .. CategoryCodes().Select(code =>
            {
                var state = result.Kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, code));
                Assert.True(state is not null, $"The pack must create tax category {code}.");
                return state;
            }),
        ];
    }

    [Fact]
    public void The_pack_that_renames_REDUCED_9_is_version_2_or_later()
    {
        // [SCENARIO] ADR 0008 item 10: the rename is a change of the pack, so its version moved to 2; companies
        // that applied version 1 keep the old name until tax.update-category. Later versions (3 adds the product
        // posting groups, ADR 0009 item 5) keep the rename, so the version never goes back below 2.
        Assert.InRange(EstonianSetup.Version, 2, int.MaxValue);
        Assert.Equal(EstonianSetup.Version, EstonianSetup.Pack.Version);
    }

    [Fact]
    public void REDUCED_9_is_named_by_what_it_covers_not_by_its_rate()
    {
        // [SCENARIO] ADR 0008 item 10: the name chosen for REDUCED-9 so that SI-1's VAT line reads
        // "SI-1 Vähendatud määr (raamatud, ravimid) 9%".
        var reduced = Assert.Single(AppliedCategories(), c => c.Code == EstonianTaxCategories.Reduced9);

        Assert.Equal("Vähendatud määr (raamatud, ravimid)", reduced.Name);
    }

    [Fact]
    public void No_Estonian_tax_category_name_contains_a_percent_sign_or_one_of_its_rates()
    {
        // [SCENARIO] ADR 0008 item 10: the rate is appended to every tax line from the dated rate table, so a
        // name holding a rate repeats it - and goes stale when the rate changes (ACCOMMODATION was 9%, is 13%).
        // No category name may contain "%" or any rate of its own table as a number.
        foreach (var category in AppliedCategories())
        {
            Assert.False(
                category.Name.Contains('%', StringComparison.Ordinal),
                $"Tax category {category.Code} \"{category.Name}\" must not contain a percent sign: the tax line appends the rate itself.");
            foreach (var rate in category.Rates)
            {
                var number = rate.Percent.ToString("0.####", CultureInfo.InvariantCulture);
                Assert.False(
                    Regex.IsMatch(category.Name, $@"(?<![0-9]){Regex.Escape(number)}(?![0-9])", RegexOptions.None, TimeSpan.FromSeconds(1)),
                    $"Tax category {category.Code} \"{category.Name}\" must not repeat its rate {number}.");
            }
        }
    }
}
