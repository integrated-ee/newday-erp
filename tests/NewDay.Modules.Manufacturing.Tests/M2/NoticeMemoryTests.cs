using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/costing.md §8, erratum of 22 Dec 2026 (#786), for the work only production gives an item and location: cost
/// notices and forwarding pages. The costing worker remembers which streams its batches left with nothing; a late cost of a
/// production order must still reach the finished item's layers, whenever its notice is committed. Every end state is compared
/// with workers that remember nothing (new ones for every event).
/// </summary>
public sealed class NoticeMemoryTests
{
    /// <summary>
    /// Both costing workers over one kernel, driven event by event. Hooks run before or after a <c>cost.adjust</c> of K the
    /// costing worker sends, once each.
    /// </summary>
    private sealed class Workers : IKernel
    {
        private readonly bool _fresh;
        private readonly List<Func<Task>> _before = [];
        private readonly List<Func<Task>> _after = [];
        private CostingWorker _costing;
        private ProductionCostingWorker _production;
        private int _delivered;

        public Workers(bool fresh, params Command[] more)
        {
            H = NewHarness([.. KTolerances(100m), .. more]);
            H.Stop();
            _fresh = fresh;
            _delivered = Kernel.Log.Count;
            _costing = NewCosting();
            _production = NewProduction();
        }

        public ManufacturingHarness H { get; }

        public InMemoryKernel Kernel => H.Kernel;

        public bool Behind => _delivered < Kernel.Log.Count;

        public int Waiting => _before.Count + _after.Count;

        /// <summary>K at PLANT had a forwarding page pending when a batch was sent.</summary>
        public bool SawForwarding { get; private set; }

        private CostingWorker NewCosting() => new(this, Kernel, TestContexts.Default.Tenant);

        private ProductionCostingWorker NewProduction() => new(Kernel, Kernel, TestContexts.Default.Tenant) { Explain = Kernel.Explainer() };

        public void Restart() => _costing = NewCosting();

        public void Forget(ExecutionResult committed) => _costing.ForgetCaughtUp(committed);

        public void BeforeNextK(Func<Task> action) => _before.Add(action);

        public void AfterNextK(Func<Task> action) => _after.Add(action);

        Task<ExecutionResult> IKernel.SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken) =>
            ((IKernel)Kernel).SimulateAsync(context, plan, cancellationToken);

        async Task<ExecutionResult> IKernel.ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken)
        {
            var ofK = plan.Commands is [AdjustCost { ItemNo: K, LocationCode: Plant }];
            if (ofK)
            {
                SawForwarding |= Kernel.State<CostState>(InventoryStreams.Cost(Company, K, Plant))?.Forwarding.Count > 0;
                await OnceAsync(_before);
            }

            var result = await ((IKernel)Kernel).ExecuteAsync(context, plan, cancellationToken);
            if (ofK)
            {
                await OnceAsync(_after);
            }

            return result;
        }

        private static async Task OnceAsync(List<Func<Task>> actions)
        {
            if (actions.Count > 0)
            {
                var action = actions[0];
                actions.RemoveAt(0);
                await action();
            }
        }

        public ExecutionResult Commit(Command command)
        {
            var result = Kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {KernelJson.Canonical(result.Errors)}");
            return result;
        }

        public async Task<IReadOnlyList<CostBatchAttempt>> CostAsync(RecordedEvent recorded)
        {
            if (_fresh)
            {
                Restart();
            }

            return await _costing.HandleAsync(recorded, Ct);
        }

        public async Task ProduceAsync(RecordedEvent recorded)
        {
            if (_fresh)
            {
                _production = NewProduction();
            }

            await _production.HandleAsync(recorded, Ct);
        }

        /// <summary>Hands every undelivered event to both workers, in log order, until none is left.</summary>
        public async Task DrainAsync()
        {
            for (var guard = 0; Behind; guard++)
            {
                Assert.True(guard < 50_000, "The workers never come to rest.");
                var recorded = Kernel.Log[_delivered];
                await CostAsync(recorded);
                await ProduceAsync(recorded);
                _delivered++;
            }
        }

        /// <summary>Every item and location costed to its newest movement, every notice applied, no forwarding page left.</summary>
        public void AssertNothingPending()
        {
            Assert.False(Behind);
            foreach (var (stream, snapshot) in Kernel.Streams())
            {
                if (snapshot.State is CostInboxState inbox)
                {
                    Assert.True(inbox.Applied == inbox.Counter && inbox.PendingMinDate is null, $"{stream}: notices {inbox.Applied + 1} to {inbox.Counter} were never applied.");
                }
                else if (snapshot.State is CostState cost)
                {
                    Assert.True(cost.Forwarding.Count == 0, $"{stream}: a forwarding page is left.");
                    Assert.Equal(StockVersion(Kernel, cost.ItemNo, cost.LocationCode), cost.Position);
                }
            }
        }
    }

    /// <summary>A K order of 10 (SW 100, R 5), outputs of 4 and 6, one K shipped out; everything costed. Returns the order.</summary>
    private static async Task<string> HistoryAsync(Workers w, bool transfer)
    {
        var order = OrderNo(w.Commit(CreateOrder(K, 10m, Nov(2))));
        Command[] documents =
        [
            Release(order, Nov(2)),
            Consume(order, Nov(2), Comp(1, 100m), Comp(2, 5m, lot: "L-R1")),
            Output(order, Nov(3), 4m),
            Output(order, Nov(4), 6m),
            StockOut(Nov(5), Plant, ILine(K, 1m)),
            .. transfer ? [new PostStockTransfer(Id(), Nov(5), Plant, Shop, [new StockTransferLine(K, 2m)])] : Array.Empty<Command>(),
        ];
        foreach (var document in documents)
        {
            w.Commit(document);
        }

        await w.DrainAsync();
        w.AssertNothingPending();
        return order;
    }

    /// <summary>The late cost: 10 more SW (1.00) on the finished order.</summary>
    private static Command Late(string order) => Consume(order, Nov(10), Comp(1, 10m));

    private static decimal Revaluation(Workers w) =>
        w.Kernel.Streams().Where(s => s.Key.Category == InventoryM2Streams.CostLayerCategory && s.Key.Key.Contains(K + ":" + Plant, StringComparison.Ordinal))
            .Sum(s => ((CostLayerState)s.Value.State!).Revaluation);

    private static async Task<string> ReferenceAsync(bool transfer, params Func<string, Command>[] documents)
    {
        var reference = new Workers(fresh: true);
        var order = await HistoryAsync(reference, transfer);
        foreach (var document in documents)
        {
            reference.Commit(document(order));
        }

        await reference.DrainAsync();
        reference.AssertNothingPending();
        return reference.H.Values();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stream_left_with_nothing_is_read_again_when_a_production_notice_reaches_it(bool transfer)
    {
        // [SCENARIO] Erratum point 3 "a cost.applied or production costing that names it in dependants": K at PLANT (and the
        // K transferred to SHOP) is costed and remembered; the late cost of its order sends it a notice, three times over.
        var w = new Workers(fresh: false);
        var order = await HistoryAsync(w, transfer);
        var before = w.H.Values();

        for (var i = 0; i < 3; i++)
        {
            w.Commit(Late(order));
            await w.DrainAsync();
            w.AssertNothingPending();
        }

        Assert.NotEqual(before, w.H.Values());
        Assert.Contains(w.Kernel.Streams(), s => s.Value.State is CostInboxState { Applied: >= 3 } && s.Key.Key.Contains(K, StringComparison.Ordinal));
        Assert.Equal(await ReferenceAsync(transfer, Late, Late, Late), w.H.Values());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task A_production_notice_committed_next_to_a_batch_is_applied(bool afterTheCommit, bool transfer)
    {
        // [SCENARIO] "a production notice in the same gap": an issue of K waits. After the worker read K and before its batch
        // (or right after the batch committed), the production worker handles the late cost and commits K's notice. The batch
        // reached the newest row its read found and that read found no notice; the notice must still be applied.
        var w = new Workers(fresh: false);
        var order = await HistoryAsync(w, transfer);
        Func<string, Command>[] documents = [Late, _ => StockOut(Nov(11), Plant, ILine(K, 1m))];
        var mark = w.Kernel.Log.Count;
        w.Commit(documents[0](order));
        foreach (var recorded in w.Kernel.Log.Skip(mark).ToArray())
        {
            await w.CostAsync(recorded); // SW's consumption gets its cost.
        }

        w.Commit(documents[1](order));
        var notices = InboxCounter(w);
        async Task ProduceAsync()
        {
            foreach (var recorded in w.Kernel.Log.Skip(mark).ToArray())
            {
                await w.ProduceAsync(recorded);
            }

            Assert.True(InboxCounter(w) > notices, "The production worker must have sent K a notice in the gap.");
        }

        if (afterTheCommit)
        {
            w.AfterNextK(ProduceAsync);
        }
        else
        {
            w.BeforeNextK(ProduceAsync);
        }

        await w.DrainAsync();

        Assert.Equal(0, w.Waiting);
        w.AssertNothingPending();
        Assert.Equal(await ReferenceAsync(transfer, documents), w.H.Values());
    }

    private static long InboxCounter(Workers w) =>
        w.Kernel.Streams().Where(s => s.Value.State is CostInboxState && s.Key.Key.Contains(K, StringComparison.Ordinal)).Sum(s => ((CostInboxState)s.Value.State!).Counter);

    [Fact]
    public async Task ForgetCaughtUp_makes_the_next_event_of_the_noticed_stream_find_the_notice()
    {
        // [SCENARIO] CostingWorker.ForgetCaughtUp: "drops it for the streams a committed result sent notices to, for a host
        // that needs the next event of such a stream, whichever it is, to find a notice another worker just sent". K's batch
        // commits and is remembered; a notice is committed; the host tells the worker; the batch's own cost.applied then
        // finds it. Forgetting a result without a notice, or a refused one, changes nothing.
        var w = new Workers(fresh: false);
        var order = await HistoryAsync(w, transfer: false);
        w.Commit(Late(order));
        w.Commit(StockOut(Nov(11), Plant, ILine(K, 1m)));
        var mark = w.Kernel.Log.Count;
        foreach (var recorded in w.Kernel.Log.Where(e => e.Event is StockMovementPosted).TakeLast(2).ToArray())
        {
            await w.CostAsync(recorded);
        }

        var ownApplied = Assert.Single(w.Kernel.Log.Skip(mark), e => e.Event is CostApplied && e.Stream == InventoryStreams.Cost(Company, K, Plant));
        var noticed = InboxCounter(w);
        var sent = w.Commit(new AdjustProductionCost(Id(), order));
        Assert.True(InboxCounter(w) > noticed, "The production batch must send K a notice.");
        w.Forget(sent);

        var attempts = await w.CostAsync(ownApplied);

        Assert.Contains(attempts, a => a.Outcome == CostBatchOutcome.Committed);
        Assert.Contains(w.Kernel.Streams(), s => s.Value.State is CostInboxState i && s.Key.Key.Contains(K, StringComparison.Ordinal) && i.Applied == i.Counter && i.Counter > 0);

        await w.DrainAsync();
        w.AssertNothingPending();
        Assert.Equal(await ReferenceAsync(false, Late, _ => StockOut(Nov(11), Plant, ILine(K, 1m))), w.H.Values());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_batch_that_leaves_a_forwarding_page_is_followed_by_the_rest(bool restartInBetween)
    {
        // [SCENARIO] Erratum point 2 "left no forwarding page": one output of 1,200 K issued on 1,200 lines, then a late cost.
        // The layer has more than 1,000 takes, so its forwarding needs a second page; the worker must send it, also when the
        // process stops right after the first page committed.
        async Task<Workers> RunAsync(bool fresh, bool crash)
        {
            var w = new Workers(fresh, StockIn(Nov(1), Plant, RLine(Sw, 20000m, 0.10m)));
            var order = OrderNo(w.Commit(CreateOrder(K, 1200m, Nov(2))));
            w.Commit(Release(order, Nov(2)));
            w.Commit(Consume(order, Nov(2), Comp(1, 12000m)));
            w.Commit(Output(order, Nov(3), 1200m));
            for (var i = 0; i < 3; i++)
            {
                w.Commit(StockOut(Nov(5), Plant, [.. Enumerable.Range(0, 400).Select(_ => ILine(K, 1m))]));
            }

            await w.DrainAsync();
            Assert.False(w.SawForwarding);
            w.Commit(Consume(order, Nov(10), Comp(1, 1200m)));
            if (crash)
            {
                w.AfterNextK(() => throw new InvalidOperationException("the process stops here"));
                await Assert.ThrowsAnyAsync<Exception>(w.DrainAsync);
                w.Restart();
            }

            await w.DrainAsync();
            Assert.True(w.SawForwarding, "The history must leave a forwarding page.");
            w.AssertNothingPending();
            return w;
        }

        var run = await RunAsync(fresh: false, crash: restartInBetween);

        Assert.Equal(120.00m, Revaluation(run)); // 1,200 SW x 0.10, all on the one layer
        Assert.Equal((await RunAsync(fresh: true, crash: false)).H.Values(), run.H.Values());
    }
}
