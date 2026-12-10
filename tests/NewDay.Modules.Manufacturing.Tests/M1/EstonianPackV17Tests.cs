using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md "Localization", version 17 (M1), with each step in the module that owns it (decisions 71
/// and 81): the inventory step (1530, 4030, 4040, 4060, PRODUCTS, the PPV and revaluation accounts on GOODS and PRODUCTS,
/// series SV), the orders step (PRODUCTS → 2110 / 1510 / 4030 / 4000) and the manufacturing step (1520, 4050, 4070, 4400,
/// the GOODS and PRODUCTS manufacturing setups, the settings, series MO and MP). A distribution without Manufacturing gets
/// the first two and none of the third.
/// <para>Deferred: the guarded update of an existing GOODS setup from an older pack (needs an older-pack harness, as
/// Inventory's OlderEstonianPack; left to the implementation together with the pinned v17 fingerprint).</para>
/// </summary>
public sealed class EstonianPackV17Tests
{
    private static InMemoryKernel Applied(IModule[]? modules = null)
    {
        var kernel = EmptyKernel(modules);
        Run(kernel, new CreateCompany(Id(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)));
        Run(kernel, new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode));
        return kernel;
    }

    private static AccountState? AccountOf(InMemoryKernel kernel, string no) => kernel.State<AccountState>(FinanceStreams.Account(Company, no));

    private static NumberSeriesState? SeriesOf(InMemoryKernel kernel, string code) => kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, code));

    [Fact]
    public void The_pack_is_at_least_version_17()
    {
        Assert.True(EstonianSetup.Version >= 17, $"Estonian pack version {EstonianSetup.Version}: the M1 content needs version 17.");
    }

    [Theory]
    [InlineData("1530", "Valmistoodang", AccountCategory.Asset, false)]
    [InlineData("4030", "Müüdud valmistoodangu kulu", AccountCategory.Expense, true)]
    [InlineData("4040", "Ostuhinna hälbed", AccountCategory.Expense, true)]
    [InlineData("4060", "Standardkulu ümberhindlus", AccountCategory.Expense, true)]
    [InlineData("1520", "Lõpetamata toodang", AccountCategory.Asset, false)]
    [InlineData("4050", "Tootmise hälbed", AccountCategory.Expense, true)]
    [InlineData("4070", "Ebatavalised tootmiskaod", AccountCategory.Expense, true)]
    [InlineData("4400", "Toodangu kulude kapitaliseerimine varudesse", AccountCategory.Expense, true)]
    public void The_pack_adds_the_M1_accounts(string no, string name, AccountCategory category, bool directPosting)
    {
        var account = AccountOf(Applied(), no);

        Assert.NotNull(account);
        Assert.Equal((no, name, category, directPosting), (account.No, account.Name, account.Category, account.DirectPosting));
    }

    [Fact]
    public void The_inventory_step_adds_PRODUCTS_and_the_PPV_and_revaluation_accounts_on_GOODS_and_PRODUCTS_and_series_SV()
    {
        var kernel = Applied();

        var group = kernel.State<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(Company, Products));
        Assert.NotNull(group);
        Assert.Equal(("Valmistooted", (string?)EstonianTaxCategories.Standard), (group.Description, group.DefaultTaxCategory));

        // v18 (M2, #151) moves PRODUCTS adjustment and revaluation to 4080 and gives GOODS a production consumption
        // account (EstonianPackV18Tests); what v17 set and v18 keeps is asserted here.
        var products = kernel.State<InventoryPostingSetupState>(InventoryStreams.PostingSetup(Company, Products));
        Assert.NotNull(products);
        Assert.Equal((Products, FinishedGoods, (string?)Ppv), (products.ProductGroup, products.InventoryAccount, products.PurchasePriceVarianceAccount));
        var goods = kernel.State<InventoryPostingSetupState>(InventoryStreams.PostingSetup(Company, Goods));
        Assert.NotNull(goods);
        Assert.Equal((Goods, InventoryAccount, Adjustment, (string?)Ppv, (string?)Revaluation), (goods.ProductGroup, goods.InventoryAccount, goods.AdjustmentAccount, goods.PurchasePriceVarianceAccount, goods.StandardRevaluationAccount));

        Assert.Equal(new NumberSeriesState(SvSeries, "SV-", 0), SeriesOf(kernel, SvSeries));
    }

    [Fact]
    public void The_orders_step_adds_the_PRODUCTS_order_setup_with_COGS_4030()
    {
        var kernel = Applied();

        Assert.Equal(
            new OrderPostingSetupState(Products, Grni, Sni, "4030", Adjustment),
            kernel.State<OrderPostingSetupState>(OrderStreams.PostingSetup(Company, Products)));
    }

    [Fact]
    public void The_manufacturing_step_adds_the_setups_the_settings_and_series_MO_and_MP()
    {
        var kernel = Applied();

        foreach (var group in new[] { Goods, Products })
        {
            Assert.Equal(
                new ManufacturingPostingSetupState(group, Wip, "4050", "4050", "4050", "4050", "4050", "4050", "4050", "4050", "4050", "4070"),
                kernel.State<ManufacturingPostingSetupState>(ManufacturingStreams.PostingSetup(Company, group)));
        }

        // v18 (M2, #151) adds capitalisation 4400 to the settings (EstonianPackV18Tests).
        var settings = kernel.State<ManufacturingSettingsState>(ManufacturingStreams.Settings(Company));
        Assert.NotNull(settings);
        Assert.Equal(("4400", "4400"), (settings.AppliedLabourAccount, settings.AppliedMachineAccount));
        Assert.Equal(new NumberSeriesState("MO", "MO-", 0), SeriesOf(kernel, "MO"));
        Assert.Equal(new NumberSeriesState("MP", "MP-", 0), SeriesOf(kernel, "MP"));
    }

    [Fact]
    public void Without_Manufacturing_the_pack_applies_the_inventory_and_orders_steps_only()
    {
        var kernel = Applied(ModulesWithoutManufacturing());

        Assert.NotNull(AccountOf(kernel, FinishedGoods));
        Assert.NotNull(AccountOf(kernel, Ppv));
        Assert.NotNull(kernel.State<OrderPostingSetupState>(OrderStreams.PostingSetup(Company, Products)));
        Assert.NotNull(SeriesOf(kernel, SvSeries));

        Assert.Null(AccountOf(kernel, Wip));
        Assert.Null(AccountOf(kernel, "4050"));
        Assert.Null(AccountOf(kernel, "4070"));
        Assert.Null(AccountOf(kernel, "4400"));
        Assert.Null(SeriesOf(kernel, "MO"));
        Assert.Null(SeriesOf(kernel, "MP"));
    }

    [Fact]
    public async Task Account_uses_name_1520_as_WIP_once_the_pack_set_up_manufacturing()
    {
        var kernel = Applied();

        var uses = await AccountUses(kernel);

        Assert.Contains(uses, u => u.Account == Wip && u.Use == "wip");
    }
}
