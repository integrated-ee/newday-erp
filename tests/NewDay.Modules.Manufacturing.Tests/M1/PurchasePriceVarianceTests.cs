using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md §5 "Standard valuation and purchase price variance (M1)", the orders part: MF41–MF43, MF48,
/// the explain row MF184 (§17), the reversal of a receipt after the standard changed (the value rule's table, "Reversal of
/// a purchase receipt"), and the property PPV = (receipt value − standard) + (invoice − receipt value).
/// <para>
/// The spec's PO-9 / GR-9 are the next numbers after G-STOCK here (PO-3 / GR-4); the tests read the numbers drawn.
/// </para>
/// </summary>
public sealed class PurchasePriceVarianceTests
{
    private static PartyRef V1Party => Vendor(V1);

    /// <summary>GRNI with V1 after G-STOCK: GR-1 400.00, GR-2 80.00 and GR-3 90.00, not invoiced.</summary>
    private const decimal GStockGrni = -570.00m;

    /// <summary>The primary lines of a result's entries, netted per (account, stock, party), zero sums left out.</summary>
    private static (string Account, decimal Amount, string? Stock, string? Party)[] NetOf(ExecutionResult result, params string[] accounts) =>
        Sorted(result.JournalEntries
            .SelectMany(e => e.Lines.Where(l => l.Ledger is null))
            .Where(l => accounts.Length == 0 || accounts.Contains(l.Account))
            .GroupBy(l => (l.Account, Stock: l.Stock is { } s ? s.Item + "/" + s.Location : null, Party: l.Party?.ToString()))
            .Select(g => (g.Key.Account, g.Sum(l => l.Amount.Amount), g.Key.Stock, g.Key.Party))
            .Where(x => x.Item2 != 0m));

    /// <summary>G-STOCK, then PO from V1 for B 50 × 4.20, issued; returns the kernel and the order number.</summary>
    private static (InMemoryKernel Kernel, string OrderNo) Ordered()
    {
        var kernel = NewKernel(GStock());
        var order = Run(kernel, Po(V1, Nov(9), Plant, PoLine(B, 50m, 4.20m)));
        var orderNo = No(order, "PO");
        Run(kernel, IssuePo(orderNo));
        return (kernel, orderNo);
    }

    /// <summary>MF41's given and command: the kernel, the order and receipt numbers, and the receipt's result.</summary>
    private static (InMemoryKernel Kernel, string OrderNo, string ReceiptNo, ExecutionResult Receipt) Mf41()
    {
        var (kernel, orderNo) = Ordered();
        var receipt = Run(kernel, Receive(orderNo, Nov(10), RcLine(1, 50m)));
        return (kernel, orderNo, No(receipt, "GR"), receipt);
    }

    private static PostPurchaseInvoice Invoice(string vendorInvoiceNo, DateOnly date, string receiptNo, decimal quantity, decimal unitPrice) =>
        new(Id(), V1, vendorInvoiceNo, date, date, [new PurchaseLine("Board", quantity, unitPrice, Account: null, ReceiptNo: receiptNo, ReceiptLineNo: 1)]);

    // --- MF41 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF41_a_purchase_receipt_of_a_standard_item_values_stock_at_the_rule_and_puts_the_order_price_difference_on_PPV_with_the_vendor()
    {
        var (kernel, orderNo) = Ordered();
        Assert.Equal((100m, 400.00m), Position(kernel, B, Plant));

        var receipt = RunSimulated(kernel, Receive(orderNo, Nov(10), RcLine(1, 50m)));

        Assert.Equal(200.00m, Round2(150m * 4.00m) - 400.00m);
        Assert.Equal(
            Sorted([L(InventoryAccount, 200.00m, B, Plant), L(Grni, -210.00m, party: V1Party), L(Ppv, 10.00m, party: V1Party)]),
            NetOf(receipt));
        Assert.Equal((150m, 600.00m), Position(kernel, B, Plant));
        var line = Assert.Single(Movement(kernel, B, Plant, StockVersion(kernel, B, Plant))!.Lines);
        Assert.Equal(200.00m, line.Value);
        Assert.Equal(10.00m, Balance(kernel, Ppv, V1Party));
    }

    // --- MF42 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF42_the_matched_invoice_difference_goes_to_PPV_and_no_price_difference_movement_is_made()
    {
        var (kernel, _, receiptNo, _) = Mf41();
        var version = StockVersion(kernel, B, Plant);

        var invoice = RunSimulated(kernel, Invoice("V-501", Nov(12), receiptNo, 50m, 4.30m));

        var net = NetOf(invoice, Grni, Ppv, InventoryAccount, PriceDifference);
        Assert.Equal(210.00m, net.Where(l => l.Account == Grni).Sum(l => l.Amount));
        Assert.Equal(new[] { L(Ppv, 5.00m, party: V1Party) }, net.Where(l => l.Account == Ppv));
        Assert.DoesNotContain(net, l => l.Account == InventoryAccount || l.Account == PriceDifference);
        Assert.Equal(version, StockVersion(kernel, B, Plant));
        Assert.DoesNotContain(invoice.Events, e => e.Event is StockMovementPosted m && m.Kind == StockMovementKind.PriceDifference);
        Assert.Equal((150m, 600.00m), Position(kernel, B, Plant));
        Assert.Equal(GStockGrni, Balance(kernel, Grni, V1Party));
        Assert.Equal(15.00m, Balance(kernel, Ppv, V1Party));
    }

    // --- MF43 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF43_reversing_the_receipt_reverses_its_PPV_exactly_while_the_standard_is_unchanged()
    {
        var (kernel, _, receiptNo, _) = Mf41();

        var reversal = RunSimulated(kernel, new ReversePurchaseReceipt(Id(), receiptNo, Nov(11)));

        Assert.Equal(
            Sorted([L(InventoryAccount, -200.00m, B, Plant), L(Grni, 210.00m, party: V1Party), L(Ppv, -10.00m, party: V1Party)]),
            NetOf(reversal));
        Assert.Equal((100m, 400.00m), Position(kernel, B, Plant));
        Assert.Equal(0m, Balance(kernel, Ppv, V1Party));
        Assert.Equal(GStockGrni, Balance(kernel, Grni, V1Party)); // only G-STOCK's uninvoiced receipts are left
        Assert.DoesNotContain(NetOf(reversal), l => l.Account == Adjustment);
    }

    [Fact]
    public void Reversing_a_receipt_after_the_standard_changed_puts_only_the_rule_difference_on_the_adjustment_account()
    {
        var (kernel, _, receiptNo, _) = Mf41();
        Run(kernel, CostVersion(Std2027, Dec(1)));
        Run(kernel, Set(Std2027, B, 4.20m));
        Run(kernel, Activate(B, Std2027, Dec(1)));
        Assert.Equal((150m, 630.00m), Position(kernel, B, Plant));

        var reversal = Run(kernel, new ReversePurchaseReceipt(Id(), receiptNo, Dec(2)));

        // Out: 630.00 − round(100 × 4.20) = 210.00; GRNI and the receipt's PPV exactly as posted; Δ 10.00 to 4000.
        Assert.Equal(
            Sorted([L(InventoryAccount, -210.00m, B, Plant), L(Grni, 210.00m, party: V1Party), L(Ppv, -10.00m, party: V1Party), L(Adjustment, 10.00m)]),
            NetOf(reversal));
        Assert.Equal((100m, 420.00m), Position(kernel, B, Plant));
        Assert.Equal(0m, Balance(kernel, Ppv, V1Party));
    }

    // --- MF48 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF48_a_purchase_return_values_stock_at_the_rule_and_puts_the_difference_on_PPV_with_the_vendor()
    {
        var (kernel, _, receiptNo, _) = Mf41();
        var adjustment = Balance(kernel, Adjustment);

        var ret = RunSimulated(kernel, new PostPurchaseReturnShipment(Id(), V1, Nov(12), [new PurchaseReturnShipmentLineInput(receiptNo, 1, 10m)]));

        Assert.Equal(-40.00m, Round2(140m * 4.00m) - Round2(150m * 4.00m));
        Assert.Equal(
            Sorted([L(InventoryAccount, -40.00m, B, Plant), L(Grni, 42.00m, party: V1Party), L(Ppv, -2.00m, party: V1Party)]),
            NetOf(ret));
        Assert.Equal((140m, 560.00m), Position(kernel, B, Plant));
        Assert.Equal(8.00m, Balance(kernel, Ppv, V1Party));
        Assert.Equal(adjustment, Balance(kernel, Adjustment));
        Assert.Equal(GStockGrni - 210.00m + 42.00m, Balance(kernel, Grni, V1Party));
    }

    // --- MF184 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF184_explain_names_the_receipt_the_order_line_the_quantity_the_order_price_and_the_standard()
    {
        var (kernel, orderNo, receiptNo, _) = Mf41();
        var entry = Assert.Single(Entries(kernel, receiptNo));
        var index = entry.Entry.Lines.Select((l, i) => (l, i)).Single(x => x.l.Ledger is null && x.l.Account == Ppv).i;
        Assert.Equal(V1Party, entry.Entry.Lines[index].Party);

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(entry.Sequence, index)), Ct);

        Assert.NotNull(explanation);
        var line = Assert.Single(Assert.Single(explanation.Entries).Lines);
        string Fact(string code)
        {
            var fact = Assert.Single(line.Facts, f => f.Code == code);
            Assert.False(string.IsNullOrWhiteSpace(fact.Label), $"Fact {code} needs a label.");
            return fact.Value;
        }

        Assert.Equal((receiptNo, orderNo, 1m), (Fact(OrderLineFacts.Receipt), Fact(OrderLineFacts.Order), Num(Fact(OrderLineFacts.OrderLine))));
        Assert.Equal((50m, 4.20m, 4.00m), (Num(Fact(OrderLineFacts.Quantity)), Num(Fact(OrderLineFacts.UnitPrice)), Num(Fact(OrderLineFacts.Standard))));
    }

    // --- property: the PPV split ------------------------------------------------------------------------------------------

    private static readonly decimal[] OrderPrices = [4.20m, 3.80m, 4.00m, 4.015m, 3.333333m];

    private static readonly decimal[] InvoicePrices = [4.30m, 4.20m, 3.90m, 4.005m, 4.444444m];

    /// <summary>
    /// For any receipt quantity, order price and invoice price of B: PPV with V1 = (receipt value − standard value) +
    /// (invoice − receipt value) = round(q × a) − (round((Q + q) × s) − V), GRNI with V1 clears to 0, the stream stays at
    /// round(Q × s) and the invoice makes no stock movement.
    /// </summary>
    [Fact]
    public void Property_PPV_is_the_invoice_amount_minus_the_standard_value_the_receipt_added()
    {
        Gen.Select(Gen.Int[1, 80], Gen.Int[0, OrderPrices.Length - 1], Gen.Int[0, InvoicePrices.Length - 1], Gen.Int[0, 3]).Sample(
            sample =>
            {
                var (q, p, a, issued) = sample;
                // Nothing issued is a case of its own; a 0-quantity issue is not a valid line, so it is left out then.
                var kernel = NewKernel([.. GStock(), .. issued > 0 ? new Command[] { StockOut(Nov(5), Plant, ILine(B, issued)) } : []]);
                var (before, valueBefore) = Position(kernel, B, Plant);
                var order = No(Run(kernel, Po(V1, Nov(9), Plant, PoLine(B, q, OrderPrices[p]))), "PO");
                Run(kernel, IssuePo(order));
                var receiptNo = No(Run(kernel, Receive(order, Nov(10), RcLine(1, q))), "GR");

                var standardAdded = Round2((before + q) * 4.00m) - valueBefore;
                var receiptValue = Round2(q * OrderPrices[p]);
                Assert.Equal(receiptValue - standardAdded, Balance(kernel, Ppv, V1Party));
                Assert.Equal(GStockGrni - receiptValue, Balance(kernel, Grni, V1Party));
                var version = StockVersion(kernel, B, Plant);

                Run(kernel, Invoice("V-" + q.ToString(CultureInfo.InvariantCulture), Nov(12), receiptNo, q, InvoicePrices[a]));

                var invoiced = Round2(q * InvoicePrices[a]);
                Assert.Equal((receiptValue - standardAdded) + (invoiced - receiptValue), Balance(kernel, Ppv, V1Party));
                Assert.Equal(GStockGrni, Balance(kernel, Grni, V1Party));
                Assert.Equal(version, StockVersion(kernel, B, Plant));
                Assert.Equal((before + q, Round2((before + q) * 4.00m)), Position(kernel, B, Plant));
                Assert.Equal(Round2((before + q) * 4.00m), StockBalance(kernel, InventoryAccount, B, Plant));
            },
            iter: 25,
            threads: 1,
            print: sample => sample.ToString());
    }
}
