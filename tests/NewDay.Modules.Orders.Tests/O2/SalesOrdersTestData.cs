using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// The O2 givens of docs/specs/orders.md (order to cash, #139): every given of <see cref="OrdersTestData"/>, plus the
/// customers C1 "Klient AS" and C2 "Ostja OÜ" (domestic, receivables 1200; GOODS sales to 3000, output VAT 24% to 2410),
/// G-S (ST-1 2 Nov W 10 × 12.50 into MAIN A-01; SO-1 3 Nov C1, MAIN, line 1 W 8 × 20.00 DEPT SALES; released), and the
/// commands and reads of the sales side. Everything in this folder names the O2 public surface (PUBLIC_SURFACE.md, O2).
/// </summary>
public static class SalesOrdersTestData
{
    public static readonly Guid C1 = new("00000000-0000-4000-8000-0000000000c1");
    public static readonly Guid C2 = new("00000000-0000-4000-8000-0000000000c2");
    public const string C1Name = "Klient AS";
    public const string C2Name = "Ostja OÜ";

    public const string Receivables = "1200";
    public const string Revenue = "3000";
    public const string VatPayable = "2410";

    public const string SalesOrderSeries = "SO";
    public const string ShipmentSeries = "SH";
    public const string SalesInvoiceSeries = "SI";
    public const string SalesCreditMemoSeries = "SC";

    public static PartyRef CustomerParty(Guid customer) => SalesStreams.Party(customer);

    public static DateOnly December(int day) => new(2026, 12, day);

    public static CreateCustomer NewCustomer(Guid id, string name, string registration) =>
        new(Id(), id, name, EstonianPostingGroups.Domestic, 14, registration, null, name + ", Tallinn", PartyVatTreatment.Domestic);

    /// <summary>Every O1 given plus the two customers.</summary>
    public static Command[] SalesGivens() =>
    [
        .. Givens(),
        NewCustomer(C1, C1Name, "10000001"),
        NewCustomer(C2, C2Name, "10000002"),
    ];

    /// <summary>A kernel with every sales given, then <paramref name="more"/>, each its own plan that must commit.</summary>
    public static InMemoryKernel NewSalesKernel(params Command[] more)
    {
        var kernel = EmptyKernel();
        foreach (var command in SalesGivens().Concat(more))
        {
            Run(kernel, command);
        }

        return kernel;
    }

    /// <summary>A scenario (simulate, then execute, compared) with every sales given, then <paramref name="more"/>.</summary>
    public static Scenario GivenSales(params Command[] more) => Scenario.For(TestModules()).GivenExecuted([.. SalesGivens(), .. more]);

    public static IReadOnlyList<DimensionValueRef> SalesDept => DeptOf("SALES");

    // --- commands --------------------------------------------------------------------------------------------------

    public static SalesOrderLineInput SoLine(
        string item,
        decimal quantity,
        decimal unitPrice,
        string? location = null,
        IReadOnlyList<DimensionValueRef>? dimensions = null,
        int? lineNo = null,
        string? description = null,
        string? taxCategory = null) =>
        new(item, quantity, unitPrice, location, description, taxCategory, dimensions, lineNo);

    public static CreateSalesOrder CreateSo(Guid customer, DateOnly date, string location, params SalesOrderLineInput[] lines) =>
        new(Id(), customer, date, location, lines);

    public static CreateSalesOrder CreateSoIn(string currency, Guid customer, DateOnly date, string location, params SalesOrderLineInput[] lines) =>
        new(Id(), customer, date, location, lines, Currency: currency);

    public static ReleaseSalesOrder Release(string orderNo) => new(Id(), orderNo);

    public static ChangeSalesOrder ChangeSo(string orderNo, params SalesOrderLineInput[] lines) => new(Id(), orderNo, lines);

    public static CancelSalesOrder CancelSo(string orderNo) => new(Id(), orderNo);

    public static CloseSalesOrder CloseSo(string orderNo) => new(Id(), orderNo);

    public static ReopenSalesOrder ReopenSo(string orderNo) => new(Id(), orderNo);

    public static SalesShipmentLineInput ShLine(int orderLineNo, decimal quantity, string? bin = null, string? lot = null, IReadOnlyList<string>? serials = null) =>
        new(orderLineNo, quantity, bin, lot, serials);

    public static PostSalesShipment Ship(string orderNo, DateOnly date, params SalesShipmentLineInput[] lines) => new(Id(), orderNo, date, lines);

    public static ReverseSalesShipment ReverseShipment(string shipmentNo, DateOnly date) => new(Id(), shipmentNo, date);

    /// <summary>A sales invoice line matched to a shipment line (S2), GOODS unless said otherwise.</summary>
    public static SalesLine FromShipment(
        string shipmentNo,
        int shipmentLineNo,
        decimal quantity,
        decimal unitPrice,
        IReadOnlyList<DimensionValueRef>? dimensions = null,
        string productGroup = Goods,
        DateOnly? supplyDate = null,
        string description = "Widget") =>
        new(description, quantity, unitPrice, productGroup, null, dimensions, ShipmentNo: shipmentNo, ShipmentLineNo: shipmentLineNo, SupplyDate: supplyDate);

    /// <summary>An ordinary sales line, with an optional per-line supply date (S1).</summary>
    public static SalesLine PlainLine(string description, decimal quantity, decimal unitPrice, string productGroup = Goods, DateOnly? supplyDate = null) =>
        new(description, quantity, unitPrice, productGroup, SupplyDate: supplyDate);

    public static PostSalesInvoice SalesInvoice(Guid customer, DateOnly date, params SalesLine[] lines) => new(Id(), customer, date, lines);

    public static PostSalesInvoice SalesInvoiceIn(string currency, Guid customer, DateOnly date, params SalesLine[] lines) =>
        new(Id(), customer, date, lines, Currency: currency);

    public static PostSalesCreditMemo SalesCreditMemo(string invoiceNo, DateOnly date) => new(Id(), invoiceNo, date);

    public static ReverseSalesCreditMemo ReverseSalesMemo(string creditMemoNo, DateOnly date) => new(Id(), creditMemoNo, date);

    /// <summary>A stock receipt against the inventory adjustment account (the default offset).</summary>
    public static PostStockReceipt StockIn(DateOnly date, string location, string item, decimal quantity, decimal unitCost, string? bin = null, IReadOnlyList<string>? serials = null) =>
        new(Id(), date, location, [new StockReceiptLine(item, quantity, unitCost, bin, Serials: serials)]);

    // --- the spec's givens as commands -----------------------------------------------------------------------------

    /// <summary>G-S's inventory receipt: ST-1 2 Nov W 10 × 12.50 into MAIN A-01 (W/MAIN 10, 125.00).</summary>
    public static PostStockReceipt St1() => StockIn(Nov(2), Main, W, 10m, 12.50m, A01);

    /// <summary>OR100: 3 Nov, C1, MAIN, line 1 W 8 × 20.00 with DEPT SALES. Gives SO-1, a draft.</summary>
    public static CreateSalesOrder Or100() => CreateSo(C1, Nov(3), Main, SoLine(W, 8m, 20.00m, dimensions: SalesDept));

    /// <summary>G-S: ST-1, OR100, released. SO-1, released, version 2.</summary>
    public static Command[] GS() => [St1(), Or100(), Release("SO-1")];

    /// <summary>OR103: 5 Nov, SO-1 line 1 W 5 from A-01. Gives SH-1 (value 62.50).</summary>
    public static PostSalesShipment Or103() => Ship("SO-1", Nov(5), ShLine(1, 5m, A01));

    /// <summary>OR120: 6 Nov, C1, a line matched to SH-1 line 1, "Widget", W 5 × 20.00, GOODS, DEPT SALES. Gives SI-1.</summary>
    public static PostSalesInvoice Or120() => SalesInvoice(C1, Nov(6), FromShipment("SH-1", 1, 5m, 20.00m, SalesDept));

    // --- reading -----------------------------------------------------------------------------------------------------

    public static StreamId So(string no) => OrderStreams.SalesOrder(Company, no);

    public static StreamId Sh(string no) => OrderStreams.SalesShipment(Company, no);

    public static Task<SalesOrderView> SalesOrderOf(InMemoryKernel kernel, string no) => View<SalesOrderView>(kernel, OrderReadNames.SalesOrder, no);

    public static Task<SalesShipmentView> ShipmentOf(InMemoryKernel kernel, string no) => View<SalesShipmentView>(kernel, OrderReadNames.SalesShipment, no);

    public static Task<List<ShippedNotInvoicedRow>> ShippedNotInvoiced(InMemoryKernel kernel, IReadOnlyDictionary<string, string>? filters = null) =>
        All<ShippedNotInvoicedRow>(kernel, OrderReadNames.ShippedNotInvoiced, filters);

    public static Task<List<ItemAvailabilityRow>> Availability(InMemoryKernel kernel, IReadOnlyDictionary<string, string>? filters = null) =>
        All<ItemAvailabilityRow>(kernel, OrderReadNames.Availability, filters);

    public static async Task<ItemAvailabilityRow> AvailabilityOf(InMemoryKernel kernel, string item, string location) =>
        Assert.Single(await Availability(kernel, Filter(("itemNo", item), ("locationCode", location))));

    public static SalesOrderLineView SoLineOf(SalesOrderView view, int lineNo) => Assert.Single(view.Lines, l => l.LineNo == lineNo);
}
