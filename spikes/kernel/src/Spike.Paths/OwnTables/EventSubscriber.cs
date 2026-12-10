using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using Spike.Harness;
using Spike.Model;

namespace Spike.Paths.OwnTables;

/// <summary>
/// A subscriber that polls the event store during the run and builds its own copy of the
/// projections and the ledger from the events alone.
/// <para><b>High-water mark.</b> It reads only events whose transaction id is below
/// <c>pg_snapshot_xmin(pg_current_snapshot())</c>, the oldest transaction still in flight, so every
/// transaction it reads from has ended and none can add events behind its cursor. It delivers in
/// (transaction id, seq) order. Transaction ids are assigned at a transaction's first write, which
/// the posting path makes only after taking all its stream and series locks, so for any two
/// transactions that lock a common stream or series, at least one of them exclusively, the
/// earlier commit has the lower id. Transactions with nothing in common may arrive in id order
/// rather than commit order. The mark covers the whole server: a long transaction in any database
/// holds back every subscriber.</para>
/// <para>It counts what would break the invariant "every event exactly once, in commit order":
/// redeliveries, events never delivered, a stream version that is not the last one + 1, and an
/// invoice number that is not the series' last one + 1.</para>
/// </summary>
internal sealed class EventSubscriber : IAsyncDisposable
{
    public const string Name = "replay";
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(60);
    private const int BatchSize = 2_000;

    private const string PollSql = """
        SELECT e.seq, e.tx_id::text AS tx, e.stream_id, e.stream_version, e.type, e.data::text,
               (extract(epoch FROM clock_timestamp() - e.appended_at) * 1000)::float8
        FROM event e
        WHERE (e.tx_id, e.seq) > ($1::xid8, $2) AND e.tx_id < pg_snapshot_xmin(pg_current_snapshot())
        ORDER BY e.tx_id, e.seq
        LIMIT $3
        """;

    private readonly NpgsqlDataSource _db;
    private readonly PathMetrics _metrics;
    private readonly ProjectionState _state;
    private readonly EventApplier? _extra;
    private readonly CancellationTokenSource _stop = new();
    private Task _loop = Task.CompletedTask;

    // Touched only by the polling loop until it has stopped.
    private string _txCursor = "0";
    private long _seqCursor;
    private readonly HashSet<long> _seen = [];
    private readonly Dictionary<string, long> _streamVersions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _lastNumbers = new(StringComparer.Ordinal);
    private readonly List<string> _orderExamples = [];
    private readonly List<string> _duplicateExamples = [];
    private long _duplicates, _outOfOrder, _pollErrors, _polls;
    private long _delivered;
    private Exception? _fatal;
    private bool _stopped;

    private EventSubscriber(NpgsqlDataSource db, PathMetrics metrics, ProjectionState initial, EventApplier? extra)
    {
        _db = db;
        _metrics = metrics;
        _state = initial;
        _extra = extra;
        foreach (var (id, item) in initial.Items) _streamVersions[Streams.Item(id)] = item.Version;
        foreach (var ((itemId, location), stock) in initial.Stock) _streamVersions[Streams.Stock(itemId, location)] = stock.Version;
        foreach (var (id, party) in initial.Parties) _streamVersions[Streams.Party(id)] = party.Version;
    }

    /// <summary>
    /// Starts from the projections as they are now (the seed), before any command runs.
    /// <paramref name="extra"/> replays event types of a path variant.
    /// </summary>
    public static async Task<EventSubscriber> StartAsync(NpgsqlDataSource db, PathMetrics metrics, CancellationToken ct, EventApplier? extra = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ProjectionState initial;
        await using (var conn = await db.OpenConnectionAsync(ct).ConfigureAwait(false))
            initial = await ProjectionState.LoadAsync(conn, ct).ConfigureAwait(false);
        var s = new EventSubscriber(db, metrics, initial, extra);
        s._loop = Task.Run(() => s.RunAsync(s._stop.Token), CancellationToken.None);
        return s;
    }

    /// <summary>Events delivered so far (distinct).</summary>
    public long Delivered => Interlocked.Read(ref _delivered);

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var n = 0;
            try
            {
                n = await PollAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (NpgsqlException)
            {
                _pollErrors++;   // e.g. a dropped connection: poll again from the same cursor
            }
#pragma warning disable CA1031 // Anything else is a bug in the subscriber: stop and report it as a failed check.
            catch (Exception e)
#pragma warning restore CA1031
            {
                Volatile.Write(ref _fatal, e);
                return;
            }
            if (n < BatchSize)
            {
                try { await Task.Delay(PollInterval, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task<int> PollAsync(CancellationToken ct)
    {
        _polls++;
        await using var conn = await _db.OpenConnectionAsync(ct).ConfigureAwait(false);
        var rows = new List<(long Seq, string Tx, string Stream, long Version, string Type, string Data, double LagMs)>();
        await using (var cmd = new NpgsqlCommand(PollSql, conn))
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = _txCursor });
            cmd.Parameters.Add(new NpgsqlParameter { Value = _seqCursor });
            cmd.Parameters.Add(new NpgsqlParameter { Value = BatchSize });
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                rows.Add((r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetString(4), r.GetString(5), r.GetDouble(6)));
        }
        foreach (var e in rows)
        {
            Deliver(e.Seq, e.Tx, e.Stream, e.Version, e.Type, e.Data);
            _metrics.SubscriberLagMs.Add(e.LagMs);
            (_txCursor, _seqCursor) = (e.Tx, e.Seq);
        }
        if (rows.Count > 0)
        {
            await using var save = new NpgsqlCommand("""
                INSERT INTO subscriber_position VALUES ($1, $2::xid8, $3, clock_timestamp())
                ON CONFLICT (name) DO UPDATE SET tx_id = excluded.tx_id, seq = excluded.seq, updated_at = excluded.updated_at
                """, conn);
            foreach (var v in new object[] { Name, _txCursor, _seqCursor }) save.Parameters.Add(new NpgsqlParameter { Value = v });
            await save.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        return rows.Count;
    }

    private void Deliver(long seq, string tx, string stream, long version, string type, string data)
    {
        if (!_seen.Add(seq))
        {
            _duplicates++;
            if (_duplicateExamples.Count < 3) _duplicateExamples.Add($"seq {seq} tx {tx} in poll {_polls}, cursor ({_txCursor}, {_seqCursor})");
            return;
        }
        var last = _streamVersions.GetValueOrDefault(stream);
        if (version != last + 1) OutOfOrder($"{stream} v{version} after v{last} (seq {seq} tx {tx}, poll {_polls})");
        _streamVersions[stream] = version;

        switch (type)
        {
            case Handlers.SalesInvoicePosted or Handlers.PurchaseInvoicePosted or Handlers.PaymentPosted:
                var doc = Parse<DocumentPosted>(data);
                if (doc.Series is { } series)
                {
                    var lastNo = _lastNumbers.GetValueOrDefault(series);
                    if (doc.Number != lastNo + 1) OutOfOrder($"{series} no. {doc.Number} after {lastNo} (seq {seq} tx {tx}, poll {_polls})");
                    _lastNumbers[series] = doc.Number ?? lastNo;
                }
                _state.Post(doc.Lines);
                break;
            case nameof(ShipmentPosted):
                var ship = Parse<ShipmentPosted>(data);
                var before = _state.Stock[(ship.ItemId, ship.LocationId)];
                _state.Stock[(ship.ItemId, ship.LocationId)] = (before.Quantity - ship.Quantity, before.Value - ship.Value, version);
                _state.Post(ship.Lines);
                break;
            case nameof(StockRevalued):
                var reval = Parse<StockRevalued>(data);
                _state.Stock[(reval.ItemId, reval.LocationId)] = (_state.Stock[(reval.ItemId, reval.LocationId)].Quantity, reval.Value, version);
                break;
            case nameof(ItemCostAdjusted):
                var cost = Parse<ItemCostAdjusted>(data);
                _state.Items[cost.ItemId] = (cost.UnitCost, version);
                _state.Post(cost.Lines);
                break;
            case nameof(PartyRenamed):
                var rename = Parse<PartyRenamed>(data);
                _state.Parties[rename.PartyId] = (rename.Name, version);
                break;
            case nameof(ExchangeRatesImported):
                foreach (var (currency, rate) in Parse<ExchangeRatesImported>(data).Rates) _state.Rates[currency] = rate;
                break;
            default:
                if (_extra?.Invoke(type, data, version, _state) != true) throw new InvalidOperationException($"Unknown event type {type}");
                break;
        }
        Interlocked.Increment(ref _delivered);
    }

    private void OutOfOrder(string example)
    {
        _outOfOrder++;
        if (_orderExamples.Count < 3) _orderExamples.Add(example);
    }

    private static T Parse<T>(string json) => JsonSerializer.Deserialize<T>(json, EventJson.Options)!;

    /// <summary>Waits until every stored event was delivered (or a timeout), stops, and checks what it saw.</summary>
    public async Task<IReadOnlyList<Check>> DrainAndVerifyAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(conn);
        var stored = new HashSet<long>();
        await using (var cmd = new NpgsqlCommand("SELECT seq FROM event", conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false)) stored.Add(r.GetInt64(0));

        var waited = Stopwatch.StartNew();
        while (Delivered < stored.Count && Volatile.Read(ref _fatal) is null && waited.Elapsed < DrainTimeout)
            await Task.Delay(20, ct).ConfigureAwait(false);
        await StopAsync().ConfigureAwait(false);

        var missing = stored.Count(s => !_seen.Contains(s));
        var unknown = _seen.Count(s => !stored.Contains(s));
        var lag = _metrics.SubscriberLagMs.Summarize();
        string F(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        var checks = new List<Check>
        {
            new("Subscriber ran without errors", _fatal is null, _fatal is null ? "no fatal errors" : $"stopped by {_fatal.GetType().Name}: {_fatal.Message}"),
            new("Subscriber saw every event exactly once", missing == 0 && unknown == 0 && _duplicates == 0,
                $"{stored.Count} events stored, {_seen.Count} delivered: {missing} never delivered, {_duplicates} delivered twice, {unknown} not in the store; "
                + $"lag p50/p95/max {F(lag.P50)}/{F(lag.P95)}/{F(lag.Max)} ms; {_polls} polls, {_pollErrors} poll errors"
                + (_duplicateExamples.Count > 0 ? " — e.g. " + string.Join("; ", _duplicateExamples) : "")),
            new("Subscriber saw each stream in version order and each series in number order", _outOfOrder == 0,
                $"{_streamVersions.Count} streams, {_lastNumbers.Count} series: {_outOfOrder} out of order"
                + (_orderExamples.Count > 0 ? " — e.g. " + string.Join("; ", _orderExamples) : "")),
        };

        var actual = await ProjectionState.LoadAsync(conn, ct).ConfigureAwait(false);
        var differences = _state.Differences(actual);
        checks.Add(new("Replaying the events rebuilds the projections and the ledger", differences.Count == 0,
            $"stock, item costs, parties, account totals and rates compared: {differences.Count} differ"
            + (differences.Count > 0 ? " — e.g. " + string.Join("; ", differences.Take(3)) : "")));
        return checks;
    }

    private async Task StopAsync()
    {
        if (_stopped) return;
        _stopped = true;
        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);   // never faults: RunAsync keeps its errors in _fatal
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        finally
        {
            _stop.Dispose();
        }
    }
}

/// <summary>The state the events must rebuild: projection rows, account totals and the latest rates.</summary>
internal sealed class ProjectionState
{
    public Dictionary<(Guid Item, Guid Location), (decimal Quantity, decimal Value, long Version)> Stock { get; } = [];
    public Dictionary<Guid, (decimal UnitCost, long Version)> Items { get; } = [];
    public Dictionary<Guid, (string Name, long Version)> Parties { get; } = [];
    public Dictionary<string, decimal> Accounts { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, decimal> Rates { get; } = new(StringComparer.Ordinal);

    public void Post(IReadOnlyList<JournalLine> lines)
    {
        foreach (var l in lines) Accounts[l.Account] = Accounts.GetValueOrDefault(l.Account) + l.Amount;
    }

    public static async Task<ProjectionState> LoadAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var s = new ProjectionState();
        await foreach (var r in Rows(conn, "SELECT item_id, location_id, quantity, value, version FROM stock", ct).ConfigureAwait(false))
            s.Stock[(r.GetGuid(0), r.GetGuid(1))] = (r.GetDecimal(2), r.GetDecimal(3), r.GetInt64(4));
        await foreach (var r in Rows(conn, "SELECT id, unit_cost, version FROM item", ct).ConfigureAwait(false))
            s.Items[r.GetGuid(0)] = (r.GetDecimal(1), r.GetInt64(2));
        await foreach (var r in Rows(conn, "SELECT id, name, version FROM party", ct).ConfigureAwait(false))
            s.Parties[r.GetGuid(0)] = (r.GetString(1), r.GetInt32(2));
        await foreach (var r in Rows(conn, "SELECT account, sum(amount) FROM journal_line GROUP BY account", ct).ConfigureAwait(false))
            s.Accounts[r.GetString(0)] = r.GetDecimal(1);
        await foreach (var r in Rows(conn, "SELECT DISTINCT ON (currency) currency, rate FROM exchange_rate ORDER BY currency, rate_date DESC", ct).ConfigureAwait(false))
            s.Rates[r.GetString(0)] = r.GetDecimal(1);
        return s;
    }

    public IReadOnlyList<string> Differences(ProjectionState actual)
    {
        ArgumentNullException.ThrowIfNull(actual);
        var diffs = new List<string>();
        void Compare<TKey, TValue>(string what, Dictionary<TKey, TValue> replayed, Dictionary<TKey, TValue> stored) where TKey : notnull
        {
            foreach (var key in replayed.Keys.Union(stored.Keys))
            {
                var hasR = replayed.TryGetValue(key, out var r);
                var hasS = stored.TryGetValue(key, out var s);
                if (hasR != hasS || !EqualityComparer<TValue>.Default.Equals(r, s))
                    diffs.Add($"{what} {key}: replayed {(hasR ? r : "none")}, stored {(hasS ? s : "none")}");
            }
        }
        Compare("stock", Stock, actual.Stock);
        Compare("item", Items, actual.Items);
        Compare("party", Parties, actual.Parties);
        Compare("account", NonZero(Accounts), NonZero(actual.Accounts));
        Compare("rate", Rates, actual.Rates);
        return diffs;
    }

    private static Dictionary<string, decimal> NonZero(Dictionary<string, decimal> d) =>
        d.Where(x => x.Value != 0).ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);

    private static async IAsyncEnumerable<NpgsqlDataReader> Rows(NpgsqlConnection conn, string sql,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) yield return r;
    }
}
