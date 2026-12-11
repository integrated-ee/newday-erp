using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// ADR 0009 item 5: the Estonian pack, version 3, adds the product posting groups SERVICES "Teenused" and GOODS
/// "Kaubad", so an Estonian company's revenue lines read "SI-1 Teenused" in Estonian. A company that applied
/// version 2 gets exactly those two groups when the current version is applied (packs add only what is new), plus what
/// later versions added on top of them: version 7 gives both groups the default tax category STANDARD and ships the
/// VAT treatment mappings (spec <c>docs/specs/vat-from-item.md</c> T26), so a group ends at version 2.
/// </summary>
public sealed class EstonianProductPostingGroupTests
{
    private const string ServicesKey = "product-posting-group:" + EstonianPostingGroups.Services;
    private const string GoodsKey = "product-posting-group:" + EstonianPostingGroups.Goods;
    private const string ProductsKey = "product-posting-group:PRODUCTS";
    private const string ProductsTaxDefaultKey = "product-group-tax-default:PRODUCTS";

    private static readonly CompanyId Company = TestContexts.Default.Company;

    private static bool IsProductGroupStep(SetupStep step) => step.Key.StartsWith("product-posting-group:", StringComparison.Ordinal);

    /// <summary>
    /// The version 7 steps that build on the product groups (spec T26): each group's default tax category and the
    /// treatment mappings whose rows name the groups. A pack without the groups cannot have them.
    /// </summary>
    private static bool IsVatDefaultStep(SetupStep step) =>
        step.Key.StartsWith("product-group-tax-default:", StringComparison.Ordinal) || step.Key.StartsWith("tax-treatment-mapping:", StringComparison.Ordinal);

    private static bool IsGeneralSetupStep(SetupStep step) => step.Key.StartsWith("general-posting-setup:", StringComparison.Ordinal);

    /// <summary>Version 2 as it shipped: today's pack without its product posting group steps and the steps that build on them (legacy general setups are seeded directly onto the v2 log, since #58 now requires product groups on new commands).</summary>
    private static SetupPack Version2() =>
        new(EstonianLocalizationModule.PackCode, 2, "EE", [.. EstonianSetup.Pack.Steps.Where(s => !IsProductGroupStep(s) && !IsVatDefaultStep(s) && !IsGeneralSetupStep(s))]);

    /// <summary>A group as the current pack leaves it: created (version 1), then given its default tax category (version 2, spec T26).</summary>
    private static ProductPostingGroupState Shipped(string code, string description) =>
        new(code, description, 2, EstonianTaxCategories.Standard);

    [Fact]
    public void The_pack_that_adds_the_product_posting_groups_is_version_3_or_later()
    {
        // [SCENARIO] ADR 0009 item 5: new pack records are a new pack version, or companies that applied version 2
        // could never receive them (applying the same version twice is refused). Later versions add more (Slice 2
        // purchases: vendor posting groups and the purchase series, version 4).
        Assert.InRange(EstonianSetup.Version, 3, int.MaxValue);
        Assert.Equal(EstonianSetup.Version, EstonianSetup.Pack.Version);
    }

    [Fact]
    public void The_pack_has_one_product_posting_group_step_each_for_SERVICES_GOODS_and_PRODUCTS()
    {
        // [SCENARIO] ADR 0009 item 5: exactly the product groups the pack's general posting setup uses; version 17 adds
        // PRODUCTS "Valmistooted" in its inventory step (spec manufacturing "Localization").
        var keys = EstonianSetup.Pack.Steps.Where(IsProductGroupStep).Select(s => s.Key).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(new[] { GoodsKey, ProductsKey, ServicesKey }, keys);
    }

    [Theory]
    [InlineData(EstonianPostingGroups.Services, "Teenused")]
    [InlineData(EstonianPostingGroups.Goods, "Kaubad")]
    public void A_new_company_gets_the_product_posting_groups_with_their_Estonian_descriptions(string code, string description)
    {
        // [SCENARIO] ADR 0009 items 4-5: the descriptions are what revenue lines print, in the company's language
        // ("SI-1 Teenused"), never English text. Spec vat-from-item T26: the default tax category step of version 7
        // makes version 2 of the group with the default STANDARD, the description unchanged.
        var applied = EstonianPackTests.Estonian().GivenExecuted(EstonianPackTests.NewCompany()).When(EstonianPackTests.ApplyPack());

        applied.ThenState(FinanceStreams.ProductPostingGroup(Company, code), Shipped(code, description));
    }

    [Fact]
    public void A_company_on_version_2_gets_exactly_the_product_posting_groups_and_what_builds_on_them_from_the_current_version()
    {
        // [SCENARIO] ADR 0009 item 5: setup packs add only what is new. A company that applied version 2 (no product
        // groups) applies the current version and gets SERVICES "Teenused" and GOODS "Kaubad", their default tax
        // category and the treatment mappings (spec vat-from-item T26/T27), and nothing else: no account, tax
        // category, posting group or number series step runs again.
        var onVersion2 = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new Version2Module(Version2()))
            .GivenExecuted(EstonianPackTests.NewCompany())
            .When(EstonianPackTests.ApplyPack());
        Assert.True(onVersion2.Executed.Committed, "Test setup: version 2 must apply; got " + KernelJson.Canonical(onVersion2.Executed.Errors));
        Assert.Null(onVersion2.Kernel.State<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(Company, EstonianPostingGroups.Services)));
        var upgrade = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        foreach (var recorded in onVersion2.Kernel.Log)
        {
            upgrade.Given(recorded.Stream, recorded.Event);
        }

        // Seed the legacy general posting setup rows that version 2 committed before product posting groups existed.
        foreach (var biz in new[] { EstonianPostingGroups.Domestic, EstonianPostingGroups.EuropeanUnion, EstonianPostingGroups.Foreign })
        {
            foreach (var prod in new[] { EstonianPostingGroups.Services, EstonianPostingGroups.Goods })
            {
                upgrade.Given(
                    FinanceStreams.GeneralPostingSetup(Company, biz, prod),
                    new GeneralPostingSetupSet(biz, prod, 1, EstonianAccounts.Revenue, EstonianAccounts.Purchases));
            }
        }

        var pack = EstonianSetup.Pack;
        var result = upgrade.When(EstonianPackTests.ApplyPack());

        var expected = pack.Steps
            .Where(s => IsProductGroupStep(s) || IsVatDefaultStep(s))
            .Select(s => s.Create(SetupPacks.StepCommandId(TestContexts.Default.Tenant, Company, pack.Code, pack.Version, s.Key)))
            .ToArray();
        Assert.Equal(8, expected.Length); // three groups (PRODUCTS since version 17), their three defaults, the eu and non-eu mappings

        // PRODUCTS and its default belong to version 17's inventory step, which runs only where the system has the
        // inventory module (decisions 71 and 81); this kernel has none, so they are skipped.
        var inventoryGated = new[] { ProductsKey, ProductsTaxDefaultKey };
        var simulated = pack.Steps
            .Where(s => (IsProductGroupStep(s) || IsVatDefaultStep(s)) && !inventoryGated.Contains(s.Key, StringComparer.Ordinal))
            .Select(s => s.Create(SetupPacks.StepCommandId(TestContexts.Default.Tenant, Company, pack.Code, pack.Version, s.Key)))
            .ToArray();
        Assert.Equal(6, simulated.Length);
        Assert.Equal(KernelJson.Canonical(simulated), KernelJson.Canonical(result.Simulated.Steps.Skip(1).Select(s => s.Command).ToArray()));
        result
            .ThenEventsIn(FinanceStreams.SetupPack(Company, EstonianLocalizationModule.PackCode), new CountryPackApplied(EstonianLocalizationModule.PackCode, EstonianSetup.Version, "EE"))
            .ThenState(FinanceStreams.SetupPack(Company, EstonianLocalizationModule.PackCode), new AppliedSetupPackState(EstonianLocalizationModule.PackCode, EstonianSetup.Version))
            .ThenState(FinanceStreams.ProductPostingGroup(Company, EstonianPostingGroups.Services), Shipped(EstonianPostingGroups.Services, "Teenused"))
            .ThenState(FinanceStreams.ProductPostingGroup(Company, EstonianPostingGroups.Goods), Shipped(EstonianPostingGroups.Goods, "Kaubad"));
        Assert.NotNull(result.Kernel.State<TaxTreatmentMappingState>(FinanceStreams.TaxTreatmentMapping(Company, PartyVatTreatment.Eu)));
        Assert.NotNull(result.Kernel.State<TaxTreatmentMappingState>(FinanceStreams.TaxTreatmentMapping(Company, PartyVatTreatment.NonEu)));
    }

    /// <summary>Supplies the Estonian pack code with version 2's content, standing in for the pack before version 3.</summary>
    private sealed class Version2Module(SetupPack pack) : IModule
    {
        public string Name => "ee-version-2";

        public void Register(IModuleBuilder builder) => builder.Provide(SetupPacks.Content, new Supplier(pack));

        private sealed class Supplier(SetupPack pack) : IChainedProvider<SetupPackRequest, SetupPack?>
        {
            public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) =>
                request.PackCode == pack.Code ? pack : previous;
        }
    }
}
