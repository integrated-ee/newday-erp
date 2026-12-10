using NewDay.Kernel;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// docs/specs/production-web.md (#517) PW13: the refusals the <i>New production order</i> form shows, each on its field
/// with its next step, built as the form builds the command (the form view's $today default for startDate).
/// </summary>
public sealed class NewOrderRefusalTests
{
    private static Command NewOrder(ManufacturingHarness h, string item, decimal quantity) =>
        CommandFrom(h.Kernel, "production.create-order", new System.Text.Json.Nodes.JsonObject
        {
            ["itemNo"] = item,
            ["locationCode"] = Plant,
            ["quantity"] = quantity,
            ["startDate"] = "2026-11-02",
        });

    [Fact]
    public void PW13_quantity_0_no_BOM_and_an_average_actual_cost_output_are_refused_on_their_fields()
    {
        // [SCENARIO] PW13: TABLE quantity 0 → production.quantity-invalid on quantity; BOARD → production.bom-missing on
        // itemNo with the next step bom.certify; KIT while average → production.average-output on itemNo with the next step
        // item.change-costing-method.
        var h = NewHarness();

        Assert.Equal("quantity", Error(h.Refuse(NewOrder(h, T, 0m)), "production.quantity-invalid").Field);

        var bom = Error(h.Refuse(NewOrder(h, B, 5m)), "production.bom-missing");
        Assert.Equal(("itemNo", "bom.certify"), (bom.Field, bom.Suggestion?.Command));

        var averageKit = NewHarness(new UpdateItem(Id(), K, CostingMethod: CostingMethod.Average));
        var average = Error(averageKit.Refuse(NewOrder(averageKit, K, 5m)), "production.average-output");
        Assert.Equal(("itemNo", "item.change-costing-method"), (average.Field, average.Suggestion?.Command));

        // The same form with a valid quantity and a certified BOM commits MO-1 (the form's command is complete).
        Assert.Equal("MO-1", OrderNo(h.Run(NewOrder(h, T, 10m))));
    }
}
