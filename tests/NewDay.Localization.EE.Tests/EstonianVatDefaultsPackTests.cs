using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-from-item.md</c> T26–T28 (decision 10, open questions 1 and 3): Estonian pack version 7 adds
/// the tax category OUTSIDE-SCOPE, gives SERVICES and GOODS the default category STANDARD and ships the EU and non-EU
/// treatment mappings (STANDARD, REDUCED-9 and PRESS; not ACCOMMODATION), each as its own step that is skipped when the
/// company already has a default on the group or a mapping for the treatment. A company on version 6 gets exactly
/// these five steps; a company's own choices are never overwritten.
/// </summary>
public sealed class EstonianVatDefaultsPackTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;

    private const string OutsideScopeKey = "tax-category:" + EstonianTaxCategories.OutsideScope;

    private static readonly string[] NewKeys =
    [
        OutsideScopeKey,
        "product-group-tax-default:" + EstonianPostingGroups.Services,
        "product-group-tax-default:" + EstonianPostingGroups.Goods,
        "tax-treatment-mapping:eu",
        "tax-treatment-mapping:non-eu",
    ];

    /// <summary>The sales categories mapped like STANDARD (open question 3): the reduced rates whose place of supply follows the buyer.</summary>
    private static readonly string[] SalesMapped = [EstonianTaxCategories.Standard, EstonianTaxCategories.Reduced9, EstonianTaxCategories.Press];

    /// <summary>Spec T26, the eu table: sales rows for each category of <see cref="SalesMapped"/>; purchase rows for STANDARD only.</summary>
    private static readonly TaxTreatmentMappingRow[] EuRows =
    [
        .. SalesMapped.SelectMany(c => new TaxTreatmentMappingRow[]
        {
            new(TaxDirection.Sales, c, EstonianTaxCategories.EuServices, EstonianPostingGroups.Services),
            new(TaxDirection.Sales, c, EstonianTaxCategories.EuGoods, EstonianPostingGroups.Goods),
        }),
        new(TaxDirection.Purchase, EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargePurchase, EstonianPostingGroups.Services),
        new(TaxDirection.Purchase, EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargeEuGoods, EstonianPostingGroups.Goods),
    ];

    /// <summary>Spec T26, the non-eu table: goods are exports, services outside the scope (open question 1); STANDARD services bought reverse-charge.</summary>
    private static readonly TaxTreatmentMappingRow[] NonEuRows =
    [
        .. SalesMapped.SelectMany(c => new TaxTreatmentMappingRow[]
        {
            new(TaxDirection.Sales, c, EstonianTaxCategories.OutsideScope, EstonianPostingGroups.Services),
            new(TaxDirection.Sales, c, EstonianTaxCategories.Export, EstonianPostingGroups.Goods),
        }),
        new(TaxDirection.Purchase, EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargePurchase, EstonianPostingGroups.Services),
    ];

    /// <summary>A step version 7 added: one of <see cref="NewKeys"/>, or a rate row of the new category (if the pack keeps one apart).</summary>
    private static bool IsNew(SetupStep step) =>
        NewKeys.Contains(step.Key, StringComparer.Ordinal) || step.Key.StartsWith("tax-rate:" + EstonianTaxCategories.OutsideScope + ":", StringComparison.Ordinal);

    /// <summary>The new steps that run on an upgrade: a new category's rates come with the category, as for a new company.</summary>
    private static bool RunsOnUpgrade(SetupStep step) => IsNew(step) && !step.Key.StartsWith("tax-rate:", StringComparison.Ordinal);

    private static string Sorted(IEnumerable<TaxTreatmentMappingRow> rows) =>
        KernelJson.Canonical(rows.OrderBy(r => r.Direction).ThenBy(r => r.Category, StringComparer.Ordinal).ThenBy(r => r.ProductGroup, StringComparer.Ordinal).ToArray());

    private static ProductPostingGroupState? Group(InMemoryKernel kernel, string code) => kernel.State<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(Company, code));

    private static TaxTreatmentMappingState? Mapping(InMemoryKernel kernel, PartyVatTreatment treatment) => kernel.State<TaxTreatmentMappingState>(FinanceStreams.TaxTreatmentMapping(Company, treatment));

    /// <summary>A kernel whose company applied version 6: today's pack without the new steps; then <paramref name="more"/>.</summary>
    private static Scenario OnVersion6(params Command[] more)
    {
        var version6 = new SetupPack(EstonianLocalizationModule.PackCode, 6, "EE", [.. EstonianSetup.Pack.Steps.Where(s => !IsNew(s))]);
        var old = new InMemoryKernel(new FinanceModule(), new EuLocalizationModule(), new PackModule(version6));
        Command[] givens = [EstonianPackTests.NewCompany(), EstonianPackTests.ApplyPack(), .. more];
        foreach (var command in givens)
        {
            var result = old.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(result.Committed, "Test setup: version 6 and the givens must apply; got " + KernelJson.Canonical(result.Errors));
        }

        var upgrade = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        foreach (var recorded in old.Log)
        {
            upgrade.Given(recorded.Stream, recorded.Event);
        }

        return upgrade;
    }

    private static Command[] StepCommands(Func<SetupStep, bool> which)
    {
        var pack = EstonianSetup.Pack;
        return [.. pack.Steps.Where(which).Select(s => s.Create(SetupPacks.StepCommandId(TestContexts.Default.Tenant, Company, pack.Code, pack.Version, s.Key)))];
    }

    [Fact]
    public void T26_the_pack_is_version_7_or_later_with_one_step_per_new_key()
    {
        Assert.InRange(EstonianSetup.Version, 7, int.MaxValue);
        Assert.Equal(NewKeys.Order(StringComparer.Ordinal), EstonianSetup.Pack.Steps.Where(s => NewKeys.Contains(s.Key, StringComparer.Ordinal)).Select(s => s.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void T26_OUTSIDE_SCOPE_charges_no_estonian_vat_and_is_not_a_taxable_supply()
    {
        // [SCENARIO] T26, open question 1 (c): services to a party outside the EU are supplied abroad. Not ZERO or
        // EXPORT (taxable at 0%, reported as Estonian supplies): outside the scope, 0%.
        var result = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule())
            .GivenExecuted(EstonianPackTests.NewCompany())
            .When(EstonianPackTests.ApplyPack());
        var category = result.Kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, EstonianTaxCategories.OutsideScope));

        Assert.NotNull(category);
        Assert.Equal(TaxTreatment.OutsideScope, category.Treatment);
        Assert.NotEmpty(category.Rates);
        Assert.All(category.Rates, r => Assert.Equal(0m, r.Percent));
        Assert.NotNull(category.RateOn(new DateOnly(2026, 11, 5)));
        Assert.False(string.IsNullOrWhiteSpace(category.Name));
    }

    [Fact]
    public void T26_ACCOMMODATION_is_never_mapped_because_it_is_taxed_where_the_property_is()
    {
        // [SCENARIO] T26, open question 3: accommodation in Estonia carries Estonian VAT whoever the guest is (place of
        // supply of a service connected with immovable property), so no treatment may switch it to reverse charge,
        // EU-GOODS, EXPORT or OUTSIDE-SCOPE; a defaulted ACCOMMODATION line of a foreign party names its category.
        var result = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule())
            .GivenExecuted(EstonianPackTests.NewCompany())
            .When(EstonianPackTests.ApplyPack());

        foreach (var treatment in new[] { PartyVatTreatment.Eu, PartyVatTreatment.NonEu })
        {
            Assert.DoesNotContain(Mapping(result.Kernel, treatment)!.Rows, r => r.Category == EstonianTaxCategories.Accommodation);
        }
    }

    [Fact]
    public void T26_a_new_company_gets_standard_defaults_on_services_and_goods_and_both_mappings()
    {
        var result = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule())
            .GivenExecuted(EstonianPackTests.NewCompany())
            .When(EstonianPackTests.ApplyPack());
        Assert.True(result.Executed.Committed, KernelJson.Canonical(result.Executed.Errors));

        Assert.Equal(EstonianTaxCategories.Standard, Group(result.Kernel, EstonianPostingGroups.Services)?.DefaultTaxCategory);
        Assert.Equal(EstonianTaxCategories.Standard, Group(result.Kernel, EstonianPostingGroups.Goods)?.DefaultTaxCategory);
        Assert.Equal(Sorted(EuRows), Sorted(Mapping(result.Kernel, PartyVatTreatment.Eu)!.Rows));
        Assert.Equal(Sorted(NonEuRows), Sorted(Mapping(result.Kernel, PartyVatTreatment.NonEu)!.Rows));
        Assert.Null(Mapping(result.Kernel, PartyVatTreatment.Domestic));
    }

    [Fact]
    public void T27_a_company_on_version_6_gets_exactly_the_five_new_steps()
    {
        // [SCENARIO] T27: OUTSIDE-SCOPE (which the non-eu mapping names), the two defaults and the two mappings.
        var result = OnVersion6().When(EstonianPackTests.ApplyPack());

        Assert.True(result.Executed.Committed, KernelJson.Canonical(result.Executed.Errors));
        Assert.Equal(KernelJson.Canonical(StepCommands(RunsOnUpgrade)), KernelJson.Canonical(result.Simulated.Steps.Skip(1).Select(s => s.Command).ToArray()));
        Assert.Equal(5, StepCommands(RunsOnUpgrade).Length);
        Assert.Equal(EstonianTaxCategories.Standard, Group(result.Kernel, EstonianPostingGroups.Services)?.DefaultTaxCategory);
        Assert.Equal(Sorted(EuRows), Sorted(Mapping(result.Kernel, PartyVatTreatment.Eu)!.Rows));
        Assert.Equal(Sorted(NonEuRows), Sorted(Mapping(result.Kernel, PartyVatTreatment.NonEu)!.Rows));
        Assert.Equal(TaxTreatment.OutsideScope, result.Kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, EstonianTaxCategories.OutsideScope))?.Treatment);
    }

    [Fact]
    public void T27_a_companys_own_default_and_mapping_are_kept_by_the_upgrade()
    {
        // [SCENARIO] T27: packs merge, never overwrite (ADR 0005 item 9).
        TaxTreatmentMappingRow[] own = [new(TaxDirection.Sales, EstonianTaxCategories.Standard, EstonianTaxCategories.Zero)];
        var result = OnVersion6(
                new UpdateProductPostingGroup(Guid.NewGuid(), EstonianPostingGroups.Services, DefaultTaxCategory: Optional.Of(EstonianTaxCategories.Reduced9)),
                new SetTaxTreatmentMapping(Guid.NewGuid(), PartyVatTreatment.Eu, own))
            .When(EstonianPackTests.ApplyPack());

        Assert.True(result.Executed.Committed, KernelJson.Canonical(result.Executed.Errors));
        var ran = result.Simulated.Steps.Skip(1).Select(s => s.Command).ToArray();
        Assert.Equal(
            KernelJson.Canonical(StepCommands(s => s.Key is OutsideScopeKey or "product-group-tax-default:" + EstonianPostingGroups.Goods or "tax-treatment-mapping:non-eu")),
            KernelJson.Canonical(ran));
        Assert.Equal(EstonianTaxCategories.Reduced9, Group(result.Kernel, EstonianPostingGroups.Services)?.DefaultTaxCategory);
        Assert.Equal(Sorted(own), Sorted(Mapping(result.Kernel, PartyVatTreatment.Eu)!.Rows));
    }

    /// <summary>Supplies the Estonian pack code with older content.</summary>
    private sealed class PackModule(SetupPack pack) : IModule
    {
        public string Name => "ee-version-6";

        public void Register(IModuleBuilder builder) => builder.Provide(SetupPacks.Content, new Supplier(pack));

        private sealed class Supplier(SetupPack pack) : IChainedProvider<SetupPackRequest, SetupPack?>
        {
            public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) =>
                request.PackCode == pack.Code ? pack : previous;
        }
    }
}
