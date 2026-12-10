using NewDay.Kernel;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Production orders (docs/specs/manufacturing.md section 6): create, release, change, cancel, and the refusals of
/// MF52–MF56, plus MF4 (a time posting before a work center's first rate).
/// </summary>
public sealed class ProductionOrderTests
{
    [Fact]
    public void MF50_create_order_explodes_the_BOM_and_routing_scaled_to_the_quantity()
    {
        // [SCENARIO] MF50
        var h = NewHarness();

        var result = h.RunSimulated(CreateOrder(T, 10m, Nov(2)));

        var no = OrderNo(result);
        Assert.StartsWith("MO-", no, StringComparison.Ordinal);
        var created = Assert.Single(Emitted<ProductionOrderCreated>(result));
        Assert.Equal((no, T, Plant, Nov(2), 10m, ProductionSharing.Planned), (created.OrderNo, created.ItemNo, created.LocationCode, created.StartDate, created.Quantity, created.Sharing));
        Assert.Equal(V1Code, created.BomVersion);
        Assert.Equal(V1Code, created.RoutingVersion);

        var order = Order(h.Kernel, no)!;
        Assert.Equal(ProductionOrderStatus.Draft, order.Status);
        Assert.Equal(1L, h.Kernel.Load(ProductionStreams.Order(Company, no)).Version);
        Assert.Equal(
            new[] { (1, B, 40m), (2, Sw, 160m), (3, R, 5m) },
            order.Components.Select(c => (c.LineNo, c.ItemNo, c.ExpectedQuantity)).ToArray());
        Assert.All(order.Components, c => Assert.Equal((Plant, 0m, false), (c.LocationCode, c.ConsumedQuantity, c.Unplanned)));
        // CNC: setup 1.0 + run 0.2 × 10 = 3.0 h; ASSY run 0.5 × 10 = 5.0 h.
        Assert.Equal(
            new[] { (10, Cnc, 3.0m), (20, Assy, 5.0m) },
            order.Operations.Select(o => (o.OperationNo, o.WorkCenterCode, o.ExpectedHours)).ToArray());
        var output = Assert.Single(order.Outputs);
        Assert.Equal((T, 10m, 0m), (output.ItemNo, output.PlannedQuantity, output.OutputQuantity));
        Assert.Null(order.CostSheet);

        // A draft has no money effect.
        Assert.Empty(result.JournalEntries);
    }

    [Fact]
    public void MF51_release_snapshots_the_active_standard_cost_sheet()
    {
        // [SCENARIO] MF51
        var h = NewHarness();
        var no = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));

        var result = h.RunSimulated(Release(no, Nov(2)));

        var released = Assert.Single(Emitted<ProductionOrderReleased>(result));
        Assert.Equal((no, Products, Wip), (released.OrderNo, released.ProductGroup, released.WipAccount));
        var expected = Entry(h.Kernel, T, Std2026).Sheet;
        Assert.NotNull(expected);
        Assert.Equal(Json(expected), Json(released.CostSheet));
        var order = Order(h.Kernel, no)!;
        Assert.Equal(ProductionOrderStatus.Released, order.Status);
        Assert.Equal(Json(expected), Json(order.CostSheet));
        Assert.Empty(result.JournalEntries);
    }

    [Fact]
    public void MF52_create_refusals_bom_missing_quantity_invalid_no_valid_version_average_output_whole_serial_units()
    {
        // [SCENARIO] MF52
        var h = NewHarness(Item("KIT-A", "Kit, average", "PCS", Products, CostingMethod.Average), Bom("KIT-A", V1Code, Oct(1), Line(Sw, 10m)), Certify("KIT-A", V1Code));

        var noBom = Error(h.Refuse(CreateOrder(B, 10m, Nov(2))), "production.bom-missing");
        Assert.Equal("itemNo", noBom.Field);

        Assert.Equal("quantity", Error(h.Refuse(CreateOrder(T, 0m, Nov(2))), "production.quantity-invalid").Field);
        Assert.Equal("quantity", Error(h.Refuse(CreateOrder(T, -1m, Nov(2))), "production.quantity-invalid").Field);

        var noVersion = Error(h.Refuse(CreateOrder(T, 10m, new DateOnly(2026, 9, 15))), "production.bom-missing");
        Assert.Equal("2026-09-15", Arg(noVersion, "date"));

        var average = Error(h.Refuse(CreateOrder("KIT-A", 10m, Nov(2))), "production.average-output");
        Assert.Equal("itemNo", average.Field);

        Assert.Equal("quantity", Error(h.Refuse(CreateOrder(Ms, 1.5m, Nov(2))), "production.quantity-invalid").Field);
    }

    [Fact]
    public void MF53_change_order_scales_components_and_hours_then_refuses_a_quantity_below_output()
    {
        // [SCENARIO] MF53
        var h = NewHarness();
        var no = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(no, Nov(2)));
        h.Run(Consume(no, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1")));
        h.Run(Output(no, Nov(5), 4m, lot: "T-1"));

        var result = h.RunSimulated(new ChangeProductionOrder(Id(), no, Nov(6), Quantity: 12m));

        var changed = Assert.Single(Emitted<ProductionOrderChanged>(result));
        Assert.Equal(12m, changed.Quantity);
        var order = Order(h.Kernel, no)!;
        Assert.Equal(12m, order.Quantity);
        Assert.Equal(new[] { (B, 48m), (Sw, 192m), (R, 6m) }, order.Components.Select(c => (c.ItemNo, c.ExpectedQuantity)).ToArray());
        // Hours are recomputed from the routing (setup + run × quantity), not scaled pro rata: CNC 1.0 + 0.2 × 12 = 3.4.
        Assert.Equal(new[] { (10, 3.4m), (20, 6.0m) }, order.Operations.Select(o => (o.OperationNo, o.ExpectedHours)).ToArray());
        Assert.Equal(12m, Assert.Single(order.Outputs).PlannedQuantity);
        // Consumed quantities survive the change.
        Assert.Equal(42m, order.Components.Single(c => c.ItemNo == B).ConsumedQuantity);

        var below = Error(h.Refuse(new ChangeProductionOrder(Id(), no, Nov(6), Quantity: 3m)), "production.quantity-below-output");
        Assert.Equal("4", Arg(below, "output"));
        Assert.Equal("quantity", below.Field);
    }

    [Fact]
    public void MF54_cancel_a_released_order_without_postings_then_refuse_after_a_posting_suggesting_close()
    {
        // [SCENARIO] MF54
        var h = NewHarness();
        var first = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(first, Nov(2)));

        var cancelled = h.RunSimulated(new CancelProductionOrder(Id(), first));

        Assert.Single(Emitted<ProductionOrderCancelled>(cancelled));
        Assert.Equal(ProductionOrderStatus.Cancelled, Order(h.Kernel, first)!.Status);
        Assert.Empty(cancelled.JournalEntries);
        Assert.Equal("orderNo", Error(h.Refuse(Consume(first, Nov(3), Comp(1, 1m))), "production.order-not-released").Field);

        var second = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(second, Nov(2)));
        h.Run(Consume(second, Nov(3), Comp(1, 1m)));

        var refused = Error(h.Refuse(new CancelProductionOrder(Id(), second)), "production.order-has-postings");
        Assert.Equal("production.close-order", refused.Suggestion?.Command);
        Assert.Equal(ProductionOrderStatus.Released, Order(h.Kernel, second)!.Status);
    }

    [Fact]
    public void MF54_cancel_needs_a_reason()
    {
        var h = NewHarness();
        var no = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));

        var result = h.Refuse(new CancelProductionOrder(Id(), no), NoReason);

        Assert.Contains(result.Errors, e => e.Code == "kernel.reason-required");
    }

    [Fact]
    public void MF55_a_posting_on_a_draft_order_is_refused_suggesting_release()
    {
        // [SCENARIO] MF55
        var h = NewHarness();
        var no = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));

        foreach (var command in new Command[] { Consume(no, Nov(3), Comp(1, 1m)), Time(no, Nov(3), Op(10, 1m)), Output(no, Nov(3), 1m, lot: "T-1") })
        {
            var error = Error(h.Refuse(command), "production.order-not-released");
            Assert.Equal("orderNo", error.Field);
            Assert.Equal("production.release-order", error.Suggestion?.Command);
        }
    }

    [Fact]
    public void MF56_release_of_a_standard_item_without_an_active_standard_is_refused()
    {
        // [SCENARIO] MF56: T2 is a standard item with a certified BOM but no active standard.
        var h = NewHarness(
            Item("TABLE-2", "Table 2", "PCS", Products, CostingMethod.Standard, ItemTracking.Lot),
            Bom("TABLE-2", V1Code, Oct(1), Line(B, 4m)),
            Certify("TABLE-2", V1Code));
        var no = OrderNo(h.Run(CreateOrder("TABLE-2", 10m, Nov(2))));

        var error = Error(h.Refuse(Release(no, Nov(2))), "item.standard-cost-missing");

        Assert.Equal("orderNo", error.Field);
        Assert.Equal(ProductionOrderStatus.Draft, Order(h.Kernel, no)!.Status);
    }

    [Fact]
    public void MF4_a_time_posting_dated_before_the_work_centers_first_rate_is_refused()
    {
        // [SCENARIO] MF4. The givens close every period before November, so the row's 15 Sep cannot reach the rate rule;
        // the same rule is shown with a work center whose first rate is from 1 Dec and a time posting on 15 Nov (choice C5).
        var h = NewHarness(
            new CreateWorkCenter(Id(), "LATE", "Late rate", Rates: [Rate(Dec(1), 30.00m)]),
            Item("LATE-P", "Late product", "PCS", Products, CostingMethod.Fifo),
            Bom("LATE-P", V1Code, Oct(1), Line(Sw, 1m)),
            Certify("LATE-P", V1Code),
            Routing("LATE-P", V1Code, Oct(1), 1m, new RoutingOperation(10, "LATE", "Work", RunHours: 1m)),
            CertifyRouting("LATE-P", V1Code));
        var no = OrderNo(h.Run(CreateOrder("LATE-P", 1m, Nov(2))));
        h.Run(Release(no, Nov(2)));

        var error = Error(h.Refuse(Time(no, Nov(15), Op(10, 1m))), "work-center.no-rate");

        Assert.Equal("lines[0].operationNo", error.Field);
        Assert.Equal("2026-11-15", Arg(error, "date"));
    }
}
