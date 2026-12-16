using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.PageKit;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The #788 amendment's properties over generated histories on G-CYC (steps 1–4) with the stream kinds MF338 lists:
/// member receipts, consumptions, returned outputs, cycle outputs, non-cycle outputs and co-products of cycle orders
/// (COATING), issues, shipments and their returns, transfers between member streams (SOLVENT/PLANT ⇄ SOLVENT/L1, dated in
/// the period; none dated after it, left out until #793 as the amended MF338 says), bin moves (SOLVENT/LB, valued none), output reversals that cancel a cycle output of the period,
/// charges, a member with no stock and no inbound in the period (SPENT/L2, dropped), rows dated after the period, and the
/// fallback with a floored stream (scripted, MF263's history).
/// <para>
/// MF338: settled in pages with a random budget (3–2,000, the test option), with random worker batches and postings dated
/// after the period between pages, every line's value, entry total, stream row, rest and balance equals the one-page
/// settlement of the same final history; after every page each member stream's ledger equals its pool; a further run is
/// up to date. MF339: the build that reads only C1's values and the build that reads every line's value (the test option
/// <see cref="CycleSettlementOptions.ReadAllLineValues"/>) give the same fingerprint, status, close blockers, refusals and
/// one-page settlement.
/// </para>
/// <para>
/// Not generated (open spec question): MF338's "dropped stream with an outbound line" (an issue dated in the period posted
/// after a receipt dated in the next period). Inventory decision 1 refuses it (<c>stock.backdated</c>: outbound movements
/// are never backdated), so no command sequence produces it.
/// </para>
/// </summary>
public sealed class CyclePagePropertyTests
{
    private const string Lb = "LB";
    private const string BinA = "B1";
    private const string BinB = "B2";

    private static readonly CycGivens Givens = new(CoatTolerance: 50m);

    private static readonly (string Item, string Location)[] MemberStreams =
        [(Solvent, Plant), (Spent, Plant), (Solvent, L1), (Solvent, Lb), (Spent, L2)];

    // --- histories -----------------------------------------------------------------------------------------------------------

    /// <summary>A generated operation: its kind and two selectors, interpreted against the stock model.</summary>
    private sealed record Op(int Kind, int A, int B);

    /// <summary>A generated history.</summary>
    /// <param name="December">The operations dated 8 Dec onwards, one per day.</param>
    /// <param name="January">The postings dated after the period, posted between pages (before the one-page settlement).</param>
    /// <param name="Dropped">SPENT/L2 receives and issues 5 l in November, so it is a member with no stock and no inbound in December (November is settled first).</param>
    /// <param name="Budget">The page budget (3–2,000).</param>
    /// <param name="HoldForJanuary">The costing worker is held while the January rows are posted and started after the next page (worker batches between pages).</param>
    private sealed record HistoryCase(Op[] December, Op[] January, bool Dropped, int Budget, bool HoldForJanuary)
    {
        public override string ToString() =>
            $"dec [{string.Join(" ", December.Select(o => $"{o.Kind}:{o.A}:{o.B}"))}] jan [{string.Join(" ", January.Select(o => $"{o.Kind}:{o.A}:{o.B}"))}] dropped {Dropped} budget {Budget} hold {HoldForJanuary}";
    }

    private static readonly Gen<Op> Ops = Gen.Select(Gen.Int[0, 10], Gen.Int[0, 1000], Gen.Int[0, 1000]).Select(x => new Op(x.Item1, x.Item2, x.Item3));

    private static readonly Gen<HistoryCase> Cases =
        Gen.Select(Ops.Array[1, 10], Ops.Array[0, 3], Gen.Bool, Gen.Int[3, 2_000], Gen.Bool)
            .Select(x => new HistoryCase(x.Item1, [.. x.Item2.Select(o => o with { Kind = o.Kind % 3 })], x.Item3, x.Item4, x.Item5));

    /// <summary>The on-hand stock the generator keeps, per item, location, lot and bin.</summary>
    private sealed class Model
    {
        private readonly Dictionary<(string Item, string Location, string Lot, string? Bin), decimal> _onHand = [];

        public List<(string Name, string Lot, decimal Quantity)> Sales { get; } = [];

        public HashSet<string> Returned { get; } = new(StringComparer.Ordinal);

        public void Add(string item, string location, string lot, decimal quantity, string? bin = null) =>
            _onHand[(item, location, lot, bin)] = _onHand.GetValueOrDefault((item, location, lot, bin)) + quantity;

        public (string Lot, decimal Quantity)? Pick(string item, string location, int selector, decimal atLeast = 1m)
        {
            var lots = _onHand.Where(x => x.Key.Item == item && x.Key.Location == location && x.Key.Bin is null && x.Value >= atLeast)
                .OrderBy(x => x.Key.Lot, StringComparer.Ordinal).ToArray();
            return lots.Length == 0 ? null : (lots[selector % lots.Length].Key.Lot, lots[selector % lots.Length].Value);
        }
    }

    /// <summary>A history as steps applied to a harness; numbers drawn are kept by name, so it replays on any harness.</summary>
    private sealed class Script
    {
        public List<Action<ManufacturingHarness, Dictionary<string, string>>> Base { get; } = [];

        public List<Action<ManufacturingHarness, Dictionary<string, string>>> December { get; } = [];

        public List<Action<ManufacturingHarness, Dictionary<string, string>>> January { get; } = [];

        public bool Dropped { get; set; }
    }

    private static string T(int i) => i.ToString(CultureInfo.InvariantCulture);

    /// <summary>Builds the script of a case: G-CYC steps 1–4, the December operations, the January postings.</summary>
    private static Script Build(HistoryCase c)
    {
        var script = new Script { Dropped = c.Dropped };
        var m = new Model();
        if (c.Dropped)
        {
            script.Base.Add((h, _) =>
            {
                h.Run(StockIn(Nov(20), L2, RLine(Spent, 5m, 2.00m, "SPN")));
                h.Run(StockOut(Nov(21), L2, ILine(Spent, 5m, "SPN")));
            });
        }

        script.Base.Add((h, n) =>
        {
            var docs = Cyc(h, new CycRun(ThroughStep: 4));
            n["GR50"] = docs.Gr50;
        });
        m.Add(Spent, Plant, "SP-2", 64m);

        for (var i = 0; i < c.December.Length; i++)
        {
            script.December.Add(DecemberStep(c.December[i], i, Dec(8 + i), m));
        }

        for (var j = 0; j < c.January.Length; j++)
        {
            script.January.Add(JanuaryStep(c.January[j], j, Jan(2 + j), m));
        }

        return script;
    }

    private static Action<ManufacturingHarness, Dictionary<string, string>> Receipt(string location, DateOnly day, string lot, decimal quantity, decimal price, Model m)
    {
        m.Add(Solvent, location, lot, quantity);
        return (h, _) => h.Run(StockIn(day, location, RLine(Solvent, quantity, price, lot)));
    }

    private static Action<ManufacturingHarness, Dictionary<string, string>> DecemberStep(Op op, int i, DateOnly day, Model m)
    {
        var quantity = 10m + (op.A % 60);
        var price = new[] { 1.50m, 2.00m, 2.30m }[op.B % 3];
        switch (op.Kind)
        {
            case 1 when m.Pick(Solvent, Plant, op.A) is { } lot:
            {
                var q = 1m + (op.B % Math.Min(lot.Quantity, 5m));
                m.Add(Solvent, Plant, lot.Lot, -q);
                return (h, _) => h.Run(StockOut(day, Plant, ILine(Solvent, q, lot.Lot)));
            }

            case 2 when m.Pick(Solvent, Plant, op.A) is { } lot:
            {
                var q = 1m + (op.B % Math.Min(lot.Quantity, 3m));
                m.Add(Solvent, Plant, lot.Lot, -q);
                var name = "SH" + T(i);
                m.Sales.Add((name, lot.Lot, q));
                return (h, n) => n[name] = Sell(h, Solvent, q, day, lot.Lot);
            }

            case 3 when m.Sales.FirstOrDefault(s => !m.Returned.Contains(s.Name)) is { Name: not null } sale:
            {
                m.Returned.Add(sale.Name);
                m.Add(Solvent, Plant, sale.Lot, 1m);
                return (h, n) => h.Run(new PostSalesReturnReceipt(Id(), C1, day, [new SalesReturnReceiptLineInput(n[sale.Name], 1, 1m, Lot: sale.Lot)]));
            }

            case 4 when m.Pick(Solvent, Plant, op.A) is { } lot:
            {
                var q = 1m + (op.B % lot.Quantity);
                m.Add(Solvent, Plant, lot.Lot, -q);
                m.Add(Solvent, L1, lot.Lot, q);
                return (h, _) => h.Run(new PostStockTransfer(Id(), day, Plant, L1, [new StockTransferLine(Solvent, q, Lot: lot.Lot)]));
            }

            case 5 when m.Pick(Solvent, L1, op.A) is { } lot:
            {
                var q = 1m + (op.B % lot.Quantity);
                m.Add(Solvent, L1, lot.Lot, -q);
                m.Add(Solvent, Plant, lot.Lot, q);
                return (h, _) => h.Run(new PostStockTransfer(Id(), day, L1, Plant, [new StockTransferLine(Solvent, q, Lot: lot.Lot)]));
            }

            case 6 when m.Pick(Solvent, Plant, op.A) is { } lot:
            {
                var q = 1m + (op.B % lot.Quantity);
                m.Add(Solvent, Plant, lot.Lot, -q);
                m.Add(Solvent, Lb, lot.Lot, q, BinB);
                return (h, _) =>
                {
                    h.Run(new PostStockTransfer(Id(), day, Plant, Lb, [new StockTransferLine(Solvent, q, ToBin: BinA, Lot: lot.Lot)]));
                    h.Run(new MoveStockBins(Id(), day, Lb, [new StockBinMoveLine(Solvent, q, BinA, BinB, lot.Lot)]));
                };
            }

            case 7 when m.Pick(Solvent, Plant, op.A, 10m) is { } lot:
            {
                var batches = 1m + (op.B % Math.Min(Math.Floor(lot.Quantity / 10m), 2m));
                m.Add(Solvent, Plant, lot.Lot, -10m * batches);
                var spent = "SP" + T(i);
                m.Add(Spent, Plant, spent, 8m * batches);
                return (h, _) =>
                {
                    var order = OrderNo(h.Run(CoOrder(Coating, batches, day)));
                    h.Run(Release(order, day));
                    h.Run(Consume(order, day, Comp(1, 10m * batches, lot: lot.Lot)));
                    h.Run(Time(order, day, Op(10, 0.5m * batches)));
                    h.Run(OutputLines(order, day, OutLine(1, batches), OutLine(2, 8m * batches, spent)));
                };
            }

            case 8 or 9 when m.Pick(Spent, Plant, op.A) is { } lot:
            {
                var q = Math.Min(lot.Quantity, 8m + (op.B % 40));
                m.Add(Spent, Plant, lot.Lot, -q);
                var output = "S" + T(i);
                m.Add(Solvent, Plant, output, q);
                var cancel = op.Kind == 9;
                return (h, _) =>
                {
                    var order = OrderNo(h.Run(CreateOrder(Solvent, q, day)));
                    h.Run(Release(order, day));
                    h.Run(Consume(order, day, Comp(1, q, lot: lot.Lot)));
                    h.Run(Time(order, day, Op(10, 1m)));
                    if (cancel)
                    {
                        // An output reversal that cancels a cycle output of the period: a cancelled pair, then the real output.
                        var first = PostingNo(h.Run(Output(order, day, q, lot: "SX" + T(i))));
                        h.Run(ReversePosting(first, day));
                    }

                    h.Run(Output(order, day, q, lot: output));
                };
            }

            case 10:
            {
                var amount = 1m + (op.A % 30);
                return (h, n) => h.Run(ChargeInvoice(V4, "V4-P" + T(i), day, n["GR50"], 1, amount));
            }

            default:
                return Receipt(Plant, day, "R" + T(i), quantity, price, m);
        }
    }

    private static Action<ManufacturingHarness, Dictionary<string, string>> JanuaryStep(Op op, int j, DateOnly day, Model m)
    {
        switch (op.Kind)
        {
            case 1 when m.Pick(Solvent, Plant, op.A) is { } lot:
            {
                var q = 1m + (op.B % Math.Min(lot.Quantity, 5m));
                m.Add(Solvent, Plant, lot.Lot, -q);
                return (h, _) => h.Run(StockOut(day, Plant, ILine(Solvent, q, lot.Lot)));
            }

            case 2 when m.Pick(Solvent, Plant, op.A) is { } lot:
            {
                // A sale dated after the period (3 names in the re-take). No transfer between member streams is dated after
                // the period: the amended MF338 leaves it out until #793 (one the worker costs before the settlement keeps
                // its value from the pool before settlement; found with seed 6-oiioFhChw1). Transfers across the month's
                // end stay covered by December's transfers into L1 and LB, whose stock is still there in January.
                var q = 1m + (op.B % Math.Min(lot.Quantity, 3m));
                m.Add(Solvent, Plant, lot.Lot, -q);
                var name = "JS" + T(j);
                return (h, n) => n[name] = Sell(h, Solvent, q, day, lot.Lot);
            }

            default:
                return Receipt(Plant, day, "J" + T(j), 5m + (op.A % 15), 2.00m, m);
        }
    }

    // --- the comparison ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What paging must not change: the harness's values (outputs, layers, balances per account, party and stock), the
    /// ledger also per cost object, every member line's value (as costed plus the settlement's change), every stream row and
    /// rest, and each settlement's basis, fingerprint and solution.
    /// </summary>
    private static string Snapshot(ManufacturingHarness h, bool marks = true)
    {
        var k = h.Kernel;
        var streams = k.Streams();
        var lines = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var (stream, snapshot) in streams)
        {
            if (snapshot.State is CostMovementRow row && row.ItemNo is Solvent or Spent)
            {
                var key = stream.Key;
                lines[key] = lines.GetValueOrDefault(key) + row.Actual;
            }
            else if (snapshot.State is CostCycleLineState line)
            {
                var key = stream.Key;
                lines[key] = lines.GetValueOrDefault(key) + line.Delta;
            }
        }

        return Json(new
        {
            values = h.Values(),
            ledger = k.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null)
                .GroupBy(l => string.Create(CultureInfo.InvariantCulture, $"{l.Account}|{l.Party}|{l.Stock}|{l.CostObject?.Id}"))
                .Select(g => new { key = g.Key, amount = g.Sum(l => l.Amount.Amount) })
                .Where(x => x.amount != 0m)
                .OrderBy(x => x.key, StringComparer.Ordinal)
                .ToArray(),
            lines = lines.Where(x => x.Value != 0m).Select(x => x.Key + "=" + x.Value.ToString(CultureInfo.InvariantCulture)).ToArray(),
            rows = streams.Where(s => s.Key.Category == InventoryM3bStreams.CostCycleStreamCategory)
                .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
                .Select(s => marks ? s.Value.State : Unmarked(s.Value.State as CostCycleStreamState))
                .ToArray(),
            cycles = streams.Where(s => s.Key.Category == InventoryM3bStreams.CostCycleCategory)
                .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
                .Select(s => s.Value.State is CostCycleState c ? new { c.Period, c.Basis, c.FixedReason, c.Fingerprint, c.Solution, c.Cursor } : null)
                .ToArray(),
        });
    }

    /// <summary>After a page, with the costing worker caught up: each member stream's inventory in the ledger equals its pool.</summary>
    private static void LedgerEqualsPool(ManufacturingHarness h, string context)
    {
        foreach (var (item, location) in MemberStreams)
        {
            Assert.True(
                (CostStateOf(h.Kernel, item, location)?.PoolValue ?? 0m) == StockBalance(h.Kernel, InventoryAccount, item, location),
                $"{item}/{location}: pool {CostStateOf(h.Kernel, item, location)?.PoolValue} against the ledger's {StockBalance(h.Kernel, InventoryAccount, item, location)} {context}");
        }
    }

    /// <summary>One page of the paged harness: simulated first; when a held worker leaves a member pending, it is started and the page sent again.</summary>
    /// <summary>Whether the next run would be the final block (a simulated run whose cursor is null).</summary>
    private static bool FinalBlockNext(ManufacturingHarness h, string period, bool? useFixedValues)
    {
        var probe = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(Settle(Solvent, period, useFixedValues)));
        if (!probe.Succeeded && probe.Errors.Any(e => e.Code == "cost.cycle-pending") && h.CostingStopped)
        {
            h.StartCosting();
            probe = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(Settle(Solvent, period, useFixedValues)));
        }

        return probe.Succeeded && Emitted<CostCycleSettled>(probe).Single().Cursor is null;
    }

    private static PageRun Page(ManufacturingHarness h, string period, bool? useFixedValues = null)
    {
        var probe = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(Settle(Solvent, period, useFixedValues)));
        if (!probe.Succeeded && probe.Errors.Any(e => e.Code == "cost.cycle-pending") && h.CostingStopped)
        {
            h.StartCosting();
        }

        return SettlePage(h, Solvent, period, useFixedValues);
    }

    /// <summary>
    /// Settles a period in pages, applying the January steps one by one between pages; returns the pages. Steps still
    /// queued when the next run would be the final block are all applied before it, so every step is part of the history
    /// the settlement covers (rows posted after the final block are a later period's business, not MF338's).
    /// </summary>
    private static int SettleInPages(ManufacturingHarness h, string period, Queue<Action<ManufacturingHarness, Dictionary<string, string>>> between, Dictionary<string, string> numbers, bool hold, string context, bool? useFixedValues = null)
    {
        var pages = 0;
        while (true)
        {
            if (between.Count > 0 && FinalBlockNext(h, period, useFixedValues))
            {
                if (hold && !h.CostingStopped)
                {
                    h.StopCosting();
                }

                while (between.Count > 0)
                {
                    between.Dequeue()(h, numbers);
                }
            }

            var run = Page(h, period, useFixedValues);
            pages++;
            if (!h.CostingStopped)
            {
                LedgerEqualsPool(h, $"after page {pages} of {period}: {context}");
            }

            if (run.Cursor is null)
            {
                break;
            }

            Assert.True(pages < 3_000, $"{period} did not finish: {context}");
            if (h.CostingStopped)
            {
                h.StartCosting();
            }
            else if (between.Count > 0)
            {
                if (hold)
                {
                    h.StopCosting();
                }

                between.Dequeue()(h, numbers);
            }
        }

        if (h.CostingStopped)
        {
            h.StartCosting();
        }

        return pages;
    }

    private static ManufacturingHarness Harness(int? budget, bool readAll = false) =>
        PagedHarness(budget, Givens, readAll, maxPlanFootprint: NoFootprintLimit, new CreateLocation(Id(), Lb, "Binned", BinsRequired: true, Bins: [BinA, BinB]));

    private static void Apply(ManufacturingHarness h, IEnumerable<Action<ManufacturingHarness, Dictionary<string, string>>> steps, Dictionary<string, string> numbers)
    {
        foreach (var step in steps)
        {
            step(h, numbers);
        }
    }

    // --- MF338 ---------------------------------------------------------------------------------------------------------------

    private static void RunPagedCase(HistoryCase c, int[] covered)
    {
        var script = Build(c);
        var context = c.ToString();

        // The one-page settlement of the final history.
        var reference = Harness(Unbounded);
        var refNumbers = new Dictionary<string, string>(StringComparer.Ordinal);
        Apply(reference, [.. script.Base, .. script.December], refNumbers);
        if (script.Dropped)
        {
            Assert.Null(SettlePage(reference, Solvent, Nov26).Cursor);
        }

        Apply(reference, script.January, refNumbers);

        Assert.Null(SettlePage(reference, Solvent, Dec26).Cursor);
        Refused(reference, Solvent, Dec26, "cost.cycle-up-to-date");

        // Pages of the random budget, with the January rows and worker batches between them.
        var h = Harness(c.Budget);
        var numbers = new Dictionary<string, string>(StringComparer.Ordinal);
        Apply(h, [.. script.Base, .. script.December], numbers);
        var january = new Queue<Action<ManufacturingHarness, Dictionary<string, string>>>(script.January);
        if (script.Dropped)
        {
            SettleInPages(h, Nov26, new Queue<Action<ManufacturingHarness, Dictionary<string, string>>>(), numbers, false, context);
            covered[0]++;
        }

        var pages = SettleInPages(h, Dec26, january, numbers, c.HoldForJanuary, context);
        Assert.Empty(january);

        Refused(h, Solvent, Dec26, "cost.cycle-up-to-date");
        Assert.True(Snapshot(reference) == Snapshot(h), $"Paged ({pages} pages) and one-page settlements differ: {context}\n{Snapshot(reference)}\n{Snapshot(h)}");
        LedgerEqualsPool(h, context);
        EveryEntryBalances(h.Kernel);
        if (pages > 1)
        {
            covered[1]++;
        }

        if (script.January.Count > 0 && pages > 1)
        {
            covered[2]++;
        }

        if (c.December.Any(o => o.Kind is 9) || c.December.Any(o => o.Kind is 6))
        {
            covered[3]++;
        }
    }

    [Fact]
    public void MF338_property_a_settlement_in_pages_of_any_budget_equals_the_one_page_settlement_of_the_same_final_history()
    {
        // [SCENARIO] MF338 (in memory). covered: 0 dropped member, 1 several pages, 2 January rows between pages,
        // 3 cancelled pair or bin move. The scripted cases reach every one.
        var covered = new int[4];
        HistoryCase[] scripted =
        [
            // Receipts, a recovery with a cancelled output, coating, a sale and its return, transfers both ways, a bin
            // move, a charge; January rows between pages of 3 names, the worker held for them.
            new([new(0, 50, 1), new(9, 0, 10), new(7, 0, 1), new(2, 0, 1), new(3, 0, 0), new(4, 0, 3), new(6, 0, 2), new(10, 7, 0), new(1, 0, 2)], [new(0, 3, 0), new(2, 0, 1), new(1, 0, 0)], true, 3, true),
            // The same with a mid budget and the worker running.
            new([new(0, 50, 1), new(9, 0, 10), new(7, 0, 1), new(2, 0, 1), new(3, 0, 0), new(4, 0, 3), new(6, 0, 2), new(10, 7, 0), new(1, 0, 2)], [new(0, 3, 0), new(2, 0, 1)], false, 25, false),
            // A large budget: one page.
            new([new(0, 20, 2), new(8, 3, 5), new(1, 0, 4)], [new(0, 1, 0)], false, 2_000, false),
        ];
        foreach (var c in scripted)
        {
            RunPagedCase(c, covered);
        }

        Assert.All(covered, n => Assert.True(n > 0, $"The scripted cases must reach every case: {string.Join(",", covered)}"));
        Cases.Sample(c => RunPagedCase(c, covered), iter: 6, threads: 1, print: c => c.ToString());
    }

    /// <summary>MF263's history up to January's settlement (refused cost.cycle-negative-cost without fixed values).</summary>
    private static ManufacturingHarness Mf263(int budget)
    {
        var h = Harness(budget);
        var docs = Cyc(h);
        SettleInPages(h, Dec26, new(), [], false, "MF263 December");
        h.Run(ChargeInvoice(V4, "V4-50", Dec(20), docs.Gr50, 1, 18.00m));
        SettleInPages(h, Dec26, new(), [], false, "MF263 December again");
        CloseThrough(h, Dec(1));
        var po = No(h.Run(Po(V1, Jan(3), Plant, PoLine(Solvent, 1m, 0.50m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Jan(3), RcLine(1, 1m, "S-6")));
        h.Run(ChargeCredit(V4, "V4-CM1", Jan(8), docs.Gr50, 1, 18.00m));
        Refused(h, Solvent, Jan27, "cost.cycle-negative-cost");
        return h;
    }

    [Fact]
    public void MF338_the_fallback_with_a_floored_stream_settles_in_pages_as_in_one_page()
    {
        // [SCENARIO] MF338, the fallback with floored streams: MF263's history (December settled at 62/25 and closed; GR-54
        // SOLVENT 1 l × 0.50 on 3 Jan; V4 credits the 18.00 on 8 Jan), January settled with useFixedValues: true. SOLVENT
        // is floored at 0. With a budget of 3 names it equals the one-page settlement. January has one valued line (GR-54)
        // and an empty final block, so it settles in one page even at 3 names (a page covers at least one line).
        var reference = Mf263(Unbounded);
        Assert.Null(SettlePage(reference, Solvent, Jan27, useFixedValues: true).Cursor);
        var h = Mf263(3);

        var pages = SettleInPages(h, Jan27, new(), [], false, "MF263 January", useFixedValues: true);

        Assert.Equal(1, pages);
        var solvent = CycleStreamOf(h.Kernel, Solvent, Plant, Jan27)!;
        Assert.Equal(("0/1", true), (solvent.UnitCostFraction, solvent.Floored));
        Assert.Equal(Snapshot(reference), Snapshot(h));
        Refused(h, Solvent, Jan27, "cost.cycle-up-to-date", useFixedValues: true);
    }

    /// <summary>
    /// The January settlement's entries (every page's), totalled per account, stock, party and cost object: the members'
    /// changes and the differences the final block posts.
    /// </summary>
    private static string[] SettlementTotals(ManufacturingHarness h)
    {
        var entries = CycleOf(h.Kernel, Solvent, Jan27)!.Entries.ToHashSet(StringComparer.Ordinal);
        return [.. h.Kernel.Journal.Where(e => e.Entry.DocumentNo is { } no && entries.Contains(no))
            .SelectMany(e => e.Entry.Lines)
            .GroupBy(l => $"{l.Account}|{l.Stock?.Item}|{l.Stock?.Location}|{l.Party}|{l.CostObject?.Kind}|{l.CostObject?.Id}")
            .Select(g => g.Key + "=" + g.Sum(l => l.Amount.Amount).ToString(CultureInfo.InvariantCulture))
            .Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void MF338_the_fallback_with_a_floored_stream_split_into_two_pages_equals_the_one_page_settlement()
    {
        // [SCENARIO] MF338, the fallback with floored streams, really split: MF263's January with the page budget at 1 name.
        // Page 1 covers the single valued line (GR-54; a page covers at least one line), page 2 is the final block alone.
        // Every stream row equals the one-page settlement's, Floored included (true for SOLVENT/PLANT), and so do the
        // settlement's entries in total (the final block's differences; MF263's January has no cycle order, so they go to
        // the accounts, not to orders), the orders' costs and every value of MF338's comparison.
        var reference = Mf263(Unbounded);
        Assert.Null(SettlePage(reference, Solvent, Jan27, useFixedValues: true).Cursor);
        Assert.NotEmpty(SettlementTotals(reference));
        var h = Mf263(1);

        var page1 = SettlePage(h, Solvent, Jan27, useFixedValues: true);
        Assert.Equal(1L, page1.Cursor);
        var page2 = SettlePage(h, Solvent, Jan27, useFixedValues: true);
        Assert.Null(page2.Cursor);

        foreach (var (item, location) in MemberStreams)
        {
            Assert.Equal(Json(CycleStreamOf(reference.Kernel, item, location, Jan27)), Json(CycleStreamOf(h.Kernel, item, location, Jan27)));
        }

        var solvent = CycleStreamOf(h.Kernel, Solvent, Plant, Jan27)!;
        Assert.Equal(("0/1", true), (solvent.UnitCostFraction, solvent.Floored));
        Assert.Equal(SettlementTotals(reference), SettlementTotals(h));
        Assert.Equal(Snapshot(reference), Snapshot(h));
        Refused(h, Solvent, Jan27, "cost.cycle-up-to-date", useFixedValues: true);
        EveryEntryBalances(h.Kernel);
    }

    // --- MF339 ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What the two builds must agree on before a settlement: the statuses of <c>cost.cycles</c>, the close blockers, the
    /// simulated <c>cost.settle-cycle</c> (its refusal, or its events, entries and numbers) with and without fixed values,
    /// and the stored fingerprints.
    /// </summary>
    private static async Task<string> ObserveAsync(ManufacturingHarness h, params string[] periods)
    {
        var k = h.Kernel;
        var seen = new List<object>();
        foreach (var period in periods)
        {
            var cycles = await Cycles(k, period);
            var blockers = await CloseBlockersAsync(k, Month(period));
            var settle = k.Simulate(TestContexts.Default, CommandPlan.Of(Settle(Solvent, period)));
            var fixedValues = k.Simulate(TestContexts.Default, CommandPlan.Of(Settle(Solvent, period, useFixedValues: true)));
            seen.Add(new
            {
                period,
                cycles = cycles.Select(r => new { r.CycleKey, r.Members, r.Status, r.Basis }).OrderBy(r => r.CycleKey, StringComparer.Ordinal).ToArray(),
                blockers = blockers.Where(b => b.Error.Code == "cost.cycle-unsettled").Select(b => new { b.Subject, b.Error.Code, b.Error.Field, b.Error.Args }).ToArray(),
                settle = WithoutIds(Describe(settle)),
                fixedValues = WithoutIds(Describe(fixedValues)),
                fingerprint = CycleOf(k, Solvent, period)?.Fingerprint,
            });
        }

        return Json(seen);
    }

    /// <summary>Settles a period in one page under both builds; the two settlements give the same targets, changes, rests and stream rows (marks aside).</summary>
    private static void SettleBoth(ManufacturingHarness c1, ManufacturingHarness full, string period, bool? useFixedValues = null)
    {
        var a = c1.Run(Settle(Solvent, period, useFixedValues));
        var b = full.Run(Settle(Solvent, period, useFixedValues));
        Assert.Equal(WithoutIds(Describe(b)), WithoutIds(Describe(a)));
        Assert.Null(CycleOf(c1.Kernel, Solvent, period)!.Cursor);
        Assert.Equal(Snapshot(full, marks: false), Snapshot(c1, marks: false));
    }

    /// <summary>A result's text with every id masked: the two harnesses draw their own command ids.</summary>
    private static string WithoutIds(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", "<id>");

    private static async Task SameAsync(ManufacturingHarness c1, ManufacturingHarness full, string context, params string[] periods)
    {
        var expected = await ObserveAsync(full, periods);
        var actual = await ObserveAsync(c1, periods);
        Assert.True(expected == actual, $"The builds differ {context}:\n{expected}\n{actual}");
    }

    private static async Task RunBuildCase(HistoryCase c, HashSet<CycleStatus> statuses)
    {
        var script = Build(c);
        var context = c.ToString();
        var c1 = Harness(Unbounded);
        var full = Harness(Unbounded, readAll: true);
        var n1 = new Dictionary<string, string>(StringComparer.Ordinal);
        var n2 = new Dictionary<string, string>(StringComparer.Ordinal);
        Apply(c1, [.. script.Base, .. script.December, .. script.January], n1);
        Apply(full, [.. script.Base, .. script.December, .. script.January], n2);
        string[] periods = script.Dropped ? [Nov26, Dec26] : [Dec26];

        await SameAsync(c1, full, "before any settlement: " + context, periods);
        Collect(statuses, await Cycles(c1.Kernel, Dec26));
        if (script.Dropped)
        {
            SettleBoth(c1, full, Nov26);
        }

        if (c.Budget % 2 == 0)
        {
            SettleBoth(c1, full, Dec26);
            await SameAsync(c1, full, "after the settlement: " + context, periods);
            Collect(statuses, await Cycles(c1.Kernel, Dec26));
            c1.Run(ChargeInvoice(V4, "V4-L", Dec(28), n1["GR50"], 1, 3.00m));
            full.Run(ChargeInvoice(V4, "V4-L", Dec(28), n2["GR50"], 1, 3.00m));
            await SameAsync(c1, full, "after a late charge: " + context, periods);
            Collect(statuses, await Cycles(c1.Kernel, Dec26));
        }

        SettleBoth(c1, full, Dec26);
        await SameAsync(c1, full, "settled: " + context, periods);
    }

    private static void Collect(HashSet<CycleStatus> statuses, IEnumerable<CostCycleRow> rows) =>
        statuses.UnionWith(rows.Where(r => r.CycleKey == Solvent).Select(r => r.Status));

    [Fact]
    public async Task MF339_property_the_build_with_C1s_reads_gives_the_same_fingerprint_status_blockers_refusals_and_settlement_as_reading_every_value()
    {
        // [SCENARIO] MF339 (in memory) over MF338's histories, settled not at all, settled, then stale after a late charge,
        // then settled again: both builds give the same fingerprint and status, the close blocker the same errors and args,
        // cost.settle-cycle the same refusals and the same one-page settlement (marks aside). The statuses singular,
        // negative, previous and posting come from the scripted histories of MF339_the_builds_agree_on_*.
        var statuses = new HashSet<CycleStatus>();
        HistoryCase[] scripted =
        [
            new([new(0, 50, 1), new(9, 0, 10), new(7, 0, 1), new(2, 0, 1), new(3, 0, 0), new(4, 0, 3), new(6, 0, 2), new(10, 7, 0)], [new(0, 3, 0), new(2, 0, 1)], true, 4, false),
            new([new(0, 20, 2), new(8, 3, 5), new(1, 0, 4)], [], false, 6, false),
        ];
        foreach (var c in scripted)
        {
            await RunBuildCase(c, statuses);
        }

        Assert.Superset(new HashSet<CycleStatus> { CycleStatus.NotRun, CycleStatus.Settled, CycleStatus.Stale }, statuses);
        await Cases.SampleAsync(c => RunBuildCase(c, statuses), iter: 4, threads: 1, print: c => c.ToString());
    }

    [Fact]
    public async Task MF339_the_builds_agree_on_singular_negative_previous_and_posting_and_on_the_fallbacks_settlement()
    {
        // [SCENARIO] MF339 for the statuses a random history does not reach: singular (MF217's history), negative (MF218's),
        // previous (MF262's: November unsettled) and posting (G-CYC with a page budget of 3, one page run). The two builds give
        // the same status, blockers and refusals, and the same fallback (useFixedValues: true) settlement.
        var statuses = new HashSet<CycleStatus>();

        // Singular: 100 % returned (MF217).
        {
            var (c1, full) = Pair(Unbounded, new CycGivens(SpentPerBatch: 10m), h =>
            {
                var mo70 = OrderNo(h.Run(CreateOrder(Solvent, 100m, Dec(1))));
                h.Run(Release(mo70, Dec(1)));
                h.Run(Output(mo70, Dec(1), 100m, lot: "S-7"));
                var mo71 = OrderNo(h.Run(CoOrder(Coating, 10m, Dec(1))));
                h.Run(Release(mo71, Dec(1)));
                h.Run(Consume(mo71, Dec(2), Comp(1, 100m, lot: "S-7")));
                h.Run(OutputLines(mo71, Dec(3), OutLine(1, 10m), OutLine(2, 100m, "SP-7")));
                h.Run(Consume(mo70, Dec(4), Comp(1, 100m, lot: "SP-7")));
            });
            await SameAsync(c1, full, "singular", Dec26);
            Collect(statuses, await Cycles(c1.Kernel, Dec26));
            SettleBoth(c1, full, Dec26, useFixedValues: true);
        }

        // Negative: a by-product credit larger than the cycle's cost (MF218).
        {
            var (c1, full) = Pair(Unbounded, new CycGivens(WaterByProduct: true), h => Cyc(h, new CycRun(Mo51Batches: true)));
            await SameAsync(c1, full, "negative", Dec26);
            Collect(statuses, await Cycles(c1.Kernel, Dec26));
            SettleBoth(c1, full, Dec26, useFixedValues: true);
        }

        // Previous: steps 1–2 in November, November not settled (MF262).
        {
            var (c1, full) = Pair(Unbounded, null, h => Cyc(h, new CycRun(StepsOneTwoInNovember: true)));
            await SameAsync(c1, full, "previous", Nov26, Dec26);
            Collect(statuses, await Cycles(c1.Kernel, Dec26));
            SettleBoth(c1, full, Dec26, useFixedValues: true);
            SettleBoth(c1, full, Nov26);
            await SameAsync(c1, full, "previous, November settled", Nov26, Dec26);
        }

        // Posting: a page budget of 3, one page run.
        {
            var (c1, full) = Pair(3, null, h => Cyc(h));
            c1.Run(Settle(Solvent, Dec26));
            full.Run(Settle(Solvent, Dec26));
            Assert.NotNull(CycleOf(c1.Kernel, Solvent, Dec26)!.Cursor);
            await SameAsync(c1, full, "posting", Dec26);
            Collect(statuses, await Cycles(c1.Kernel, Dec26));
        }

        Assert.Superset(new HashSet<CycleStatus> { CycleStatus.Singular, CycleStatus.Negative, CycleStatus.Previous, CycleStatus.Posting }, statuses);
    }

    private static (ManufacturingHarness C1, ManufacturingHarness Full) Pair(int budget, CycGivens? givens, Action<ManufacturingHarness> history)
    {
        var c1 = PagedHarness(budget, givens, readAll: false, maxPlanFootprint: NoFootprintLimit);
        var full = PagedHarness(budget, givens, readAll: true, maxPlanFootprint: NoFootprintLimit);
        history(c1);
        history(full);
        return (c1, full);
    }
}
