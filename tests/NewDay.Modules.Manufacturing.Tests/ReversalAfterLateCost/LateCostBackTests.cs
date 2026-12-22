using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost;

/// <summary>
/// #911 (docs/specs/costing.md, erratum of 22 Dec 2026, COST83 to COST91): goods that come back by a reversal come back at the
/// cost they were taken at plus everything forwarded to them later. The expected balances are those of a company that never took
/// the goods, so they do not depend on any costing of a reversal.
/// </summary>
public sealed class LateCostBackTests
{
    private const string KitStock = K + "/" + Plant;

    /// <summary>Every item with every way of taking it. CONTROLLER has serials, so it is not counted here.</summary>
    public static TheoryData<string, string, string> BoughtCases
    {
        get
        {
            var cases = new TheoryData<string, string, string>();
            foreach (var item in new[] { Paste, W, Ctrl, B })
            {
                foreach (var path in new[] { "issue", "count", "transfer", "consumption", "purchase return", "shipment", "customer return" })
                {
                    foreach (var freight in new[] { "before", "twice before", "before and after", "after", "before the take", "credited" })
                    {
                        // A standard item's count of 6 would be of the 110 on hand; freight never reaches its takes anyway.
                        if (path != "count" || item is Paste or W)
                        {
                            cases.Add(item, path, freight);
                        }
                    }
                }
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(BoughtCases))]
    public void COST83_whatever_took_the_goods_the_balances_are_as_if_they_had_never_left(string item, string path, string freight)
    {
        // [SCENARIO] COST83. FIFO, average, specific and standard. For a customer return of 1 of 4: as if 3 had been shipped.
        // credited: the freight was there when the goods were taken and the vendor credits it before they come back.
        Command Late(int no, DateOnly date) => Freight(item, $"F-{no}", date);
        (Command[] earlier, Command[] first, Command[] last) = freight switch
        {
            "before" => ([], [Late(1, Nov(10))], []),
            "twice before" => ([], [Late(1, Nov(10)), Late(2, Nov(11))], []),
            "before and after" => ([], [Late(1, Nov(10))], [Late(2, Nov(14))]),
            "after" => ([], [], [Late(1, Nov(14)), Late(2, Nov(15))]),
            "before the take" => ([Late(1, Nov(4))], [Late(2, Nov(10))], []),
            _ => (new[] { Late(1, Nov(4)) }, new Command[] { FreightCredit(item, "C-1", Nov(10)) }, Array.Empty<Command>()),
        };
        var taken = Of(item, path);

        var h = Company(BoughtGoods(), [.. earlier, .. taken.Take, .. first, taken.Back, .. last]);

        Command[] kept = path == "customer return" && item != Ctrl
            ? [
                new CreateSalesOrder(Id(), C1, Nov(5), Plant, [new SalesOrderLineInput(item, 3m, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1"),
                new PostSalesShipment(Id(), "SO-1", Nov(5), [new SalesShipmentLineInput(1, 3m)]),
            ]
            : [];
        var never = Company(BoughtGoods(), [.. earlier, .. kept, .. first, .. last]);
        Assert.Equal(Balances(JournalOf(never)), Balances(JournalOf(h)));
        Assert.Equal(0m, WipOf(h.Kernel, Mo1));
        AssertSettled(h);
    }

    [Theory]
    [InlineData("issue", Adjustment)]
    [InlineData("shipment", Cogs)]
    [InlineData("consumption", Wip)]
    public void COST84_the_reversal_brings_the_share_back_to_a_layer_of_its_own_and_takes_it_out_of_the_account(string path, string account)
    {
        // [SCENARIO] COST84: KIT 4 at 1.60, 2 taken (0.80), SCREW +0.40 (0.20 for them), reversed on 5 Dec. By hand, simulated
        // and executed alike.
        var taken = KitsTaken(path, Nov(29), Dec(5));
        var h = Company(Kits(), [.. taken.Take, LateScrew(Nov(30))]);
        Assert.Equal((0.40m, 0.20m), (Layer(h.Kernel, K, Plant, 1)!.Revaluation, Layer(h.Kernel, K, Plant, 1)!.RevaluationLeft));
        h.StopCosting();
        h.Run(taken.Back);
        var after = LastSequence(h.Kernel);

        h.RunSimulated(new AdjustCost(Id(), K, Plant));

        var order = path == "consumption" ? Mo2 : null;
        Assert.Equal(
            [(Dec(5), account, -0.20m, null, order), (Dec(5), FinishedGoods, 0.20m, KitStock, null)],
            CaLines(h.Kernel, after).OrderBy(l => l.Amount));
        var back = Layer(h.Kernel, K, Plant, 3)!;
        Assert.Equal((2m, 0.80m, 0.20m, 0.20m), (back.QuantityLeft, back.BaseLeft, back.Revaluation, back.RevaluationLeft));
        h.StartCosting();
        Assert.Equal(2.00m, StockBalance(h.Kernel, FinishedGoods, K, Plant));
        Assert.Equal(0m, WipOf(h.Kernel, Mo2));
        Assert.Equal(Balances(JournalOf(Company(Kits(), LateScrew(Nov(30))))), Balances(JournalOf(h)));
        var again = ManufacturingTestData.Refuse(h.Kernel, new AdjustCost(Id(), K, Plant));
        Assert.Equal("cost.up-to-date", Assert.Single(again.Errors).Code);
        AssertSettled(h);
    }

    [Fact]
    public void COST84_an_order_whose_consumption_came_back_with_its_share_costs_its_boxes_at_what_it_uses_now()
    {
        // [SCENARIO] COST84, MF270's kind: MO-2 gives back its 2 KIT, uses 2 others and puts out 2 boxes. It holds nothing of the first
        // two: the order must hear of the share once, in the reversal's cost or in a notice, never in both.
        var taken = KitsTaken("consumption", Nov(29), Dec(5));
        Command[] use = [Consume(Mo2, Dec(6), Comp(1, 2m), Comp(2, 1m, lot: "L-R1")), Output(Mo2, Dec(7), 2m), LateScrew(Dec(8))];

        var h = Company(Kits(), [.. taken.Take, LateScrew(Nov(30)), taken.Back, .. use]);

        var never = Company(Kits(), [LateScrew(Nov(30)), .. use]);
        Assert.Equal(Balances(JournalOf(never)), Balances(JournalOf(h)));
        AssertSettled(h);
    }

    [Fact]
    public void COST85_goods_returned_in_parts_bring_back_the_share_to_the_cent_and_a_later_cost_corrects_each_part()
    {
        // [SCENARIO] COST85: 3 of 10 PASTE shipped. Freight 3.33: their share is 1.00. After the first return 0.03 more: 1.01.
        // Cumulative over the returns: 0.34, 0.67, 1.01.
        static PostSalesReturnReceipt Return(DateOnly date) => new(Id(), C1, date, [new SalesReturnReceiptLineInput("SH-1", 1, 1m)]);
        Command[] ship =
        [
            new CreateSalesOrder(Id(), C1, Nov(5), Plant, [new SalesOrderLineInput(Paste, 3m, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1"),
            new PostSalesShipment(Id(), "SO-1", Nov(5), [new SalesShipmentLineInput(1, 3m)]),
        ];
        var h = Company(BoughtGoods(), [.. ship, Freight(Paste, "F-1", Nov(6), 3.33m), Return(Nov(7))]);
        Assert.Equal(0.33m, Layer(h.Kernel, Paste, Plant, StockVersion(h.Kernel, Paste, Plant))!.Revaluation);
        Assert.Equal(0.67m, Balance(h.Kernel, Cogs, Customer(C1)));

        Post(h, Freight(Paste, "F-2", Nov(8), 0.03m), Return(Nov(9)), Return(Nov(10)));

        var returns = LayersOf(h.Kernel, Paste, Plant).Where(l => l.QuantityIn == 1m).OrderBy(l => l.Version).ToArray();
        Assert.Equal([0.34m, 0.33m, 0.34m], returns.Select(l => l.Revaluation));
        Assert.Equal([2.00m, 2.00m, 2.00m], returns.Select(l => l.BaseIn));
        Assert.Equal(0m, Balance(h.Kernel, Cogs, Customer(C1)));
        Assert.Equal(23.36m, StockBalance(h.Kernel, InventoryAccount, Paste, Plant));
        AssertSettled(h);
    }

    [Fact]
    public void COST85_goods_taken_from_two_receipts_bring_back_a_part_of_each_ones_share()
    {
        // [SCENARIO] COST85: 2 PASTE shipped, one from each of two receipts, freight 0.01 on each. One comes back: half of 0.01
        // rounded, for each take: 0.02. Half of the line's 0.02 would be 0.01. A later 0.02 on the first receipt: 0.02 of
        // its 0.03 and the other's 0.01. As with every freight after the return.
        Command[] givens =
        [
            CreateV4(), LateCostRule(2, Nov(1)), Item(Paste, "Paste", "PCS", Goods, CostingMethod.Fifo),
            Po(V1, Nov(2), Plant, PoLine(Paste, 1m, 2.00m), PoLine(Paste, 1m, 2.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 1m), RcLine(2, 1m)),
            new CreateSalesOrder(Id(), C1, Nov(5), Plant, [new SalesOrderLineInput(Paste, 2m, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1"),
            new PostSalesShipment(Id(), "SO-1", Nov(5), [new SalesShipmentLineInput(1, 2m)]),
        ];
        Command[] first = [ChargeInvoice(V4, "F-1", Nov(6), "GR-5", 1, 0.01m), ChargeInvoice(V4, "F-2", Nov(6), "GR-5", 2, 0.01m)];
        var back = new PostSalesReturnReceipt(Id(), C1, Nov(7), [new SalesReturnReceiptLineInput("SH-1", 1, 1m)]);
        var more = ChargeInvoice(V4, "F-3", Nov(8), "GR-5", 1, 0.02m);

        var h = Company(givens, [.. first, back]);
        Assert.Equal((2.02m, 0m), (StockBalance(h.Kernel, InventoryAccount, Paste, Plant), Balance(h.Kernel, Cogs, Customer(C1))));

        h.Run(more);
        Assert.Equal((2.03m, 0.01m), (StockBalance(h.Kernel, InventoryAccount, Paste, Plant), Balance(h.Kernel, Cogs, Customer(C1))));
        Assert.Equal(Balances(JournalOf(Company(givens, [back, .. first, more]))), Balances(JournalOf(h)));
        AssertSettled(h);
    }

    [Fact]
    public void COST86_what_came_back_with_its_share_takes_it_along_when_it_leaves_again()
    {
        // [SCENARIO] COST86: 4 of 10 PASTE issued, freight 5.00, reversed; all 10 shipped: COGS 25.00. Freight 5.00 more: 30.00,
        // 4 of the 10 through the layer that came back. The shipment reversed: all 30.00 in stock again.
        var taken = Of(Paste, "issue");
        var h = Company(
            BoughtGoods(),
            [
                .. taken.Take, Freight(Paste, "F-1", Nov(10)), taken.Back,
                new CreateSalesOrder(Id(), C1, Nov(13), Plant, [new SalesOrderLineInput(Paste, 10m, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1"),
                new PostSalesShipment(Id(), "SO-1", Nov(13), [new SalesShipmentLineInput(1, 10m)]),
            ]);
        // The shipment is not invoiced: its posted 20.00 are in shipped not invoiced, the freight in COGS.
        Assert.Equal((5.00m, 0m), (Balance(h.Kernel, Cogs, Customer(C1)), StockBalance(h.Kernel, InventoryAccount, Paste, Plant)));

        Post(h, Freight(Paste, "F-2", Nov(14)));
        Assert.Equal((10.00m, 0m), (Balance(h.Kernel, Cogs, Customer(C1)), StockBalance(h.Kernel, InventoryAccount, Paste, Plant)));

        Post(h, new ReverseSalesShipment(Id(), "SH-1", Nov(15)));
        Assert.Equal((0m, 30.00m), (Balance(h.Kernel, Cogs, Customer(C1)), StockBalance(h.Kernel, InventoryAccount, Paste, Plant)));
        Assert.Equal(Balances(JournalOf(Company(BoughtGoods(), Freight(Paste, "F-1", Nov(10)), Freight(Paste, "F-2", Nov(14))))), Balances(JournalOf(h)));
        AssertSettled(h);
    }

    [Theory]
    [InlineData("before")]
    [InlineData("after")]
    public void COST87_an_average_transfer_that_was_reversed_leaves_nothing_at_the_other_location(string freight)
    {
        // [SCENARIO] COST87: 4 of 10 WIDGET to SHOP and back. Freight 5.00 stays at PLANT; today 2.00 of a later freight stays at
        // SHOP, which has no stock.
        var taken = Of(W, "transfer");
        var late = Freight(W, "F-1", freight == "before" ? Nov(10) : Nov(14));

        var h = Company(BoughtGoods(), freight == "before" ? [.. taken.Take, late, taken.Back] : [.. taken.Take, taken.Back, late]);

        Assert.Equal((0m, 0m), (Position(h.Kernel, W, Shop).Quantity, StockBalance(h.Kernel, InventoryAccount, W, Shop)));
        Assert.Equal(25.00m, StockBalance(h.Kernel, InventoryAccount, W, Plant));
        Assert.Equal((10m, 25.00m), (CostStateOf(h.Kernel, W, Plant)!.PoolQuantity, CostStateOf(h.Kernel, W, Plant)!.PoolValue));
        AssertSettled(h);
    }

    [Theory]
    [InlineData(Paste, "before the return")]
    [InlineData(Paste, "between")]
    [InlineData(Paste, "after")]
    [InlineData(W, "before the return")]
    [InlineData(W, "between")]
    [InlineData(W, "after")]
    [InlineData(Ctrl, "before the return")]
    [InlineData(Ctrl, "between")]
    [InlineData(Ctrl, "after")]
    public void COST88_a_customer_return_that_was_reversed_leaves_the_whole_share_in_COGS(string item, string freight)
    {
        // [SCENARIO] COST88: 4 shipped (CONTROLLER 1), 1 returned, the return reversed: the goods are gone again, with their share.
        // As if nothing had been returned.
        IReadOnlyList<string>? serials = item == Ctrl ? ["S-1"] : null;
        var ship = Of(item, "shipment").Take;
        Command[] back =
        [
            new PostSalesReturnReceipt(Id(), C1, Nov(8), [new SalesReturnReceiptLineInput("SH-1", 1, 1m, Serials: serials)]),
            new ReverseSalesReturnReceipt(Id(), "SRT-1", Nov(12)),
        ];
        var late = Freight(item, "F-1", freight switch { "before the return" => Nov(6), "between" => Nov(10), _ => Nov(14) });

        var h = Company(BoughtGoods(), freight switch
        {
            "before the return" => [.. ship, late, .. back],
            "between" => [.. ship, back[0], late, back[1]],
            _ => [.. ship, .. back, late],
        });

        Assert.Equal(item == Ctrl ? 2.50m : 2.00m, Balance(h.Kernel, Cogs, Customer(C1)));
        Assert.Equal(Balances(JournalOf(Company(BoughtGoods(), [.. ship, late]))), Balances(JournalOf(h)));
        AssertSettled(h);
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("soft-closed")]
    [InlineData("later")]
    public void COST89_the_share_comes_back_on_the_reversals_date_or_the_first_later_day_that_accepts_it(string month)
    {
        // [SCENARIO] COST89. closed: the share reached the issue in November, which is closed; the goods come back on 5 Dec.
        // soft-closed: reversed on 30 Nov while item costing was behind; November no longer takes cost.adjust. later: the late
        // cost is dated 5 Dec but was there before the reversal of 29 Nov, whose costing brings back all there is.
        var (back, late, date) = month switch
        {
            "closed" => (Dec(5), Nov(30), Dec(5)),
            "soft-closed" => (Nov(30), Nov(30), Dec(1)),
            _ => (Nov(29), Dec(5), Nov(29)),
        };
        var taken = KitsTaken("issue", Nov(28), back);
        var h = Company(Kits(), [.. taken.Take, LateScrew(late)]);
        if (month == "closed")
        {
            h.Run(new ClosePeriod(Id(), Nov1));
        }

        var november = NovemberOf(h);
        h.StopCosting();
        h.Run(taken.Back);
        if (month == "soft-closed")
        {
            h.Run(new SoftClosePeriod(Id(), Nov1, ["revaluation.post"]));
        }

        var after = LastSequence(h.Kernel);
        h.StartCosting();

        Assert.Equal([(date, Adjustment, -0.20m, null, null), (date, FinishedGoods, 0.20m, KitStock, null)], CaLines(h.Kernel, after).OrderBy(l => l.Amount));
        if (month == "closed")
        {
            Assert.Equal(november, NovemberOf(h));
        }

        Assert.Equal(Balances(JournalOf(Company(Kits(), LateScrew(late)))), Balances(JournalOf(h)));
        AssertSettled(h);

        static string[] NovemberOf(ManufacturingHarness h) => [.. Months(JournalOf(h)).Where(m => m.StartsWith("2026-11", StringComparison.Ordinal))];
    }

    [Theory]
    [InlineData("issue")]
    [InlineData("shipment")]
    [InlineData("consumption")]
    public void COST90_item_costing_that_was_behind_gives_the_same_months(string path)
    {
        // [SCENARIO] COST90: the late cost and the reversal both wait for item costing. The notice of 30 Nov is applied first, then the
        // reversal is costed; or the late cost comes last. In every month the amounts are the same.
        var taken = KitsTaken(path, Nov(29), Dec(5));
        var never = Company(Kits(), [.. taken.Take, taken.Back, LateScrew(Nov(30))]);
        Assert.Equal(2.00m, StockBalance(never.Kernel, FinishedGoods, K, Plant));

        var h = Company(Kits(), taken.Take);
        h.StopCosting();
        Post(h, LateScrew(Nov(30)), taken.Back);
        h.StartCosting();

        Assert.Equal(Months(JournalOf(never)), Months(JournalOf(h)));
        Assert.Equal(Months(JournalOf(never)), Months(JournalOf(Company(Kits(), [.. taken.Take, LateScrew(Nov(30)), taken.Back]))));
        AssertSettled(h);
    }
}
