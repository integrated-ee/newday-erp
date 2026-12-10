using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M4Data;
using static NewDay.Modules.Manufacturing.Tests.M4PendingMembers;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Subcontract lines on purchase orders (section 14, "Subcontracting (M4)"): MF144, the line itself (MF192), the checks
/// of <c>purchase.subcontract-link</c> on create and change (errata E44, E45) and <c>purchase.subcontract-unavailable</c>
/// without Manufacturing.
/// </summary>
public sealed class SubcontractLineTests
{
    [Fact]
    public void MF144_PO6_is_a_subcontract_line_on_MO6_operation_10_without_item_or_location_and_simulates_as_it_commits()
    {
        // [SCENARIO] MF144 (the given PO-6, and MF192's line members)
        var (h, docs) = GSubHarness(withPo: false);

        var result = h.RunSimulated(SubcontractPo(V3, Nov(6), SubcontractLine(docs.Mo6, 10, 5m, 12.50m)));

        var po = h.Kernel.State<PurchaseOrderState>(OrderStreams.PurchaseOrder(Company, PoNo(result)))!;
        var line = Assert.Single(po.Lines).Line;
        Assert.Equal(PurchaseOrderLineKind.Subcontract, line.KindOf());
        Assert.Equal((docs.Mo6, (int?)10), (line.ProductionOrderNoOf(), line.OperationNoOf()));
        Assert.Equal((5m, 12.50m, 62.50m), (line.Quantity, line.UnitPrice, line.Amount));
        Assert.Equal(62.50m, po.NetTotal);
        // A subcontract line posts nothing and moves nothing when the order is created.
        Assert.Empty(result.JournalEntries);
        Assert.DoesNotContain(result.Events, e => e.Stream.Category == InventoryStreams.StockCategory);
    }

    [Fact]
    public void MF144_an_operation_at_an_internal_work_center_is_refused_operation_not_subcontracted()
    {
        // [SCENARIO] MF144 (MO-1 op 10, at CNC)
        var (h, docs) = GSubHarness(withPo: false);

        var refused = h.Refuse(SubcontractPo(V3, Nov(7), SubcontractLine(docs.Mo1, 10, 5m, 12.50m)));

        Error(refused, "production.operation-not-subcontracted", "lines[0].operationNo");
    }

    [Fact]
    public void MF144_a_vendor_other_than_the_work_centers_is_refused_subcontract_vendor_mismatch_naming_V3()
    {
        // [SCENARIO] MF144 (MO-6 op 10 on a PO to V1); args vendor = the work center's vendor id (erratum E44)
        var (h, docs) = GSubHarness(withPo: false);

        var refused = h.Refuse(SubcontractPo(V1, Nov(7), SubcontractLine(docs.Mo6, 10, 5m, 12.50m)));

        var error = Error(refused, "production.subcontract-vendor-mismatch", "vendorId");
        Assert.Equal(V3, Guid.Parse(Arg(error, "vendor")));
    }

    [Fact]
    public void MF144_a_draft_orders_subcontract_operation_is_refused_order_not_released()
    {
        // [SCENARIO] MF144 (a draft order's subcontract operation)
        var (h, _) = GSubHarness(withPo: false);
        var draft = OrderNo(h.Run(CreateOrder(Tp, 2m, Nov(7))));

        var refused = h.Refuse(SubcontractPo(V3, Nov(7), SubcontractLine(draft, 10, 2m, 12.00m)));

        var error = Error(refused, "production.order-not-released", "lines[0].productionOrderNo");
        Assert.Equal("production.release-order", error.Suggestion?.Command);
    }

    [Fact]
    public void MF144_an_order_that_does_not_exist_is_refused_order_not_found()
    {
        // [SCENARIO] MF144 (order MO-99); field as the other line checks (erratum E44)
        var (h, _) = GSubHarness(withPo: false);

        var refused = h.Refuse(SubcontractPo(V3, Nov(7), SubcontractLine("MO-99", 10, 5m, 12.50m)));

        Error(refused, "production.order-not-found", "lines[0].productionOrderNo");
    }

    [Fact]
    public void An_operation_the_order_does_not_have_is_refused_operation_not_subcontracted()
    {
        // Spec: "the operation exists and is at a subcontract work center (production.operation-not-subcontracted)" (E45).
        var (h, docs) = GSubHarness(withPo: false);

        var refused = h.Refuse(SubcontractPo(V3, Nov(7), SubcontractLine(docs.Mo6, 20, 5m, 12.50m)));

        Error(refused, "production.operation-not-subcontracted", "lines[0].operationNo");
    }

    [Fact]
    public void A_closed_orders_subcontract_operation_is_refused_order_not_released()
    {
        // The link needs a released order; a closed one is not (E44).
        var (h, docs) = GSubHarness(withPo: false);
        h.Run(CloseOrder(docs.Mo6, Nov(7)));

        var refused = h.Refuse(SubcontractPo(V3, Nov(7), SubcontractLine(docs.Mo6, 10, 5m, 12.50m)));

        Error(refused, "production.order-not-released", "lines[0].productionOrderNo");
    }

    [Fact]
    public void The_errors_name_the_offending_line_when_the_subcontract_line_is_not_the_first()
    {
        // An item line first, then a bad subcontract line: the field is lines[1].
        var (h, docs) = GSubHarness(withPo: false);

        var refused = h.Refuse(SubcontractPo(V3, Nov(7), PoLine(B, 1m, 4.00m), SubcontractLine(docs.Mo1, 10, 5m, 12.50m)));

        Error(refused, "production.operation-not-subcontracted", "lines[1].operationNo");
    }

    [Fact]
    public void Change_order_runs_the_same_checks_on_a_subcontract_line_it_adds()
    {
        // Erratum E44: purchase.change-order checks every subcontract line it adds or changes.
        var (h, docs) = GSubHarness();
        var draft = OrderNo(h.Run(CreateOrder(Tp, 2m, Nov(7))));

        var refused = h.Refuse(new ChangePurchaseOrder(
            Id(),
            docs.Po6!,
            [SubcontractLine(docs.Mo6, 10, 5m, 12.50m).AsLine(1), SubcontractLine(draft, 10, 2m, 12.00m)]));

        Error(refused, "production.order-not-released", "lines[1].productionOrderNo");
    }

    [Fact]
    public void Change_order_to_another_vendor_is_refused_subcontract_vendor_mismatch()
    {
        // Erratum E44: a vendor change rechecks the vendor of every subcontract line.
        var (h, docs) = GSubHarness();

        var refused = h.Refuse(new ChangePurchaseOrder(Id(), docs.Po6!, [SubcontractLine(docs.Mo6, 10, 5m, 12.50m).AsLine(1)], VendorId: V1));

        var error = Error(refused, "production.subcontract-vendor-mismatch", "vendorId");
        Assert.Equal(V3, Guid.Parse(Arg(error, "vendor")));
    }

    [Fact]
    public void Without_Manufacturing_a_subcontract_line_is_refused_subcontract_unavailable_on_its_kind()
    {
        // "Without a provider, a subcontract line is refused purchase.subcontract-unavailable" (lines[i].kind).
        var kernel = EmptyKernel(ModulesWithoutManufacturing());
        foreach (var command in Books())
        {
            Run(kernel, command);
        }

        var refused = Refuse(kernel, SubcontractPo(V3, Nov(7), PoLine(B, 1m, 4.00m), SubcontractLine("MO-1", 10, 5m, 12.50m)));

        Error(refused, "purchase.subcontract-unavailable", "lines[1].kind");
        // An item line alone still works on a reseller's system.
        Run(kernel, SubcontractPo(V3, Nov(7), PoLine(B, 1m, 4.00m)));
    }

    /// <summary>Erratum E51: a typed refusal on the field, with a code of Orders' <c>purchase.*</c> (the implementer names it).</summary>
    private static void AssertTypedPurchaseRefusal(NewDay.Kernel.ExecutionResult refused, string field) =>
        Assert.Contains(refused.Errors, e => e.Field == field && e.Code.StartsWith("purchase.", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(e.Message));

    [Fact]
    public void An_item_line_without_an_item_is_refused_on_its_itemNo()
    {
        // MF192: itemNo becomes required only for item lines; an item line still needs one (code: erratum E51).
        var (h, _) = GSubHarness(withPo: false);

        var refused = h.Refuse(SubcontractPo(V1, Nov(7), ItemLineWithoutItem(1m, 4.00m)));

        AssertTypedPurchaseRefusal(refused, "lines[0].itemNo");
    }

    [Fact]
    public void A_subcontract_line_without_a_production_order_is_refused_on_its_productionOrderNo()
    {
        // Erratum E51.
        var (h, _) = GSubHarness(withPo: false);

        var refused = h.Refuse(SubcontractPo(V3, Nov(7), SubcontractLineWithoutOrder(10, 5m, 12.50m)));

        AssertTypedPurchaseRefusal(refused, "lines[0].productionOrderNo");
    }

    [Fact]
    public void A_subcontract_line_that_names_an_item_is_refused_on_its_itemNo()
    {
        // "... and no itemNo or location" (erratum E51).
        var (h, docs) = GSubHarness(withPo: false);

        var refused = h.Refuse(SubcontractPo(V3, Nov(7), SubcontractLineWithItem(docs.Mo6, 10, Tp, 5m, 12.50m)));

        AssertTypedPurchaseRefusal(refused, "lines[0].itemNo");
    }

    [Fact]
    public void A_retried_create_with_a_subcontract_line_is_a_duplicate_and_draws_no_second_number()
    {
        // The kernel harness: a retry is a duplicate.
        var (h, docs) = GSubHarness(withPo: false);
        var command = SubcontractPo(V3, Nov(7), SubcontractLine(docs.Mo6, 10, 5m, 12.50m));
        var first = h.Run(command);
        var before = h.Kernel.LastSequence(Company, PoSeries);

        var again = h.Kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(again.Duplicate);
        Assert.Equal(before, h.Kernel.LastSequence(Company, PoSeries));
        Assert.Equal(PoNo(first), PoNo(again));
    }
}
