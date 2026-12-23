#pragma warning disable
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost.MethodChangeKit;

namespace NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost;

public sealed class R981Probe(ITestOutputHelper output)
{
    private static ManufacturingHarness Big(int before, int after, bool change = true)
    {
        var h = NewHarness([CreateV4(), LateCostRule(2, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, 5000m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 5000m)),
            new CreateSalesOrder(Id(), C1, Nov(3), Plant, [new SalesOrderLineInput(W, 4000m, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1")]);
        for (var i = 0; i < before; i++)
        {
            h.Run(new PostSalesShipment(Id(), "SO-1", Nov(20), [new SalesShipmentLineInput(1, 1m)]));
        }

        if (change)
        {
            h.Run(ToFifo(Nov(29)));
        }

        for (var i = 0; i < after; i++)
        {
            h.Run(new PostSalesShipment(Id(), "SO-1", Dec(2), [new SalesShipmentLineInput(1, 1m)]));
        }

        return h;
    }

    [Theory]
    [InlineData(490, 1000)]
    [InlineData(300, 1000)]
    [InlineData(0, 1000)]
    public async Task P1_footprint(int before, int after)
    {
        var h = Big(before, after);
        h.StopCosting();
        h.Run(Freight(Dec(5), amount: 50.00m));
        var r = await h.Kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new AdjustCost(Id(), W, Plant)), Ct);
        output.WriteLine($"{before}/{after}: committed {r.Committed} {string.Join(";", r.Errors.Select(e => e.Code + " " + e.Message))}");
        h.StartCosting();
        output.WriteLine("pending after worker: " + (await All<CostPendingRow>(h.Kernel, InventoryReadNames.CostPending)).Count);
        output.WriteLine("stock " + StockBalance(h.Kernel, InventoryAccount, W, Plant));
        Assert.True(r.Committed);
    }

    [Theory]
    [InlineData("before the change", true)]
    [InlineData("after the change", true)]
    [InlineData("after the reversal", true)]
    [InlineData("at the end", true)]
    [InlineData("after the change", false)]
    public void P2_return_twice(string freight, bool change)
    {
        var h = MethodChangeKit.Books(Widgets());
        Command[] At(string w, DateOnly d) => w == freight ? [Freight(d)] : [];
        Post(h, [.. Take("shipment", Plant, 10m, 4m, Nov(20)), new PostSalesReturnReceipt(Id(), C1, Nov(23), [new SalesReturnReceiptLineInput("SH-1", 1, 1m)]), .. At("before the change", Nov(24)),
            .. change ? [ToFifo(Nov(29))] : (Command[])[], .. At("after the change", Nov(30)), new ReverseSalesReturnReceipt(Id(), "SRT-1", Dec(1)), .. At("after the reversal", Dec(2)),
            new PostSalesReturnReceipt(Id(), C1, Dec(3), [new SalesReturnReceiptLineInput("SH-1", 1, 4m)]), .. At("at the end", Dec(4))]);
        output.WriteLine($"{freight} change={change}: COGS {Balance(h.Kernel, Cogs, Customer(C1))} SNI {Balance(h.Kernel, ShippedNotInvoiced)} stock {StockBalance(h.Kernel, InventoryAccount, W, Plant)} 4000 {Balance(h.Kernel, Adjustment)}");
    }

    internal sealed record S(int Op, int Pick);

    private static readonly Gen<S[]> Steps = Gen.Select(Gen.Int[0, 17], Gen.Int[0, 999], (o, p) => new S(o, p)).Array[2, 12];

    // Returns the commands, null = stop / start markers.
    private static (ManufacturingHarness H, List<(Command? C, bool Start)> L, HashSet<string> Seen) Book(bool fifo, int rule, bool twice, S[] before, S[] after)
    {
        var givens = (Command[])[.. Widgets(rule), Po(V1, Nov(3), Plant, PoLine(W, 6m, 7.00m)), IssuePo("PO-5"), Receive("PO-5", Nov(3), RcLine(1, 6m))];
        var h = NewHarness(givens);
        List<(Command?, bool)> l = [];
        foreach (var g in givens) { l.Add((g, false)); }
        HashSet<string> seen = [];
        var on = new Dictionary<string, decimal> { [Plant] = 16m, [Shop] = 0m, [Store] = 0m };
        var ships = new List<(string No, string At, decimal Left)>();
        var returns = new List<(string No, int Ship, decimal Q, bool Before)>();
        var undo = new List<(string No, string From, string? To, decimal Q)>();
        var freights = new List<(string Gr, string No, decimal A)>();
        var pd = new HashSet<string>();
        var day = Dec(1);
        int so = 0, inv = 0;
        var changed = false; var h2 = false;
        ExecutionResult Do(Command c) { var r = h.Run(c); l.Add((c, false)); return r; }
        void Go(S s)
        {
            decimal U(string at) => Math.Min((s.Pick % 4) + 1m, on[at]);
            day = day.AddDays(1);
            switch (s.Op)
            {
                case 0 or 1 or 2:
                    var (f, t) = s.Op == 2 ? (Shop, Store) : (Plant, Shop);
                    if (U(f) is > 0m and var m) { on[f] -= m; on[t] += m; undo.Add((No(Do(Move(f, t, day, m)), "ST"), f, t, m)); }
                    break;
                case 3 or 4:
                    var at = s.Op == 3 ? Shop : Plant;
                    if (U(at) is > 0m and var q) { on[at] -= q; undo.Add((No(Do(Issue(day, q, at)), "ST"), at, null, q)); }
                    break;
                case 5 or 6:
                    var sat = s.Op == 5 ? Shop : Plant;
                    if (U(sat) is > 0m and var sq)
                    {
                        on[sat] -= sq; so++;
                        Do(new CreateSalesOrder(Id(), C1, day, sat, [new SalesOrderLineInput(W, sq, 100.00m)])); Do(new ReleaseSalesOrder(Id(), $"SO-{so}"));
                        ships.Add((No(Do(new PostSalesShipment(Id(), $"SO-{so}", day, [new SalesShipmentLineInput(1, sq)])), "SH"), sat, sq));
                    }

                    break;
                case 7 or 8:
                    var open = Enumerable.Range(0, ships.Count).Where(i => ships[i].Left > 0m).ToArray();
                    if (open.Length > 0)
                    {
                        var i = open[s.Pick % open.Length]; var x = ships[i]; var rq = Math.Min(x.Left, (s.Pick % 2) + 1m);
                        ships[i] = x with { Left = x.Left - rq }; on[x.At] += rq;
                        returns.Add((No(Do(new PostSalesReturnReceipt(Id(), C1, day, [new SalesReturnReceiptLineInput(x.No, 1, rq)])), "SRT"), i, rq, !changed));
                    }

                    break;
                case 9 or 10:
                    var ro = Enumerable.Range(0, returns.Count).Where(i => on[ships[returns[i].Ship].At] >= returns[i].Q).ToArray();
                    if (ro.Length > 0)
                    {
                        var i = ro[s.Pick % ro.Length]; var r = returns[i]; returns.RemoveAt(i);
                        on[ships[r.Ship].At] -= r.Q; ships[r.Ship] = ships[r.Ship] with { Left = ships[r.Ship].Left + r.Q };
                        Do(new ReverseSalesReturnReceipt(Id(), r.No, day));
                        if (changed && r.Before) { seen.Add("oldreturnreversed"); }
                    }

                    break;
                case 11 or 12:
                    var uo = Enumerable.Range(0, undo.Count).Where(i => undo[i].To is null || on[undo[i].To!] >= undo[i].Q).ToArray();
                    if (uo.Length > 0)
                    {
                        var i = uo[s.Pick % uo.Length]; var u = undo[i]; undo.RemoveAt(i);
                        on[u.From] += u.Q; if (u.To is { } to) { on[to] -= u.Q; }
                        Do(Undo(u.No, day));
                    }

                    break;
                case 13 or 14:
                    var gr = s.Pick % 2 == 0 ? "GR-5" : "GR-6"; var a = ((s.Pick % 997) + 1) / 100m; inv++;
                    freights.Add((gr, $"C-{inv}", a)); Do(ChargeInvoice(V4, $"F-{inv}", day, gr, 1, a));
                    if (changed) { seen.Add("late"); if (h2) { seen.Add("behindlate"); } }
                    break;
                case 15:
                    if (freights.Count > 0 && s.Pick % 2 == 0)
                    {
                        var i = s.Pick % freights.Count; var fr = freights[i]; freights.RemoveAt(i);
                        Do(ChargeCredit(V4, fr.No, day, fr.Gr, 1, fr.A));
                    }
                    else
                    {
                        var g = s.Pick % 4 < 2 ? "GR-5" : "GR-6";
                        if (pd.Add(g)) { Do(MatchInvoice(V1, "V-" + g, day, g, 1, g == "GR-5" ? 10m : 6m, 7.33m)); if (changed) { seen.Add("pd"); } }
                    }

                    break;
                case 16: l.Add((null, false)); h2 = true; break;
                default:
                    if (s.Pick % 2 == 0) { l.Add((null, true)); h2 = false; } else { var p = s.Pick % 3 == 0 ? Shop : Plant; on[p] += 3m; Do(StockIn(day, p, RLine(W, 3m, 5.00m))); }
                    break;
            }
        }

        var half = before.Length / 2;
        for (var i = 0; i < before.Length; i++)
        {
            if (twice && i == half) { l.Add((null, true)); h2 = false; day = day.AddDays(1); Do(ToFifo(day)); Do(ChangeBack(day)); }
            Go(before[i]);
        }

        l.Add((null, true)); h2 = false;
        day = Jan1; Do(ToFifo(Jan1, fifo ? OpeningValueBasis.Fifo : OpeningValueBasis.Carrying)); changed = true;
        foreach (var s in after) { Go(s); }
        return (h, l, seen);
    }

    [Fact]
    public async Task P3_random()
    {
        var iterations = int.Parse(Environment.GetEnvironmentVariable("R981_ITER") ?? "300");
        var counts = new Dictionary<string, int>();
        var failures = new Dictionary<string, (int N, string Example)>();
        var gen = Gen.Select(Gen.Bool, Gen.Int[1, 2], Gen.Bool, Steps, Steps);
        var rnd = new List<(bool, int, bool, S[], S[])>();
        gen.Sample(x => { lock (rnd) { rnd.Add(x); } }, iter: iterations, threads: 1);
        foreach (var x in rnd)
        {
            var text = $"fifo={x.Item1} rule={x.Item2} twice={x.Item3} " + string.Join(" ", x.Item4.Select(s => $"{s.Op}:{s.Pick}")) + " | " + string.Join(" ", x.Item5.Select(s => $"{s.Op}:{s.Pick}"));
            void Fail(string kind, string more)
            {
                var had = failures.GetValueOrDefault(kind);
                var example = text + "\n   " + more;
                failures[kind] = (had.N + 1, had.Example is null || example.Length < had.Example.Length ? example : had.Example);
            }

            ManufacturingHarness h; List<(Command? C, bool Start)> l; HashSet<string> seen;
            try { (h, l, seen) = Book(x.Item1, x.Item2, x.Item3, x.Item4, x.Item5); }
            catch (Exception e) { Fail("book " + e.GetType().Name + " " + e.Message.Split('\n')[0][..Math.Min(80, e.Message.Split('\n')[0].Length)], e.ToString()[..Math.Min(1500, e.ToString().Length)]); continue; }
            foreach (var k in seen) { counts[k] = counts.GetValueOrDefault(k) + 1; }
            try { await AssertSettledAsync(h, (W, Plant), (W, Shop), (W, Store)); } catch (Exception e) { Fail("settled-kept-up", e.Message); }
            try
            {
                var b = NewHarness();
                foreach (var (c, start) in l) { if (c is not null) { b.Run(c); } else if (start) { b.StartCosting(); } else { b.StopCosting(); } }
                b.StartCosting();
                var (p, q) = (Balances(JournalOf(h)), Balances(JournalOf(b)));
                if (!p.SequenceEqual(q)) { Fail("behind differs", "kept up: " + string.Join(" | ", p.Except(q)) + "\n   behind: " + string.Join(" | ", q.Except(p))); }
                await AssertSettledAsync(b, (W, Plant), (W, Shop), (W, Store));
            }
            catch (Exception e) { Fail("behind threw", e.Message[..Math.Min(800, e.Message.Length)]); }
        }

        output.WriteLine($"{rnd.Count} histories; " + string.Join(", ", counts.Select(c => $"{c.Key} {c.Value}")));
        foreach (var f in failures) { output.WriteLine($"{f.Key}: {f.Value.N}\n   {f.Value.Example}"); }
        Assert.Empty(failures);
    }

    [Fact]
    public void P4_rule1_price_difference_by_hand()
    {
        decimal[] Run(bool hand)
        {
            var h = NewHarness([CreateV4(), LateCostRule(1, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, 1200m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 1200m)),
                .. new[] { 400, 400 }.Select(n => StockOut(Dec(5), Plant, [.. Enumerable.Repeat(ILine(W, 1m), n)])), ToFifo(Jan1)]);
            h.StopCosting();
            h.Run(MatchInvoice(V1, "V1-9", Jan(5), Receipt, 1, 1200m, 8.10m));
            h.Run(Issue(Jan(6), 200m, Plant));
            if (hand)
            {
                h.Run(new AdjustCost(Id(), W, Plant));
                var p = h.Kernel.State<CostState>(InventoryStreams.Cost(Company, W, Plant))!;
                output.WriteLine("pending passes " + p.Forwarding.Count);
                h.Run(new AdjustCost(Id(), W, Plant, p.Position + 1, p.Position + 1));
            }

            h.StartCosting();
            return [StockBalance(h.Kernel, InventoryAccount, W, Plant), Balance(h.Kernel, Adjustment), Balance(h.Kernel, PriceDifference)];
        }

        output.WriteLine("worker " + string.Join(" ", Run(false)) + " / by hand " + string.Join(" ", Run(true)));
    }
}

public sealed class R981Cycle(ITestOutputHelper output)
{
    [Fact]
    public async Task P5_cycle_settled_after_change()
    {
        var earlier = CycData.CycHarness();
        CycData.Cyc(earlier);
        earlier.Run(CycData.Settle(CycData.Solvent, CycData.Dec26));
        earlier.Run(ToFifo(Jan1, item: CycData.Spent));
        var h = CycData.CycHarness();
        CycData.Cyc(h);
        h.Run(ToFifo(Jan1, item: CycData.Spent));
        h.Run(CycData.Settle(CycData.Solvent, CycData.Dec26));
        var (a, b) = (Balances(JournalOf(earlier)), Balances(JournalOf(h)));
        output.WriteLine("earlier only: " + string.Join(" | ", a.Except(b)) + "\nafter only: " + string.Join(" | ", b.Except(a)));
        var s = h.Kernel.State<CostState>(InventoryStreams.Cost(Company, CycData.Spent, Plant))!;
        output.WriteLine($"pool {s.PoolQuantity} {s.PoolValue} layers {string.Join(",", s.Layers.Select(l => l.QuantityLeft + "@" + l.ValueLeft))}; account {StockBalance(h.Kernel, InventoryAccount, CycData.Spent, Plant)}");
        await AssertSettledAsync(h, (CycData.Spent, Plant));
    }
}
