#pragma warning disable
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalFits.ReversalFitsKit;
namespace NewDay.Modules.Manufacturing.Tests.ReversalFits;
using Size = ReversalFitsKit.Size;

public sealed class R957Tests
{
    static void Say(string s) => TestContext.Current.TestOutputHelper!.WriteLine(s);

    // The job log shows a test's own output only when the test fails, so each one fails once it has said everything.
    static void ShowInTheLog() => Assert.Fail("Not a failure: the numbers are in the output below.");

    static IEnumerable<Command> Groups(int n)
    {
        for (var g = 1; g <= n; g++)
        {
            var code = $"G{g:000}";
            yield return Account($"7{g:000}", $"Adj {g}");
            yield return new CreateProductPostingGroup(Id(), code, $"Group {g}");
            yield return new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, code, EstonianAccounts.Revenue, EstonianAccounts.Purchases);
            yield return new SetInventoryPostingSetup(Id(), code, InventoryAccount, $"7{g:000}", Ppv, Revaluation);
            yield return new SetOrderPostingSetup(Id(), code, Grni, Sni, Cogs, PriceDifference);
            yield return MfgSetup(code);
        }
    }

    // each item in a product group with an adjustment account of its own
    [Fact]
    public void A_adjustment_accounts()
    {
        try
        {
            foreach (var offset in new[] { null, Adjustment })
            foreach (var kind in Enum.GetValues<Kind>().Where(k => k is not (Kind.Time or Kind.Output)))
            foreach (var ware in new[] { new Ware(ItemTracking.None, CostingMethod.Fifo), new Ware(ItemTracking.Lot, CostingMethod.Standard) })
            foreach (var std in new[] { false, true })
            {
                if (std && ware.Method != CostingMethod.Standard) continue;
                if (offset is not null && kind is not (Kind.Receipt or Kind.Issue)) continue;
                var line = $"{kind} {ware} offset={offset} stdChanged={std}:";
                foreach (var n in new[] { 1, 10, 30 })
                {
                    GroupOf = i => $"G{i:000}"; Offset = offset;
                    var doc = new Doc(kind, ware, new Size(n, 1, 2), kind == Kind.BinMove);
                    if (!Allowed(doc)) continue;
                    var k = NewCompany(1_000_000, [.. Groups(n), .. Before(doc)]);
                    var (posted, a) = RunCounted(k, Posting(doc));
                    if (std)
                    {
                        Run(k, CostVersion(Std2027, Nov(6)));
                        for (var i = 1; i <= n; i++) { var no = $"LST-{i:000}"; Run(k, Set(Std2027, no, 3.33m)); Run(k, Activate(no, Std2027, Nov(6))); }
                    }
                    var b = RunCounted(k, Reversal(doc, posted)).Names;
                    line += $" n={n} post {a.Count} rev {b.Count}{(b.Count > a.Count ? " !!!" : "")};";
                    if (n == 30 && b.Count > a.Count) line += " extra: " + PerCategory(b.Except(a));
                }
                Say(line);
            }
        }
        finally { GroupOf = _ => Goods; Offset = null; }
        ShowInTheLog();
    }

    // time with a fixed overhead rule: history of months and rules
    [Fact]
    public void B_fixed_overhead_history()
    {
        foreach (var rules in new[] { 1, 5, 20 })
        {
            var k = NewCompany(1_000_000, []);
            for (var r = 1; r <= rules; r++)
            {
                Run(k, Account($"79{r:00}", $"Overhead {r}"));
                Run(k, new SetOverheadRule(Id(), $"OH-{r:00}", Oct(1), OverheadBasis.WorkCenterHour, 1.00m, OverheadAbsorption, WorkCenterCode: Cnc).AsFixed(100m, [$"79{r:00}"]));
            }

            Run(k, Routing(K, V1Code, Oct(1), 1m, new RoutingOperation(10, Cnc, "Machining", RunHours: 6m))); Run(k, CertifyRouting(K, V1Code));
            foreach (var (m, date) in new[] { Nov(3), Dec(3), Jan(3), Feb(3) }.Index())
            {
                var order = No(Run(k, CreateOrder(K, 1m, date)), "MO"); Run(k, Release(order, date));
                var (posted, a) = RunCounted(k, Time(order, date, Op(10, 1m)));
                var (_, b) = RunCounted(k, ReversePosting(No(posted, "MP"), date));
                Say($"rules {rules}, month {m + 1}: time posting {a.Count}, reversal {b.Count}{(b.Count > a.Count ? " !!!" : "")} extra {PerCategory(b.Except(a))}");
                Run(k, Time(order, date, Op(10, 1m)));
            }
        }
        ShowInTheLog();
    }

    static readonly Kind[] Kinds = [Kind.Receipt, Kind.OpeningReceipt, Kind.Issue, Kind.Transfer, Kind.BinMove, Kind.CountSurplus, Kind.CountShortage, Kind.PurchaseReceipt, Kind.Shipment, Kind.PurchaseReturn, Kind.SalesReturn, Kind.Consumption, Kind.Output];

    static readonly int Iter = int.Parse(Environment.GetEnvironmentVariable("R957_ITER") ?? "2000");

    [Fact]
    public void C_random_standard_documents()
    {
        int runs = 0, over = 0, diffs = 0, changed = 0; var perKind = new SortedDictionary<string, int>(); var worst = new SortedDictionary<string, string>();
        var gen = from kind in Gen.OneOf(Kinds)
                  from t in Gen.OneOf(ItemTracking.None, ItemTracking.Lot, ItemTracking.Serial)
                  from i in Gen.Int[1, 3] from l in Gen.Int[1, 3] from u in Gen.Int[1, 4]
                  from bins in Gen.Bool from known in Gen.Bool
                  from std in Gen.Int[1, 9_999_999] from std2 in Gen.Int[1, 9_999_999]
                  from ops in Gen.Int[0, 3].Array[0, 4]
                  from q in Gen.Int[1, 9] from cost in Gen.Int[0, 9_999_999]
                  from mix in Gen.Bool
                  select (kind, t, i, l, u, bins, known, std, std2, ops, q, cost, mix);
        gen.Sample(x =>
        {
            var size = new Size(x.kind == Kind.Output ? 1 : x.i, x.t == ItemTracking.None && x.kind is Kind.CountSurplus or Kind.CountShortage ? 1 : x.l, x.u);
            if (x.t == ItemTracking.None && x.kind is Kind.CountSurplus or Kind.CountShortage) size = size with { Lines = 1 };
            var known = x.known || !(x.kind is Kind.Receipt or Kind.OpeningReceipt or Kind.Transfer or Kind.PurchaseReceipt or Kind.CountSurplus);
            var doc = new Doc(x.kind, new Ware(x.t, CostingMethod.Standard), size, x.bins || x.kind == Kind.BinMove, known);
            if (x.mix && x.kind != Kind.Output) doc = doc with { More = [(new Ware(ItemTracking.Lot, CostingMethod.Fifo), new Size(1, 1, 2))] };
            var s1 = x.std / 1_000_000m; var s2 = x.std2 / 1_000_000m;
            var before = Before(doc).Select(c => c is SetStandardCost sc ? sc with { Elements = new CostElements(Material: s1) } : c).ToArray();
            var posting = Posting(doc);
            var nos = Enumerable.Range(1, size.Items).Select(i => $"{x.t.ToString()[0]}ST-{i:000}").ToArray();
            var where = x.kind == Kind.Transfer ? (doc.Bins ? Binned2 : Shop) : doc.Bins ? Binned : Plant;
            var bin = doc.Bins ? A1 : null;
            var between = new List<Command>(); var step = 0; var std27 = false;
            foreach (var op in x.ops)
            {
                step++;
                var no = nos[step % nos.Length];
                string? lot = x.t == ItemTracking.Lot ? $"Z{step}" : null; string[]? ser = x.t == ItemTracking.Serial ? [.. Enumerable.Range(1, x.q).Select(n => $"Z{step}-{n}")] : null;
                switch (op)
                {
                    case 0 or 1 when !std27:
                        std27 = true; between.Add(CostVersion(Std2027, Nov(6)));
                        foreach (var n in nos) { between.Add(Set(Std2027, n, s2)); between.Add(Activate(n, Std2027, Nov(6))); }
                        break;
                    case 2:
                        between.Add(StockIn(Nov(6), where, new StockReceiptLine(no, x.q, x.cost / 1_000_000m, bin, lot, Serials: ser)));
                        break;
                    case 3 when x.t != ItemTracking.None:
                        between.Add(new PostStockCount(Id(), Nov(6), where, Nov(6), [Members.Jaan], "c", x.t == ItemTracking.Lot ? [new StockCountLine(no, x.q, bin, $"C{step}")] : [new StockCountLine(no, 1m, bin, Serial: $"C{step}")]));
                        break;
                }
            }
            if (std27) changed++;
            Command? reversal = null;
            (string, string, HashSet<string>, int) One(bool old, decimal garbage)
            {
                R957.OldRead = old; R957.Garbage = garbage;
                try
                {
                    var k = NewCompany(1_000_000, before);
                    var hold = Holdings(k);
                    var (posted, a) = RunCounted(k, posting);
                    // the stored values against the movement row and against the ledger
                    foreach (var (item, loc, v, ln, moved) in Emitted<StockReceiptPosted>(posted).SelectMany(r => r.Lines.Select(l => (l.ItemNo, r.LocationCode, l.Version, l.Line, l.MovedValue)))
                        .Concat(Emitted<PurchaseReceiptPosted>(posted).SelectMany(r => r.Lines.Select(l => (l.ItemNo!, l.LocationCode, l.StockVersion, l.StockLine, l.StandardCost is null ? (decimal?)null : l.Value - l.PurchasePriceVariance)))))
                    {
                        var isStd = !item.StartsWith("LFI");
                        Assert.Equal(isStd, moved is not null);
                        if (isStd) Assert.Equal(Movement(k, item, loc, v)!.Lines[ln - 1].Value, moved);
                    }
                    Books(k, s1, s2);
                    foreach (var c in between) Run(k, c);
                    reversal ??= Reversal(doc, posted);
                    var states = k.Streams();
                    var rev = RunSimulated(k, reversal);
                    var b = Names(k.Catalog, states, rev);
                    Books(k, s1, s2);
                    if (between.Count == 0) Assert.Equal(hold, Holdings(k));
                    if (!old && garbage == 0m) ReplayAssert.RebuildsIdenticalState(k);
                    return (Json(rev.JournalEntries), Json(rev.Events.Select(e => e.Event)), b, a.Count);
                }
                finally { R957.OldRead = false; R957.Garbage = 0m; }
            }

            var now = One(false, 0m); var was = One(true, 0m);
            Assert.Equal(was.Item1, now.Item1); Assert.Equal(was.Item2, now.Item2);
            if (x.kind == Kind.SalesReturn) Assert.Equal(now.Item1, One(false, 1000m).Item1);
            runs++; perKind[x.kind.ToString()] = perKind.GetValueOrDefault(x.kind.ToString()) + 1;
            if (now.Item3.Count > now.Item4) { over++; worst[x.kind.ToString()] = $"{doc} ops {string.Join(",", x.ops)}: post {now.Item4}, reverse {now.Item3.Count}"; }
            if (was.Item3.Count > now.Item3.Count) diffs++;
        }, iter: Iter, threads: 1);
        Say($"{runs} documents, {changed} with a changed standard, {diffs} where the old reversal read more, {over} where the reversal needs more names than its posting");
        foreach (var p in perKind) Say($"  {p.Key} {p.Value}");
        foreach (var p in worst) Say($"  OVER {p.Value}");
        ShowInTheLog();
    }

    static void Books(InMemoryKernel k, decimal s1, decimal s2)
    {
        foreach (var e in k.Journal) Assert.Equal(0m, e.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount));
        var ledger = k.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Stock is not null && l.Account is InventoryAccount or FinishedGoods).Where(l => l.Stock is not null)
            .GroupBy(l => (l.Stock!.Item, l.Stock!.Location)).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount.Amount));
        foreach (var s in k.Streams().Values.Select(s => s.State).OfType<StockState>())
        {
            Assert.Equal(s.Value, ledger.GetValueOrDefault((s.ItemNo, s.LocationCode)));
            if (s.ItemNo.Contains("ST-")) Assert.Contains(s.Value, new[] { Round2(s.Quantity * s1), Round2(s.Quantity * s2) });
        }
    }
}
