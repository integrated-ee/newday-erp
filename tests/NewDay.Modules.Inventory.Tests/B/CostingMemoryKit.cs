using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// A kernel that lets a test act in the gap between a costing worker's read and its batch, or between the batch's commit and
/// the worker's next step (#786): each action runs once, for the first <c>cost.adjust</c> it accepts, on the inner kernel.
/// </summary>
internal sealed class GapKernel(IKernel inner) : IKernel
{
    private readonly List<(Func<AdjustCost, bool> When, Func<CommandPlan, Task> Do)> _before = [];
    private readonly List<(Func<AdjustCost, bool> When, Func<CommandPlan, Task> Do)> _after = [];

    /// <summary>Runs <paramref name="action"/> after the worker read and before its next matching batch is executed.</summary>
    public void BeforeNext(Func<CommandPlan, Task> action, Func<AdjustCost, bool>? when = null) => _before.Add((when ?? (_ => true), action));

    /// <summary>Runs <paramref name="action"/> after the next matching batch ended and before the worker is told (throw: a crash after the commit).</summary>
    public void AfterNext(Func<CommandPlan, Task> action, Func<AdjustCost, bool>? when = null) => _after.Add((when ?? (_ => true), action));

    /// <summary>How many actions have not run yet.</summary>
    public int Waiting => _before.Count + _after.Count;

    /// <inheritdoc />
    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    /// <inheritdoc />
    public async Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        await RunAsync(_before, plan);
        var result = await inner.ExecuteAsync(context, plan, cancellationToken);
        await RunAsync(_after, plan);
        return result;
    }

    private static async Task RunAsync(List<(Func<AdjustCost, bool> When, Func<CommandPlan, Task> Do)> actions, CommandPlan plan)
    {
        if (plan.Commands is [AdjustCost adjust] && actions.FindIndex(a => a.When(adjust)) is >= 0 and var index)
        {
            var action = actions[index];
            actions.RemoveAt(index);
            await action.Do(plan);
        }
    }
}

/// <summary>Counts the committed reads a worker makes.</summary>
internal sealed class CountedCommittedReads(ICommittedReads inner) : ICommittedReads
{
    public int Calls { get; private set; }

    /// <inheritdoc />
    public Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default)
    {
        Calls++;
        return inner.ReadCommittedAsync(context, read, cancellationToken);
    }
}

/// <summary>
/// The costing worker over an in-memory kernel, driven event by event (#786). Unlike <see cref="CostingHarness"/> it never
/// runs the worker by itself, so a test decides what is committed, delivered, redelivered or lost at every point. With
/// <paramref name="freshWorkerPerEvent"/> every event goes to a new worker, which remembers nothing: the reference the
/// remembering worker is compared with.
/// </summary>
internal sealed class CostingRun
{
    private readonly InMemoryKernel _kernel;
    private readonly bool _fresh;
    private CostingWorker _worker;
    private int _delivered;

    public CostingRun(InMemoryKernel kernel, bool freshWorkerPerEvent = false)
    {
        _kernel = kernel;
        _fresh = freshWorkerPerEvent;
        Gap = new GapKernel(kernel);
        Reads = new CountedCommittedReads(kernel);
        _worker = NewWorker();
        _delivered = kernel.Log.Count;
    }

    /// <summary>A run on the costing givens (no stock yet).</summary>
    public static CostingRun Start(bool freshWorkerPerEvent = false, params IModule[] extra)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. CostingTestData.CostingModules(), .. extra]));
        foreach (var command in CostingTestData.CostingGivens())
        {
            InventoryTestData.Run(kernel, command, A2.InventoryA2TestData.AnnaPosts);
        }

        return new CostingRun(kernel, freshWorkerPerEvent);
    }

    public InMemoryKernel Kernel => _kernel;

    public GapKernel Gap { get; }

    public CountedCommittedReads Reads { get; }

    /// <summary>Every attempt the worker reported.</summary>
    public List<CostBatchAttempt> Attempts { get; } = [];

    /// <summary>Whether an event waits to be delivered.</summary>
    public bool Behind => _delivered < _kernel.Log.Count;

    /// <summary>A new worker over the run's kernel wrappers.</summary>
    public CostingWorker NewWorker() => new(Gap, Reads, TestContexts.Default.Tenant);

    /// <summary>The process restarts: a new worker, which remembers nothing.</summary>
    public void Restart() => _worker = NewWorker();

    /// <summary>The host tells the worker what another worker or a person just committed.</summary>
    public void Forget(ExecutionResult committed) => _worker.ForgetCaughtUp(committed);

    /// <summary>Executes one command, whatever the outcome, without delivering anything.</summary>
    public ExecutionResult Execute(Command command) =>
        _kernel.Execute(command is PostStockCount ? A2.InventoryA2TestData.AnnaPosts : TestContexts.Default, CommandPlan.Of(command));

    /// <summary>Executes one command, which must commit, without delivering anything.</summary>
    public ExecutionResult Commit(Command command)
    {
        var result = Execute(command);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    /// <summary>Hands one event to the worker, whether or not it was delivered before.</summary>
    public async Task<IReadOnlyList<CostBatchAttempt>> HandAsync(RecordedEvent recorded)
    {
        if (_fresh)
        {
            Restart();
        }

        var attempts = await _worker.HandleAsync(recorded, Ct);
        Attempts.AddRange(attempts);
        return attempts;
    }

    /// <summary>Delivers the next event of the log; it counts as delivered only when the worker did not throw.</summary>
    public async Task<IReadOnlyList<CostBatchAttempt>> NextAsync()
    {
        var attempts = await HandAsync(_kernel.Log[_delivered]);
        _delivered++;
        return attempts;
    }

    /// <summary>Delivers events up to and including the next stock movement; returns the attempts made for the movement.</summary>
    public async Task<IReadOnlyList<CostBatchAttempt>> NextMovementAsync()
    {
        while (_kernel.Log[_delivered].Event is not StockMovementPosted)
        {
            await NextAsync();
        }

        return await NextAsync();
    }

    /// <summary>Marks every event committed so far as delivered (a test then hands on what it wants).</summary>
    public void SkipBacklog() => _delivered = _kernel.Log.Count;

    /// <summary>Delivers events in log order until none is left, each <paramref name="times"/> times in a row.</summary>
    public async Task DrainAsync(int times = 1)
    {
        for (var guard = 0; Behind; guard++)
        {
            Assert.True(guard < 100_000, "The worker never comes to rest.");
            var recorded = _kernel.Log[_delivered];
            await NextAsync();
            for (var i = 1; i < times; i++)
            {
                await HandAsync(recorded);
            }
        }
    }

    // --- what the end is compared by --------------------------------------------------------------------------------------

    /// <summary>Fails unless every item and location is costed to its newest movement.</summary>
    public void AssertNothingPending()
    {
        Assert.False(Behind, "Events are still undelivered.");
        CostingChecks.NothingPending(CostingChecks.Snapshot(_kernel, Company));
    }

    public string Costs() => CostsOf(_kernel.Streams(), _kernel.Journal.Select(e => e.Entry));

    /// <summary>
    /// The costs, to the cent, whatever batches they were reached by: per item and location the position, pool, layers and
    /// adjustment total; per costed line its actual cost, adjustment and takes; every account's balance per stock reference.
    /// Batch ranges, CA numbers and command ids are left out.
    /// </summary>
    public static string CostsOf(IReadOnlyDictionary<StreamId, StreamSnapshot> streams, IEnumerable<JournalEntry> journal) => KernelJson.Canonical(new
    {
        costs = streams.Where(s => s.Value.State is CostState)
            .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
            .Select(s => (Stream: s.Key.ToString(), State: (CostState)s.Value.State!))
            .Select(s => new { s.Stream, s.State.Position, s.State.PoolQuantity, s.State.PoolValue, s.State.Layers, s.State.AdjustmentTotal })
            .ToArray(),
        rows = streams.Where(s => s.Value.State is CostMovementRow)
            .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
            .Select(s => (Stream: s.Key.ToString(), Row: (CostMovementRow)s.Value.State!))
            .Select(s => new { s.Stream, s.Row.Kind, s.Row.Quantity, s.Row.Provisional, s.Row.Actual, s.Row.Adjustment, s.Row.Takes })
            .ToArray(),
        balances = journal.SelectMany(e => e.Lines).Where(l => l.Ledger is null)
            .GroupBy(l => (l.Account, Stock: l.Stock is { } r ? r.Item + "/" + r.Location : ""))
            .Select(g => new { g.Key.Account, g.Key.Stock, Amount = g.Sum(l => l.Amount.Amount) })
            .Where(b => b.Amount != 0m)
            .OrderBy(b => b.Account, StringComparer.Ordinal).ThenBy(b => b.Stock, StringComparer.Ordinal)
            .ToArray(),
    });

    /// <summary>The costs of the same documents, in the same order, by a fresh worker for every event.</summary>
    public static async Task<string> ReferenceAsync(params Command[] documents)
    {
        var reference = Start(freshWorkerPerEvent: true);
        foreach (var document in documents)
        {
            reference.Execute(document);
            await reference.DrainAsync();
        }

        reference.AssertNothingPending();
        return reference.Costs();
    }
}
