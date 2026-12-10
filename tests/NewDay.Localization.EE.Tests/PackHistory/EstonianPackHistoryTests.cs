using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// The fixture's own checks (docs/specs/auto-pack-updates.md section 10 and "Increments and test notes", #505): each
/// version only adds keys (but v20, which replaces PRESS's rate row from 2022-01-01 with the one from 2022-08-01),
/// <c>At(19)</c> plus the keys of version 20 is the current key set, the content differences the
/// version comment names are there, and every version applies in full with today's <c>countrypack.apply</c> (with every
/// optional module), so the properties AP-P1 and AP-P3 start from states a real company could have had.
/// </summary>
public sealed class EstonianPackHistoryTests
{
    private static string[] Keys(SetupPack pack) => [.. pack.Steps.Select(s => s.Key)];

    [Fact]
    public void Each_version_is_pack_EE_at_that_version()
    {
        foreach (var version in EstonianPackHistory.Versions)
        {
            var pack = EstonianPackHistory.At(version);
            Assert.Equal(("EE", version, (string?)"EE"), (pack.Code, pack.Version, pack.Country));
        }

        Assert.Same(EstonianSetup.Pack, EstonianPackHistory.At(EstonianSetup.Version));
        Assert.Equal(22, EstonianSetup.Version);
        Assert.Equal(21, EstonianPackHistory.Last);
        Assert.Throws<ArgumentOutOfRangeException>(() => EstonianPackHistory.At(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => EstonianPackHistory.At(23));
    }

    [Fact]
    public void Version_19_plus_the_keys_of_version_20_without_the_replaced_PRESS_row_is_version_20()
    {
        // [SCENARIO] PP11 (spec vat-returns-history "EE pack v20", decision E8): v20 adds two keys and replaces one.
        var current = Keys(EstonianPackHistory.At(20)).ToHashSet(StringComparer.Ordinal);
        var v19 = Keys(EstonianPackHistory.At(19));

        var rebuilt = v19.Where(k => k != EstonianPackHistory.PressRowBefore20).Concat(EstonianPackHistory.Version20Keys).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(current.Order(StringComparer.Ordinal), rebuilt.Order(StringComparer.Ordinal));
        Assert.Contains(EstonianPackHistory.PressRowBefore20, v19);
        Assert.DoesNotContain(EstonianPackHistory.PressRowBefore20, current);
        Assert.Empty(v19.Intersect(EstonianPackHistory.Version20Keys));
        Assert.Equal(["tax-rate:PRESS:2022-08-01", "tax-rate-correction:PRESS:2022-01-01"], EstonianPackHistory.Version20Keys);
    }

    [Fact]
    public void Version_20_plus_the_planning_series_is_version_21_in_the_same_order()
    {
        // Planning P3 (#492): v21 appends number-series:PLN after v20's last step and changes no other step.
        Assert.Equal(Keys(EstonianPackHistory.At(20)).Concat(EstonianPackHistory.Version21Keys), Keys(EstonianPackHistory.At(21)));
        Assert.Equal(["number-series:PLN"], EstonianPackHistory.Version21Keys);
        Assert.Equal(21, EstonianPackHistory.IntroducedIn("number-series:PLN"));
    }

    [Fact]
    public void Version_21_plus_the_keys_of_version_22_is_the_current_pack()
    {
        // Spec ee-products-vat-mapping (#599): v22 adds the two PRODUCTS mapping steps and the two general setups and
        // changes no other step's place.
        var v21 = Keys(EstonianPackHistory.At(21));
        var current = Keys(EstonianSetup.Pack);

        Assert.Equal(current.Order(StringComparer.Ordinal), v21.Concat(EstonianPackHistory.Version22Keys).Order(StringComparer.Ordinal));
        Assert.Empty(v21.Intersect(EstonianPackHistory.Version22Keys));
        Assert.Equal(v21, current.Where(k => !EstonianPackHistory.Version22Keys.Contains(k)));
        Assert.All(EstonianPackHistory.Version22Keys, k => Assert.Equal(22, EstonianPackHistory.IntroducedIn(k)));
    }

    [Fact]
    public void Version_18_plus_the_keys_of_version_19_is_version_19()
    {
        var rebuilt = Keys(EstonianPackHistory.At(18)).Concat(EstonianPackHistory.Version19Keys).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(Keys(EstonianPackHistory.At(19)).Order(StringComparer.Ordinal), rebuilt.Order(StringComparer.Ordinal));
        Assert.Empty(Keys(EstonianPackHistory.At(18)).Intersect(EstonianPackHistory.Version19Keys));
        Assert.Single(EstonianPackHistory.Version19Keys);
    }

    [Fact]
    public void In_version_19_the_PRESS_row_is_5_percent_from_2022_01_01_in_the_place_of_version_20s_row()
    {
        // [SCENARIO] PP11: the content difference of v20 (decision E8).
        var v19 = EstonianPackHistory.At(19).Steps;
        var current = EstonianSetup.Pack.Steps;

        var category = (CreateTaxCategory)v19.Single(s => s.Key == "tax-category:PRESS").Create(Guid.Empty);
        Assert.Equal(
            [(new DateOnly(2009, 1, 1), 9m), (new DateOnly(2022, 1, 1), 5m), (new DateOnly(2025, 1, 1), 9m)],
            category.Rates.Select(r => (r.ValidFrom, r.Percent)));
        var row = v19.Single(s => s.Key == EstonianPackHistory.PressRowBefore20);
        Assert.Equal(PackStepKind.Modifying, row.Kind);
        Assert.Equal(KernelJson.Canonical(new SetTaxRate(Guid.Empty, "PRESS", new DateOnly(2022, 1, 1), 5m)), KernelJson.Canonical(row.Create(Guid.Empty)));
        var index = v19.ToList().FindIndex(s => s.Key == EstonianPackHistory.PressRowBefore20);
        Assert.Equal(index, current.ToList().FindIndex(s => s.Key == EstonianPackHistory.PressRow20));
        Assert.DoesNotContain(v19, s => s.Key == EstonianPackHistory.PressCorrection20);

        // Every other PRESS-free step is the current one, in the same place.
        Assert.Equal(
            current.Where(s => !s.Key.Contains("PRESS", StringComparison.Ordinal) && EstonianPackHistory.IntroducedIn(s.Key) <= 19).Select(s => s.Key),
            v19.Where(s => !s.Key.Contains("PRESS", StringComparison.Ordinal)).Select(s => s.Key));
    }

    [Fact]
    public void Version_17_plus_the_keys_of_version_18_is_version_18()
    {
        var rebuilt = Keys(EstonianPackHistory.At(17)).Concat(EstonianPackHistory.Version18Keys).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(Keys(EstonianPackHistory.At(18)).Order(StringComparer.Ordinal), rebuilt.Order(StringComparer.Ordinal));
        Assert.Empty(Keys(EstonianPackHistory.At(17)).Intersect(EstonianPackHistory.Version18Keys));
        Assert.Equal(4, EstonianPackHistory.Version18Keys.Count);
    }

    [Fact]
    public void Version_16_plus_the_keys_of_version_17_is_version_17()
    {
        var rebuilt = Keys(EstonianPackHistory.At(16)).Concat(EstonianPackHistory.Version17Keys).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(Keys(EstonianPackHistory.At(17)).Order(StringComparer.Ordinal), rebuilt.Order(StringComparer.Ordinal));
        Assert.Empty(Keys(EstonianPackHistory.At(16)).Intersect(EstonianPackHistory.Version17Keys));
    }

    [Fact]
    public void Each_version_keeps_every_key_of_the_one_before_in_the_current_order()
    {
        // v20 replaces PRESS's rate row from 2022-01-01 with the one from 2022-08-01 (decision E8); up to 19 the order is v19's.
        for (var version = 2; version <= EstonianSetup.Version; version++)
        {
            var order = Keys(version <= 19 ? EstonianPackHistory.At(19) : EstonianSetup.Pack).ToList();
            var before = Keys(EstonianPackHistory.At(version - 1)).Where(k => version <= 19 || k != EstonianPackHistory.PressRowBefore20);
            var now = Keys(EstonianPackHistory.At(version));
            Assert.Superset(before.ToHashSet(StringComparer.Ordinal), now.ToHashSet(StringComparer.Ordinal));
            Assert.Equal(now.OrderBy(order.IndexOf).ToArray(), now);
        }
    }

    [Theory]
    [InlineData("product-posting-group:GOODS", 3)]
    [InlineData("vendor-posting-group:EU", 4)]
    [InlineData("number-series:PI", 4)]
    [InlineData("number-series:SQ", 5)]
    [InlineData("number-series:PM", 6)]
    [InlineData("product-group-tax-default:SERVICES", 7)]
    [InlineData("tax-treatment-mapping:non-eu", 7)]
    [InlineData("tax-category:OUTSIDE-SCOPE", 7)]
    [InlineData("tax-rate:OUTSIDE-SCOPE:2004-05-01", 7)]
    [InlineData("account:4520", 8)]
    [InlineData("account:1350", 9)]
    [InlineData("number-series:V", 10)]
    [InlineData("number-series:BP", 11)]
    [InlineData("account-update:1500:no-direct-posting", 12)]
    [InlineData("inventory-setup:GOODS", 12)]
    [InlineData("order-setup:GOODS", 13)]
    [InlineData("account:2110", 13)]
    [InlineData("number-series:SH", 14)]
    [InlineData("number-series:CA", 15)]
    [InlineData("number-series:SRT", 16)]
    [InlineData("manufacturing-settings", 17)]
    [InlineData("general-posting-setup:DOMESTIC:GOODS", 3)]
    [InlineData("general-posting-setup:DOMESTIC:PRODUCTS", 17)]
    [InlineData("account:4080", 18)]
    [InlineData("manufacturing-settings-capitalisation", 18)]
    [InlineData("ledger-setup:year-end-result-account", 19)]
    [InlineData("tax-rate:PRESS:2022-08-01", 20)]
    [InlineData("tax-rate-correction:PRESS:2022-01-01", 20)]
    [InlineData("number-series:PLN", 21)]
    [InlineData("tax-treatment-mapping-products:eu", 22)]
    [InlineData("tax-treatment-mapping-products:non-eu", 22)]
    [InlineData("general-posting-setup:EU:PRODUCTS", 22)]
    [InlineData("general-posting-setup:FOREIGN:PRODUCTS", 22)]
    [InlineData("account:1500", 1)]
    [InlineData("tax-category:STANDARD", 1)]
    [InlineData("customer-posting-group:EU", 1)]
    [InlineData("number-series:SI", 1)]
    public void A_key_is_in_the_versions_from_the_one_that_introduced_it(string key, int version)
    {
        Assert.Equal(version, EstonianPackHistory.IntroducedIn(key));
        if (version > 1)
        {
            Assert.DoesNotContain(key, Keys(EstonianPackHistory.At(version - 1)));
        }

        Assert.Contains(key, Keys(EstonianPackHistory.At(version)));
    }

    [Fact]
    public void Before_version_2_tax_category_names_repeat_the_rate()
    {
        var standard = (CreateTaxCategory)EstonianPackHistory.At(1).Steps.Single(s => s.Key == "tax-category:STANDARD").Create(Guid.Empty);
        var current = (CreateTaxCategory)EstonianSetup.Pack.Steps.Single(s => s.Key == "tax-category:STANDARD").Create(Guid.Empty);

        Assert.NotEqual(current.Name, standard.Name);
        Assert.Contains("24%", standard.Name, StringComparison.Ordinal);
        Assert.Equal(current.Name, ((CreateTaxCategory)EstonianPackHistory.At(2).Steps.Single(s => s.Key == "tax-category:STANDARD").Create(Guid.Empty)).Name);
    }

    [Fact]
    public void Before_version_12_account_1500_allows_direct_posting()
    {
        Assert.True(((CreateAccount)EstonianPackHistory.At(11).Steps.Single(s => s.Key == "account:1500").Create(Guid.Empty)).DirectPosting);
        Assert.False(((CreateAccount)EstonianPackHistory.At(12).Steps.Single(s => s.Key == "account:1500").Create(Guid.Empty)).DirectPosting);
    }

    [Fact]
    public void In_versions_12_to_16_the_GOODS_inventory_setup_names_no_variance_or_revaluation_account()
    {
        foreach (var version in new[] { 12, 16 })
        {
            var setup = (SetInventoryPostingSetup)EstonianPackHistory.At(version).Steps.Single(s => s.Key == "inventory-setup:GOODS").Create(Guid.Empty);
            Assert.Equal((EstonianAccounts.Inventory, (string?)null, (string?)null), (setup.InventoryAccount, setup.PurchasePriceVarianceAccount, setup.StandardRevaluationAccount));
        }

        var current = (SetInventoryPostingSetup)EstonianSetup.Pack.Steps.Single(s => s.Key == "inventory-setup:GOODS").Create(Guid.Empty);
        Assert.Equal((EstonianAccounts.PurchasePriceVariance, EstonianAccounts.StandardRevaluation), (current.PurchasePriceVarianceAccount, current.StandardRevaluationAccount));
    }

    [Fact]
    public void Each_step_keeps_its_kind_requires_and_completes_from_the_current_pack()
    {
        var current = EstonianSetup.Pack.Steps.ToDictionary(s => s.Key);
        foreach (var version in EstonianPackHistory.Versions)
        {
            foreach (var step in EstonianPackHistory.At(version).Steps)
            {
                // The PRESS row of versions 1–19 is in v20 the row from 2022-08-01 (decision E8).
                var now = current[step.Key == EstonianPackHistory.PressRowBefore20 ? EstonianPackHistory.PressRow20 : step.Key];
                Assert.Equal(now.Kind, step.Kind);
                Assert.Equal(now.Completes, step.Completes);
                Assert.Subset(now.Requires.ToHashSet(StringComparer.Ordinal), step.Requires.ToHashSet(StringComparer.Ordinal));
            }
        }
    }

    public static TheoryData<int> AllVersions() => new(EstonianPackHistory.Versions);

    [Theory]
    [MemberData(nameof(AllVersions))]
    public void Every_version_applies_in_full_with_every_module(int version)
    {
        var history = new EstonianPackHistoryModule(version);
        var kernel = EstonianHistoryKit.Kernel(history, EstonianHistoryKit.AllOptional);

        EstonianHistoryKit.ApplyAt(kernel, history, version);

        Assert.Equal(version, kernel.State<AppliedSetupPackState>(FinanceStreams.SetupPack(EstonianHistoryKit.Company, "EE"))?.Version);
        Assert.Equal(version < 12, kernel.State<AccountState>(FinanceStreams.Account(EstonianHistoryKit.Company, "1500"))!.DirectPosting);
    }
}
