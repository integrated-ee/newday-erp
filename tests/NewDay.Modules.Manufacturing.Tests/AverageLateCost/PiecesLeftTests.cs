using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing.Tests.ForwardingPages;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.PiecesLeftKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost.MethodChangeKit;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>
/// #1069 (docs/specs/costing.md, erratum of the decision lead, 23 Dec 2026, COST144 to COST147 and COST149): when a late cost is shared out, a receipt of an average item has
/// no more pieces left than its location has on hand. What a reversed transfer or customer's return took of them gets their part.
/// </summary>
public sealed class PiecesLeftTests
{
    /// <summary>Every case, with the late cost before the reversal and after it, all on one day and on a day each.</summary>
    public static TheoryData<string, bool, bool> Cases
    {
        get
        {
            var cases = new TheoryData<string, bool, bool>();
            foreach (var name in PiecesLeftKit.Names)
            {
                foreach (var first in new[] { false, true })
                {
                    cases.Add(name, first, false);
                    cases.Add(name, first, true);
                }
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task COST144_every_case_has_its_amounts(string name, bool lateCostFirst, bool oneDay)
    {
        // [SCENARIO] COST144.
        var x = PiecesLeftKit.Of(name, lateCostFirst, oneDay);
        var h = NewHarness(x.Givens);
        var before = JournalOf(h).ToArray();

        Post(h, x.Bookings);

        Assert.Equal(x.Result, AmountsOf(before, [.. JournalOf(h)]));
        await AssertSettledAsync(h, Places(x));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task COST145_however_costing_runs_every_line_costs_the_same(string name)
    {
        // [SCENARIO] COST145: prices and late costs with odd cents, and PLANT issues all it has piece by piece at the end. The service stops
        // before booking i and starts at the end; it has pages of 8 names, also in books that do not say what was on hand after a line; or it
        // does not run and someone costs by hand.
        foreach (var first in new[] { false, true })
        {
            var bookings = PiecesLeftKit.Of(name, first, oneDay: false, odd: true).Bookings.Length;
            var expected = Play(NewHarness, stop: null);
            for (var stop = 0; stop < bookings; stop++)
            {
                Same(expected, Play(NewHarness, stop));
            }

            Same(expected, Play(Paged, stop: null));
            Same(expected, Play(Paged, stop: 0));
            Same(expected, Play(Paged, stop: null, old: true));
            Same(expected, Play(NewHarness, stop: 0, byHand: true));
            await AssertSettledAsync(expected, Places(PiecesLeftKit.Of(name, first, oneDay: false)));

            ManufacturingHarness Play(Func<Command[], ManufacturingHarness> company, int? stop, bool byHand = false, bool old = false)
            {
                var x = PiecesLeftKit.Of(name, first, oneDay: false, odd: true);
                var h = company(x.Givens);
                for (var i = 0; i < x.Bookings.Length; i++)
                {
                    if (i == stop)
                    {
                        h.StopCosting();
                    }

                    if (old && x.Bookings[i] is PostPurchaseInvoice)
                    {
                        Forget(h.Kernel, Plant);
                        Forget(h.Kernel, Shop);
                    }

                    h.Run(x.Bookings[i]);
                }

                Post(h, Enumerable.Repeat(0, (int)Position(h.Kernel, W, Plant).Quantity).Select(_ => Issue(Dec(12), 1m, Plant)));
                if (byHand)
                {
                    CostByHand(h);
                }

                h.StartCosting();
                return h;
            }
        }

        static void Same(ManufacturingHarness expected, ManufacturingHarness actual)
        {
            Assert.Equal(Balances(JournalOf(expected)), Balances(JournalOf(actual)));
            Assert.Equal(ShortPagesTests.LineCosts(expected.Kernel), ShortPagesTests.LineCosts(actual.Kernel));
        }
    }

    public static TheoryData<string> Names => [.. PiecesLeftKit.Names];

    [Fact]
    public async Task COST146_what_the_version_before_began_ends_as_it_began()
    {
        // [SCENARIO] COST146: 2 moved to SHOP and 1 issued; SHOP receives 5 at 5.00 and issues 4 one by one; the transfer is reversed, and takes 1
        // of the 5. Then the late cost of 5.00. A batch has 8 names, so it waits before it reaches the reversal, and is as #943 wrote it.
        var h = ShortPagesTests.Company([
            .. GStockM2(), .. Bought(10m, 8.00m), Move(Plant, Shop, Nov(28), 2m), Issue(Nov(29), 1m), Po(V1, Nov(30), Shop, PoLine(W, 5m, 5.00m)), IssuePo("PO-5"),
            Receive("PO-5", Nov(30), RcLine(1, 5m)), .. Enumerable.Repeat(0, 4).Select(_ => Issue(Dec(1), 1m)), Undo("ST-3", Dec(2))]);
        Assert.Equal((0m, 75.00m), (StockBalance(h.Kernel, InventoryAccount, W, Shop), StockBalance(h.Kernel, InventoryAccount, W, Plant)));
        h.StopCosting();
        h.Run(ChargeInvoice(V4, "F-1", Dec(3), Second, 1, 5.00m));
        h.Run(new AdjustCost(Id(), W, Shop));
        var name = InventoryStreams.Cost(Company, W, Shop);
        var state = h.Kernel.State<CostState>(name)!;
        var waiting = Assert.Single(state.Forwarding);
        Assert.InRange(waiting.Sharing!.Quantity, 1m, 4m);
        Assert.False(waiting.Sharing.Returned);
        h.Kernel.SeedRecord(name, state with { Forwarding = [waiting with { Sharing = new CostSharing(waiting.Sharing.Version, waiting.Sharing.Line, waiting.Sharing.Quantity) }] });

        h.StartCosting();
        Assert.Equal((1.00m, 75.00m), (StockBalance(h.Kernel, InventoryAccount, W, Shop), StockBalance(h.Kernel, InventoryAccount, W, Plant)));

        // The credit memo follows the new rule: PLANT gives 1.00 back, and SHOP keeps what it has.
        h.Run(ChargeCredit(V4, "C-1", Dec(4), Second, 1, 5.00m));
        Assert.Equal((1.00m, 74.00m), (StockBalance(h.Kernel, InventoryAccount, W, Shop), StockBalance(h.Kernel, InventoryAccount, W, Plant)));
        Assert.Equal((0m, 1.00m), await PoolAsync(h.Kernel, W, Shop));
        Assert.Equal((10m, 74.00m), await PoolAsync(h.Kernel, W, Plant));
        EveryEntryBalances(h.Kernel);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 3)]
    [InlineData(false, 0)]
    public async Task COST147_in_old_books_what_was_there_before_the_receipt_is_looked_for_only_when_a_reversal_needs_it(bool reversed, int since)
    {
        // [SCENARIO] COST147: 2 moved to SHOP and 1 issued; SHOP receives 1,601 at 5.00 and issues 1,600 on lines of 1; the transfer is reversed and takes the
        // last 2. Books of before #923 do not say what was on hand after a line. Then 3 more lines or none, and a late cost of 0.01 a piece.
        var recorded = Late(old: false);
        var old = Late(old: true);

        Assert.Equal(Balances(JournalOf(recorded.Books)), Balances(JournalOf(old.Books)));
        Assert.Equal(ShortPagesTests.LineCosts(recorded.Books.Kernel), ShortPagesTests.LineCosts(old.Books.Kernel));
        Assert.All(old.Names.Concat(recorded.Names), n => Assert.InRange(n, 1, 2_520));
        if (reversed)
        {
            // 0.01 is for the piece that went back to PLANT.
            Assert.Equal(((decimal)since, since * 8.00m), await PoolAsync(old.Books.Kernel, W, Shop));
            Assert.True(old.Names.Count >= recorded.Names.Count + 2, $"The 1,600 lines are looked through in batches of 500, not in {old.Names.Count - recorded.Names.Count} more.");
        }
        else
        {
            Assert.Equal(recorded.Names, old.Names);
        }

        (ManufacturingHarness Books, List<int> Names) Late(bool old)
        {
            var h = NewHarness([
                .. Bought(10m, 8.00m), Move(Plant, Shop, Nov(28), 2m), Issue(Nov(28), 1m), Po(V1, Nov(29), Shop, PoLine(W, 1601m, 5.00m)), IssuePo("PO-5"), Receive("PO-5", Nov(29), RcLine(1, 1601m)),
                .. Enumerable.Repeat(0, 4).Select(_ => StockOut(Nov(30), Shop, [.. Enumerable.Repeat(ILine(W, 1m), 400)])), .. reversed ? [Undo("ST-3", Dec(1))] : (Command[])[]]);
            if (old)
            {
                Forget(h.Kernel, Shop);
            }

            Post(h, Enumerable.Repeat(0, since).Select(_ => StockIn(Dec(2), Shop, RLine(W, 1m, 8.00m))));
            h.StopCosting();
            h.Run(ChargeInvoice(V4, "F-1", Dec(5), Second, 1, 16.01m));
            var names = new List<int>();
            do
            {
                names.Add(PageKit.Names(h.RunSimulated(new AdjustCost(Id(), W, Shop))).Count);
                Assert.InRange(names.Count, 1, 20);
            }
            while (h.Kernel.State<CostState>(InventoryStreams.Cost(Company, W, Shop))!.Forwarding.Count > 0);
            h.StartCosting();
            return (h, names);
        }
    }

    [Fact]
    public async Task COST149_a_reversal_costed_before_911_leaves_its_part_where_it_was()
    {
        // [SCENARIO] COST149: case 1, but the reversal does not say which line of PLANT brought the goods back. If SHOP gave the 1.00 to PLANT's
        // account, PLANT's cost would never hear of it, and the two would differ for ever. So it stays, as before.
        var x = PiecesLeftKit.Of(PiecesLeftKit.Names[0], first: false, oneDay: false);
        var h = NewHarness(x.Givens);
        Post(h, x.Bookings[..^1]);
        Forget(h.Kernel, Shop);
        var reversal = InventoryM2Streams.CostLine(Company, W, Shop, StockVersion(h.Kernel, W, Shop), 1);
        var line = h.Kernel.State<CostLineState>(reversal)!;
        Assert.Equal(Plant, Assert.Single(line.Followers).LocationCode);
        h.Kernel.SeedRecord(reversal, line with { Followers = [] });

        h.Run(x.Bookings[^1]);

        Assert.Equal((1.00m, 77.00m), (StockBalance(h.Kernel, InventoryAccount, W, Shop), StockBalance(h.Kernel, InventoryAccount, W, Plant)));
        Assert.Equal((0m, 1.00m), await PoolAsync(h.Kernel, W, Shop));
        Assert.Equal((10m, 77.00m), await PoolAsync(h.Kernel, W, Plant));
        Assert.Empty(await All<CostPendingRow>(h.Kernel, InventoryReadNames.CostPending));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task COST150_after_a_change_to_fifo_a_late_cost_is_shared_as_without_it(string name)
    {
        // [SCENARIO] COST150: the cases with the late cost last, and WIDGET is changed to FIFO before it, at its carrying value or at the FIFO value. The same with
        // books of before #923, where the quantity on hand is looked for up to the change.
        foreach (var (basis, old) in new[] { OpeningValueBasis.Carrying, OpeningValueBasis.Fifo }.SelectMany(b => new[] { (b, false), (b, true) }))
        {
            var x = PiecesLeftKit.Of(name, first: false, oneDay: false);
            var h = NewHarness(x.Givens);
            Post(h, x.Bookings[..^1]);
            if (old)
            {
                Forget(h.Kernel, Plant);
                Forget(h.Kernel, Shop);
            }

            h.Run(ToFifo(Jan1, basis));
            var before = JournalOf(h).ToArray();
            h.Run(x.Bookings[^1]);

            Assert.Equal((basis, SpreadOf(name, basis)), (basis, PiecesLeftKit.SpreadOf(before, [.. JournalOf(h)])));
            Assert.Empty(await All<CostPendingRow>(h.Kernel, InventoryReadNames.CostPending));
            EveryEntryBalances(h.Kernel);
        }

        // Where the late cost goes. The FIFO value counts the last goods received: in case 4 that is the piece the late cost is for, so it stays with it; in case 12
        // it is a piece of the second line, so the one of the first went back.
        static Amounts SpreadOf(string name, OpeningValueBasis basis) => name.Split(' ')[0] switch
        {
            "1" or "2" => new(1.00m, 0m, 0m, 0m, 0m),
            "3" => new(4.00m, 1.00m, 0m, 0m, 0m),
            "4" when basis == OpeningValueBasis.Carrying => new(1.00m, 0m, 0m, 0m, 0m),
            "12" when basis == OpeningValueBasis.Fifo => new(1.00m, 0m, 0m, 0m, 0m),
            "4" or "5" or "6" or "12" => new(0m, 1.00m, 0m, 0m, 0m),
            "7" => new(0m, 0m, 0m, 0m, 1.00m),
            "8" => new(0m, 0m, 0m, 0m, 2.00m),
            "9" => new(2.00m, 0m, 0m, 0m, 2.00m),
            "10" => new(1.00m, 0m, 0m, 2.00m, 1.00m),
            _ => new(6.00m, 0m, 0m, 4.00m, 0m),
        };
    }

    /// <summary>Someone costs WIDGET until nothing waits, SHOP first; each time what is simulated is what is done.</summary>
    private static void CostByHand(ManufacturingHarness h)
    {
        for (var steps = 0; Waiting() is { } location; steps++)
        {
            Assert.InRange(steps, 0, 100);
            h.RunSimulated(new AdjustCost(Id(), W, location));
        }

        // A location whose next movement waits for the other one's cost is refused, so the other one goes first.
        string? Waiting() => new[] { Shop, Plant }.FirstOrDefault(at =>
            StockVersion(h.Kernel, W, at) > 0 && h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new AdjustCost(Id(), W, at))).Succeeded);
    }
}
