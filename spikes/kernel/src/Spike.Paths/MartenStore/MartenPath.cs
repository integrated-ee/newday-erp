using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using JasperFx;
using JasperFx.Events;
using JasperFx.Events.Daemon;
using JasperFx.Events.Projections;
using Marten;
using Marten.Services;
using Marten.Services.BatchQuerying;
using Npgsql;
using Spike.Harness;
using Spike.Model;
using Spike.Paths.OwnTables;
using Weasel.Core;
using Command = Spike.Model.Command;

namespace Spike.Paths.MartenStore;

/// <summary>Marten settings the spike varies. Defaults are what the comparison runs used.</summary>
public sealed record MartenSettings
{
    /// <summary>
    /// The async daemon's high-water polling (fast and slow). Marten's defaults are 250 ms and 1 s;
    /// 10 ms matches the own-tables subscriber's poll interval, so lag is compared like for like.
    /// </summary>
    public TimeSpan DaemonPolling { get; init; } = TimeSpan.FromMilliseconds(10);

    /// <summary>How long a sequence gap must be stuck before the daemon may skip it. Marten's default.</summary>
    public TimeSpan StaleSequenceThreshold { get; init; } = TimeSpan.FromSeconds(3);
}

/// <summary>
/// Q1 on Marten 9: the same commands, handlers, two-phase execution and ledger as
/// <see cref="OwnTablesPath"/>, with Marten storing the events and the validation projections.
/// <para>Each stream (item, stock, party, currency rates, document) is a Marten event stream with an
/// <b>inline</b> self-aggregating document, which Marten updates in the posting transaction. The
/// handlers (<see cref="Handlers"/>) are shared with own tables and decide on rows built from those
/// documents and their stream versions.</para>
/// <para><b>One transaction we own.</b> The path opens the connection and transaction and hands the
/// transaction to a Marten session (<c>SessionOptions.ForTransaction</c>); Marten never commits it.
/// Phase 2 is the same two round trips as own tables, then COMMIT:</para>
/// <list type="number">
/// <item><description>One Marten batched query: our advisory locks in key order, our command-id claim,
/// <c>FetchForWriting</c> of every stream the handler read (version from <c>mt_streams</c> plus the
/// inline document), the rates it used, and the next number of the series. Locks, claim and number
/// are our SQL passed through as scalar queries.</description></item>
/// <item><description><c>SaveChangesAsync</c>: Marten's appends (<c>mt_quick_append_events</c>) and
/// inline document upserts, plus our journal entry, lines and outbox row queued into the same batch
/// with <c>QueueSqlCommand</c>.</description></item>
/// </list>
/// <para>Marten's own optimistic check (the expected stream version from <c>FetchForWriting</c>) never
/// fires, because the advisory locks keep the streams still between the fetch and the save; the
/// read-set check against phase 1 is ours, as in own tables, because Marten checks only streams the
/// command appends to, and by version, not by the value used.</para>
/// </summary>
public sealed class MartenPath(MartenSettings? settings = null) : IPostingPath
{
    public const string PathName = "marten";
    private const int MaxRetries = 100;
    private const string OpeningStream = "opening";

    private readonly MartenSettings _settings = settings ?? new MartenSettings();
    private NpgsqlDataSource? _db;
    private DocumentStore? _store;
    private IProjectionDaemon? _daemon;
    private MartenSubscriber? _subscriber;
    private string _connectionString = "";
    private SeedData? _seed;
    private RunContext _context = new(NoFaults.Instance, new PathMetrics());

    private readonly ConcurrentDictionary<string, long> _appendedAt = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<RowKind, long> _conflicts = new();
    private readonly SampleSet _phase1Ms = new();
    private readonly SampleSet _lockWaitMs = new();
    private readonly SampleSet _lockHoldMs = new();

    public string Name => PathName;

    /// <summary>Read-set conflicts so far, by kind of row that changed.</summary>
    internal IReadOnlyDictionary<RowKind, long> Conflicts => _conflicts;

    /// <summary>For tests: runs between phase 1 and phase 2 of every attempt, to change data in between.</summary>
    internal Func<Command, Task>? BetweenPhases { get; set; }

    /// <summary>For tests: adjusts the data source before it is built, e.g. to log every command.</summary>
    internal Action<NpgsqlDataSourceBuilder>? ConfigureDataSource { get; init; }

    /// <summary>For tests: runs after phase 2's reads and before SaveChanges (with the locks held, unless <see cref="SkipLocks"/>).</summary>
    internal Func<Command, Task>? BeforeSave { get; set; }

    /// <summary>For tests: a path broken on purpose, taking no advisory locks, to prove the checks catch it.</summary>
    internal bool SkipLocks { get; init; }

    /// <summary>For tests: the store, to append outside the path.</summary>
    internal DocumentStore Store => _store!;

    internal NpgsqlDataSource DataSource => _db!;

    internal MartenSubscriber Subscriber => _subscriber!;

    public async Task InitializeAsync(string connectionString, SeedData seed, RunContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(seed);
        _connectionString = connectionString;
        _seed = seed;
        _context = context;
        var builder = new NpgsqlDataSourceBuilder(connectionString);
        ConfigureDataSource?.Invoke(builder);
        _db = builder.Build();
        await using (var conn = await _db.OpenConnectionAsync(ct).ConfigureAwait(false))
            await SharedSchema.CreateAsync(conn, seed, ct).ConfigureAwait(false);

        _subscriber = new MartenSubscriber(context.Metrics, _appendedAt);
        _store = DocumentStore.For(opts =>
        {
            opts.Connection(_db);
            opts.UseSystemTextJsonForSerialization(casing: Casing.CamelCase);
            opts.Events.StreamIdentity = StreamIdentity.AsString;
            opts.Events.MetadataConfig.CorrelationIdEnabled = true;   // the command id, on every event
            opts.Projections.Snapshot<StockLevel>(SnapshotLifecycle.Inline).DocumentAlias(MartenSchema.StockAlias);
            opts.Projections.Snapshot<ItemCost>(SnapshotLifecycle.Inline).DocumentAlias(MartenSchema.ItemAlias);
            opts.Projections.Snapshot<PartyState>(SnapshotLifecycle.Inline).DocumentAlias(MartenSchema.PartyAlias);
            opts.Projections.Snapshot<CurrencyRates>(SnapshotLifecycle.Inline).DocumentAlias(MartenSchema.RatesAlias);
            opts.Events.Subscribe(_subscriber, s => s.Name = MartenSubscriber.SubscriptionName);
            opts.Projections.FastPollingTime = _settings.DaemonPolling;
            opts.Projections.SlowPollingTime = _settings.DaemonPolling;
            opts.Projections.StaleSequenceThreshold = _settings.StaleSequenceThreshold;
            // The path owns retries: Marten's policies would replay a batch inside our transaction
            // after the error has already aborted it.
            opts.ConfigurePolly(_ => { });
            opts.ConfigureWritePolly(_ => { });
        });
        await _store.Storage.ApplyAllConfiguredChangesToDatabaseAsync().ConfigureAwait(false);
        await using (var conn = await _db.OpenConnectionAsync(ct).ConfigureAwait(false))
            await SharedSchema.Exec(conn, MartenSchema.Ddl, ct).ConfigureAwait(false);
        await SeedAsync(seed, ct).ConfigureAwait(false);

        _daemon = await _store.BuildProjectionDaemonAsync().ConfigureAwait(false);
        await _daemon.StartAllAsync().ConfigureAwait(false);
    }

    /// <summary>Master data as the first event of each stream; the inline projections build the documents.</summary>
    private async Task SeedAsync(SeedData seed, CancellationToken ct)
    {
        await using var session = _store!.LightweightSession();
        session.CorrelationId = SharedSchema.OpeningCommandId.ToString();
        foreach (var p in seed.Customers.Concat(seed.Vendors))
            session.Events.StartStream<PartyState>(Streams.Party(p.Id), new PartyRegistered(p.Id, p.Name, p.IsCustomer));
        decimal openingValue = 0;
        foreach (var i in seed.Items)
        {
            session.Events.StartStream<ItemCost>(Streams.Item(i.Id), new ItemRegistered(i.Id, i.Code, i.UnitCost));
            foreach (var l in seed.Locations)
            {
                var quantity = seed.OpeningQuantity(i.Id);
                var value = Posting.Round(quantity * i.UnitCost);
                openingValue += value;
                session.Events.StartStream<StockLevel>(Streams.Stock(i.Id, l.Id), new StockOpened(i.Id, l.Id, quantity, value));
            }
        }
        foreach (var (currency, rate) in seed.Rates)
            session.Events.StartStream<CurrencyRates>(Streams.Rate(currency),
                new ExchangeRatesImported(seed.PostingDate, new Dictionary<string, decimal> { [currency] = rate }));
        // The same opening entry SharedSchema posts, so replaying the events rebuilds the account totals.
        session.Events.StartStream(OpeningStream, new OpeningBalancePosted(
            [new(Accounts.Inventory, openingValue, Dimensions.None), new(SharedSchema.OpeningAccount, -openingValue, Dimensions.None)]));
        await session.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await ExecuteOnce(command, attempt, ct).ConfigureAwait(false);
            }
            catch (InjectedFaultException f)
            {
                return CommandOutcome.Failed(CommandOutcome.InjectedPrefix + f.Kind, attempt);
            }
            catch (ReadSetConflictException c)
            {
                foreach (var read in c.Changed) _conflicts.AddOrUpdate(read.Kind, 1, (_, n) => n + 1);
                if (attempt >= MaxRetries) return CommandOutcome.Failed("conflict.retries-exhausted", attempt);
                _context.Metrics.RecordRetry();
            }
            catch (Exception e) when (Chain(e).Any(x => x is ConcurrencyException or EventStreamUnexpectedMaxEventIdException))
            {
                // Marten's own stream-version check. The advisory locks make it impossible, so it means a
                // lock or read is missing: fail loudly, as own tables does when a versioned write misses.
                throw new InvalidOperationException("Marten's stream-version check failed although the stream was locked; a lock or read-set entry is missing", e);
            }
            catch (Exception e) when (Postgres(e) is { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected } && attempt < MaxRetries)
            {
                _context.Metrics.RecordRetry();
            }
            catch (Exception e) when (Postgres(e) is { SqlState: PostgresErrorCodes.CheckViolation, ConstraintName: LedgerGuards.BalancedConstraint })
            {
                return CommandOutcome.Failed(OwnTablesPath.Unbalanced, attempt);   // refused at COMMIT by the deferred trigger
            }
        }
    }

    /// <summary>Marten wraps database errors from its batches, possibly several levels deep; COMMIT is ours and is not wrapped.</summary>
    private static PostgresException? Postgres(Exception e) => Chain(e).OfType<PostgresException>().FirstOrDefault();

    private static IEnumerable<Exception> Chain(Exception e)
    {
        var pending = new Stack<Exception>([e]);
        while (pending.TryPop(out var x))
        {
            yield return x;
            if (x is AggregateException a) foreach (var inner in a.InnerExceptions) pending.Push(inner);
            else if (x.InnerException is { } inner) pending.Push(inner);
        }
    }

    private async Task<CommandOutcome> ExecuteOnce(Command command, int attempt, CancellationToken ct)
    {
        var reads = Handlers.Plan(command, _seed!.Locations);
        var locks = SkipLocks ? [] : OwnTablesPath.Locks(command, reads);

        await using var conn = await _db!.OpenConnectionAsync(ct).ConfigureAwait(false);

        // Phase 1: decide on a snapshot, outside any write transaction.
        var p1 = Stopwatch.StartNew();
        var phase1 = Snapshot.Empty;
        if (reads.Count > 0)
        {
            // Several reads share a REPEATABLE READ snapshot; a single one needs no transaction (as in
            // own tables). A single FetchForWriting reads the version before the document, so a torn
            // read shows a version too old, which phase 2 catches as a conflict. Without a transaction
            // the read runs on a pooled connection of Marten's own: SessionOptions.ForConnection would
            // dispose ours when the session is disposed, even though it was open.
            await using var snapshotTx = reads.Count > 1 ? await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct).ConfigureAwait(false) : null;
            await using var reader = snapshotTx is null ? _store!.LightweightSession() : _store!.LightweightSession(SessionOptions.ForTransaction(snapshotTx));
            var batch = reader.CreateBatchQuery();
            var fetches = reads.Select(r => Fetch(batch, r)).ToList();
            await batch.Execute(ct).ConfigureAwait(false);
            phase1 = await ToSnapshot(reads, fetches).ConfigureAwait(false);
            if (snapshotTx is not null) await snapshotTx.CommitAsync(ct).ConfigureAwait(false);
        }
        var decision = Handlers.Decide(command, phase1);
        _phase1Ms.Add(p1.Elapsed.TotalMilliseconds);
        if (BetweenPhases is { } between) await between(command).ConfigureAwait(false);

        // Phase 2, first round trip: one Marten batch with our locks in key order, our claim, the
        // stream fetches and the next number of the series (its lock is among the locks).
        var p2 = Stopwatch.StartNew();
        double? lockWaitMs = null;
        var lagTracked = false;   // the subscriber measures lag from here for every event this command appends
        try
        {
            await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using var session = _store!.LightweightSession(SessionOptions.ForTransaction(tx));
            session.CorrelationId = command.CommandId.ToString();
            var series = decision.Refusal is null ? Handlers.Series(command) : null;

            // Marten's batch takes user SQL only for reference types, so our scalars come back as text.
            var batch = session.CreateBatchQuery();
            var requested = batch.Query<string>("select (extract(epoch from clock_timestamp()) * 1000)::text");
            foreach (var l in locks)
                _ = batch.Query<string>(l.Exclusive ? "select '' from pg_advisory_xact_lock(?)" : "select '' from pg_advisory_xact_lock_shared(?)", l.Key);
            // Also checks nothing was written before the locks, as own tables does.
            var granted = batch.Query<string>("select (extract(epoch from clock_timestamp()) * 1000)::text || ' ' || (pg_current_xact_id_if_assigned() is null)::text");
            var claimed = batch.Query<string>(
                "with c as (insert into command_log (command_id, kind) values (?, ?) on conflict do nothing returning 1) select count(*)::text from c",
                command.CommandId, command.Kind);
            var fetches = reads.Select(r => Fetch(batch, r)).ToList();
            // Streams written without being read (a rate import's currencies): fetched so the inline
            // projection finds their documents in the session instead of loading them in SaveChanges.
            var writeOnly = WriteOnlyStreams(command).Select(key => Stream(batch.Events.FetchForWriting<CurrencyRates>(key), key, (_, _) => [])).ToList();
            var drawn = series is null ? null
                : batch.Query<string>("with n as (update number_series set next_no = next_no + 1 where code = ? returning next_no - 1 as no) select no::text from n", series);
            await batch.Execute(ct).ConfigureAwait(false);
            var grantedAt = (await granted.ConfigureAwait(false)).Single().Split(' ');
            lockWaitMs = double.Parse(grantedAt[0], CultureInfo.InvariantCulture) - await Scalar(requested).ConfigureAwait(false);
            if (grantedAt[1] != "true")
                throw new InvalidOperationException("The transaction had an id before it held its locks: something was written before them");

            if (await Scalar(claimed).ConfigureAwait(false) == 0) return CommandOutcome.Dup();   // disposing tx rolls back
            var current = await ToSnapshot(reads, fetches).ConfigureAwait(false);
            if (phase1.ChangedIn(current) is { Count: > 0 } changed) throw new ReadSetConflictException(changed);
            if (decision.Refusal is { } refusal) return CommandOutcome.Failed(refusal, attempt);

            long? number = drawn is null ? null : (long)await Scalar(drawn).ConfigureAwait(false);
            if (number is not null && _context.Faults.Decide(FaultPoint.AfterNumberDrawn, command.CommandId) is { } fault)
                await FaultActions.ApplyAsync(fault, conn, tx, _context, _connectionString, ct).ConfigureAwait(false);

            // Second round trip: Marten's appends and inline documents, our journal entry and outbox.
            var streams = (await Task.WhenAll(fetches.Concat(writeOnly)).ConfigureAwait(false)).Where(f => f.Append is not null).ToDictionary(f => f.Stream, StringComparer.Ordinal);
            Append(session, command, decision, series, number, streams);
            if (BeforeSave is { } beforeSave) await beforeSave(command).ConfigureAwait(false);
            _appendedAt[session.CorrelationId] = Stopwatch.GetTimestamp();
            lagTracked = true;
            await session.SaveChangesAsync(ct).ConfigureAwait(false);

            var replyLost = _context.Faults.Decide(FaultPoint.AtCommit, command.CommandId) == FaultKind.CommitReplyLost;
            if (replyLost) FaultActions.ArmCommitReplyLost(conn, _context);
            try
            {
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
            catch (NpgsqlException e) when (BaselinePath.IsAmbiguousCommitFailure(e))
            {
                lagTracked = false;   // may have committed: keep its start time
                return CommandOutcome.Unknown(replyLost ? CommandOutcome.InjectedPrefix + FaultKind.CommitReplyLost : CommandOutcome.CommitOutcomeUnknown, attempt);
            }
            lagTracked = false;
            return CommandOutcome.Ok(attempt);
        }
        finally
        {
            if (lagTracked) _appendedAt.TryRemove(command.CommandId.ToString(), out _);   // rolled back: nothing to deliver
            if (lockWaitMs is { } wait)
            {
                _lockWaitMs.Add(wait);
                _lockHoldMs.Add(Math.Max(0, p2.Elapsed.TotalMilliseconds - wait));
            }
        }
    }

    /// <summary>Streams a command appends to without reading them: the currencies a rate import sets.</summary>
    private static IEnumerable<string> WriteOnlyStreams(Command command) =>
        command is ImportExchangeRates c ? c.Rates.Keys.Select(Streams.Rate) : [];

    private static async Task<double> Scalar(Task<IReadOnlyList<string>> query) =>
        double.Parse((await query.ConfigureAwait(false)).Single(), CultureInfo.InvariantCulture);

    /// <summary>What one read returned: the row the shared handlers decide on, and for event streams a way to append.</summary>
    private sealed record Fetched(string Stream, object?[]? Row, long Version, Action<IReadOnlyList<object>>? Append);

    private static Task<Fetched> Fetch(IBatchedQuery batch, Read read) => read.Kind switch
    {
        RowKind.Item => Stream(batch.Events.FetchForWriting<ItemCost>(read.LockName), read.LockName, (d, v) => [v, d.UnitCost]),
        RowKind.Stock => Stream(batch.Events.FetchForWriting<StockLevel>(read.LockName), read.LockName, (d, v) => [v, d.Quantity, d.Value]),
        RowKind.Party => Stream(batch.Events.FetchForWriting<PartyState>(read.LockName), read.LockName, (d, v) => [v, d.Name]),
        _ => RateRow(batch.Load<CurrencyRates>(read.LockName), read),
    };

    private static async Task<Fetched> Stream<T>(Task<IEventStream<T>> fetch, string key, Func<T, long, object?[]> row) where T : class
    {
        var stream = await fetch.ConfigureAwait(false);
        var version = stream.StartingVersion ?? 0;
        return new(key, stream.Aggregate is { } doc ? row(doc, version) : null, version, events => stream.AppendMany(events.ToArray()));
    }

    /// <summary>For rates the token is the value used, so an import that leaves it unchanged invalidates nothing.</summary>
    private static async Task<Fetched> RateRow(Task<CurrencyRates?> load, Read read) =>
        new(read.LockName, (await load.ConfigureAwait(false))?.RateAt(read.Date) is { } rate ? [rate] : null, 0, null);

    private static async Task<Snapshot> ToSnapshot(IReadOnlyList<Read> reads, IReadOnlyList<Task<Fetched>> fetches)
    {
        var rows = await Task.WhenAll(fetches).ConfigureAwait(false);
        return new Snapshot(reads.Select((r, i) => new ReadResult(r, rows[i].Row)).ToList());
    }

    /// <summary>Queues the decision's events, journal entry and outbox message on the session.</summary>
    private static void Append(IDocumentSession session, Command command, Decision d, string? series, long? number, Dictionary<string, Fetched> streams)
    {
        var events = d.Events.Select(e => e.Data is DocumentPosted p ? e with { Data = p with { Number = number } } : e).ToList();
        foreach (var group in events.GroupBy(e => e.StreamId, StringComparer.Ordinal))
        {
            var data = group.Select(e => e.Data).ToList();
            if (streams.TryGetValue(group.Key, out var stream))
            {
                if (group.First().Version != stream.Version + 1)
                    throw new InvalidOperationException($"{group.Key}: handler expects v{group.First().Version}, stream is at v{stream.Version}");
                stream.Append!(data);
            }
            else if (data is [ExchangeRatesImported rates])
            {
                // One stream per currency, so a rate read loads one document.
                foreach (var (currency, rate) in rates.Rates)
                    streams[Streams.Rate(currency)].Append!([new ExchangeRatesImported(rates.RateDate, new Dictionary<string, decimal> { [currency] = rate })]);
            }
            else
            {
                session.Events.StartStream(group.Key, data.ToArray());   // a new document
            }
        }

        if (d.Lines.Count > 0)
            session.QueueSqlCommand("""
                WITH e AS (INSERT INTO journal_entry (command_id, series, series_no, posting_date) VALUES (?, ?, ?, ?) RETURNING id)
                INSERT INTO journal_line (entry_id, line_no, account, amount, dim1, dim2)
                SELECT e.id, l.line_no, l.account, l.amount, l.dim1, l.dim2
                FROM e, unnest(?::int[], ?::text[], ?::numeric[], ?::text[], ?::text[]) AS l(line_no, account, amount, dim1, dim2)
                """,
                command.CommandId, (object?)series ?? DBNull.Value, (object?)number ?? DBNull.Value, d.PostingDate,
                Enumerable.Range(1, d.Lines.Count).ToArray(), d.Lines.Select(l => l.Account).ToArray(), d.Lines.Select(l => l.Amount).ToArray(),
                d.Lines.Select(l => l.Dimensions.Department).ToArray(), d.Lines.Select(l => l.Dimensions.Project).ToArray());

        // The outbox message is the document's event.
        if (d.OutboxTopic is { } topic)
        {
            var posted = events.First(e => e.Data is DocumentPosted).Data;
            session.QueueSqlCommand("INSERT INTO outbox (command_id, topic, payload) VALUES (?, ?, ?::jsonb)",
                command.CommandId, topic, JsonSerializer.Serialize(posted, posted.GetType(), EventJson.Options));
        }
    }

    public async Task<VerificationReport> VerifyAsync(RunLedger ledger, CancellationToken ct)
    {
        await using var conn = await _db!.OpenConnectionAsync(ct).ConfigureAwait(false);
        var checks = new List<Check>();
        checks.AddRange(await _subscriber!.DrainAndVerifyAsync(conn, StopDaemonAsync, ct).ConfigureAwait(false));
        checks.AddRange(await SqlChecks.RunAsync(conn, ledger, _seed!, ct).ConfigureAwait(false));
        checks.AddRange(await OwnTablesChecks.RunAsync(conn, MartenSchema.LedgerTables, ct).ConfigureAwait(false));
        checks.Add(Statistics());
        return new VerificationReport(checks);
    }

    private async Task StopDaemonAsync()
    {
        if (_daemon is null) return;
        await _daemon.StopAllAsync().ConfigureAwait(false);
        _daemon.Dispose();
        _daemon = null;
    }

    private Check Statistics()
    {
        static string S(SampleSet set)
        {
            var s = set.Summarize();
            return string.Create(CultureInfo.InvariantCulture, $"p50/p95/max {s.P50:0.0}/{s.P95:0.0}/{s.Max:0.0} ms over {s.Count}");
        }
        var conflicts = _conflicts.IsEmpty ? "none" : string.Join(", ", _conflicts.OrderBy(c => c.Key).Select(c => $"{c.Key} {c.Value}"));
        return new Check("Info: two-phase statistics", true,
            $"read-set conflicts by row kind: {conflicts}; "
            + $"phase 1 (snapshot read + decide) {S(_phase1Ms)}; "
            + $"lock wait (request to grant) {S(_lockWaitMs)}; "
            + $"lock hold (grant to commit or rollback decision; upper bound, includes about one network round trip) {S(_lockHoldMs)}");
    }

    public async ValueTask DisposeAsync()
    {
        await StopDaemonAsync().ConfigureAwait(false);
        if (_store is not null) await _store.DisposeAsync().ConfigureAwait(false);
        if (_db is not null) await _db.DisposeAsync().ConfigureAwait(false);
    }
}
