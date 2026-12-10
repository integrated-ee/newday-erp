using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Spike.Harness;
using Spike.Model;
using Spike.Paths.OwnTables;

namespace Spike.Paths.Costing;

/// <summary>
/// The background costing worker. Every <see cref="PollInterval"/> it finds the items and locations
/// with cost pending (stock stream version past the costed version), reads their movements from the
/// events in stream order, and sends one <see cref="ApplyCost"/> per item and location through the
/// same two-phase executor as every other command. A batch holds the pending movements of one item,
/// location and posting date, at most <see cref="MaxBatch"/>.
/// <para>No high-water mark is needed: a stock row's version commits with the event that bumped it,
/// and versions of one stream commit in order under its lock, so every version up to the one the
/// worker sees is committed and readable.</para>
/// <para>Command ids are derived from the item, location and version range, so the same batch sent
/// twice is a duplicate; a batch with other boundaries is refused because costing no longer stands
/// at its start.</para>
/// </summary>
internal sealed class CostingWorker : IAsyncDisposable
{
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(100);
    public const int MaxBatch = 1_000;
    private const int Parallelism = 4;

    private const string PendingSql = "SELECT item_id, location_id, applied_version FROM cost_pending";
    private const string MovementsSql = """
        SELECT stream_version, type, data::text, (extract(epoch FROM clock_timestamp() - appended_at) * 1000)::float8
        FROM event WHERE stream_id = $1 AND stream_version > $2 ORDER BY stream_version LIMIT $3
        """;

    private readonly OwnTablesPath _path;
    private readonly Sabotage _sabotage;
    private readonly TimeSpan _pollInterval;
    private readonly CancellationTokenSource _stop = new();
    private Task _loop = Task.CompletedTask;
    private long _batches, _movements, _passes, _pollErrors;
    private Exception? _fatal;

    public CostingWorker(OwnTablesPath path, Sabotage sabotage, TimeSpan pollInterval)
    {
        _path = path;
        _sabotage = sabotage;
        _pollInterval = pollInterval;
    }

    /// <summary>Every batch that committed (or was found committed), in no particular order.</summary>
    public ConcurrentBag<ApplyCost> Committed { get; } = [];

    /// <summary>From a movement's event being appended to the commit of the batch that costed it.</summary>
    public SampleSet LagMs { get; } = new();

    /// <summary>Movements waiting for their cost, sampled at the start of every pass.</summary>
    public SampleSet Backlog { get; } = new();

    /// <summary>Batch commands that ended other than committed, by error code.</summary>
    public ConcurrentDictionary<string, long> Failures { get; } = new(StringComparer.Ordinal);

    public long Batches => Interlocked.Read(ref _batches);
    public long Movements => Interlocked.Read(ref _movements);
    public long PollErrors => Interlocked.Read(ref _pollErrors);
    public Exception? Fatal => Volatile.Read(ref _fatal);
    public TimeSpan PollInterval => _pollInterval;

    public void Start() => _loop = Task.Run(() => RunAsync(_stop.Token), CancellationToken.None);

    private async Task RunAsync(CancellationToken ct)
    {
        var more = false;
        while (!ct.IsCancellationRequested)
        {
            if (!more)   // a full batch means more is waiting: go on without waiting
            {
                try { await Task.Delay(_pollInterval, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
            more = false;
            try
            {
                more = await PassAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (NpgsqlException e) when (e is not PostgresException)
            {
                Interlocked.Increment(ref _pollErrors);   // e.g. a dropped connection: try again next pass
            }
#pragma warning disable CA1031 // Anything else is a bug: stop and report it as a failed check.
            catch (Exception e)
#pragma warning restore CA1031
            {
                Volatile.Write(ref _fatal, e);
                return;
            }
        }
    }

    /// <summary>One pass over everything pending. Returns true if some batch was full, so more is waiting.</summary>
    public async Task<bool> PassAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _passes);
        var pending = new List<(Guid Item, Guid Location, long Applied)>();
        await using (var conn = await _path.Db.OpenConnectionAsync(ct).ConfigureAwait(false))
        await using (var cmd = new NpgsqlCommand(PendingSql, conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false)) pending.Add((r.GetGuid(0), r.GetGuid(1), r.GetInt64(2)));
        var skipped = _sabotage.HasFlag(Sabotage.WorkerSkipsHotItem) ? _path.Seed.HotItems[0].Id : Guid.Empty;
        pending.RemoveAll(p => p.Item == skipped);

        var full = 0;
        await Parallel.ForEachAsync(pending, new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct }, async (p, token) =>
        {
            if (await CostAsync(p.Item, p.Location, p.Applied, token).ConfigureAwait(false)) Interlocked.Increment(ref full);
        }).ConfigureAwait(false);
        return full > 0;
    }

    /// <summary>Costs the next batch of one item and location. Returns true if the batch was full.</summary>
    private async Task<bool> CostAsync(Guid item, Guid location, long applied, CancellationToken ct)
    {
        var read = Stopwatch.StartNew();
        var movements = new List<(StockMovement Movement, double AgeMs)>();
        await using (var conn = await _path.Db.OpenConnectionAsync(ct).ConfigureAwait(false))
        await using (var cmd = new NpgsqlCommand(MovementsSql, conn))
        {
            foreach (var v in new object[] { Streams.Stock(item, location), applied, MaxBatch }) cmd.Parameters.Add(new NpgsqlParameter { Value = v });
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                movements.Add((ToMovement(r.GetInt64(0), r.GetString(1), r.GetString(2)), r.GetDouble(3)));
        }
        Backlog.Add(movements.Count);
        if (movements.Count == 0) return false;

        // One posting date per batch, so the adjustment is one journal entry on one date.
        var date = movements[0].Movement.PostingDate;
        var batch = movements.TakeWhile(m => m.Movement.PostingDate == date).ToList();
        var command = new ApplyCost(BatchId(item, location, applied, applied + batch.Count), item, location, applied, batch.Select(m => m.Movement).ToList());
        var outcome = await _path.ExecuteAsync(command, ct).ConfigureAwait(false);
        if (outcome.Committed)
        {
            Committed.Add(command);
            Interlocked.Increment(ref _batches);
            Interlocked.Add(ref _movements, batch.Count);
            var sinceRead = read.Elapsed.TotalMilliseconds;
            foreach (var m in batch) LagMs.Add(m.AgeMs + sinceRead);
        }
        else
        {
            Failures.AddOrUpdate(outcome.ErrorCode ?? outcome.Status.ToString(), 1, (_, n) => n + 1);
        }
        return movements.Count == MaxBatch && batch.Count == movements.Count;
    }

    /// <summary>A movement as the costing engine sees it, from its event on the stock stream.</summary>
    public static StockMovement ToMovement(long version, string type, string data) => type switch
    {
        nameof(GoodsShipped) => JsonSerializer.Deserialize<GoodsShipped>(data, EventJson.Options) is { } s
            ? new StockMovement(version, false, s.Quantity, s.Value, s.PostingDate)
            : throw new InvalidOperationException("Empty event"),
        nameof(GoodsReceived) => JsonSerializer.Deserialize<GoodsReceived>(data, EventJson.Options) is { } g
            ? new StockMovement(version, true, g.Quantity, g.Value, g.PostingDate)
            : throw new InvalidOperationException("Empty event"),
        _ => throw new InvalidOperationException($"Event {type} on a stock stream is not a movement the costing engine knows"),
    };

    /// <summary>A command id that is the same every time the same batch is sent.</summary>
    public static Guid BatchId(Guid item, Guid location, long from, long to, string salt = "")
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"cost-apply|{item}|{location}|{from}|{to}|{salt}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    public async Task StopAsync()
    {
        if (_stop.IsCancellationRequested) return;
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
