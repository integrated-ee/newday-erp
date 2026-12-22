using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversedOutput.ReversedOutputKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversedOutput;

/// <summary>One step of a random history. <c>A</c> and <c>B</c> pick what it acts on; <c>Days</c> moves the date first.</summary>
public sealed record KitStep(KitOp Op, int A, int B, int Days);

/// <summary>What a step does; one that cannot apply is refused or does nothing.</summary>
public enum KitOp
{
    Output,
    Issue,
    Reverse,

    /// <summary>An output whose kits are all issued, another output, and the first reversed from it: the way into #910.</summary>
    ReverseFromAnother,

    /// <summary>The same twice between the two orders, so that each takes the other's good kits.</summary>
    ReverseFromEachOther,
    TransferThere,
    TransferBack,
    Ship,
    ReverseShipment,
    Buy,
    LateCost,
    Consume,

    /// <summary>The third order takes kits.</summary>
    ConsumeKits,
    OutputGadget,

    /// <summary>An order gives back what it took: screws, or kits.</summary>
    ReverseConsumption,

    /// <summary>Kits are shipped or taken by the third order, cost more while they are out, and come back: the way into #911.</summary>
    LaterCostWhileOut,
    Close,
    Reopen,
    ToggleProduction,
}

/// <summary>A kernel with both cost workers, driven event by event so that the rounds can be counted.</summary>
internal abstract class CostWorld
{
    private CostingWorker _costing = null!;
    private ProductionCostingWorker _production = null!;
    private int _costed;
    private int _produced;

    public abstract ExecutionResult Execute(Command command);

    public abstract IReadOnlyList<RecordedEvent> Log();

    public abstract IReadOnlyDictionary<StreamId, StreamSnapshot> Streams();

    public abstract IReadOnlyList<JournalEntry> Entries();

    protected abstract (CostingWorker Costing, ProductionCostingWorker Production) NewWorkers();

    /// <summary>The most events the workers may add before they rest.</summary>
    public const int EventBound = 400;

    /// <summary>The most they added so far.</summary>
    public int MostEvents { get; private set; }

    public bool ProductionStopped { get; set; }

    public void Begin()
    {
        (_costing, _production) = NewWorkers();
        (_costed, _produced) = (0, 0);
    }

    /// <summary>
    /// Delivers what is committed to both workers, then what that added, and so on; returns how many rounds until a round has
    /// nothing to deliver. Fails past <paramref name="bound"/>, and past <see cref="EventBound"/> events: every event that is
    /// delivered moves a loop on, so an endless one doubles with each round.
    /// </summary>
    public int Rest(int bound)
    {
        var start = -1;
        for (var rounds = 0; ; rounds++)
        {
            var log = Log();
            start = start < 0 ? log.Count : start;
            MostEvents = Math.Max(MostEvents, log.Count - start);
            Assert.True(log.Count - start <= EventBound, $"The costing workers are not at rest after {log.Count - start} events (#910).");
            if (_costed == log.Count && (ProductionStopped || _produced == log.Count))
            {
                return rounds;
            }

            Assert.True(rounds < bound, $"The costing workers are not at rest after {bound} rounds (#910): {string.Join(", ", log.Skip(log.Count - 6).Select(e => $"{e.Event.GetType().Name} {e.Stream}"))}.");
            for (; _costed < log.Count; _costed++)
            {
                _costing.HandleAsync(log[_costed], Ct).GetAwaiter().GetResult();
            }

            for (; !ProductionStopped && _produced < log.Count; _produced++)
            {
                _production.HandleAsync(log[_produced], Ct).GetAwaiter().GetResult();
            }
        }
    }

    public sealed class Memory : CostWorld
    {
        public Memory()
        {
            Kernel = ClockedKernel([.. Givens(), .. KitGivens()]);
            Begin();
        }

        public InMemoryKernel Kernel { get; }

        public override ExecutionResult Execute(Command command) => Kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        public override IReadOnlyList<RecordedEvent> Log() => [.. Kernel.Log];

        public override IReadOnlyDictionary<StreamId, StreamSnapshot> Streams() => Kernel.Streams();

        public override IReadOnlyList<JournalEntry> Entries() => [.. Kernel.Journal.Select(e => e.Entry)];

        protected override (CostingWorker Costing, ProductionCostingWorker Production) NewWorkers() =>
            (new(Kernel, Kernel, TestContexts.Default.Tenant), new(Kernel, Kernel, TestContexts.Default.Tenant) { Explain = Kernel.Explainer() });
    }

    public sealed class Postgres : CostWorld
    {
        private readonly PostgresKernel _pg;

        public Postgres(PostgresKernel pg)
        {
            _pg = pg;
            foreach (var command in Givens().Concat(KitGivens()))
            {
                var result = Execute(command);
                Assert.True(result.Committed, Json(result.Errors));
            }

            Begin();
        }

        public override ExecutionResult Execute(Command command) => _pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct).GetAwaiter().GetResult();

        public override IReadOnlyList<RecordedEvent> Log() => _pg.ReadLogAsync(Ct).GetAwaiter().GetResult();

        public override IReadOnlyDictionary<StreamId, StreamSnapshot> Streams() => _pg.StreamsAsync(Ct).GetAwaiter().GetResult();

        public override IReadOnlyList<JournalEntry> Entries() => [.. _pg.ReadJournalAsync(Ct).GetAwaiter().GetResult().Select(e => e.Entry)];

        protected override (CostingWorker Costing, ProductionCostingWorker Production) NewWorkers() =>
            (new(_pg, _pg, TestContexts.Default.Tenant), new(_pg, _pg, TestContexts.Default.Tenant) { Explain = new ExplainService(_pg.Catalog, _pg) });
    }
}

/// <summary>
/// Random histories of two orders of one kit and a third that makes gadgets of these kits: outputs, issues, reversals from the
/// kits of the same or the other order, transfers there and back, shipments and their reversals, bought kits, late costs,
/// consumptions and their reversals, closes and reopens, and the production worker stopping and starting. The item worker is never
/// behind (ItemNotice.ItemNoticePropertyTests has that).
/// </summary>
internal sealed class ReversedOutputHistory(CostWorld world)
{
    /// <summary>A round is one delivery of everything committed so far to both workers. A cost takes one per stream it passes.</summary>
    public const int BaseRounds = 10;

    /// <summary>A transfer adds two streams, a reversed shipment or output one more pass of a stream it has been through.</summary>
    public const int RoundsPerHop = 2;

    public static readonly Gen<KitStep[]> Steps = Gen.Select(Gen.Int[0, 3], Step(Way), Step(Any).Array[4, 14], Gen.Int[0, 999], (first, way, steps, b) =>
        // Three of four histories begin with a way into #910; the rest is free to undo it.
        first == 0 ? steps : [way with { B = b }, .. steps]);

    private static Gen<KitOp> Way => Gen.Frequency((1, Gen.Const(KitOp.ReverseFromAnother)), (1, Gen.Const(KitOp.ReverseFromEachOther)));

    private static Gen<KitOp> Any => Gen.Frequency(
        (5, Gen.Const(KitOp.Output)),
        (3, Gen.Const(KitOp.Issue)),
        (2, Gen.Const(KitOp.Reverse)),
        (2, Way),
        (2, Gen.Const(KitOp.TransferThere)),
        (2, Gen.Const(KitOp.TransferBack)),
        (2, Gen.Const(KitOp.Ship)),
        (2, Gen.Const(KitOp.ReverseShipment)),
        (1, Gen.Const(KitOp.Buy)),
        (4, Gen.Const(KitOp.LateCost)),
        (2, Gen.Const(KitOp.Consume)),
        (3, Gen.Const(KitOp.ConsumeKits)),
        (2, Gen.Const(KitOp.OutputGadget)),
        (3, Gen.Const(KitOp.ReverseConsumption)),
        (4, Gen.Const(KitOp.LaterCostWhileOut)),
        (3, Gen.Const(KitOp.Close)),
        (3, Gen.Const(KitOp.Reopen)),
        (2, Gen.Const(KitOp.ToggleProduction)));

    private static Gen<KitStep> Step(Gen<KitOp> op) => Gen.Select(op, Gen.Int[0, 999], Gen.Int[0, 999], Gen.Int[0, 3], (o, a, b, d) => new KitStep(o, a, b, d));

    /// <summary>An output as posted: the value X it took out of WIP, and whether it was reversed.</summary>
    private sealed class Put(string order, string no, decimal kits, decimal posted)
    {
        public string Order => order;

        public string No => no;

        public decimal Kits => kits;

        public decimal Posted => posted;

        public bool Reversed { get; set; }
    }

    private const string Gadget = "GADGET";

    /// <summary>Two of kits, and one that makes gadgets of them.</summary>
    private readonly string[] _orders = new string[3];
    private readonly List<Put> _outputs = [];
    private readonly List<string> _consumptions = [];
    private readonly List<string> _shipments = [];
    private DateOnly _today = Nov(3);
    private int _hops;
    private int _documents;

    public int MostRounds { get; private set; }

    public CostWorld World => world;

    /// <summary>Runs the steps, each followed by the workers, and closes every order at the end.</summary>
    public ReversedOutputHistory Run(KitStep[] steps)
    {
        for (var i = 0; i < 2; i++)
        {
            _orders[i] = OrderNo(Ok(CreateOrder(K, 10m, Nov(2))));
            Ok(Release(_orders[i], Nov(2)));
            _consumptions.Add(PostingNo(Ok(Consume(_orders[i], Nov(2), Comp(1, i == 0 ? 100m : 165m)))));
        }

        Ok(Item(Gadget, "Gadget", "PCS", Products, CostingMethod.Fifo));
        Ok(Bom(Gadget, "V1", Nov(1), Line(K, 1m).WithAbnormalTolerance(10000m)));
        Ok(Certify(Gadget, "V1"));
        _orders[2] = OrderNo(Ok(CreateOrder(Gadget, 10m, Nov(2))));
        Ok(Release(_orders[2], Nov(2)));

        foreach (var step in steps)
        {
            _today = _today.AddDays(step.Days);
            Apply(step);
            Rest();
        }

        world.ProductionStopped = false;
        Rest();
        foreach (var order in _orders)
        {
            world.Execute(CloseOrder(order, _today));
            Rest();
        }

        return this;
    }

    private void Rest() => MostRounds = Math.Max(MostRounds, world.Rest(BaseRounds + (RoundsPerHop * _hops)));

    private ExecutionResult Ok(Command command)
    {
        var result = world.Execute(command);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private void Apply(KitStep s)
    {
        var order = _orders[s.A % 2];
        var kits = 1m + (s.B % 4);
        switch (s.Op)
        {
            case KitOp.Output:
                PutOut(order, kits);
                break;
            case KitOp.Issue:
                IssueAll(s.B % 3 == 0 ? 1m : null);
                break;
            case KitOp.Reverse when _outputs.Exists(o => !o.Reversed):
                var open = _outputs.Where(o => !o.Reversed).ToArray();
                Reverse(open[s.B % open.Length]);
                break;
            case KitOp.ReverseFromAnother:
                if (PutOut(order, kits) is { } first)
                {
                    IssueAll();
                    PutOut(s.B % 3 == 0 ? _orders[(s.A + 1) % 2] : order, kits + (s.B % 2));
                    Reverse(first);
                }

                break;
            case KitOp.ReverseFromEachOther:
                var other = _orders[(s.A + 1) % 2];
                if (PutOut(order, kits) is { } mine && PutOut(other, kits) is { } theirs)
                {
                    IssueAll();
                    PutOut(other, kits);
                    Reverse(mine);
                    PutOut(order, kits + (s.B % 2));
                    Reverse(theirs);
                }

                break;
            case KitOp.TransferThere:
                Transfer(Plant, Shop, s.B);
                break;
            case KitOp.TransferBack:
                Transfer(Shop, Plant, s.B);
                break;
            case KitOp.Ship when OnHand(Plant) >= 1m:
                Ship();
                break;
            case KitOp.ReverseShipment when _shipments.Count > 0:
                ReverseShipment();
                break;
            case KitOp.Buy:
                Ok(StockIn(_today, Plant, RLine(K, kits, 2.05m)));
                break;
            case KitOp.LateCost:
                AddLateCost(s.B);
                break;
            case KitOp.LaterCostWhileOut:
                PutOut(order, kits);
                if (OnHand(Plant, reserved: true) is >= 1m and var hand)
                {
                    var (taken, shipped) = (_consumptions.Count, _shipments.Count);
                    if (s.B % 3 == 0 && OnHand(Plant) >= 1m)
                    {
                        Ship();
                    }
                    else
                    {
                        Take(Consume(_orders[2], _today, Comp(1, hand)));
                    }

                    Rest();
                    AddLateCost(s.B);
                    Rest();
                    if (_shipments.Count > shipped)
                    {
                        ReverseShipment();
                    }
                    else if (_consumptions.Count > taken)
                    {
                        GiveBack(_consumptions.Count - 1);
                    }
                }

                break;
            case KitOp.Consume:
                Take(Consume(order, _today, Comp(1, 7m)));
                break;
            case KitOp.ConsumeKits:
                Take(Consume(_orders[2], _today, Comp(1, kits)));
                break;
            case KitOp.OutputGadget:
                PutOut(_orders[2], 1m + (s.B % 2));
                break;
            case KitOp.ReverseConsumption when _consumptions.Count > 0:
                GiveBack(s.B % _consumptions.Count);
                break;
            case KitOp.Close:
                world.Execute(CloseOrder(_orders[s.A % 3], _today));
                break;
            case KitOp.Reopen:
                world.Execute(ReopenOrder(_orders[s.A % 3], _today));
                break;
            case KitOp.ToggleProduction:
                world.ProductionStopped = !world.ProductionStopped;
                break;
        }
    }

    /// <summary>The kits on hand that are free; with <paramref name="reserved"/> also those the third order reserved for itself when it was reopened.</summary>
    private decimal OnHand(string location, bool reserved = false) =>
        world.Streams().TryGetValue(InventoryStreams.Stock(Company, K, location), out var s) && s.State is StockState stock ? stock.Quantity - (reserved ? 0m : stock.Reserved) : 0m;

    /// <summary>Null when the order is closed.</summary>
    private Put? PutOut(string order, decimal kits)
    {
        var result = world.Execute(Output(order, _today, kits));
        if (!result.Committed)
        {
            return null;
        }

        var put = new Put(order, PostingNo(result), kits, -NetOf(result, Wip).Sum(l => l.Amount));
        _outputs.Add(put);
        return put;
    }

    private void Ship()
    {
        var so = No(Ok(new CreateSalesOrder(Id(), C1, _today, Plant, [new SalesOrderLineInput(K, 1m, 100.00m)])), "SO");
        Ok(new ReleaseSalesOrder(Id(), so));
        _shipments.Add(No(Ok(new PostSalesShipment(Id(), so, _today, [new SalesShipmentLineInput(1, 1m)])), "SH"));
    }

    private void ReverseShipment()
    {
        Ok(new ReverseSalesShipment(Id(), _shipments[^1], _today));
        _shipments.RemoveAt(_shipments.Count - 1);
        _hops++;
    }

    private void AddLateCost(int b) => Ok(LateCost(_today, 0.50m + (0.37m * (b % 9)), $"V4-{++_documents}"));

    /// <summary>Refused when the order is closed or the plant holds too few.</summary>
    private void Take(Command consumption)
    {
        var result = world.Execute(consumption);
        if (result.Committed)
        {
            _consumptions.Add(PostingNo(result));
        }
    }

    /// <summary>Refused when the order is closed.</summary>
    private void GiveBack(int at)
    {
        if (world.Execute(ReversePosting(_consumptions[at], _today)).Committed)
        {
            _consumptions.RemoveAt(at);
            _hops++;
        }
    }

    private void IssueAll(decimal? kits = null)
    {
        var hand = OnHand(Plant);
        if (hand > 0m)
        {
            Ok(StockOut(_today, Plant, ILine(K, Math.Min(hand, kits ?? hand))));
        }
    }

    /// <summary>Refused when the plant holds too few kits or the order is closed.</summary>
    private void Reverse(Put output)
    {
        if (world.Execute(ReversePosting(output.No, _today)).Committed)
        {
            output.Reversed = true;
            _hops++;
        }
    }

    private void Transfer(string from, string to, int pick)
    {
        var hand = OnHand(from);
        if (hand > 0m)
        {
            Ok(new PostStockTransfer(Id(), _today, from, to, [new StockTransferLine(K, pick % 2 == 0 ? hand : 1m)]));
            _hops++;
        }
    }

    // --- what must hold ---------------------------------------------------------------------------------------------------

    /// <summary>What a history contained, so that the property can show it is not vacuous.</summary>
    /// <param name="FromGoodKits">A reversal took kits of an output that is still good.</param>
    /// <param name="Difference">A closed order has a cost difference other than 0.</param>
    /// <param name="LaterCostBack">Kits came back with what later costs gave them while they were out (#911).</param>
    public sealed record Seen(bool FromGoodKits, bool Difference, bool LaterCostBack);

    /// <summary>
    /// Every entry sums to zero; every inbox is empty and every posting costed; stock accounts equal the layers; a closed order's
    /// WIP is 0; and per order, 4059 is what the units its reversals took cost less what the reversed outputs were posted at, or 0
    /// with no good output, where 4440 has it all.
    /// </summary>
    public Seen AssertAtRest()
    {
        var (streams, entries) = (world.Streams(), world.Entries());
        Assert.All(entries, e => Assert.True(e.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount) == 0m, $"{e.DocumentNo} does not balance."));
        Assert.All(streams.Values.Select(s => s.State).OfType<CostInboxState>(), i => Assert.True(i.Applied == i.Counter, $"{i.Target} applied {i.Applied} of {i.Counter}."));
        var lines = entries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        decimal Sum(string account, Func<JournalLine, bool> of) => lines.Where(l => l.Account == account && of(l)).Sum(l => l.Amount.Amount);

        foreach (var stock in streams.Values.Select(s => s.State).OfType<CostLayerState>().GroupBy(l => (l.ItemNo, l.LocationCode)))
        {
            var account = stock.Key.ItemNo is K or Gadget ? FinishedGoods : InventoryAccount;
            Assert.Equal(stock.Sum(l => l.BaseLeft + l.RevaluationLeft), Sum(account, l => l.Stock == new StockRef(stock.Key.ItemNo, stock.Key.LocationCode)));
        }

        var rows = streams.Values.Select(s => s.State).OfType<ProductionMovementRow>().ToLookup(r => r.OrderNo, StringComparer.Ordinal);
        var difference = false;
        foreach (var order in new Scan(streams).Orders)
        {
            Assert.Null(order.PendingDate);
            Assert.Equal(ProductionOrderStatus.Closed, order.Order.Status);
            var no = order.Order.No;
            decimal Of(string account) => Sum(account, l => l.CostObject == ProductionRef(no));
            Assert.True(Of(Wip) == 0m, $"{no} is closed with {Of(Wip)} in WIP.");

            var expected = 0m;
            foreach (var reversal in rows[no].Where(r => r is { Kind: ProductionMovementKind.Reversal, ReversedKind: ProductionPostingKind.Output }))
            {
                var x = _outputs.Single(o => o.No == rows[no].Single(r => r.Version == reversal.Reverses).DocumentNo);
                var taken = Assert.Single(reversal.StockLines.OfType<StockLineRef>());
                expected += ActualOf(streams, taken) - x.Posted;
            }

            if (!_outputs.Exists(o => o.Order == no && !o.Reversed))
            {
                Assert.Equal(0m, Of(CostDifference));
                continue;
            }

            Assert.Equal((expected, 0m), (Of(CostDifference), Of(AbnormalLoss)));
            difference |= expected != 0m;
        }

        var back = world.Log().Select(e => e.Event).OfType<CostApplied>().Where(c => c.ItemNo == K).SelectMany(c => c.Lines).Any(l => l.Share is { } share && share != 0m);
        return new Seen(TookGoodKits(), difference, back);
    }

    /// <summary>A reversal took kits from the layer of an output that is still good, of either order.</summary>
    public bool TookGoodKits()
    {
        var streams = world.Streams();
        var rows = streams.Values.Select(s => s.State).OfType<ProductionMovementRow>().ToArray();
        var good = rows.Where(r => r.Kind == ProductionMovementKind.Output && _outputs.Exists(o => o.No == r.DocumentNo && !o.Reversed))
            .SelectMany(r => r.StockLines.OfType<StockLineRef>()).Where(l => l.ItemNo == K).Select(l => (l.LocationCode, l.Version)).ToHashSet();
        var reversals = rows.Where(r => r.Kind == ProductionMovementKind.Reversal).SelectMany(r => r.StockLines.OfType<StockLineRef>()).ToHashSet();
        return streams.Values.Select(s => s.State).OfType<CostTakeState>()
            .Any(t => t.ItemNo == K && reversals.Contains(t.Take) && good.Contains((t.LocationCode, t.LayerVersion)));
    }

    /// <summary>Every event again, to new workers: nothing is committed.</summary>
    public void AssertASecondRunPostsNothing()
    {
        var before = world.Log().Count;
        world.Begin();
        Assert.Equal(1, world.Rest(2));
        Assert.Equal(before, world.Log().Count);
    }

    /// <summary>The balances per account, order, stock and party.</summary>
    public string[] Balances() =>
    [
        .. world.Entries().SelectMany(e => e.Lines).Where(l => l.Ledger is null)
            .GroupBy(l => $"{l.Account} {l.CostObject?.Id} {(l.Stock is { } s ? s.Item + "/" + s.Location : "")} {l.Party}")
            .Select(g => (g.Key, Amount: g.Sum(l => l.Amount.Amount))).Where(x => x.Amount != 0m)
            .Select(x => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{x.Key} {x.Amount:0.00}")).Order(StringComparer.Ordinal),
    ];
}
