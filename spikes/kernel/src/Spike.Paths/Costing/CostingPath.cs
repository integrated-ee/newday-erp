using System.Diagnostics;
using System.Globalization;
using Spike.Harness;
using Spike.Model;
using Spike.Paths.OwnTables;

namespace Spike.Paths.Costing;

/// <summary>
/// Q3 on the own-tables path: FIFO costing with the costing split (<see cref="CostingMode.Deferred"/>,
/// a shipment posts at a provisional cost and the <see cref="CostingWorker"/> assigns FIFO layers
/// during the run) or without it (<see cref="CostingMode.Inline"/>, a shipment consumes FIFO layers
/// when it posts). Everything else is the own-tables path: the same two-phase executor, locks,
/// subscriber and checks.
/// <para>After a run it waits for the worker to catch up (cost pending clears), then checks the
/// own-tables invariants, the costing invariants (<see cref="CostingChecks"/>) and that running
/// cost adjustment again changes nothing.</para>
/// </summary>
public sealed class CostingPath : IPostingPath
{
    public static readonly TimeSpan DefaultCatchUpTimeout = TimeSpan.FromSeconds(120);
    public const string PendingCleared = "Cost pending cleared after the run (the costing worker caught up)";
    public const string Idempotent = "Running cost adjustment again changes nothing";

    private readonly CostingMode _mode;
    private readonly HotStreams _hotStreams;
    private readonly Sabotage _sabotage;
    private readonly TimeSpan _catchUpTimeout;
    private readonly TimeSpan _pollInterval;
    private readonly OwnTablesPath _inner;
    private CostingWorker? _worker;

    private readonly bool _workerAfterLoad;

    /// <param name="mode">With the costing split or without it.</param>
    /// <param name="hotStreams">As for <see cref="OwnTablesPath"/>: <see cref="HotStreams.LockFirst"/> is the plan's fallback for hot streams.</param>
    /// <param name="workerAfterLoad">The worker starts only when the load stops, to measure how fast it works off a backlog.</param>
    public CostingPath(CostingMode mode = CostingMode.Deferred, HotStreams hotStreams = HotStreams.Optimistic, bool workerAfterLoad = false)
        : this(mode, Sabotage.None, hotStreams: hotStreams, workerAfterLoad: workerAfterLoad) { }

    /// <summary>For tests: a broken variant, a shorter wait for the worker, or another worker poll interval.</summary>
    internal CostingPath(CostingMode mode, Sabotage sabotage, TimeSpan? catchUpTimeout = null, TimeSpan? workerPollInterval = null,
        HotStreams hotStreams = HotStreams.Optimistic, bool workerAfterLoad = false)
    {
        _mode = mode;
        _hotStreams = hotStreams;
        _workerAfterLoad = workerAfterLoad;
        _sabotage = sabotage;
        _catchUpTimeout = catchUpTimeout ?? DefaultCatchUpTimeout;
        _pollInterval = workerPollInterval ?? CostingWorker.DefaultPollInterval;
        _inner = new OwnTablesPath(hotStreams, sabotage, new OwnTablesVariant(
            Name, new CostingHandlers(mode, sabotage), CostingSchema.CreateAsync, CostingHandlers.ApplyEvent, CostingSchema.ValueOnHandSql));
    }

    public string Name => _mode switch
    {
        CostingMode.Deferred => "own-tables-costing",
        CostingMode.DeferredOnStockRow => "own-tables-costing-rowlock",
        _ => "own-tables-fifo-inline",
    } + (_hotStreams == HotStreams.LockFirst ? "-hotlock" : "") + (_workerAfterLoad ? "-worker-after-load" : "");

    internal OwnTablesPath Inner => _inner;
    internal CostingWorker? Worker => _worker;

    public async Task InitializeAsync(string connectionString, SeedData seed, RunContext context, CancellationToken ct)
    {
        await _inner.InitializeAsync(connectionString, seed, context, ct).ConfigureAwait(false);
        if (_mode != CostingMode.Inline)
        {
            _worker = new CostingWorker(_inner, _sabotage, _pollInterval);
            if (!_workerAfterLoad) _worker.Start();
        }
    }

    public Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct) => _inner.ExecuteAsync(command, ct);

    /// <summary>Movements waiting for their actual cost right now.</summary>
    internal async Task<long> PendingMovementsAsync(CancellationToken ct)
    {
        await using var conn = await _inner.Db.OpenConnectionAsync(ct).ConfigureAwait(false);
        return await CostingChecks.PendingMovementsAsync(conn, ct).ConfigureAwait(false);
    }

    public async Task<VerificationReport> VerifyAsync(RunLedger ledger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        // The primary streams have finished: from here on, how long until every cost is assigned.
        var catchUp = Stopwatch.StartNew();
        var pendingAtEnd = await PendingMovementsAsync(ct).ConfigureAwait(false);
        if (_workerAfterLoad) _worker?.Start();
        var pending = pendingAtEnd;
        while (pending > 0 && catchUp.Elapsed < _catchUpTimeout && _worker?.Fatal is null)
        {
            await Task.Delay(20, ct).ConfigureAwait(false);
            pending = await PendingMovementsAsync(ct).ConfigureAwait(false);
        }
        var caughtUpMs = catchUp.Elapsed.TotalMilliseconds;
        if (_worker is not null) await _worker.StopAsync().ConfigureAwait(false);

        var caughtUp = pending == 0 && _worker?.Fatal is null;
        var checks = new List<Check>
        {
            new(PendingCleared, caughtUp,
                string.Create(CultureInfo.InvariantCulture, $"{pendingAtEnd} movements pending when the load stopped, {pending} after {caughtUpMs:0} ms")
                + (_worker?.Fatal is { } fatal ? $"; worker stopped by {fatal.GetType().Name}: {fatal.Message}" : "")),
        };
        checks.AddRange((await _inner.VerifyAsync(ledger, ct).ConfigureAwait(false)).Checks);
        await using (var conn = await _inner.Db.OpenConnectionAsync(ct).ConfigureAwait(false))
            checks.AddRange(await CostingChecks.RunAsync(conn, ct).ConfigureAwait(false));
        // Measured before the idempotency check re-sends commands, which must not count.
        var statistics = Statistics(pendingAtEnd, caughtUp ? caughtUpMs : null);
        // Last, because with a broken guard it does change things.
        _inner.RecordMetrics = false;
        checks.Add(await IdempotencyCheckAsync(ledger, ct).ConfigureAwait(false));
        checks.Add(statistics);
        return new VerificationReport(checks);
    }

    /// <summary>
    /// Sends the cost adjustment again: every batch the worker committed, the same movements again
    /// with other batch boundaries (as a restarted worker that lost its place would), and a fresh
    /// worker pass. Then every inventory command the harness committed, again. Nothing may change.
    /// </summary>
    private async Task<Check> IdempotencyCheckAsync(RunLedger ledger, CancellationToken ct)
    {
        await using var conn = await _inner.Db.OpenConnectionAsync(ct).ConfigureAwait(false);
        var before = await CostingChecks.FingerprintAsync(conn, ct).ConfigureAwait(false);
        var unexpected = new List<string>();
        var notAsExpected = 0;
        async Task Resend(Command c, Func<CommandOutcome, bool> ok, string what)
        {
            CommandOutcome o;
            try
            {
                o = await _inner.ExecuteAsync(c, ct).ConfigureAwait(false);
            }
            catch (CostingException e)
            {
                o = CommandOutcome.Failed(e.Code);
            }
            catch (Npgsql.PostgresException e)
            {
                o = CommandOutcome.Failed($"exception:{e.SqlState} {e.ConstraintName}");
            }
            if (ok(o)) return;
            notAsExpected++;
            if (unexpected.Count < 3) unexpected.Add($"{what} {c.Kind} {c.CommandId}: {o.Status} {o.ErrorCode}");
        }

        int resent = 0, rebatched = 0, freshBatches = 0, commands = 0;
        if (_worker is not null)
        {
            var committed = _worker.Committed.OrderBy(b => b.ItemId).ThenBy(b => b.LocationId).ThenBy(b => b.FromVersion).ToList();
            foreach (var batch in committed)
            {
                await Resend(batch, o => o.Duplicate, "resent batch").ConfigureAwait(false);
                resent++;
            }
            // Per item and location, movements an applied batch already costed, sent as a new batch
            // (a worker that lost its place): from the first batch with a receipt, up to and including
            // that receipt (it would add a layer); without receipts, the last batch's first movement.
            foreach (var group in committed.GroupBy(b => (b.ItemId, b.LocationId)))
            {
                var source = group.FirstOrDefault(b => b.Movements.Any(m => m.Inbound)) ?? group.Last();
                var firstReceipt = source.Movements.ToList().FindIndex(m => m.Inbound);
                var movements = source.Movements.Take(firstReceipt >= 0 ? firstReceipt + 1 : 1).ToList();
                var again = new ApplyCost(CostingWorker.BatchId(source.ItemId, source.LocationId, source.FromVersion, source.FromVersion + movements.Count, "rerun"),
                    source.ItemId, source.LocationId, source.FromVersion, movements);
                await Resend(again, o => o.ErrorCode == "cost.stale-batch", "re-batched").ConfigureAwait(false);
                rebatched++;
            }
            var fresh = new CostingWorker(_inner, Sabotage.None, _pollInterval);
            await using (fresh.ConfigureAwait(false))
            {
                await fresh.PassAsync(ct).ConfigureAwait(false);
                freshBatches = (int)fresh.Batches + fresh.Failures.Values.Sum(v => (int)v);
            }
        }
        foreach (var r in ledger.Commands.Values.Where(r => r.Status == CommandStatus.Committed && r.Command is PostShipment or PostReceipt).Take(500))
        {
            await Resend(r.Command, o => o.Duplicate, "resent").ConfigureAwait(false);
            commands++;
        }

        var after = await CostingChecks.FingerprintAsync(conn, ct).ConfigureAwait(false);
        return new(Idempotent, before == after && notAsExpected == 0 && freshBatches == 0,
            $"{resent} worker batches resent, {rebatched} re-batched, a fresh worker pass sent {freshBatches} batches, {commands} inventory commands resent; "
            + $"{notAsExpected} not answered as duplicate or stale; state {(before == after ? "unchanged" : $"changed from [{before}] to [{after}]")}"
            + (unexpected.Count > 0 ? " — e.g. " + string.Join("; ", unexpected) : ""));
    }

    /// <summary>Q3 measures the harness cannot see, as an always-passing check.</summary>
    private Check Statistics(long pendingAtEnd, double? caughtUpMs)
    {
        static string S(Summary s) => string.Create(CultureInfo.InvariantCulture, $"p50/p95/p99/max {s.P50:0.0}/{s.P95:0.0}/{s.P99:0.0}/{s.Max:0.0} ms over {s.Count}");
        var ship = _inner.LockTimes("inventory.post-shipment");
        var receive = _inner.LockTimes("inventory.post-receipt");
        var apply = _inner.LockTimes("worker.cost-apply");
        var detail = $"mode {_mode}; shipment lock wait {S(ship.Wait)}, hold {S(ship.Hold)}; receipt lock wait {S(receive.Wait)}, hold {S(receive.Hold)}";
        if (_worker is { } w)
        {
            var backlog = w.Backlog.Summarize();
            var caught = caughtUpMs is { } ms ? string.Create(CultureInfo.InvariantCulture, $"caught up {ms:0} ms later") : "NOT caught up";
            detail += string.Create(CultureInfo.InvariantCulture,
                $"; worker (poll {w.PollInterval.TotalMilliseconds:0} ms): {w.Batches} batches, {w.Movements} movements ({(w.Batches > 0 ? (double)w.Movements / w.Batches : 0):0.0} per batch), "
                + $"lag {S(w.LagMs.Summarize())}, movements read per batch p95/max {backlog.P95:0}/{backlog.Max:0}, "
                + $"batch lock wait {S(apply.Wait)}, hold {S(apply.Hold)}, "
                + $"{pendingAtEnd} movements pending when the load stopped, {caught}, "
                + $"failures {(w.Failures.IsEmpty ? "none" : string.Join(", ", w.Failures.Select(f => $"{f.Key} {f.Value}")))}, {w.PollErrors} poll errors");
        }
        return new("Info: costing statistics", true, detail);
    }

    public async ValueTask DisposeAsync()
    {
        if (_worker is not null) await _worker.DisposeAsync().ConfigureAwait(false);
        await _inner.DisposeAsync().ConfigureAwait(false);
    }
}
