using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Localization.EE.Tests.EstonianHistoryKit;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// docs/specs/ee-products-vat-mapping.md (#599), Option A and "How companies get it": pack version 22 adds, gated on the
/// inventory module, the Modifying steps <c>tax-treatment-mapping-products:eu</c> and <c>:non-eu</c>, each sending the
/// whole version-22 table (version 7's rows in their order, then the PRODUCTS rows: the GOODS rows with the group
/// changed), and the Additive general setups EU × PRODUCTS and FOREIGN × PRODUCTS → 3000 / 4030. A new company with
/// inventory gets mapping version 1 then version 2 in the same apply; one without inventory keeps version 1. EG15 (the
/// property) is here too. Upgrades of existing companies (EG11–EG13) are in <see cref="EstonianProductsVatUpdateTests"/>.
/// <para>
/// The spec fixes the PRODUCTS rows as a set but not their order after version 7's rows, so the tests compare that part
/// as a set and version 7's part exactly.
/// </para>
/// </summary>
public sealed class EstonianProductsVatPackTests
{
    private const string Products = EstonianPostingGroups.Products;

    private const string MappingEu = "tax-treatment-mapping-products:eu";

    private const string MappingNonEu = "tax-treatment-mapping-products:non-eu";

    private const string SetupEu = "general-posting-setup:EU:PRODUCTS";

    private const string SetupForeign = "general-posting-setup:FOREIGN:PRODUCTS";

    /// <summary>The sales categories version 7 maps (vat-from-item open question 3).</summary>
    private static readonly string[] SalesMapped = [EstonianTaxCategories.Standard, EstonianTaxCategories.Reduced9, EstonianTaxCategories.Press];

    /// <summary>The PRODUCTS rows of the eu table (Option A, item 1; open question 3: purchases to RC-EU-GOODS).</summary>
    internal static readonly TaxTreatmentMappingRow[] ProductsEuRows =
    [
        .. SalesMapped.Select(c => new TaxTreatmentMappingRow(TaxDirection.Sales, c, EstonianTaxCategories.EuGoods, Products)),
        new(TaxDirection.Purchase, EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargeEuGoods, Products),
    ];

    /// <summary>The PRODUCTS rows of the non-eu table: exports; no purchase row (import VAT is on the customs declaration).</summary>
    internal static readonly TaxTreatmentMappingRow[] ProductsNonEuRows =
        [.. SalesMapped.Select(c => new TaxTreatmentMappingRow(TaxDirection.Sales, c, EstonianTaxCategories.Export, Products))];

    private static SetupStep Step(string key) => Assert.Single(EstonianSetup.Pack.Steps, s => s.Key == key);

    private static int IndexOf(string key) => EstonianSetup.Pack.Steps.ToList().FindIndex(s => s.Key == key);

    /// <summary>Version 7's rows of a treatment, in their order: the command of the base mapping step.</summary>
    internal static TaxTreatmentMappingRow[] Version7Rows(PartyVatTreatment treatment) =>
        [.. ((SetTaxTreatmentMapping)Step("tax-treatment-mapping:" + (treatment == PartyVatTreatment.Eu ? "eu" : "non-eu")).Create(Guid.Empty)).Rows];

    internal static TaxTreatmentMappingRow[] ProductsRows(PartyVatTreatment treatment) => treatment == PartyVatTreatment.Eu ? ProductsEuRows : ProductsNonEuRows;

    internal static string Set(IEnumerable<TaxTreatmentMappingRow> rows) =>
        KernelJson.Canonical(rows.OrderBy(r => r.Direction).ThenBy(r => r.Category, StringComparer.Ordinal).ThenBy(r => r.EffectiveCategory, StringComparer.Ordinal).ThenBy(r => r.ProductGroup, StringComparer.Ordinal).ToArray());

    internal static TaxTreatmentMappingState? Mapping(InMemoryKernel kernel, PartyVatTreatment treatment) =>
        kernel.State<TaxTreatmentMappingState>(FinanceStreams.TaxTreatmentMapping(Company, treatment));

    internal static GeneralPostingSetupState? Setup(InMemoryKernel kernel, string businessGroup) =>
        kernel.State<GeneralPostingSetupState>(FinanceStreams.GeneralPostingSetup(Company, businessGroup, Products));

    /// <summary>Asserts a mapping is version 7's rows in their order, then exactly the PRODUCTS rows (as a set).</summary>
    internal static void AssertVersion22Table(PartyVatTreatment treatment, IReadOnlyList<TaxTreatmentMappingRow> rows)
    {
        var v7 = Version7Rows(treatment);
        Assert.Equal(v7.Length + ProductsRows(treatment).Length, rows.Count);
        Assert.Equal(KernelJson.Canonical(v7), KernelJson.Canonical(rows.Take(v7.Length).ToArray()));
        Assert.Equal(Set(ProductsRows(treatment)), Set(rows.Skip(v7.Length)));
    }

    public static TheoryData<PartyVatTreatment> Treatments() => new(PartyVatTreatment.Eu, PartyVatTreatment.NonEu);

    // ---------------------------------------------------------------- the steps

    [Fact]
    public void The_pack_is_version_22_with_the_four_products_VAT_steps_and_their_kinds()
    {
        // [SCENARIO] "How companies get it", decisions (2) and (4): the mappings are Modifying (a person accepts them on an
        // existing company); the general setups are Additive (they apply at once).
        Assert.Equal(22, EstonianSetup.Version);
        Assert.Equal(22, EstonianSetup.Pack.Version);

        Assert.Equal((PackStepKind.Modifying, (string?)null), (Step(MappingEu).Kind, Step(MappingEu).Completes));
        Assert.Equal((PackStepKind.Modifying, (string?)null), (Step(MappingNonEu).Kind, Step(MappingNonEu).Completes));
        Assert.Equal(PackStepKind.Additive, Step(SetupEu).Kind);
        Assert.Equal(PackStepKind.Additive, Step(SetupForeign).Kind);
    }

    [Theory]
    [MemberData(nameof(Treatments))]
    public void Each_mapping_step_sends_version_7s_rows_in_their_order_then_the_PRODUCTS_rows(PartyVatTreatment treatment)
    {
        // [SCENARIO] Option A item 1, "How companies get it": eu 8 → 12 rows, non-eu 7 → 10.
        var key = treatment == PartyVatTreatment.Eu ? MappingEu : MappingNonEu;

        var command = Assert.IsType<SetTaxTreatmentMapping>(Step(key).Create(Guid.Empty));

        Assert.Equal(treatment, command.Treatment);
        Assert.Equal(treatment == PartyVatTreatment.Eu ? (8, 12) : (7, 10), (Version7Rows(treatment).Length, command.Rows.Count));
        AssertVersion22Table(treatment, command.Rows);

        // The PRODUCTS rows are the GOODS rows with the group changed: same direction, category and effective category.
        var goods = Version7Rows(treatment).Where(r => r.ProductGroup == EstonianPostingGroups.Goods).Select(r => r with { ProductGroup = Products });
        Assert.Equal(Set(goods), Set(command.Rows.Where(r => r.ProductGroup == Products)));

        // Never a row for any group (Option B, EG10), never OUTSIDE-SCOPE (the services category) for PRODUCTS.
        Assert.DoesNotContain(command.Rows, r => r.ProductGroup is null);
        Assert.DoesNotContain(command.Rows, r => r.ProductGroup == Products && r.EffectiveCategory == EstonianTaxCategories.OutsideScope);
    }

    [Fact]
    public void The_mapping_steps_come_after_the_PRODUCTS_group_and_after_the_base_mappings()
    {
        // [SCENARIO] "How companies get it": placed after the PRODUCTS group step; on a new company they follow the base
        // mapping steps they extend (mapping version 1, then version 2 in the same apply).
        var products = IndexOf("product-posting-group:" + Products);
        Assert.True(products >= 0);
        Assert.True(IndexOf(MappingEu) > products, "The eu products mapping step must come after the PRODUCTS group step.");
        Assert.True(IndexOf(MappingNonEu) > products, "The non-eu products mapping step must come after the PRODUCTS group step.");
        Assert.True(IndexOf(MappingEu) > IndexOf("tax-treatment-mapping:eu"));
        Assert.True(IndexOf(MappingNonEu) > IndexOf("tax-treatment-mapping:non-eu"));
    }

    [Theory]
    [InlineData(SetupEu, EstonianPostingGroups.EuropeanUnion)]
    [InlineData(SetupForeign, EstonianPostingGroups.Foreign)]
    public void Each_general_setup_step_sets_3000_and_4030_as_DOMESTIC_x_PRODUCTS(string key, string businessGroup)
    {
        // [SCENARIO] Option A item 2.
        var command = Assert.IsType<SetGeneralPostingSetup>(Step(key).Create(Guid.Empty));
        var domestic = Assert.IsType<SetGeneralPostingSetup>(Step("general-posting-setup:DOMESTIC:PRODUCTS").Create(Guid.Empty));

        Assert.Equal((businessGroup, Products, (string?)EstonianAccounts.Revenue, (string?)EstonianAccounts.CostOfProductsSold), (command.BusinessGroup, command.ProductGroup, command.SalesAccount, command.PurchaseAccount));
        Assert.Equal((domestic.SalesAccount, domestic.PurchaseAccount), (command.SalesAccount, command.PurchaseAccount));
    }

    // ---------------------------------------------------------------- new companies

    [Theory]
    [InlineData("inventory")]
    [InlineData("inventory+orders")]
    [InlineData("inventory+orders+manufacturing")]
    public void A_new_company_with_inventory_gets_mapping_version_1_then_version_2_and_both_general_setups(string modules)
    {
        // [SCENARIO] "How companies get it": new companies with inventory get version 7's table, then the version-22 table
        // from the gated step in the same apply.
        var kernel = OnVersion(EstonianSetup.Version, modules, rename1500: false);

        foreach (var treatment in new[] { PartyVatTreatment.Eu, PartyVatTreatment.NonEu })
        {
            var mapping = Mapping(kernel, treatment)!;
            Assert.Equal(2, mapping.Version);
            AssertVersion22Table(treatment, mapping.Rows);
            var set = kernel.Log.Select(r => r.Event).OfType<TaxTreatmentMappingSet>().Where(e => e.Treatment == treatment).ToArray();
            Assert.Equal([1L, 2L], set.Select(e => e.Version));
            Assert.Equal(KernelJson.Canonical(Version7Rows(treatment)), KernelJson.Canonical(set[0].Rows));
        }

        foreach (var group in new[] { EstonianPostingGroups.EuropeanUnion, EstonianPostingGroups.Foreign })
        {
            var setup = Setup(kernel, group);
            Assert.NotNull(setup);
            Assert.Equal((EstonianAccounts.Revenue, EstonianAccounts.CostOfProductsSold), (setup.SalesAccount, setup.PurchaseAccount));
        }
    }

    [Fact]
    public void A_new_company_without_inventory_keeps_mapping_version_1_and_gets_no_PRODUCTS_setup()
    {
        // [SCENARIO] "How companies get it": without inventory PRODUCTS does not exist, so a PRODUCTS row would be refused.
        var kernel = OnVersion(EstonianSetup.Version, "none", rename1500: false);

        foreach (var treatment in new[] { PartyVatTreatment.Eu, PartyVatTreatment.NonEu })
        {
            var mapping = Mapping(kernel, treatment)!;
            Assert.Equal(1, mapping.Version);
            Assert.Equal(KernelJson.Canonical(Version7Rows(treatment)), KernelJson.Canonical(mapping.Rows.ToArray()));
            Assert.DoesNotContain(mapping.Rows, r => r.ProductGroup == Products);
        }

        Assert.Null(Setup(kernel, EstonianPostingGroups.EuropeanUnion));
        Assert.Null(Setup(kernel, EstonianPostingGroups.Foreign));
        Assert.Null(kernel.State<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(Company, Products)));
    }

    // ---------------------------------------------------------------- EG15: GOODS and PRODUCTS resolve alike (property)

    public static TheoryData<string, bool> Companies()
    {
        var data = new TheoryData<string, bool>();
        foreach (var modules in new[] { "inventory", "inventory+orders", "inventory+orders+manufacturing" })
        {
            data.Add(modules, false);
            data.Add(modules, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Companies))]
    public async Task EG15_GOODS_and_PRODUCTS_get_the_same_effective_category_for_every_treatment_direction_and_mapped_category(string modules, bool upgradedFrom21)
    {
        // [SCENARIO] EG15 (a property): a company whose mappings the version-22 steps wrote, new or upgraded from 21 after a
        // person accepted the update. For each of STANDARD, REDUCED-9 and PRESS as both groups' default, every treatment
        // and direction resolves to the same category, or to the same refusal, for GOODS and PRODUCTS.
        var kernel = OnVersion(upgradedFrom21 ? 21 : EstonianSetup.Version, modules, rename1500: false);
        if (upgradedFrom21)
        {
            Assert.True(Run(kernel, SystemRun(21, 22), Additions()).Committed);
            Assert.True(Run(kernel, Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Ee))).Committed);
        }

        var cases = 0;
        var mapped = 0;
        foreach (var category in SalesMapped)
        {
            foreach (var group in new[] { EstonianPostingGroups.Goods, Products })
            {
                Given(kernel, Person, new UpdateProductPostingGroup(Guid.NewGuid(), group, DefaultTaxCategory: NewDay.Kernel.Optional.Of(category)));
            }

            foreach (var treatment in new[] { PartyVatTreatment.Eu, PartyVatTreatment.NonEu })
            {
                foreach (var direction in new[] { TaxDirection.Sales, TaxDirection.Purchase })
                {
                    var goods = await ResolveAsync(kernel, EstonianPostingGroups.Goods, treatment, direction);
                    var products = await ResolveAsync(kernel, Products, treatment, direction);
                    Assert.True(goods == products, $"{modules}, {(upgradedFrom21 ? "upgraded" : "new")}: {treatment} {direction} {category}: GOODS {goods}, PRODUCTS {products}.");
                    cases++;
                    mapped += products.StartsWith("category ", StringComparison.Ordinal) ? 1 : 0;
                }
            }
        }

        // Not vacuous: 3 categories × 2 treatments × 2 directions, of which sales to eu and non-eu (6) and STANDARD purchases
        // from eu (1) are mapped.
        Assert.Equal((12, 7), (cases, mapped));
        Assert.Equal("category " + EstonianTaxCategories.Export, await ResolveAsync(kernel, Products, PartyVatTreatment.NonEu, TaxDirection.Sales));
    }

    /// <summary>The line's effective category (<c>category X</c>) or the refusal's code (<c>refused code</c>) for a defaulted line of <paramref name="group"/>.</summary>
    private static async Task<string> ResolveAsync(InMemoryKernel kernel, string group, PartyVatTreatment treatment, TaxDirection direction)
    {
        var party = new TaxParty(treatment, IsBusiness: true, "customer.vat-treatment-required", "customer.update", "customer");
        var resolution = await kernel.ReadCommittedAsync(
            Person,
            reads => TaxCategoryDefaults.Resolve(Company, null, group, party, direction, "lines[0].taxCategory", "lines[0].productGroup", reads),
            TestContext.Current.CancellationToken);
        return resolution.Resolved ? "category " + resolution.Category : "refused " + resolution.Error!.Code;
    }
}
