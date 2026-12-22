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

/// <summary>
/// #919 (docs/specs/manufacturing.md, *A revaluation of a layer*, MF112): the share of a late cost that belongs to goods returned
/// to their vendor goes to the price-difference account with that vendor. The PostgreSQL half needs Docker.
/// </summary>
public sealed class ReturnedShareTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const string Filter = "FILTER-R";

    /// <summary>What the commands changed.</summary>
    /// <param name="Expense">4000, any party.</param>
    /// <param name="Returned">4020 with V1, the vendor of the goods.</param>
    /// <param name="Carrier">4020 with V4, who invoices the freight.</param>
    /// <param name="Differences">4020 in all.</param>
    /// <param name="Stock">The item's stock at PLANT.</param>
    private sealed record Books(decimal Expense, decimal Returned, decimal Carrier, decimal Differences, decimal Stock);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MF112_the_returned_goods_share_of_a_freight_goes_to_4020_with_their_vendor(bool onPostgres, bool freightFirst)
    {
        // [SCENARIO] MF112: 10 at 2.00, 3 returned to V1, freight 5.00: 1.50 to 4020 (V1), the layer keeps 14.00 and 3.50.
        // Freight first: "a new take from a layer with R gets its share at once", so the same.
        Command freight = ChargeInvoice(V4, "F-1", Nov(freightFirst ? 4 : 10), "GR-5", 1, 5.00m);
        var (books, layer) = await RunAsync(onPostgres, freightFirst ? [freight, Return()] : [Return(), freight]);

        Assert.Equal(new Books(0m, 1.50m, 0m, 1.50m, 17.50m), books);
        Assert.Equal((14.00m, 3.50m), layer);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Goods_returned_after_an_invoice_with_a_higher_price_leave_nothing_on_4000_or_4020(bool onPostgres)
    {
        // [SCENARIO] OR161 with a FIFO item: V1 invoices the 10 at 2.50. The return of 3 clears GRNI and stock at the invoiced
        // cost, 7.50, so V1 owes the higher price too and no difference is left. The layer's own figures are 6.00 and 1.50.
        var (books, layer) = await RunAsync(onPostgres, [MatchInvoice(V1, "A-1", Nov(4), "GR-5", 1, 10m, 2.50m), Return()]);

        Assert.Equal(new Books(0m, 0m, 0m, 0m, 17.50m), books);
        Assert.Equal((14.00m, 3.50m), layer);
    }

    private static PostPurchaseReturnShipment Return() => new(Id(), V1, Nov(5), [new PurchaseReturnShipmentLineInput("GR-5", 1, 3m)]);

    /// <summary>10 FILTER-R (FIFO) at 2.00 from V1 at PLANT, late-cost rule 2; then the commands, each costed before the next.</summary>
    private async Task<(Books Books, (decimal Base, decimal Revaluation) Layer)> RunAsync(bool onPostgres, Command[] commands)
    {
        Command[] goods =
        [
            CreateV4(), LateCostRule(2, Nov(1)), Item(Filter, "Filter", "PCS", Goods, CostingMethod.Fifo),
            Po(V1, Nov(2), Plant, PoLine(Filter, 10m, 2.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 10m)),
        ];
        if (!onPostgres)
        {
            var h = NewHarness(goods);
            var start = h.Kernel.Journal.Count;
            foreach (var command in commands)
            {
                h.Run(command);
            }

            ReplayAssert.RebuildsIdenticalState(h.Kernel);
            return Read([.. h.Kernel.Journal.Select(e => e.Entry)], start, h.Kernel.Streams().Select(s => s.Value.State));
        }

        await using var kernel = await PostgresKernel.CreateAsync(
            await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
        foreach (var command in (Command[])[.. Givens(), .. GStockM2(), .. goods])
        {
            await ExecuteAsync(command);
        }

        await CostAsync(kernel);
        var before = (await kernel.ReadJournalAsync(Ct)).Count;
        foreach (var command in commands)
        {
            await ExecuteAsync(command);
            await CostAsync(kernel);
        }

        return Read([.. (await kernel.ReadJournalAsync(Ct)).Select(e => e.Entry)], before, (await kernel.StreamsAsync(Ct)).Values.Select(s => s.State));

        async Task ExecuteAsync(Command command)
        {
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }
    }

    private static (Books, (decimal, decimal)) Read(JournalEntry[] journal, int start, IEnumerable<object?> states)
    {
        var lines = journal.Skip(start).SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        decimal Sum(Func<JournalLine, bool> which) => lines.Where(which).Sum(l => l.Amount.Amount);
        var layer = Assert.Single(states.OfType<CostLayerState>(), l => l.ItemNo == Filter);
        return (
            new Books(
                Sum(l => l.Account == Adjustment),
                Sum(l => l.Account == PriceDifference && l.Party == Vendor(V1)),
                Sum(l => l.Account == PriceDifference && l.Party == Vendor(V4)),
                Sum(l => l.Account == PriceDifference),
                journal.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == InventoryAccount && l.Stock == new StockRef(Filter, Plant)).Sum(l => l.Amount.Amount)),
            (layer.BaseLeft, layer.RevaluationLeft));
    }
}
