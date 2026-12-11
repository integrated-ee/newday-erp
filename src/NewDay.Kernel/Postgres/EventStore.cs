using System.Text.Json;
using Npgsql;

namespace NewDay.Kernel.Postgres;

/// <summary>A subscriber's position: the transaction id (xid8, as text) and position of the last event delivered.</summary>
/// <param name="TransactionId">The xid8 of the last delivered event's transaction, as text; "0" before the first.</param>
/// <param name="Position">The last delivered event's position; 0 before the first.</param>
internal sealed record SubscriberCursor(string TransactionId, long Position)
{
    public static SubscriberCursor Start { get; } = new("0", 0);
}

/// <summary>
/// The event store on the kernel's own <c>event</c> table (see <see cref="KernelSchema"/>; Q1 chose
/// own tables over Marten). The kernel appends inside its commit transaction (events, projections,
/// journal and number series commit together) and reads events only through this class, which keeps
/// the store's SQL in one place. Nothing may be appended before the executor holds its locks: the
/// rows' transaction id orders subscriber delivery.
/// </summary>
internal sealed class EventStore(ModuleCatalog catalog, PersonalDataProtector protector)
{
    private const string Columns = "position, category, key, version, command_id, contract_name, data::text, committed_at";

    /// <summary>The statement that appends <paramref name="events"/> in order, for the commit batch.</summary>
    public static NpgsqlBatchCommand Append(IReadOnlyList<PendingEvent> events, CommandContext context, DateTimeOffset committedAt, PersonalDataKeyring keyring) => Sql.Command(
        """
        INSERT INTO event (category, key, version, contract_name, data, command_id, company, actor_id, actor_kind, correlation_id, committed_at)
        SELECT c, k, v, n, d, i, $7, $8, $9, $10::uuid, $11
        FROM unnest($1::text[], $2::text[], $3::bigint[], $4::text[], $5::jsonb[], $6::uuid[]) WITH ORDINALITY AS x(c, k, v, n, d, i, o)
        ORDER BY o
        """,
        events.Select(e => e.Stream.Category).ToArray(),
        events.Select(e => e.Stream.Key).ToArray(),
        events.Select(e => e.Version).ToArray(),
        events.Select(e => e.ContractName).ToArray(),
        events.Select(e => keyring.Serialize(e.Event)).ToArray(),
        events.Select(e => e.CommandId).ToArray(),
        context.Company.Value,
        context.Actor.Id,
        KernelJson.Serialize(context.Actor.Kind).Trim('"'),
        context.CorrelationId,
        committedAt);

    /// <summary>Every committed event, in position order.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <param name="timeout">The command timeout in seconds, 0 for none (a projection build reads the whole log); null for the connection's default.</param>
    public async Task<IReadOnlyList<RecordedEvent>> ReadAllAsync(NpgsqlConnection connection, CancellationToken cancellationToken, int? timeout = null)
    {
        await using var command = Sql.Statement(connection, null, $"SELECT {Columns} FROM event ORDER BY position");
        if (timeout is { } seconds)
        {
            command.CommandTimeout = seconds;
        }

        return await ReadAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The highest position committed so far; 0 when the log is empty.</summary>
    public static async Task<long> LastPositionAsync(NpgsqlConnection connection, CancellationToken cancellationToken) =>
        (long)(await Sql.ScalarAsync(connection, null, "SELECT coalesce(max(position), 0) FROM event", cancellationToken).ConfigureAwait(false))!;

    /// <summary>
    /// True when a committed event at or below <paramref name="upTo"/> lies after <paramref name="after"/>
    /// in delivery order, i.e. a consumer at <paramref name="after"/> has not had it yet. Events below a
    /// cursor were all delivered: the high-water mark lets a cursor pass only ended transactions.
    /// </summary>
    public static async Task<bool> PendingAsync(NpgsqlConnection connection, SubscriberCursor after, long upTo, CancellationToken cancellationToken) =>
        (bool)(await Sql.ScalarAsync(
            connection,
            null,
            "SELECT EXISTS (SELECT 1 FROM event WHERE position <= $3 AND (tx_id, position) > ($1::xid8, $2))",
            cancellationToken,
            after.TransactionId,
            after.Position,
            upTo).ConfigureAwait(false))!;

    /// <summary>True when every committed event at or below <paramref name="upTo"/> is below the high-water mark, i.e. deliverable now.</summary>
    public static async Task<bool> DeliverableAsync(NpgsqlConnection connection, long upTo, CancellationToken cancellationToken) =>
        (bool)(await Sql.ScalarAsync(
            connection,
            null,
            "SELECT NOT EXISTS (SELECT 1 FROM event WHERE position <= $1 AND tx_id >= pg_snapshot_xmin(pg_current_snapshot()))",
            cancellationToken,
            upTo).ConfigureAwait(false))!;

    /// <summary>Every event of a stream, in version order.</summary>
    public async Task<IReadOnlyList<RecordedEvent>> ReadStreamAsync(NpgsqlConnection connection, StreamId stream, CancellationToken cancellationToken)
    {
        await using var command = Sql.Statement(connection, null, $"SELECT {Columns} FROM event WHERE category = $1 AND key = $2 ORDER BY version", stream.Category, stream.Key);
        return await ReadAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Every event of the given streams, in position order.</summary>
    public async Task<IReadOnlyList<RecordedEvent>> ReadStreamsAsync(NpgsqlConnection connection, IReadOnlyCollection<StreamId> streams, CancellationToken cancellationToken)
    {
        await using var command = Sql.Statement(
            connection,
            null,
            $"SELECT {Columns} FROM event WHERE (category, key) IN (SELECT c, k FROM unnest($1::text[], $2::text[]) AS w(c, k)) ORDER BY position",
            streams.Select(s => s.Category).ToArray(),
            streams.Select(s => s.Key).ToArray());
        return await ReadAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The events the given commands appended, in position order.</summary>
    public async Task<IReadOnlyList<RecordedEvent>> ReadByCommandsAsync(NpgsqlConnection connection, IReadOnlyList<Guid> commandIds, CancellationToken cancellationToken)
    {
        await using var command = Sql.Statement(connection, null, $"SELECT {Columns} FROM event WHERE command_id = ANY($1) ORDER BY position", commandIds.ToArray());
        return await ReadAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(SubscriberCursor Cursor, RecordedEvent Event)>> ReadCommittedAsync(
        NpgsqlConnection connection, SubscriberCursor after, int max, CancellationToken cancellationToken)
    {
        await using var command = Sql.Statement(
            connection,
            null,
            $"""
            -- Order by the xid8 column itself: an output column named tx_id (text) would sort '1001' before '999'.
            SELECT e.tx_id::text AS tx, {Columns}
            FROM event e
            WHERE (e.tx_id, e.position) > ($1::xid8, $2) AND e.tx_id < pg_snapshot_xmin(pg_current_snapshot())
            ORDER BY e.tx_id, e.position
            LIMIT $3
            """,
            after.TransactionId,
            after.Position,
            max);
        var result = new List<(SubscriberCursor, RecordedEvent)>();
        var keyring = protector.Keyring();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var recorded = Read(reader, 1, keyring);
            result.Add((new SubscriberCursor(reader.GetString(0), recorded.Position), recorded));
        }

        return result;
    }

    private async Task<IReadOnlyList<RecordedEvent>> ReadAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        var result = new List<RecordedEvent>();
        var keyring = protector.Keyring();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(Read(reader, 0, keyring));
        }

        return result;
    }

    /// <summary>Every event of the given commands as stored (sealed), with the type of each: what an export reads.</summary>
    public async Task<IReadOnlyList<(RecordedEvent Event, string Json, Type Type)>> ReadStoredContainingAsync(NpgsqlConnection connection, string text, CancellationToken cancellationToken)
    {
        await using var command = Sql.Statement(connection, null, $"SELECT {Columns} FROM event WHERE strpos(data::text, $1) > 0 ORDER BY position", text);
        var result = new List<(RecordedEvent, string, Type)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var contractName = reader.GetString(5);
            var type = catalog.EventTypeOrPartner(contractName)
                ?? throw new InvalidOperationException($"Stored event type '{contractName}' is not registered by any installed module.");
            var json = reader.GetString(6);
            result.Add((new RecordedEvent(
                new StreamId(reader.GetString(1), reader.GetString(2)), reader.GetInt64(3), reader.GetInt64(0), reader.GetGuid(4), contractName, null!, reader.GetFieldValue<DateTimeOffset>(7)), json, type));
        }

        return result;
    }

    private RecordedEvent Read(NpgsqlDataReader reader, int first, PersonalDataKeyring keyring)
    {
        var contractName = reader.GetString(first + 5);
        var type = catalog.EventTypeOrPartner(contractName)
            ?? throw new InvalidOperationException($"Stored event type '{contractName}' is not registered by any installed module.");
        var @event = (Event)(keyring.Deserialize(reader.GetString(first + 6), type)
            ?? throw new InvalidOperationException($"Stored event {reader.GetInt64(first)} is null."));
        return new RecordedEvent(
            new StreamId(reader.GetString(first + 1), reader.GetString(first + 2)),
            reader.GetInt64(first + 3),
            reader.GetInt64(first),
            reader.GetGuid(first + 4),
            contractName,
            @event,
            reader.GetFieldValue<DateTimeOffset>(first + 7));
    }
}
