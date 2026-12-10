using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M4Data;
using static NewDay.Modules.Manufacturing.Tests.M4PendingMembers;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// <c>production.subcontract-proposals</c> (section 14): MF148, and what "released orders with planned quantity not yet
/// on a purchase order line" excludes (erratum E49).
/// </summary>
public sealed class SubcontractProposalTests
{
    private static async Task<List<SubcontractProposalRow>> Proposals(ManufacturingHarness h) => await All<SubcontractProposalRow>(h.Kernel, SubcontractProposals);

    [Fact]
    public async Task MF148_a_released_order_with_nothing_on_order_proposes_its_subcontract_operation_at_SUBPAINT_from_V3()
    {
        // [SCENARIO] MF148
        var (h, docs) = GSubHarness(withPo: false);

        var rows = await Proposals(h);

        // MO-1 (T: CNC, ASSY) has no subcontract operation, so MO-6 is the only row.
        var row = Assert.Single(rows);
        Assert.Equal((docs.Mo6, Tp, 10, SubPaint, V3, 5m, 12.00m), (row.OrderNo, row.ItemNo, row.OperationNo, row.WorkCenterCode, row.VendorId, row.Quantity, row.UnitPrice));
    }

    [Fact]
    public async Task A_purchase_order_for_part_of_the_quantity_leaves_the_rest_proposed()
    {
        // Erratum E49: planned less what subcontract lines of purchase orders not cancelled order.
        var (h, docs) = GSubHarness(withPo: false);
        h.Run(SubcontractPo(V3, Nov(7), SubcontractLine(docs.Mo6, 10, 3m, 12.00m)));

        var row = Assert.Single(await Proposals(h));
        Assert.Equal((docs.Mo6, 2m), (row.OrderNo, row.Quantity));
    }

    [Fact]
    public async Task An_operation_fully_on_order_is_not_proposed_and_comes_back_when_its_purchase_order_is_cancelled()
    {
        // Erratum E49: a draft PO counts (it is on order); a cancelled one does not.
        var (h, docs) = GSubHarness(withPo: false);
        h.Run(SubcontractPo(V3, Nov(7), SubcontractLine(docs.Mo6, 10, 3m, 12.00m)));
        var second = PoNo(h.Run(SubcontractPo(V3, Nov(7), SubcontractLine(docs.Mo6, 10, 2m, 12.00m))));

        Assert.Empty(await Proposals(h));

        h.Run(new CancelPurchaseOrder(Id(), second));

        var row = Assert.Single(await Proposals(h));
        Assert.Equal(2m, row.Quantity);
    }

    [Fact]
    public async Task Draft_and_closed_orders_propose_nothing()
    {
        var (h, docs) = GSubHarness(withPo: false);
        var draft = OrderNo(h.Run(CreateOrder(Tp, 3m, Nov(7))));

        Assert.DoesNotContain(await Proposals(h), r => r.OrderNo == draft);

        h.Run(Release(draft, Nov(7)));
        var released = Assert.Single(await Proposals(h), r => r.OrderNo == draft);
        Assert.Equal(3m, released.Quantity);

        h.Run(CloseOrder(docs.Mo6, Nov(8)));
        Assert.DoesNotContain(await Proposals(h), r => r.OrderNo == docs.Mo6);
    }

    [Fact]
    public async Task The_proposal_prefills_a_purchase_order_that_the_link_accepts()
    {
        // "to prefill one": the row's vendor, order, operation, quantity and price make a valid subcontract line.
        var (h, _) = GSubHarness(withPo: false);
        var row = Assert.Single(await Proposals(h));

        var po = PoNo(h.Run(SubcontractPo(row.VendorId, Nov(7), SubcontractLine(row.OrderNo, row.OperationNo, row.Quantity, row.UnitPrice))));

        var state = h.Kernel.State<PurchaseOrderState>(OrderStreams.PurchaseOrder(Company, po))!;
        Assert.Equal(60.00m, state.NetTotal);
        Assert.Empty(await Proposals(h));
    }
}
