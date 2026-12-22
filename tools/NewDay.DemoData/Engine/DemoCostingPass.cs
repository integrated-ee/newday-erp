using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;

namespace NewDay.DemoData;

/// <summary>
/// The costing pass (docs/specs/demo-data.md 2.5, stage 2c, decision 24) on an in-process target: the product's own
/// <see cref="CostingWorker"/> and <see cref="ProductionCostingWorker"/>, as a server's hosted services run them, handed
/// the events of a stage's results in engine order (plan, step, event), each read back from the target's log so its
/// version, position, command id and commit time are the committed ones. The workers' kernel is the target's behind a
/// recorder: whatever their own commands newly commit is handed to both workers again, round after round, until a round
/// commits nothing (quiescence). Its commits carry the instant the engine gives (2.3).
/// </summary>
internal sealed class DemoCostingPass
{
    private readonly RecordingKernel _kernel;
    private readonly IKernelHistory _history;
    private readonly TenantId _tenant;
    private readonly DemoClock _clock;
    private readonly CostingWorker _costing;
    private readonly ProductionCostingWorker _production;

    public DemoCostingPass(IKernel kernel, ICommittedReads reads, IKernelHistory history, TenantId tenant, DemoClock clock, IExplainService explain)
    {
        _kernel = new RecordingKernel(kernel);
        _history = history;
        _tenant = tenant;
        _clock = clock;
        _costing = new CostingWorker(_kernel, reads, tenant);
        _production = new ProductionCostingWorker(_kernel, reads, tenant) { Explain = explain };
    }

    /// <summary>
    /// Whether a stage's results moved stock or wrote a cost inbox or production stream, so the pass runs after it. A
    /// duplicate (a resumed run) carries the stored events of its first commit, so the test above sees them too; it also
    /// runs the pass when they moved nothing, in case the run stopped between the stage and its pass. What the pass covers
    /// is read back from the log, and a pass over what was costed before commits nothing (a duplicate's period events are
    /// not handed on, see <see cref="RunAsync"/>).
    /// </summary>
    public static bool Needed(IEnumerable<ExecutionResult> results) =>
        results.Any(r => r.Duplicate || r.Events.Any(e => e.Event is StockMovementPosted
            || e.Stream.Category.StartsWith("inventory.cost", StringComparison.Ordinal)
            || e.Stream.Category.StartsWith("production", StringComparison.Ordinal)
            || e.Stream.Category.StartsWith("manufacturing", StringComparison.Ordinal)));

    /// <summary>
    /// Runs the pass to quiescence; null when it did, else <c>demo.costing-refused</c>. Once a round commits nothing, the
    /// production worker's period-end pass (<see cref="ProductionCostingWorker.SettleEndedPeriodsAsync(DateOnly, CancellationToken)"/>)
    /// runs with the stage day (2.5, #602): what it commits is handed to both workers like any other round, and it runs
    /// again after the next quiet round, until a call commits nothing.
    /// </summary>
    public async Task<TypedError?> RunAsync(IReadOnlyList<ExecutionResult> results, DateOnly day, DateTimeOffset instant, CancellationToken cancellationToken)
    {
        using var at = _clock.Set(instant);
        var commands = results.SelectMany(r => r.Steps.Select(s => s.Command.CommandId)).ToArray();
        var resumed = results.Where(r => r.Duplicate).SelectMany(r => r.Steps.Select(s => s.Command.CommandId)).ToHashSet();
        _kernel.Drain();
        var stale = await StaleProductionEventsAsync(commands, resumed, cancellationToken).ConfigureAwait(false);
        while (true)
        {
            if (await HandOnAsync(commands, resumed, stale, cancellationToken).ConfigureAwait(false) is { } refused)
            {
                return refused;
            }

            // The period-end pass: the ids are the close path's, so a month the close settled is a duplicate or not sent.
            var settled = await _production.SettleEndedPeriodsAsync(day, cancellationToken).ConfigureAwait(false);
            if (settled.FirstOrDefault(a => a.Outcome is CostBatchOutcome.Refused or CostBatchOutcome.PeriodNotOpen) is { } order)
            {
                return Refused(ProductionCostingWorker.Actor.Id, order.OrderNo, Describe(order.Error));
            }

            commands = [.. _kernel.Drain().SelectMany(r => r.Steps.Select(s => s.Command.CommandId))];
            if (commands.Length == 0)
            {
                return null;
            }
        }
    }

    /// <summary>Hands the commands' events to both workers, round after round, until a round commits nothing.</summary>
    private async Task<TypedError?> HandOnAsync(Guid[] commands, HashSet<Guid> resumed, HashSet<(StreamId Stream, long Version)> stale, CancellationToken cancellationToken)
    {
        while (commands.Length > 0)
        {
            var events = await ReadBackAsync(commands, cancellationToken).ConfigureAwait(false);
            using var pass = _production.BeginPass(); // Everything the round hands on is committed.
            foreach (var recorded in events)
            {
                if (resumed.Contains(recorded.CommandId) && recorded.Event is PeriodOpened or PeriodSoftClosed or PeriodReopened)
                {
                    // A resumed run's earlier pass: a period event makes the workers retry everything pending, which would
                    // cost a later day's movements at this pass's instant. Its pass ran before; only the movements matter.
                    continue;
                }

                IReadOnlyList<CostBatchAttempt> attempts;
                try
                {
                    attempts = await _costing.HandleAsync(recorded, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e) when (FailedItem(e) is { } failed)
                {
                    return Refused(CostingWorker.Actor.Id, $"{failed.ItemNo} {failed.LocationCode}", failed.InnerException?.Message ?? failed.Message);
                }

                if (attempts.FirstOrDefault(a => a.Outcome is CostBatchOutcome.Refused or CostBatchOutcome.PeriodNotOpen) is { } refused)
                {
                    return Refused(CostingWorker.Actor.Id, $"{refused.ItemNo} {refused.LocationCode}", Describe(refused.Error));
                }

                if (stale.Contains((recorded.Stream, recorded.Version)))
                {
                    continue;
                }

                var before = _kernel.Count;
                var production = await _production.HandleAsync(recorded, cancellationToken).ConfigureAwait(false);
                foreach (var committed in _kernel.After(before))
                {
                    // The stock streams it sent notices to: the next event of each finds them, whichever event it is, so the
                    // commands and their order do not depend on what the costing worker remembers.
                    _costing.ForgetCaughtUp(committed);
                }

                if (production.FirstOrDefault(a => a.Outcome is CostBatchOutcome.Refused or CostBatchOutcome.PeriodNotOpen) is { } order)
                {
                    return Refused(ProductionCostingWorker.Actor.Id, order.OrderNo, Describe(order.Error));
                }
            }

            commands = [.. _kernel.Drain().SelectMany(r => r.Steps.Select(s => s.Command.CommandId))];
        }

        return null;
    }

    /// <summary>
    /// A resumed run's production-order events whose order moved on in a later stage (DD120): that later stage ran, so this
    /// stage's pass ran before it in the first run. The production worker costs an order up to its newest posting, so handing
    /// it the event again would cost the later stage's postings at this pass's instant; it is not handed on. An order with
    /// nothing later is handed on: its pass may not have run (the run stopped between the stage and its pass), and a pass
    /// over what was costed before commits nothing.
    /// </summary>
    private async Task<HashSet<(StreamId Stream, long Version)>> StaleProductionEventsAsync(IReadOnlyList<Guid> commands, HashSet<Guid> resumed, CancellationToken cancellationToken)
    {
        var stale = new HashSet<(StreamId Stream, long Version)>();
        if (resumed.Count == 0)
        {
            return stale;
        }

        var events = (await ReadBackAsync([.. commands.Where(resumed.Contains)], cancellationToken).ConfigureAwait(false))
            .Where(e => e.Stream.Category == ProductionStreams.OrderCategory)
            .ToArray();
        if (events.Length == 0)
        {
            return stale;
        }

        var mine = commands.ToHashSet();
        var streams = events.Select(e => e.Stream).Distinct().ToArray();
        var newest = (await _history.ReadStreamsAsync(_tenant, streams, cancellationToken).ConfigureAwait(false))
            .Where(e => !mine.Contains(e.CommandId))
            .GroupBy(e => e.Stream)
            .ToDictionary(g => g.Key, g => g.Max(e => e.Version));
        foreach (var e in events)
        {
            if (newest.TryGetValue(e.Stream, out var later) && later > e.Version)
            {
                stale.Add((e.Stream, e.Version));
            }
        }

        return stale;
    }

    /// <summary>The committed events of the commands, in the commands' order and, within one, in log order.</summary>
    private async Task<IReadOnlyList<RecordedEvent>> ReadBackAsync(IReadOnlyList<Guid> commands, CancellationToken cancellationToken)
    {
        var found = new List<RecordedEvent>();
        foreach (var chunk in commands.Distinct().Chunk(500))
        {
            found.AddRange(await _history.FindEventsAsync(_tenant, chunk, cancellationToken).ConfigureAwait(false));
        }

        var byCommand = found.GroupBy(e => e.CommandId).ToDictionary(g => g.Key, g => g.OrderBy(e => e.Position).ToArray());
        var seen = new HashSet<Guid>();
        return [.. commands.Where(seen.Add).SelectMany(c => byCommand.TryGetValue(c, out var events) ? events : [])];
    }

    /// <summary>The item and location that failed; the first when several items of one event did, which the worker throws together (#927).</summary>
    private static CostingFailedException? FailedItem(Exception thrown) =>
        thrown as CostingFailedException ?? (thrown as AggregateException)?.InnerExceptions.OfType<CostingFailedException>().FirstOrDefault();

    private static string Describe(TypedError? error) => error is null ? "refused" : $"{error.Code} {error.Field} {error.Rule}: {error.Message}";

    private static TypedError Refused(string worker, string subject, string errors) => new(
        "demo.costing-refused",
        "A costing worker's command was refused; the run stops so that no period closes with uncosted stock. Run again to resume.",
        rule: "costing-commits",
        args: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["worker"] = worker,
            ["subject"] = subject,
            ["errors"] = errors,
        });

    /// <summary>The target's kernel, keeping every result the workers' commands newly commit (duplicates are not new).</summary>
    private sealed class RecordingKernel(IKernel inner) : IKernel
    {
        private readonly Lock _gate = new();
        private readonly List<ExecutionResult> _committed = [];

        public async Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
        {
            var result = await inner.ExecuteAsync(context, plan, cancellationToken).ConfigureAwait(false);
            if (result is { Committed: true, Duplicate: false })
            {
                lock (_gate)
                {
                    _committed.Add(result);
                }
            }

            return result;
        }

        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            inner.SimulateAsync(context, plan, cancellationToken);

        /// <summary>How many results are kept now.</summary>
        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _committed.Count;
                }
            }
        }

        /// <summary>The kept results after the first <paramref name="count"/>, in commit order; they stay kept.</summary>
        public ExecutionResult[] After(int count)
        {
            lock (_gate)
            {
                return [.. _committed.Skip(count)];
            }
        }

        /// <summary>What committed since the last call, in commit order.</summary>
        public ExecutionResult[] Drain()
        {
            lock (_gate)
            {
                var taken = _committed.ToArray();
                _committed.Clear();
                return taken;
            }
        }
    }
}
