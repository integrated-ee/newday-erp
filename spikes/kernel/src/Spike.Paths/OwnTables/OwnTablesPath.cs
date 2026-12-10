using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using Spike.Harness;
using Spike.Model;

namespace Spike.Paths.OwnTables;

public enum HotStreams
{
    /// <summary>Every command runs two-phase; a conflict reruns it.</summary>
    Optimistic,

    /// <summary>
    /// The plan's fallback: a command that touches a stream which had a read-set conflict in the
    /// last <see cref="OwnTablesPath.HotForMs"/> ms takes its locks first and reads inside the
    /// commit transaction, so it cannot conflict. Other commands stay two-phase.
    /// </summary>
    LockFirst,
}

/// <summary>
/// Q1/Q2/Q4/Q5 on plain Npgsql tables. Documents, postings and settlements are event-sourced:
/// each command appends events, updates the validation projections, writes balanced journal lines
/// and an outbox row in one transaction.
/// <para><b>Phase 1</b> runs the pure handler on a REPEATABLE READ snapshot outside any write
/// transaction and keeps what it read, row by row (<see cref="Snapshot"/>).</para>
/// <para><b>Phase 2</b> opens a short READ COMMITTED transaction and, in one round trip, takes an
/// advisory lock per stream it reads (shared) or writes (exclusive) in a fixed order, claims the
/// command id, reads the same rows again and draws the invoice number. If a row's version (or a
/// read-mostly value) changed, the whole command reruns. Otherwise it writes and commits.</para>
/// <para>Locks are advisory, not row locks, because an advisory lock does not assign a transaction
/// id: a transaction gets its id at its first write, which comes after it holds every lock (checked
/// on every command). So when two transactions lock a common stream or series and at least one
/// writes it, the one that commits first has the lower id, and the subscriber, which delivers in
/// transaction-id order below the high-water mark, sees them in commit order. Transactions with no
/// common written stream may be delivered in id order rather than commit order; neither can have
/// read the other's writes. Every kernel writer takes these locks, which is what makes them
/// sufficient: only the kernel writes rows.</para>
/// </summary>
public sealed class OwnTablesPath(HotStreams hotStreams = HotStreams.Optimistic) : IPostingPath
{
    public const long HotForMs = 10_000;
    public const string Unbalanced = "ledger.unbalanced";
    private const int MaxRetries = 100;
    private const string ClaimSql = "INSERT INTO command_log (command_id, kind) VALUES ($1, $2) ON CONFLICT DO NOTHING RETURNING 1";

    private readonly Sabotage _sabotage;
    private readonly OwnTablesVariant? _variant;
    private NpgsqlDataSource? _db;
    private string _connectionString = "";
    private SeedData? _seed;
    private RunContext _context = new(NoFaults.Instance, new PathMetrics());
    private EventSubscriber? _subscriber;

    private readonly ConcurrentDictionary<long, long> _hotUntil = new();
    private readonly ConcurrentDictionary<RowKind, long> _conflicts = new();
    private readonly SampleSet _phase1Ms = new();
    private readonly SampleSet _lockWaitMs = new();
    private readonly SampleSet _lockHoldMs = new();
    private readonly ConcurrentDictionary<string, (SampleSet Wait, SampleSet Hold)> _locksByKind = new(StringComparer.Ordinal);
    private long _lockFirstCommands;

    /// <summary>For tests: a path broken in the given ways, to prove the checks catch it.</summary>
    internal OwnTablesPath(HotStreams hotStreams, Sabotage sabotage) : this(hotStreams) => _sabotage = sabotage;

    /// <summary>A variant with its own handlers and schema additions (e.g. the costing split), optionally broken for tests.</summary>
    internal OwnTablesPath(HotStreams hotStreams, Sabotage sabotage, OwnTablesVariant variant) : this(hotStreams, sabotage) => _variant = variant;

    public string Name => _variant?.Name ?? (hotStreams == HotStreams.Optimistic ? "own-tables" : "own-tables-hotlock");

    private ICommandHandlers CommandHandlers => _variant?.Handlers ?? DefaultHandlers.Instance;

    internal NpgsqlDataSource Db => _db ?? throw new InvalidOperationException("Not initialized");
    internal SeedData Seed => _seed ?? throw new InvalidOperationException("Not initialized");

    /// <summary>
    /// False while a check re-sends commands after the run, so they do not count in the lock and
    /// hot-row statistics the run is measured by.
    /// </summary>
    internal bool RecordMetrics { get; set; } = true;

    /// <summary>Lock wait (request to grant, server clock) and hold of every attempt that got its locks, by command kind.</summary>
    internal (Summary Wait, Summary Hold) LockTimes(string kind) =>
        _locksByKind.TryGetValue(kind, out var s) ? (s.Wait.Summarize(), s.Hold.Summarize()) : (new SampleSet().Summarize(), new SampleSet().Summarize());

    /// <summary>Read-set conflicts so far, by kind of row that changed.</summary>
    internal IReadOnlyDictionary<RowKind, long> Conflicts => _conflicts;

    /// <summary>For tests: runs between phase 1 and phase 2 of every attempt, to change data in between.</summary>
    internal Func<Command, Task>? BetweenPhases { get; set; }

    /// <summary>Commands that took their locks before reading because a stream they touch was hot.</summary>
    internal long LockFirstCommands => Interlocked.Read(ref _lockFirstCommands);

    public async Task InitializeAsync(string connectionString, SeedData seed, RunContext context, CancellationToken ct)
    {
        _connectionString = connectionString;
        _seed = seed;
        _context = context;
        _db = NpgsqlDataSource.Create(connectionString);
        await using (var conn = await _db.OpenConnectionAsync(ct).ConfigureAwait(false))
        {
            await OwnTablesSchema.CreateAsync(conn, seed, ct).ConfigureAwait(false);
            if (_variant is not null) await _variant.ExtendSchema(conn, seed, ct).ConfigureAwait(false);
        }
        _subscriber = await EventSubscriber.StartAsync(_db, context.Metrics, ct, _variant?.ApplyEvent).ConfigureAwait(false);
    }

    public Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct) => RunAsync(command, null, null, simulate: false, ct);

    /// <summary>
    /// Commits a command with <paramref name="stages"/> (hooks and policy) between reading its state
    /// and its handler, the way the kernel will run every command. <paramref name="trace"/> gets the
    /// time of each step of the last attempt.
    /// </summary>
    internal Task<CommandOutcome> ExecuteAsync(Command command, ICommandStages stages, CommandTrace trace, CancellationToken ct) =>
        RunAsync(command, stages, trace, simulate: false, ct);

    /// <summary>
    /// Q8, simulate: the same code path as <see cref="ExecuteAsync(Command, ICommandStages, CommandTrace, CancellationToken)"/>
    /// (phase 1, hooks and policy, handler, phase 2 with locks, read-set check, number draw and writes),
    /// but instead of COMMIT it runs the deferred checks (<c>SET CONSTRAINTS ALL IMMEDIATE</c>, so an
    /// unbalanced entry is refused exactly as at COMMIT) and rolls back. No row it wrote stays; what does
    /// stay is harmless: sequence values it drew (event, entry and outbox ids, never invoice numbers) and
    /// this path's in-memory statistics, including the hot-stream marks a conflict sets.
    /// </summary>
    internal Task<CommandOutcome> SimulateAsync(Command command, ICommandStages? stages, CommandTrace trace, CancellationToken ct) =>
        RunAsync(command, stages, trace, simulate: true, ct);

    private async Task<CommandOutcome> RunAsync(Command command, ICommandStages? stages, CommandTrace? trace, bool simulate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await ExecuteOnce(command, attempt, stages, trace, simulate, ct).ConfigureAwait(false);
            }
            catch (InjectedFaultException f)
            {
                return CommandOutcome.Failed(CommandOutcome.InjectedPrefix + f.Kind, attempt);
            }
            catch (ReadSetConflictException c)
            {
                foreach (var read in c.Changed)
                {
                    _conflicts.AddOrUpdate(read.Kind, 1, (_, n) => n + 1);
                    _hotUntil[LockKeys.Of(read.LockName)] = Environment.TickCount64 + HotForMs;
                }
                if (attempt >= MaxRetries) return CommandOutcome.Failed("conflict.retries-exhausted", attempt);
                _context.Metrics.RecordRetry();
            }
            catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected && attempt < MaxRetries)
            {
                _context.Metrics.RecordRetry();
            }
            catch (PostgresException e) when (e is { SqlState: PostgresErrorCodes.CheckViolation, ConstraintName: OwnTablesSchema.BalancedConstraint })
            {
                return CommandOutcome.Failed(Unbalanced, attempt);   // refused at COMMIT by the deferred trigger
            }
        }
    }

    private async Task<CommandOutcome> ExecuteOnce(Command command, int attempt, ICommandStages? stages, CommandTrace? trace, bool simulate, CancellationToken ct)
    {
        var handlers = CommandHandlers;
        // Rows the hooks read (e.g. the customer a validator plugin reads) join the handler's read
        // set: phase 1 reads them on the same snapshot and phase 2 checks them under their locks.
        IReadOnlyList<Read> reads = stages is null
            ? handlers.Plan(command, _seed!.Locations)
            : [.. handlers.Plan(command, _seed!.Locations), .. stages.Reads(command)];
        trace?.Reset(attempt);

        // Hooks and policy run on the same state as the handler, before it; a refusal is a decision.
        Decision Decide(Snapshot s)
        {
            var t = Stopwatch.StartNew();
            var refusal = stages?.Run(command, s);
            var decided = refusal is null ? handlers.Decide(command, s) : Decision.Refuse(refusal);
            if (trace is not null) trace.DecideMs = t.Elapsed.TotalMilliseconds;
            return decided;
        }
        var locks = Locks(handlers, command, reads);
        var lockFirst = hotStreams == HotStreams.LockFirst && locks.Any(l => IsHot(l.Key));
        if (lockFirst) Interlocked.Increment(ref _lockFirstCommands);

        await using var conn = await _db!.OpenConnectionAsync(ct).ConfigureAwait(false);

        // Phase 1: decide on a snapshot, outside any write transaction. Lock-first commands skip
        // it and decide on what phase 2 reads under their locks.
        Snapshot? phase1 = null;
        Decision? decision = null;
        if (!lockFirst)
        {
            var p1 = Stopwatch.StartNew();
            phase1 = await ReadSnapshot(conn, reads, ct).ConfigureAwait(false);
            if (trace is not null) trace.Phase1ReadMs = p1.Elapsed.TotalMilliseconds;
            decision = Decide(phase1);
            _phase1Ms.Add(p1.Elapsed.TotalMilliseconds);
            if (BetweenPhases is { } between) await between(command).ConfigureAwait(false);
        }

        // Phase 2, first round trip: locks in key order (so commands cannot deadlock), a check that
        // the transaction has no id yet, the command id claim, the reads again, and the next number
        // of the series (its lock is among the locks). Each slot is the index of a command's result.
        var p2 = Stopwatch.StartNew();
        double? lockWaitMs = null;
        try
        {
            await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            var series = decision?.Refusal is null ? handlers.Series(command) : null;
            var batch = new List<NpgsqlBatchCommand>();
            int Add(NpgsqlBatchCommand c)
            {
                batch.Add(c);
                return batch.Count - 1;
            }
            var claimFirst = _sabotage.HasFlag(Sabotage.ClaimBeforeLocks);
            IReadOnlyList<object?[]>? claimed = null;
            if (claimFirst)
            {
                claimed = (await Sql.QueryAsync(conn, tx, [Sql.Command(ClaimSql, command.CommandId, command.Kind)], ct).ConfigureAwait(false))[0];
                await Task.Delay(Random.Shared.Next(3), ct).ConfigureAwait(false);
            }
            var claimSlot = -1;
            var requestedSlot = Add(Sql.Command("SELECT clock_timestamp()"));
            foreach (var l in locks)
                Add(Sql.Command(l.Exclusive ? "SELECT 1 FROM pg_advisory_xact_lock($1)" : "SELECT 1 FROM pg_advisory_xact_lock_shared($1)", l.Key));
            var grantedSlot = Add(Sql.Command("SELECT clock_timestamp(), pg_current_xact_id_if_assigned() IS NULL"));
            if (!claimFirst) claimSlot = Add(Sql.Command(ClaimSql, command.CommandId, command.Kind));
            var readSlots = reads.Select(r => Add(r.ToCommand())).ToList();
            var numberSlot = series is null ? -1 : Add(Sql.Command("UPDATE number_series SET next_no = next_no + 1 WHERE code = $1 RETURNING next_no - 1", series));

            var batchTime = Stopwatch.StartNew();
            var results = await Sql.QueryAsync(conn, tx, batch, ct).ConfigureAwait(false);
            if (trace is not null) trace.Phase2ReadMs = batchTime.Elapsed.TotalMilliseconds;
            if (command is PostShipment or RunCostAdjustment or PostReceipt && RecordMetrics) _context.Metrics.HotRowStatementMs.Add(batchTime.Elapsed.TotalMilliseconds);
            var granted = results[grantedSlot].Single();
            lockWaitMs = ((DateTime)granted[0]! - (DateTime)results[requestedSlot].Single()[0]!).TotalMilliseconds;
            if (granted[1] is not true && !claimFirst)
                throw new InvalidOperationException("The transaction had an id before it held its locks; delivery order would not follow commit order");

            if ((claimed ?? results[claimSlot]).Count == 0) return CommandOutcome.Dup();   // disposing tx rolls back
            var current = new Snapshot(reads.Select((r, i) => new ReadResult(r, results[readSlots[i]].SingleOrDefault())).ToList());
            if (phase1 is null) decision = Decide(current);
            else if (phase1.ChangedIn(current) is { Count: > 0 } changed) throw new ReadSetConflictException(changed);
            if (decision!.Refusal is { } refusal) return CommandOutcome.Failed(refusal, attempt);

            long? number = numberSlot < 0 ? null : (long)results[numberSlot].Single()[0]!;
            if (number is not null && !simulate && _context.Faults.Decide(FaultPoint.AfterNumberDrawn, command.CommandId) is { } fault)
                await FaultActions.ApplyAsync(fault, conn, tx, _context, _connectionString, ct).ConfigureAwait(false);

            // Second round trip: projections, journal entry, events, outbox. Then COMMIT, where the
            // deferred trigger checks the entry balances.
            var write = Stopwatch.StartNew();
            await Write(conn, tx, command, decision, series, number, _sabotage, ct).ConfigureAwait(false);
            if (trace is not null)
            {
                trace.WriteMs = write.Elapsed.TotalMilliseconds;
                trace.Number = number;
                trace.JournalLines = decision.Lines.Count;
                trace.Events = decision.Events.Count;
                trace.Digest = Digest(decision);
            }

            if (simulate)
            {
                // The deferred checks run now, as they would at COMMIT (an unbalanced entry is refused
                // here), and then everything is undone: the claim, the number, the rows, the events.
                var finish = Stopwatch.StartNew();
                await using (var check = new NpgsqlCommand("SET CONSTRAINTS ALL IMMEDIATE", conn, tx))
                    await check.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                if (trace is not null) trace.FinishMs = finish.Elapsed.TotalMilliseconds;
                return CommandOutcome.Ok(attempt);
            }

            var commitTime = Stopwatch.StartNew();
            var replyLost = _context.Faults.Decide(FaultPoint.AtCommit, command.CommandId) == FaultKind.CommitReplyLost;
            if (replyLost) FaultActions.ArmCommitReplyLost(conn, _context);
            try
            {
                await tx.CommitAsync(ct).ConfigureAwait(false);
                if (trace is not null) trace.FinishMs = commitTime.Elapsed.TotalMilliseconds;
            }
            catch (NpgsqlException e) when (BaselinePath.IsAmbiguousCommitFailure(e))
            {
                return CommandOutcome.Unknown(replyLost ? CommandOutcome.InjectedPrefix + FaultKind.CommitReplyLost : CommandOutcome.CommitOutcomeUnknown, attempt);
            }
            return CommandOutcome.Ok(attempt);
        }
        finally
        {
            // Every attempt that got its locks, whatever the outcome: wait (server clock, request to
            // grant) and hold (the rest of phase 2 on the client clock).
            if (lockWaitMs is { } wait && RecordMetrics)
            {
                var hold = Math.Max(0, p2.Elapsed.TotalMilliseconds - wait);
                _lockWaitMs.Add(wait);
                _lockHoldMs.Add(hold);
                var byKind = _locksByKind.GetOrAdd(command.Kind, _ => (new SampleSet(), new SampleSet()));
                byKind.Wait.Add(wait);
                byKind.Hold.Add(hold);
            }
        }
    }

    /// <summary>
    /// What a decision posts, apart from the number: every journal line and every event (stream,
    /// version, type, payload with the number still unset), hashed, so a simulate can be compared
    /// with the commit that follows it.
    /// </summary>
    private static string Digest(Decision d)
    {
        var text = new System.Text.StringBuilder();
        foreach (var l in d.Lines) text.Append(CultureInfo.InvariantCulture, $"L|{l.Account}|{l.Amount}|{l.Dimensions.Department}|{l.Dimensions.Project}\n");
        foreach (var e in d.Events) text.Append(CultureInfo.InvariantCulture, $"E|{e.StreamId}|{e.Version}|{e.Type}|{JsonSerializer.Serialize(e.Data, e.Data.GetType(), EventJson.Options)}\n");
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.ToString())));
    }

    private bool IsHot(long key) => _hotUntil.TryGetValue(key, out var until) && until > Environment.TickCount64;

    /// <summary>One lock per stream read or written, exclusive if written, in key order.</summary>
    internal static List<(long Key, bool Exclusive)> Locks(Command command, IReadOnlyList<Read> reads) =>
        Locks(DefaultHandlers.Instance, command, reads);

    /// <summary>One lock per stream read or written, exclusive if written, in key order, for a variant's handlers.</summary>
    private static List<(long Key, bool Exclusive)> Locks(ICommandHandlers handlers, Command command, IReadOnlyList<Read> reads) =>
        reads.Select(r => (Name: r.LockName, Exclusive: r.ForWrite))
            .Concat(handlers.WriteOnlyLocks(command).Select(n => (Name: n, Exclusive: true)))
            .GroupBy(l => LockKeys.Of(l.Name))
            .Select(g => (Key: g.Key, Exclusive: g.Any(l => l.Exclusive)))
            .OrderBy(l => l.Key)
            .ToList();

    /// <summary>Phase 1 reads. One statement sees one snapshot; several share a REPEATABLE READ transaction.</summary>
    private static async Task<Snapshot> ReadSnapshot(NpgsqlConnection conn, IReadOnlyList<Read> reads, CancellationToken ct)
    {
        if (reads.Count == 0) return Snapshot.Empty;
        await using var tx = reads.Count > 1 ? await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct).ConfigureAwait(false) : null;
        var rows = await Sql.QueryAsync(conn, tx, reads.Select(r => r.ToCommand()).ToList(), ct).ConfigureAwait(false);
        if (tx is not null) await tx.CommitAsync(ct).ConfigureAwait(false);
        return new Snapshot(reads.Select((r, i) => new ReadResult(r, rows[i].SingleOrDefault())).ToList());
    }

    private static async Task Write(NpgsqlConnection conn, NpgsqlTransaction tx, Command command, Decision d, string? series, long? number,
        Sabotage sabotage, CancellationToken ct)
    {
        await using var batch = new NpgsqlBatch(conn, tx);
        foreach (var w in d.Writes) batch.BatchCommands.Add(w.ToCommand());

        var lines = sabotage.HasFlag(Sabotage.UnbalancedSalesInvoice) && command is PostSalesInvoice && d.Lines.Count > 0
            ? [d.Lines[0] with { Amount = d.Lines[0].Amount + 0.01m }, .. d.Lines.Skip(1)]
            : d.Lines;
        if (lines.Count > 0)
            batch.BatchCommands.Add(Sql.Command("""
                WITH e AS (INSERT INTO journal_entry (command_id, series, series_no, posting_date) VALUES ($1, $2, $3, $4) RETURNING id)
                INSERT INTO journal_line (entry_id, line_no, account, amount, dim1, dim2)
                SELECT e.id, l.line_no, l.account, l.amount, l.dim1, l.dim2
                FROM e, unnest($5::int[], $6::text[], $7::numeric[], $8::text[], $9::text[]) AS l(line_no, account, amount, dim1, dim2)
                """,
                command.CommandId, series, number, d.PostingDate,
                Enumerable.Range(1, lines.Count).ToArray(), lines.Select(l => l.Account).ToArray(), lines.Select(l => l.Amount).ToArray(),
                lines.Select(l => l.Dimensions.Department).ToArray(), lines.Select(l => l.Dimensions.Project).ToArray()));

        var events = d.Events.Select(e => e.Data is DocumentPosted p ? e with { Data = p with { Number = number } } : e)
            .Select(e => sabotage.HasFlag(Sabotage.WrongEventLine) && e.Data is DocumentPosted { Series: not null } p && command is PostSalesInvoice
                ? e with { Data = p with { Lines = [p.Lines[0] with { Amount = p.Lines[0].Amount + 0.01m }, .. p.Lines.Skip(1)] } }
                : e)
            .Where(e => !(sabotage.HasFlag(Sabotage.NoRenameEvents) && e.Data is PartyRenamed)).ToList();
        var payloads = events.Select(e => JsonSerializer.Serialize(e.Data, e.Data.GetType(), EventJson.Options)).ToArray();
        if (events.Count > 0)
            batch.BatchCommands.Add(Sql.Command("""
            INSERT INTO event (stream_id, stream_version, type, data, command_id)
            SELECT s, v, t, d, $5 FROM unnest($1::text[], $2::bigint[], $3::text[], $4::jsonb[]) WITH ORDINALITY AS x(s, v, t, d, n) ORDER BY n
            """,
            events.Select(e => e.StreamId).ToArray(), events.Select(e => e.Version).ToArray(), events.Select(e => e.Type).ToArray(),
            payloads, command.CommandId));

        // The outbox message is the document's event.
        if (d.OutboxTopic is { } topic && !sabotage.HasFlag(Sabotage.NoOutbox))
            batch.BatchCommands.Add(Sql.Command("INSERT INTO outbox (command_id, topic, payload) VALUES ($1, $2, $3::jsonb)",
                command.CommandId, topic, payloads[events.FindIndex(e => e.Data is DocumentPosted)]));

        await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        for (var i = 0; i < d.Writes.Count; i++)
            if (batch.BatchCommands[i].RecordsAffected != d.Writes[i].ExpectedRows)
                throw new InvalidOperationException($"{d.Writes[i]} touched {batch.BatchCommands[i].RecordsAffected} rows; the read set check should have caught a change");
    }

    public async Task<VerificationReport> VerifyAsync(RunLedger ledger, CancellationToken ct)
    {
        await using var conn = await _db!.OpenConnectionAsync(ct).ConfigureAwait(false);
        var checks = new List<Check>();
        checks.AddRange(await _subscriber!.DrainAndVerifyAsync(conn, ct).ConfigureAwait(false));
        checks.AddRange(await (_variant is { } v
            ? SqlChecks.RunAsync(conn, ledger, _seed!, ct, stockValuedAtItemCost: false, valueOnHandSql: v.ValueOnHandSql)
            : SqlChecks.RunAsync(conn, ledger, _seed!, ct)).ConfigureAwait(false));
        checks.AddRange(await OwnTablesChecks.RunAsync(conn, ct).ConfigureAwait(false));
        checks.Add(Statistics());
        return new VerificationReport(checks);
    }

    /// <summary>Q2 measures the harness cannot see, reported as an always-passing check.</summary>
    private Check Statistics()
    {
        static string S(SampleSet set)
        {
            var s = set.Summarize();
            return string.Create(CultureInfo.InvariantCulture, $"p50/p95/max {s.P50:0.0}/{s.P95:0.0}/{s.Max:0.0} ms over {s.Count}");
        }
        var conflicts = _conflicts.IsEmpty ? "none" : string.Join(", ", _conflicts.OrderBy(c => c.Key).Select(c => $"{c.Key} {c.Value}"));
        return new Check("Info: two-phase statistics", true,
            $"read-set conflicts by row kind: {conflicts}; lock-first commands: {LockFirstCommands}; "
            + $"phase 1 (snapshot read + decide) {S(_phase1Ms)}; "
            + $"lock wait (request to grant) {S(_lockWaitMs)}; "
            + $"lock hold (grant to commit or rollback decision; upper bound, includes about one network round trip) {S(_lockHoldMs)}; "
            + "lock wait / hold by command: " + string.Join("; ", _locksByKind.OrderBy(k => k.Key, StringComparer.Ordinal)
                .Select(k => $"{k.Key} wait {S(k.Value.Wait)}, hold {S(k.Value.Hold)}")));
    }

    public async ValueTask DisposeAsync()
    {
        if (_subscriber is not null) await _subscriber.DisposeAsync().ConfigureAwait(false);
        if (_db is not null) await _db.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>Ways to break the path on purpose, so tests can prove each own-tables check catches its defect.</summary>
[Flags]
internal enum Sabotage
{
    None = 0,
    /// <summary>Claims the command id (its first write, so it gets a transaction id), waits 0–2 ms, then takes its locks.</summary>
    ClaimBeforeLocks = 1,
    /// <summary>Leaves out the outbox message.</summary>
    NoOutbox = 2,
    /// <summary>Renames the party but appends no event.</summary>
    NoRenameEvents = 4,
    /// <summary>A sales invoice's event carries its first line one cent off what it posted.</summary>
    WrongEventLine = 8,

    // Costing split (see Costing/). Each breaks one costing invariant.
    /// <summary>The costing worker never costs the first hot item, so its cost stays pending.</summary>
    WorkerSkipsHotItem = 16,
    /// <summary>The costing engine consumes the newest open layer first (LIFO).</summary>
    ConsumeNewestFirst = 32,
    /// <summary>Partial takes are valued at a unit cost derived once per batch, so cents depend on batch boundaries.</summary>
    BatchUnitCost = 64,
    /// <summary>Every cost adjustment moves the ledger and the stock row one cent more than the layers.</summary>
    AdjustmentCentOff = 128,
    /// <summary>A cost batch is applied even when costing already stands past its start (no version guard).</summary>
    NoCostVersionGuard = 256,
    /// <summary>Shipments skip the stock check; the database must refuse negative stock.</summary>
    ShipWithoutStockCheck = 512,
    /// <summary>The costing event leaves out what each shipment took from each layer.</summary>
    CostEventWithoutTakes = 1024,
    /// <summary>A receipt posts one cent more than its quantity × purchase cost.</summary>
    ReceiptCentOff = 2048,
    /// <summary>A sales invoice's journal entry is written one cent out of balance (its event stays right).</summary>
    UnbalancedSalesInvoice = 4096,
}

/// <summary>
/// A variant of the own-tables path: its name, its handlers, what it adds to the schema and seed,
/// and how the subscriber replays its own event types. A variant values stock by its own method and
/// checks that itself (the shared check of valuation at the item's unit cost is left out); the
/// inventory account must equal the value on hand that <see cref="ValueOnHandSql"/> returns.
/// </summary>
internal sealed record OwnTablesVariant(
    string Name,
    ICommandHandlers Handlers,
    Func<NpgsqlConnection, SeedData, CancellationToken, Task> ExtendSchema,
    EventApplier ApplyEvent,
    string ValueOnHandSql);

/// <summary>Applies an event type the subscriber does not know to its replayed state; false if unknown here too.</summary>
internal delegate bool EventApplier(string type, string data, long version, ProjectionState state);

internal static class EventJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
