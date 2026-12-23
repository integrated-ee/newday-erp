using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>
/// #923 on random histories of an average item that becomes a member of a cycle: SOLVENT is moved between three locations, issued, sent
/// back and gets freight, item costing keeping up or not, and is a member from 1 December. The settlement of December works each
/// location's value out from its lines; it must be what the location's stock account has.
/// </summary>
public sealed class CycleMemberPropertyTests(ITestOutputHelper output)
{
    private const int Histories = 60;

    /// <summary>Cents that no line has: each late cost is rounded at each movement on the way.</summary>
    private const decimal Cents = 0.05m;

    private static readonly string[] Places = [Plant, L1, L2];

    internal enum Op
    {
        Move,
        Issue,
        Undo,
        Freight,
        Stop,
        Start,
    }

    /// <param name="NextDay">False: on the day of the step before.</param>
    internal sealed record Step(Op Op, bool NextDay, int From, int To, int Pick);

    /// <param name="November">Before SOLVENT is a member.</param>
    /// <param name="December">In the month that is settled, before the BOM that makes it a member is there.</param>
    /// <param name="Member">In that month, after the cycle's orders.</param>
    internal sealed record History(Step[] November, Step[] December, Step[] Member);

    private static Gen<Step[]> Steps(int from, int to) => Gen.Select(
        Gen.Frequency((6, Op.Move), (2, Op.Issue), (3, Op.Undo), (4, Op.Freight), (2, Op.Stop), (2, Op.Start)), Gen.Bool, Gen.Int[0, 2], Gen.Int[1, 2], Gen.Int[0, 999],
        (op, next, place, on, pick) => new Step(op, next, place, (place + on) % 3, pick)).Array[from, to];

    /// <summary>Goods are moved from PLANT, some of them moved on, and then a late cost comes. What the steps between do is random.</summary>
    private static readonly Gen<Step[]> MovedOn = Gen.Select(
        Gen.Int[1, 2], Gen.Int[1, 2], Gen.Int[10, 19], Gen.Int[0, 9], Gen.Int[0, 999], Steps(0, 2), Steps(0, 2), Steps(0, 3),
        (to, on, moved, passed, freight, before, between, after) => (Step[])
            [new(Op.Move, true, 0, to, moved), .. before, new(Op.Move, true, to, (to + on) % 3, passed), .. between, new(Op.Freight, false, 0, 0, freight), .. after]);

    private static readonly Gen<History> AnyHistory = Gen.Select(
        Gen.Frequency((1, Steps(4, 10)), (2, MovedOn)), Steps(0, 5), Steps(0, 3), (november, december, member) => new History(november, december, member));

    private static string Text(History history) => string.Join(" | ", new[] { history.November, history.December, history.Member }.Select(p => string.Join(" ", p.Select(s => $"{s.Op}:{s.NextDay}:{s.From}>{s.To}:{s.Pick}"))));

    /// <returns>The company, and whether a late cost came after goods had been moved on from where they were moved to.</returns>
    private static (ManufacturingHarness H, bool Reached) Run(History history, bool stops)
    {
        var h = CycHarness(new CycGivens(WithSolventBom: false), LateCostRule(2, Nov(1)));
        var po = No(h.Run(Po(V1, Nov(2), Plant, PoLine(Solvent, 200m, 2.00m))), "PO");
        h.Run(IssuePo(po));
        var receipt = No(h.Run(Receive(po, Nov(2), RcLine(1, 200m, "S-1"))), "GR");
        var documents = new List<string>();
        var (invoices, movedOn, reached) = (0, false, false);
        void Book(Step[] steps, DateOnly from)
        {
            var day = from;
            foreach (var step in steps)
            {
                if (step.Op is Op.Stop or Op.Start)
                {
                    if (stops && step.Op == Op.Stop)
                    {
                        h.StopCosting();
                    }
                    else if (stops)
                    {
                        h.StartCosting();
                    }

                    continue;
                }

                day = step.NextDay ? day.AddDays(1) : day;
                var quantity = (step.Pick % 20) + 1m;
                Command? command = step.Op switch
                {
                    Op.Move => new PostStockTransfer(Id(), day, Places[step.From], Places[step.To], [new StockTransferLine(Solvent, quantity, Lot: "S-1")]),
                    Op.Issue => StockOut(day, Places[step.From], new StockIssueLine(Solvent, quantity, Lot: "S-1")),
                    Op.Undo => documents.Count > 0 ? Undo(documents[step.Pick % documents.Count], day) : null,
                    _ => ChargeInvoice(V4, $"F-{++invoices}", day, receipt, 1, (step.Pick + 1) / 25m),
                };

                // Refused: more than the location has, or a document reversed before.
                if (command is null || h.Execute(command) is not { Committed: true } result)
                {
                    continue;
                }

                reached |= step.Op == Op.Freight && movedOn;
                movedOn |= step.Op == Op.Move && step.From != 0;
                if (step.Op is Op.Move or Op.Issue)
                {
                    documents.Add(No(result, "ST"));
                }
            }
        }

        Book(history.November, Nov(3));
        Book(history.December, Dec(2));
        h.StartCosting();
        foreach (var command in SolventBom(new CycGivens(SolventBomFrom: Dec(1))))
        {
            h.Run(command);
        }

        var coating = OrderNo(h.Run(CoOrder(Coating, 1m, Dec(1))));
        h.Run(Release(coating, Dec(1)));
        h.Run(Consume(coating, Dec(20), Comp(1, 10m, lot: "S-1")));
        h.Run(OutputLines(coating, Dec(21), OutLine(1, 1m), OutLine(2, 8m, "SP-1")));
        var solvent = OrderNo(h.Run(CreateOrder(Solvent, 8m, Dec(3))));
        h.Run(Release(solvent, Dec(3)));
        h.Run(Consume(solvent, Dec(22), Comp(1, 8m, lot: "SP-1")));
        h.Run(Output(solvent, Dec(23), 8m, lot: "S-2"));
        Book(history.Member, Dec(24));
        h.StartCosting();
        h.Run(Settle(Solvent, Dec26));
        h.Quiesce();
        return (h, reached);
    }

    [Fact]
    public async Task Property_a_new_member_closes_at_the_value_of_its_stock_account()
    {
        // [PROPERTY] #923, the invariant "inventory account balance = value of stock on hand" for a settled month: closing value, pool and
        // account of each location are the same, nothing but cents is written off, and the balances do not depend on how fast costing ran.
        var reached = 0;
        await AnyHistory.SampleAsync(
            async history =>
            {
                var (never, was) = Run(history, stops: false);
                var (stopping, _) = Run(history, stops: true);
                reached += was ? 1 : 0;
                Assert.Equal(Balances(JournalOf(never)), Balances(JournalOf(stopping)));
                foreach (var h in new[] { never, stopping })
                {
                    foreach (var location in Places)
                    {
                        var (quantity, value) = await PoolAsync(h.Kernel, Solvent, location);
                        Assert.Equal((location, value), (location, Inv(h.Kernel, Solvent, location)));
                        if (CycleStreamOf(h.Kernel, Solvent, location, Dec26) is { } row)
                        {
                            Assert.Equal((location, quantity, value), (location, row.ClosingQuantity, row.ClosingValue));
                            Assert.InRange(row.Rest, -Cents, Cents);
                        }
                    }

                    Assert.False(h.Execute(Settle(Solvent, Dec26)).Committed);
                    ReplayAssert.RebuildsIdenticalState(h.Kernel);
                }
            },
            iter: Histories,
            threads: 1,
            print: Text);

        output.WriteLine($"In {reached} of {Histories} histories a late cost came after goods had been moved on.");
        Assert.True(reached >= Histories / 5, $"Only {reached} of {Histories} histories had a late cost after goods had been moved on.");
    }
}
