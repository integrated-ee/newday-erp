using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Orders O2 (#139, decision on #194): quote lines share Sales' line record, which now carries the shipment references,
/// but a quote never matches a shipment. A quote line with <c>shipmentNo</c> or <c>shipmentLineNo</c> is refused
/// <c>sales.shipment-matching-unavailable</c> on that field, whether or not the Orders module is installed.
/// </summary>
public sealed class QuoteShipmentReferenceTests
{
    private const string Unavailable = "sales.shipment-matching-unavailable";

    private static Scenario WithOrdersInstalled() =>
        Scenario.For([.. AllModules(), new PurchasingModule(), new InventoryModule(), new OrdersModule()])
            .GivenExecuted(NewCompany(), ApplyPack(), NewCustomer());

    [Fact]
    public void A_quote_line_with_a_shipment_number_is_refused() =>
        WithCustomer()
            .When(NewQuote(lines: [Line(1m, 10m), Line(1m, 10m) with { ShipmentNo = "SH-1", ShipmentLineNo = 1 }]))
            .ThenRefused(Unavailable, "lines[1].shipmentNo");

    [Fact]
    public void A_quote_line_with_only_a_shipment_line_number_is_refused_on_that_line()
    {
        // The spec does not say which field a line with only shipmentLineNo is refused on; it must be that line's.
        var result = WithCustomer().When(NewQuote(lines: [Line(1m, 10m), Line(1m, 10m) with { ShipmentLineNo = 1 }])).ThenRefused(Unavailable);
        Assert.StartsWith("lines[1].", Assert.Single(result.Executed.Errors, e => e.Code == Unavailable).Field, StringComparison.Ordinal);
    }

    [Fact]
    public void With_the_orders_module_installed_a_quote_still_refuses_a_shipment_reference() =>
        WithOrdersInstalled()
            .When(NewQuote(lines: [Line(1m, 10m) with { ShipmentNo = "SH-1", ShipmentLineNo = 1 }]))
            .ThenRefused(Unavailable, "lines[0].shipmentNo");

    [Fact]
    public void Updating_a_quote_with_a_shipment_reference_is_refused() =>
        WithCustomer()
            .GivenExecuted(NewQuote())
            .When(new UpdateSalesQuote(Id(), QuoteQ, Lines: [Line(1m, 10m) with { ShipmentNo = "SH-1", ShipmentLineNo = 1 }]))
            .ThenRefused(Unavailable, "lines[0].shipmentNo");
}
