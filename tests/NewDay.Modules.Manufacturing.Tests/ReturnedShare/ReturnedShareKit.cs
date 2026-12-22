using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackOldBooksTests;

namespace NewDay.Modules.Manufacturing.Tests.ReturnedShare;

/// <summary>What some commands changed in the ledger.</summary>
/// <param name="Expense">4000, the inventory adjustment account.</param>
/// <param name="V1">4020 with V1, a vendor of goods.</param>
/// <param name="V3">4020 with V3, the other vendor of goods.</param>
/// <param name="Rest">4020 with anybody else (V4, the carrier) or without a party.</param>
/// <param name="Stock">Not a change: the item's stock at PLANT.</param>
public sealed record Books(decimal Expense, decimal V1, decimal V3, decimal Rest, decimal Stock);

/// <summary>Shared kit of #919 (docs/specs/orders.md, erratum to C1): a purchase return's cost adjustments.</summary>
internal static class ReturnedShareKit
{
    public const string Goods1 = "RETURNED";

    /// <param name="Method">The item's costing method.</param>
    /// <param name="Goods">Costed before anything is measured.</param>
    /// <param name="Then">What is measured.</param>
    public sealed record History(CostingMethod Method, Command[] Goods, Command[] Then, Books Expected);

    /// <summary>10 at 2.00 from V1 is GR-5; where a second receipt is named, 10 at 3.00 from V3 is GR-6. Freight is V4's.</summary>
    public static readonly Dictionary<string, Func<History>> Histories = new()
    {
        // --- FIFO, one receipt --------------------------------------------------------------------------------------------
        ["return, freight (MF112)"] = () => Fifo([Return(), Freight()], new(0m, 1.50m, 0m, 0m, 17.50m)),
        ["freight, return"] = () => Fifo([Freight(), Return()], new(0m, 1.50m, 0m, 0m, 17.50m)),
        ["return, freight, return reversed"] = () => Fifo([Return(), Freight(), Undo()], new(0m, 0m, 0m, 0m, 25.00m)),
        ["freight, return, return reversed"] = () => Fifo([Freight(), Return(), Undo()], new(0m, 0m, 0m, 0m, 25.00m)),
        ["return, return reversed, freight"] = () => Fifo([Return(), Undo(), Freight()], new(0m, 0m, 0m, 0m, 25.00m)),
        ["return, freight, freight credited"] = () => Fifo([Return(), Freight(), Credit()], new(0m, 0m, 0m, 0m, 14.00m)),
        ["freight, return, freight credited"] = () => Fifo([Freight(), Return(), Credit()], new(0m, 0m, 0m, 0m, 14.00m)),
        ["return, freight, return reversed, freight credited"] = () => Fifo([Return(), Freight(), Undo(), Credit()], new(0m, 0m, 0m, 0m, 20.00m)),

        // --- FIFO, V1's own invoice at 2.50 --------------------------------------------------------------------------------
        ["invoice, return"] = () => Fifo([Invoice(10m), Return()], new(0m, 0m, 0m, 0m, 17.50m)),
        ["invoice, return, return reversed"] = () => Fifo([Invoice(10m), Return(), Undo()], new(0m, 0m, 0m, 0m, 25.00m)),
        ["invoice, freight, return"] = () => Fifo([Invoice(10m), Freight(), Return()], new(0m, 1.50m, 0m, 0m, 21.00m)),
        ["invoice, return, freight"] = () => Fifo([Invoice(10m), Return(), Freight()], new(0m, 1.50m, 0m, 0m, 21.00m)),

        // Only the 7 kept can be invoiced: 3.50 more. The layer had 10, so the return's share is round(3.50 × 3 / 10).
        ["return, invoice of the rest"] = () => Fifo([Return(), Invoice(7m)], new(0m, 1.05m, 0m, 0m, 16.45m)),

        // --- FIFO, two receipts of two vendors -----------------------------------------------------------------------------
        ["two vendors, each its own share"] = () => new(
            CostingMethod.Fifo, [.. FromV1(), .. FromV3()],
            [Return(), Return(V3, "GR-6", 4m), Freight(), Freight("GR-6", 10.00m)], new(0m, 1.50m, 4.00m, 0m, 41.50m)),

        // 12 issued: GR-5's layer is empty and GR-6's has 8. The 3 for V1 were posted at 6.00 and take 9.00 of GR-6's layer.
        ["another receipt's layer"] = () => Emptied([Return()], new(0m, 3.00m, 0m, 0m, 15.00m)),
        ["another receipt's layer, return reversed"] = () => Emptied([Return(), Undo()], new(0m, 0m, 0m, 0m, 24.00m)),

        // Freight on GR-6: 1.00 for the 2 issued (4000), 1.50 for the 3 returned, 2.50 for the 5 left.
        ["another receipt's layer, with freight"] = () => Emptied([Return(), Freight("GR-6")], new(1.00m, 4.50m, 0m, 0m, 17.50m)),
        ["another receipt's layer, with freight, return reversed"] = () => Emptied([Return(), Freight("GR-6"), Undo()], new(1.00m, 0m, 0m, 0m, 28.00m)),

        // --- average --------------------------------------------------------------------------------------------------------
        ["average: return, freight"] = () => Average([Return(), Freight()], new(0m, 1.50m, 0m, 0m, 17.50m)),
        ["average: freight, return"] = () => Average([Freight(), Return()], new(0m, 0m, 0m, 0m, 19.00m)),
        ["average: return, freight, return reversed"] = () => Average([Return(), Freight(), Undo()], new(0m, 0m, 0m, 0m, 25.00m)),
        ["average: freight, return, return reversed"] = () => Average([Freight(), Return(), Undo()], new(0m, 0m, 0m, 0m, 25.00m)),
        ["average: return, freight, freight credited"] = () => Average([Return(), Freight(), Credit()], new(0m, 0m, 0m, 0m, 14.00m)),

        // --- what stays on 4000 ---------------------------------------------------------------------------------------------
        // 8 issued: GR-5's layer has 2. Its reversal was posted at 20.00 and takes 4.00 + 24.00.
        ["a receipt reversed"] = () => new(
            CostingMethod.Fifo, [.. FromV1(), .. FromV3(), StockOut(Nov(4), Plant, ILine(Goods1, 8m))],
            [new ReversePurchaseReceipt(Id(), "GR-5", Nov(5))], new(8.00m, 0m, 0m, 0m, 6.00m)),

        // 3 at 1.00 and 1 at 100.00, 1 issued at 25.75: the return of the 100.00 finds only 77.25.
        // FIFO: the 100.00 is the layer's cost, so costing clears the 22.75 the posting put on 4000. Freight on it is all the return's.
        ["a return capped when it is posted"] = () => Capped([Return(V1, "GR-5", 1m, 2)], new(0m, 0m, 0m, 0m, 2.00m)),
        ["a return capped when it is posted, return reversed"] = () => Capped([Return(V1, "GR-5", 1m, 2), Undo()], new(0m, 0m, 0m, 0m, 102.00m)),
        ["a return capped when it is posted, freight"] = () => Capped([Return(V1, "GR-5", 1m, 2), Freight(line: 2)], new(0m, 5.00m, 0m, 0m, 2.00m)),
        ["average: a return capped when it is posted"] = () => new(CostingMethod.Average, Dear(), [Return(V1, "GR-5", 1m, 2)], new(-22.75m, 0m, 0m, 0m, 0m)),

        // 1 at 1.00 and 4 at 100.00, 2 issued at 160.40: the return of 3 of the 4 finds only 240.60 of its 300.00, so 4000 gets −59.40.
        // Freight on the 4, oldest taking first: 2.50 for the 2 issued (4000) and 2.50 for 2 of the returned. It clears nothing.
        ["average: a return capped when it is posted, freight"] = () => new(
            CostingMethod.Average,
            [
                Po(V1, Nov(2), Plant, PoLine(Goods1, 1m, 1.00m), PoLine(Goods1, 4m, 100.00m)), IssuePo("PO-4"),
                Receive("PO-4", Nov(2), RcLine(1, 1m), RcLine(2, 4m)), StockOut(Nov(4), Plant, ILine(Goods1, 2m)),
            ],
            [Return(V1, "GR-5", 3m, 2), Freight(line: 2)], new(-56.90m, 2.50m, 0m, 0m, 0m)),
    };

    public static Command[] FromV1() => [Po(V1, Nov(2), Plant, PoLine(Goods1, 10m, 2.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 10m))];

    public static Command[] FromV3() => [Po(V3, Nov(3), Plant, PoLine(Goods1, 10m, 3.00m)), IssuePo("PO-5"), Receive("PO-5", Nov(3), RcLine(1, 10m))];

    public static Command[] Dear() =>
    [
        Po(V1, Nov(2), Plant, PoLine(Goods1, 3m, 1.00m), PoLine(Goods1, 1m, 100.00m)), IssuePo("PO-4"),
        Receive("PO-4", Nov(2), RcLine(1, 3m), RcLine(2, 1m)), StockOut(Nov(4), Plant, ILine(Goods1, 1m)),
    ];

    public static Command Return() => Return(V1, "GR-5", 3m);

    public static Command Return(Guid vendor, string receipt, decimal quantity, int line = 1) =>
        new PostPurchaseReturnShipment(Id(), vendor, Nov(5), [new PurchaseReturnShipmentLineInput(receipt, line, quantity)]);

    public static Command Undo(string number = "PRT-1") => new ReversePurchaseReturnShipment(Id(), number, Nov(12));

    public static Command Freight(string receipt = "GR-5", decimal amount = 5.00m, int line = 1) => ChargeInvoice(V4, $"F-{Guid.NewGuid():N}"[..12], Nov(5), receipt, line, amount);

    public static Command Credit(int line = 1, decimal amount = 5.00m) => ChargeCredit(V4, $"FC-{line}-{amount:0}", Nov(14), "GR-5", line, amount);

    /// <summary>V1 invoices goods of GR-5 at 2.50 instead of 2.00.</summary>
    public static Command Invoice(decimal quantity, int line = 1) => MatchInvoice(V1, $"A-{line}", Nov(5), "GR-5", line, quantity, 2.50m);

    private static History Fifo(Command[] then, Books expected) => new(CostingMethod.Fifo, FromV1(), then, expected);

    private static History Average(Command[] then, Books expected) => new(CostingMethod.Average, FromV1(), then, expected);

    private static History Emptied(Command[] then, Books expected) => new(CostingMethod.Fifo, [.. FromV1(), .. FromV3(), StockOut(Nov(4), Plant, ILine(Goods1, 12m))], then, expected);

    private static History Capped(Command[] then, Books expected) => new(CostingMethod.Fifo, Dear(), then, expected);

    // --- running one ------------------------------------------------------------------------------------------------------------

    public enum Costing
    {
        /// <summary>In memory, the worker after every command.</summary>
        KeepsUp,

        /// <summary>In memory, <c>cost.adjust</c> after the last command.</summary>
        Behind,

        /// <summary>PostgreSQL, new workers that get every event again after every command.</summary>
        Postgres,
    }

    /// <param name="Entries">The entries of <see cref="History.Then"/>, with their costing.</param>
    /// <param name="Layers">What the item's layers hold; null for an average item.</param>
    public sealed record Outcome(Books Books, JournalEntry[] Entries, decimal? Layers);

    public static async Task<Outcome> RunAsync(History history, Costing costing, ManufacturingPostgres postgres)
    {
        Command[] goods = [CreateV4(), LateCostRule(2, Nov(1)), Item(Goods1, "Returned goods", "PCS", Goods, history.Method), .. history.Goods];
        if (costing != Costing.Postgres)
        {
            var h = NewHarness(goods);
            var start = h.Kernel.Journal.Count;
            if (costing == Costing.Behind)
            {
                h.StopCosting();
            }

            foreach (var command in history.Then)
            {
                h.RunSimulated(command);
            }

            if (costing == Costing.Behind)
            {
                h.RunSimulated(new AdjustCost(Id(), Goods1, Plant));
                var next = h.Execute(new AdjustCost(Id(), Goods1, Plant));
                for (var batches = 0; next.Committed; next = h.Execute(new AdjustCost(Id(), Goods1, Plant)))
                {
                    Assert.True(++batches < 20, "cost.adjust does not end.");
                }

                Assert.Equal(InventoryErrors.CostUpToDate, Assert.Single(next.Errors).Code);
            }

            ReplayAssert.RebuildsIdenticalState(h.Kernel);
            return Of([.. h.Kernel.Journal.Select(e => e.Entry)], start, h.Kernel.Streams().Select(s => s.Value.State));
        }

        await using var kernel = await PostgresKernel.CreateAsync(
            await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
        await ExecuteAsync(kernel, [.. Givens(), .. GStockM2(), .. goods]);
        await CostAsync(kernel);
        var before = (await kernel.ReadJournalAsync(Ct)).Count;
        foreach (var command in history.Then)
        {
            await ExecuteAsync(kernel, command);
            await CostAsync(kernel);
        }

        return Of([.. (await kernel.ReadJournalAsync(Ct)).Select(e => e.Entry)], before, (await kernel.StreamsAsync(Ct)).Values.Select(s => s.State));
    }

    public static async Task ExecuteAsync(PostgresKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }
    }

    private static Outcome Of(JournalEntry[] journal, int start, IEnumerable<object?> states)
    {
        var layers = states.OfType<CostLayerState>().Where(l => l.ItemNo == Goods1).ToArray();
        return new(Changed(journal, start, Goods1), journal[start..], layers.Length == 0 ? null : layers.Sum(l => l.BaseLeft + l.RevaluationLeft));
    }

    /// <summary>What the entries from <paramref name="start"/> on changed, and the stock of <paramref name="item"/> at PLANT after them.</summary>
    public static Books Changed(JournalEntry[] journal, int start, string item)
    {
        var lines = Primary(journal[start..]);
        decimal Difference(Func<PartyRef?, bool> party) => lines.Where(l => l.Account == PriceDifference && party(l.Party)).Sum(l => l.Amount.Amount);
        return new(
            lines.Where(l => l.Account == Adjustment).Sum(l => l.Amount.Amount),
            Difference(p => p == Vendor(V1)), Difference(p => p == Vendor(V3)), Difference(p => p != Vendor(V1) && p != Vendor(V3)),
            Primary(journal).Where(l => l.Account == InventoryAccount && l.Stock == new StockRef(item, Plant)).Sum(l => l.Amount.Amount));
    }

    public static JournalLine[] Primary(IEnumerable<JournalEntry> entries) => [.. entries.SelectMany(e => e.Lines).Where(l => l.Ledger is null)];
}
