using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md section 1, AP3–AP5 (#505): the kinds the shipped packs declare. AP3 is proved on the
/// shipped EE pack, whose gated steps (inventory, orders, manufacturing) must keep the kind, <c>Requires</c> and
/// <c>Completes</c> they were declared with (<c>Gate</c>/<c>Gated</c> are private to the localization).
/// </summary>
public sealed class EstonianPackKindTests
{
    private static SetupStep Step(string key) => Assert.Single(EstonianSetup.Pack.Steps, s => s.Key == key);

    [Fact]
    public void AP4_the_1500_update_is_modifying_and_the_GOODS_inventory_setup_is_additive_and_requires_it()
    {
        var update = Step("account-update:1500:no-direct-posting");
        Assert.Equal(PackStepKind.Modifying, update.Kind);
        Assert.Empty(update.Requires);

        // AP3: the GOODS inventory setup is gated on the inventory module and keeps its kind and Requires.
        var goods = Step("inventory-setup:GOODS");
        Assert.Equal(PackStepKind.Additive, goods.Kind);
        Assert.Equal(["account-update:1500:no-direct-posting"], goods.Requires);
        Assert.Null(goods.Completes);
    }

    [Fact]
    public void AP4_the_standard_cost_completion_of_GOODS_is_modifying()
    {
        Assert.Equal(PackStepKind.Modifying, Step("inventory-setup-standard:GOODS").Kind);
    }

    [Theory]
    [InlineData("order-setup:GOODS")]
    [InlineData("inventory-setup:PRODUCTS")]
    [InlineData("order-setup:PRODUCTS")]
    [InlineData("manufacturing-setup:GOODS")]
    [InlineData("manufacturing-setup:PRODUCTS")]
    [InlineData("manufacturing-settings")]
    public void AP4_AP3_the_other_explicit_setup_steps_are_additive_with_nothing_required(string key)
    {
        var step = Step(key);
        Assert.Equal((PackStepKind.Additive, 0, (string?)null), (step.Kind, step.Requires.Count, step.Completes));
    }

    [Fact]
    public void AP4_builder_steps_of_the_EE_pack_have_the_builder_kinds()
    {
        foreach (var step in EstonianSetup.Pack.Steps)
        {
            var prefix = step.Key.Split(':')[0];
            switch (prefix)
            {
                case "account":
                case "customer-posting-group":
                case "vendor-posting-group":
                case "product-posting-group":
                case "general-posting-setup":
                case "number-series":
                case "tax-category":
                case "tax-treatment-mapping":
                    Assert.True(step.Kind == PackStepKind.Additive, step.Key + " must be Additive");
                    break;
                case "tax-rate":
                case "tax-rate-correction":
                case "account-update":
                    Assert.True(step.Kind == PackStepKind.Modifying, step.Key + " must be Modifying");
                    break;
                case "product-group-tax-default":
                    Assert.True(step.Kind == PackStepKind.Additive, step.Key + " must be Additive");
                    Assert.Equal("product-posting-group:" + step.Key.Split(':')[1], step.Completes);
                    break;
            }
        }

        Assert.Contains(EstonianSetup.Pack.Steps, s => s.Key.StartsWith("tax-rate:", StringComparison.Ordinal));
        Assert.Contains(EstonianSetup.Pack.Steps, s => s.Key.StartsWith("product-group-tax-default:", StringComparison.Ordinal));
    }

    [Fact]
    public void AP4_no_EE_step_is_delegating()
    {
        Assert.DoesNotContain(EstonianSetup.Pack.Steps, s => s.Kind == PackStepKind.Delegating);
    }

    [Fact]
    public void AP5_the_ECB_schedule_of_the_EU_pack_is_delegating()
    {
        var schedule = Assert.Single(EuLocalizationModule.Pack.Steps, s => s.Key == "schedule:" + EuLocalizationModule.EcbScheduleCode);

        Assert.Equal(PackStepKind.Delegating, schedule.Kind);
        Assert.All(EuLocalizationModule.Pack.Steps.Where(s => s != schedule), s => Assert.NotEqual(PackStepKind.Delegating, s.Kind));
    }
}
