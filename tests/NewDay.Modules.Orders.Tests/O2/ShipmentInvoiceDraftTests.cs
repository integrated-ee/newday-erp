using NewDay.Kernel;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/sales-invoice-drafts.md DR104 for the members Orders checks (#350): a draft whose line names a shipment moves
/// nothing until it is posted, and posting it invoices the shipment as the same command without a draft does (OR120).
/// </summary>
public sealed class ShipmentInvoiceDraftTests
{
    [Fact]
    public async Task DR104_a_draft_line_keeps_its_shipment_and_posting_the_draft_invoices_it()
    {
        // [SCENARIO] DR104 (shipment), DR101 (goods shipped not invoiced), decision 7.
        var kernel = NewSalesKernel([.. GS(), Or103()]);
        var before = Balance(kernel, Sni);
        var draft = Id();
        var line = new SalesInvoiceDraftLine("Widget", 5m, 20.00m, Goods, null, SalesDept, "SH-1", 1);

        Run(kernel, new SaveSalesInvoiceDraft(draft, C1, [line]));

        Assert.Equal(before, Balance(kernel, Sni));
        Assert.Single(await ShippedNotInvoiced(kernel));
        var saved = Assert.Single(kernel.State<SalesInvoiceDraftState>(SalesStreams.InvoiceDraft(Company, draft))!.Content.Lines);
        Assert.Equal(("SH-1", 1), (saved.ShipmentNo, saved.ShipmentLineNo));

        var posted = Run(kernel, Or120() with { DraftId = draft, DraftVersion = 1 });

        var shipment = Assert.Single(Assert.Single(Emitted<SalesInvoicePosted>(posted)).Lines).Shipment;
        Assert.Equal(new PostedShipmentMatch("SH-1", 1, 5m), shipment);
        Assert.Equal(new SalesInvoiceDraftPosted(draft, "SI-1"), Assert.Single(Emitted<SalesInvoiceDraftPosted>(posted)));
        Assert.Single(Emitted<SalesShipmentInvoiced>(posted));
        Assert.Empty(await ShippedNotInvoiced(kernel));
        Assert.Equal(0.00m, Balance(kernel, Sni));
    }
}
