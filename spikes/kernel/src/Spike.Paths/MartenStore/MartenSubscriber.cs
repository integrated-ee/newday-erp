using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using JasperFx.Events;
using JasperFx.Events.Daemon;
using JasperFx.Events.Projections;
using Marten;
using Marten.Subscriptions;
using Npgsql;
using Spike.Harness;
using Spike.Model;
using Spike.Paths.OwnTables;

namespace Spike.Paths.MartenStore;

/// <summary>
/// A Marten subscription, run by Marten's async daemon, that builds its own copy of the projections
/// and the ledger from the events alone, from the first seed event on.
/// <para><b>High-water mark.</b> Marten's, not ours. Events are delivered in <c>seq_id</c> order (a
/// sequence drawn when the event is inserted, inside the posting transaction and after its locks).
/// The daemon advances its mark only over contiguous committed sequence numbers. A gap is a sequence
/// number drawn by a transaction still in flight, or by one that rolled back. Marten 9 holds the
/// mark at a gap while PostgreSQL shows a transaction that could still fill it, and skips it once it
/// has been stuck for <c>StaleSequenceThreshold</c> with no such transaction (see
/// <c>HighWaterDetector.DetectInSafeZone</c>).</para>
/// <para>It counts what would break "every event exactly once, in commit order": redeliveries,
/// events never delivered, a stream version that is not the last one + 1, and an invoice number
/// that is not the series' last one + 1. Lag is measured per event on the client clock, from just
/// before the posting transaction's SaveChanges (the round trip that inserts the events) to delivery.</para>
/// </summary>
internal sealed class MartenSubscriber(PathMetrics metrics, ConcurrentDictionary<string, long> appendedAt) : SubscriptionBase
{
    public const string SubscriptionName = "replay";
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(60);

    private readonly ProjectionState _state = new();

    // Touched only by the daemon's (sequential) calls into ProcessEventsAsync until it has stopped.
    private readonly HashSet<long> _seen = [];
    private readonly Dictionary<string, long> _streamVersions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _lastNumbers = new(StringComparer.Ordinal);
    private readonly List<string> _orderExamples = [];
    private readonly List<string> _duplicateExamples = [];
    private long _duplicates, _outOfOrder, _pages, _tombstones, _sequenceGaps, _lastSequence;
    private long _delivered;
    private Exception? _fatal;

    /// <summary>Events delivered so far (distinct, tombstones excluded).</summary>
    public long Delivered => Interlocked.Read(ref _delivered);

    public override Task<IChangeListener> ProcessEventsAsync(EventRange page, ISubscriptionController controller,
        IDocumentOperations operations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        _pages++;
        foreach (var e in page.Events)
        {
            try
            {
                Deliver(e);
            }
#pragma warning disable CA1031 // A bug here must not make the daemon rewind and redeliver: record it and fail the check.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Volatile.Write(ref _fatal, ex);
            }
        }
        return Task.FromResult<IChangeListener>(NullChangeListener.Instance);
    }

    private void Deliver(IEvent e)
    {
        if (e.Sequence != _lastSequence + 1) _sequenceGaps++;   // a rolled-back append's numbers, skipped by the daemon
        _lastSequence = Math.Max(_lastSequence, e.Sequence);
        if (e.Data is Tombstone)
        {
            _tombstones++;
            return;
        }
        if (!_seen.Add(e.Sequence))
        {
            _duplicates++;
            if (_duplicateExamples.Count < 3) _duplicateExamples.Add($"seq {e.Sequence} in page {_pages}");
            return;
        }
        var stream = e.StreamKey!;
        var last = _streamVersions.GetValueOrDefault(stream);
        if (e.Version != last + 1) OutOfOrder($"{stream} v{e.Version} after v{last} (seq {e.Sequence}, page {_pages})");
        _streamVersions[stream] = e.Version;
        if (e.CorrelationId is { } command && appendedAt.TryGetValue(command, out var appended))
            metrics.SubscriberLagMs.Add(Stopwatch.GetElapsedTime(appended).TotalMilliseconds);

        switch (e.Data)
        {
            case DocumentPosted doc:
                if (doc.Series is { } series)
                {
                    var lastNo = _lastNumbers.GetValueOrDefault(series);
                    if (doc.Number != lastNo + 1) OutOfOrder($"{series} no. {doc.Number} after {lastNo} (seq {e.Sequence}, page {_pages})");
                    _lastNumbers[series] = doc.Number ?? lastNo;
                }
                _state.Post(doc.Lines);
                break;
            case ShipmentPosted ship:
                var before = _state.Stock[(ship.ItemId, ship.LocationId)];
                _state.Stock[(ship.ItemId, ship.LocationId)] = (before.Quantity - ship.Quantity, before.Value - ship.Value, e.Version);
                _state.Post(ship.Lines);
                break;
            case StockRevalued reval:
                _state.Stock[(reval.ItemId, reval.LocationId)] = (_state.Stock[(reval.ItemId, reval.LocationId)].Quantity, reval.Value, e.Version);
                break;
            case ItemCostAdjusted cost:
                _state.Items[cost.ItemId] = (cost.UnitCost, e.Version);
                _state.Post(cost.Lines);
                break;
            case PartyRenamed rename:
                _state.Parties[rename.PartyId] = (rename.Name, e.Version);
                break;
            case ExchangeRatesImported rates:
                foreach (var (currency, rate) in rates.Rates) _state.Rates[currency] = rate;
                break;
            case PartyRegistered party:
                _state.Parties[party.PartyId] = (party.Name, e.Version);
                break;
            case ItemRegistered item:
                _state.Items[item.ItemId] = (item.UnitCost, e.Version);
                break;
            case StockOpened stock:
                _state.Stock[(stock.ItemId, stock.LocationId)] = (stock.Quantity, stock.Value, e.Version);
                break;
            case OpeningBalancePosted opening:
                _state.Post(opening.Lines);
                break;
            default:
                throw new InvalidOperationException($"Unknown event type {e.Data.GetType().Name}");
        }
        Interlocked.Increment(ref _delivered);
    }

    private void OutOfOrder(string example)
    {
        _outOfOrder++;
        if (_orderExamples.Count < 3) _orderExamples.Add(example);
    }

    /// <summary>Waits until every stored event was delivered (or a timeout), stops the daemon, and checks what it saw.</summary>
    public async Task<IReadOnlyList<Check>> DrainAndVerifyAsync(NpgsqlConnection conn, Func<Task> stopDaemon, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(stopDaemon);
        var stored = new HashSet<long>();
        await using (var cmd = new NpgsqlCommand("SELECT seq_id FROM mt_events WHERE type <> 'tombstone'", conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false)) stored.Add(r.GetInt64(0));

        var waited = Stopwatch.StartNew();
        while (Delivered < stored.Count && Volatile.Read(ref _fatal) is null && waited.Elapsed < DrainTimeout)
            await Task.Delay(20, ct).ConfigureAwait(false);
        await stopDaemon().ConfigureAwait(false);

        var missing = stored.Count(s => !_seen.Contains(s));
        var unknown = _seen.Count(s => !stored.Contains(s));
        var lag = metrics.SubscriberLagMs.Summarize();
        string F(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        var checks = new List<Check>
        {
            new("Subscriber ran without errors", _fatal is null, _fatal is null ? "no fatal errors" : $"stopped by {_fatal.GetType().Name}: {_fatal.Message}"),
            new("Subscriber saw every event exactly once", missing == 0 && unknown == 0 && _duplicates == 0,
                $"{stored.Count} events stored (seed included), {_seen.Count} delivered: {missing} never delivered, {_duplicates} delivered twice, {unknown} not in the store; "
                + $"lag p50/p95/max {F(lag.P50)}/{F(lag.P95)}/{F(lag.Max)} ms; {_pages} pages from the async daemon, {_sequenceGaps} sequence gaps passed, {_tombstones} tombstones"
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
}
