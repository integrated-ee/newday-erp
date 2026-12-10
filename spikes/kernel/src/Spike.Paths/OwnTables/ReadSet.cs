using System.Globalization;
using Npgsql;

namespace Spike.Paths.OwnTables;

/// <summary>Event stream ids. A stream id is also the name of the lock that guards the stream.</summary>
internal static class Streams
{
    public static string Item(Guid id) => "item/" + id;
    public static string Stock(Guid item, Guid location) => "stock/" + item + "/" + location;
    public static string Party(Guid id) => "party/" + id;
    public static string Document(string kind, Guid commandId) => kind + "/" + commandId;

    /// <summary>The costing engine's stream for one item and location: its layers, consumptions and adjustments.</summary>
    public static string Cost(Guid item, Guid location) => "cost/" + item + "/" + location;
    public static string Period(DateOnly start) => "period/" + start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Lock names that are not event streams: a number series, one currency's rates, and the period table.</summary>
    public static string Series(string code) => "series/" + code;
    public static string Rate(string currency) => "rate/" + currency;
    public const string Periods = "periods";
}

/// <summary>Stable 64-bit keys for <c>pg_advisory_xact_lock</c>, one per lock name.</summary>
internal static class LockKeys
{
    /// <summary>FNV-1a, deterministic across processes. A collision only makes two names share a lock.</summary>
    public static long Of(string name)
    {
        var hash = 14695981039346656037UL;
        foreach (var ch in name)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }
        return unchecked((long)hash);
    }
}

internal enum RowKind { Item, Stock, Party, Rate, CostState, Periods, CostPending, StockWithValue }

/// <summary>
/// One row a handler reads. Phase 1 reads it on a snapshot; phase 2 reads it again under its lock
/// and compares the <see cref="ReadResult.Token"/>: the row version, or — for read-mostly data
/// such as exchange rates — the value the handler used, so a rate import invalidates only commands
/// that used a rate it changed.
/// </summary>
internal sealed record Read(RowKind Kind, Guid Id, Guid Location, string? Currency, DateOnly Date, bool ForWrite)
{
    public static Read Item(Guid id, bool forWrite) => new(RowKind.Item, id, default, null, default, forWrite);
    public static Read Stock(Guid item, Guid location, bool forWrite) => new(RowKind.Stock, item, location, null, default, forWrite);
    public static Read Party(Guid id, bool forWrite) => new(RowKind.Party, id, default, null, default, forWrite);
    public static Read Rate(string currency, DateOnly date) => new(RowKind.Rate, default, default, currency, date, false);

    /// <summary>
    /// Costing state of one item and location with its open layers (as JSON) in one row. Only
    /// commands that change the layers bump its version, so the version stands for every layer.
    /// </summary>
    public static Read CostState(Guid item, Guid location, bool forWrite) => new(RowKind.CostState, item, location, null, default, forWrite);

    /// <summary>Every period and whether it is closed, as one value: read-mostly, invalidates only when a period closes.</summary>
    public static Read Periods(bool forWrite) => new(RowKind.Periods, default, default, null, default, forWrite);

    /// <summary>
    /// A stock row whose token is its version and its value, for a variant where something changes
    /// the value without a new version (a cost adjustment): a command that used the value reruns.
    /// </summary>
    public static Read StockWithValue(Guid item, Guid location, bool forWrite) => new(RowKind.StockWithValue, item, location, null, default, forWrite);

    /// <summary>
    /// How many stock movements dated on or before <paramref name="upTo"/> still wait for their
    /// actual cost, across all items. Guarded by the period lock.
    /// </summary>
    public static Read CostPending(DateOnly upTo) => new(RowKind.CostPending, default, default, null, upTo, false);

    /// <summary>The lock that guards this row: its stream, or for rates the currency.</summary>
    public string LockName => Kind switch
    {
        RowKind.Item => Streams.Item(Id),
        RowKind.Stock or RowKind.StockWithValue => Streams.Stock(Id, Location),
        RowKind.Party => Streams.Party(Id),
        RowKind.CostState => Streams.Cost(Id, Location),
        RowKind.Periods or RowKind.CostPending => Streams.Periods,
        _ => Streams.Rate(Currency!),
    };

    /// <summary>The first column is the token phase 2 compares.</summary>
    public NpgsqlBatchCommand ToCommand() => Kind switch
    {
        RowKind.Item => Sql.Command("SELECT version, unit_cost FROM item WHERE id = $1", Id),
        RowKind.Stock => Sql.Command("SELECT version, quantity, value FROM stock WHERE item_id = $1 AND location_id = $2", Id, Location),
        RowKind.Party => Sql.Command("SELECT version, name FROM party WHERE id = $1", Id),
        RowKind.CostState => Sql.Command("""
            SELECT c.version, c.applied_version, c.next_layer,
                   (SELECT coalesce(jsonb_agg(jsonb_build_array(l.layer_no, l.quantity, l.value, l.remaining_quantity, l.remaining_value, l.source_version)
                                              ORDER BY l.layer_no), '[]'::jsonb)
                    FROM cost_layer l WHERE l.item_id = c.item_id AND l.location_id = c.location_id AND l.remaining_quantity > 0)::text
            FROM cost_state c WHERE c.item_id = $1 AND c.location_id = $2
            """, Id, Location),
        RowKind.Periods => Sql.Command("SELECT string_agg(start_date::text || CASE WHEN closed THEN '=closed' ELSE '=open' END, ',' ORDER BY start_date) FROM period"),
        RowKind.CostPending => Sql.Command("""
            SELECT count(*) FROM cost_pending p
            JOIN event e ON e.stream_id = 'stock/' || p.item_id || '/' || p.location_id AND e.stream_version > p.applied_version
            WHERE (e.data->>'postingDate')::date <= $1
            """, Date),
        RowKind.StockWithValue => Sql.Command(
            "SELECT version::text || '/' || value::text, quantity, value, version FROM stock WHERE item_id = $1 AND location_id = $2", Id, Location),
        _ => Sql.Command("SELECT rate FROM exchange_rate WHERE currency = $1 AND rate_date <= $2 ORDER BY rate_date DESC LIMIT 1", Currency, Date),
    };
}

/// <summary>What one read returned; <see cref="Row"/> is null when the row does not exist.</summary>
internal sealed record ReadResult(Read Read, object?[]? Row)
{
    public object? Token => Row?[0];
}

/// <summary>The state a handler decides on: the result of every read in its plan, in plan order.</summary>
internal sealed class Snapshot(IReadOnlyList<ReadResult> results)
{
    public static readonly Snapshot Empty = new([]);

    public IReadOnlyList<ReadResult> Results => results;

    public (decimal UnitCost, long Version) Item(Guid id)
    {
        var row = Find(RowKind.Item, r => r.Id == id) ?? throw new InvalidOperationException($"Item {id} not found");
        return ((decimal)row[1]!, (long)row[0]!);
    }

    public (decimal Quantity, decimal Value, long Version) Stock(Guid item, Guid location)
    {
        var row = Find(RowKind.Stock, r => r.Id == item && r.Location == location) ?? throw new InvalidOperationException($"Stock {item}/{location} not found");
        return ((decimal)row[1]!, (decimal)row[2]!, (long)row[0]!);
    }

    /// <summary>Every stock row of the item the plan read, in plan order.</summary>
    public IReadOnlyList<(Guid Location, decimal Quantity, decimal Value, long Version)> StockOf(Guid item) =>
        results.Where(r => r.Read.Kind == RowKind.Stock && r.Read.Id == item && r.Row is not null)
            .Select(r => (r.Read.Location, (decimal)r.Row![1]!, (decimal)r.Row[2]!, (long)r.Row[0]!)).ToList();

    public (string Name, long Version)? Party(Guid id) =>
        Find(RowKind.Party, r => r.Id == id) is { } row ? ((string)row[1]!, Convert.ToInt64(row[0], CultureInfo.InvariantCulture)) : null;

    public decimal Rate(string currency) => currency == "EUR"
        ? 1m
        : (decimal)(Find(RowKind.Rate, r => r.Currency == currency)?[0] ?? throw new InvalidOperationException($"No rate for {currency}"));

    /// <summary>The reads whose token differs in <paramref name="current"/>, taken from the same plan.</summary>
    public IReadOnlyList<Read> ChangedIn(Snapshot current) =>
        results.Where((r, i) => !Equals(r.Token, current.Results[i].Token)).Select(r => r.Read).ToList();

    private object?[]? Find(RowKind kind, Func<Read, bool> match) =>
        results.FirstOrDefault(r => r.Read.Kind == kind && match(r.Read)) is { } found
            ? found.Row
            : throw new InvalidOperationException($"The handler read a {kind} row its plan does not declare");
}

/// <summary>Phase 2 found that a row the handler read had changed; the whole command reruns.</summary>
internal sealed class ReadSetConflictException(IReadOnlyList<Read> changed)
    : Exception($"Read set changed: {string.Join(", ", changed.Select(r => r.LockName))}")
{
    public IReadOnlyList<Read> Changed { get; } = changed;
}

internal static class Sql
{
    public static NpgsqlBatchCommand Command(string sql, params object?[] args)
    {
        var c = new NpgsqlBatchCommand(sql);
        foreach (var a in args) c.Parameters.Add(new NpgsqlParameter { Value = a ?? DBNull.Value });
        return c;
    }

    /// <summary>Runs every command in one round trip and returns each one's rows. Every command must return a result set.</summary>
    public static async Task<IReadOnlyList<IReadOnlyList<object?[]>>> QueryAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, IReadOnlyList<NpgsqlBatchCommand> commands, CancellationToken ct)
    {
        await using var batch = new NpgsqlBatch(conn, tx);
        foreach (var c in commands) batch.BatchCommands.Add(c);
        var results = new List<IReadOnlyList<object?[]>>(commands.Count);
        await using var reader = await batch.ExecuteReaderAsync(ct).ConfigureAwait(false);
        do
        {
            var rows = new List<object?[]>();
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var values = new object?[reader.FieldCount];
                reader.GetValues(values!);
                for (var i = 0; i < values.Length; i++) if (values[i] is DBNull) values[i] = null;
                rows.Add(values);
            }
            results.Add(rows);
        } while (await reader.NextResultAsync(ct).ConfigureAwait(false));
        if (results.Count != commands.Count)
            throw new InvalidOperationException($"Batch of {commands.Count} commands returned {results.Count} result sets");
        return results;
    }
}
