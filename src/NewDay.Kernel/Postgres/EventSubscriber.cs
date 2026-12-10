using System.Reflection;
using Npgsql;

namespace NewDay.Kernel.Postgres;

/// <summary>
/// Delivers committed events to one named consumer, at least once, and keeps its position in
/// <c>subscriber_position</c> so a new instance with the same name continues where the last stopped.
/// <para>
/// <b>High-water mark.</b> It reads only events whose transaction is older than the oldest
/// transaction still in flight (<c>pg_snapshot_xmin</c>), in (transaction id, position) order, so an
/// event that commits late is never skipped. Because the kernel takes all its locks before its first
/// write, this order is commit order for any two commands that touch a common stream, series or
/// setting, and each stream in version order. No event is skipped, and none is delivered twice
/// unless the consumer stops between handling events and storing its position.
/// </para>
/// The mark covers the whole database server: any transaction with an id anywhere on it (another
/// tenant's command, an autovacuum ANALYZE) holds every subscriber back until it ends, so a poll can
/// return nothing although events have committed. Use <see cref="CatchUpAsync"/> to wait until
/// everything committed so far has been delivered. Handlers must be idempotent: after a crash, events since the last stored position
/// are delivered again. Run one instance per name at a time; a second instance can only cause
/// redelivery, since a stored position never moves backwards.
/// </summary>
public sealed class EventSubscriber
{
    private readonly NpgsqlDataSource _db;
    private readonly EventStore _events;
    private readonly bool _migrateOnFirstUse;
    private bool _migrated;

    /// <summary>Creates a subscriber.</summary>
    /// <param name="dataSource">The tenant database.</param>
    /// <param name="catalog">The installed modules, to deserialize events.</param>
    /// <param name="name">The consumer's stable name.</param>
    /// <param name="personalDataKeys">
    /// The subjects' key store that opens personal data in the events delivered (spec personal-data decision 4; pass
    /// <see cref="PostgresKernel.PersonalDataKeys"/>); the database <c>{tenant database}_keys</c> when null.
    /// </param>
    /// <param name="migrateOnFirstUse">
    /// Whether the first poll may create or upgrade the kernel's tables (as <see cref="PostgresKernelOptions.MigrateOnFirstUse"/>).
    /// When false it never migrates: a poll throws while the schema is missing or old, and polls again once it is current
    /// (docs/specs/migration-off.md, #643). Host workers use <see cref="PostgresKernel.Subscriber(string)"/>, which follows the kernel;
    /// there this value is ignored and the kernel's start check decides.
    /// </param>
    public EventSubscriber(NpgsqlDataSource dataSource, ModuleCatalog catalog, string name, IPersonalDataKeyStore? personalDataKeys = null, bool migrateOnFirstUse = true)
    {
        _migrateOnFirstUse = migrateOnFirstUse;
        _db = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _events = new EventStore(catalog, new PersonalDataProtector(dataSource, personalDataKeys ?? PersonalDataProtector.DefaultKeys(dataSource, migrateOnFirstUse)));
        Name = name;
    }

    /// <summary>The consumer's name.</summary>
    public string Name { get; }

    /// <summary>
    /// Delivers up to <paramref name="maxEvents"/> events after the stored position, one at a time in
    /// delivery order, and stores the position after each batch. If the handler throws, the position of
    /// the last event it completed is stored and the exception is rethrown; the failed event comes again
    /// on the next poll.
    /// </summary>
    /// <param name="handler">Handles one event.</param>
    /// <param name="maxEvents">The most events to deliver in this call.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The number of events delivered.</returns>
    public async Task<int> PollAsync(Func<RecordedEvent, CancellationToken, Task> handler, int maxEvents = 500, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEvents, 1);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var start = await PositionAsync(connection, cancellationToken).ConfigureAwait(false);
        var batch = await _events.ReadCommittedAsync(connection, start, maxEvents, cancellationToken).ConfigureAwait(false);
        var delivered = 0;
        try
        {
            foreach (var (_, recorded) in batch)
            {
                await handler(recorded, cancellationToken).ConfigureAwait(false);
                delivered++;
            }
        }
        finally
        {
            if (delivered > 0)
            {
                // Stored even when the handler failed or the call was cancelled, so completed events are
                // not delivered again. Not cancellable: losing it would only cause redelivery.
                await SaveAsync(connection, batch[delivered - 1].Cursor, CancellationToken.None).ConfigureAwait(false);
            }
        }

        return delivered;
    }

    /// <summary>
    /// Delivers every event committed before the call (and whatever else comes first in delivery
    /// order), and returns once the stored position has passed all of them. While a transaction
    /// elsewhere on the server holds the high-water mark back, it waits for it, checking every
    /// <paramref name="pollInterval"/>; cancel it to give up. Handler failures behave as in <see cref="PollAsync"/>.
    /// </summary>
    /// <param name="handler">Handles one event.</param>
    /// <param name="pollInterval">The wait between checks while held back; 10 ms when null.</param>
    /// <param name="cancellationToken">Cancels the call; events delivered so far stay delivered.</param>
    /// <returns>The number of events delivered.</returns>
    public async Task<int> CatchUpAsync(Func<RecordedEvent, CancellationToken, Task> handler, TimeSpan? pollInterval = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handler);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        long target;
        await using (var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            target = await EventStore.LastPositionAsync(connection, cancellationToken).ConfigureAwait(false);
        }

        var delivered = 0;
        while (true)
        {
            var batch = await PollAsync(handler, cancellationToken: cancellationToken).ConfigureAwait(false);
            delivered += batch;
            if (batch > 0)
            {
                continue;
            }

            await using (var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            {
                var position = await PositionAsync(connection, cancellationToken).ConfigureAwait(false);
                if (!await EventStore.PendingAsync(connection, position, target, cancellationToken).ConfigureAwait(false))
                {
                    return delivered;
                }
            }

            await Task.Delay(pollInterval ?? TimeSpan.FromMilliseconds(10), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits until every event committed before the call is below the high-water mark, so the next
    /// <see cref="PollAsync"/> can deliver all of them (up to its limit). Delivers nothing. Useful where a
    /// caller needs a poll to see a known set of events, e.g. in tests; cancel it to give up.
    /// </summary>
    /// <param name="pollInterval">The wait between checks while held back; 10 ms when null.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public async Task WaitUntilDeliverableAsync(TimeSpan? pollInterval = null, CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var target = await EventStore.LastPositionAsync(connection, cancellationToken).ConfigureAwait(false);
        while (!await EventStore.DeliverableAsync(connection, target, cancellationToken).ConfigureAwait(false))
        {
            await Task.Delay(pollInterval ?? TimeSpan.FromMilliseconds(10), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Polls until cancelled, waiting <paramref name="pollInterval"/> when there is nothing to deliver. Returns when cancelled.</summary>
    /// <param name="handler">Handles one event.</param>
    /// <param name="pollInterval">The wait between empty polls.</param>
    /// <param name="cancellationToken">Stops the loop.</param>
    public async Task RunAsync(Func<RecordedEvent, CancellationToken, Task> handler, TimeSpan pollInterval, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handler);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (await PollAsync(handler, cancellationToken: cancellationToken).ConfigureAwait(false) == 0)
                {
                    await Task.Delay(pollInterval, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopped.
        }
    }

    /// <summary>
    /// What the first delivery waits for: the kernel's start check when the kernel made this subscriber (it migrates or checks
    /// the schema as the kernel's setting says); null for a subscriber of its own.
    /// </summary>
    internal Func<CancellationToken, Task>? Ready { get; init; }

    private async Task EnsureMigratedAsync(CancellationToken cancellationToken)
    {
        if (_migrated)
        {
            return;
        }

        if (Ready is { } ready)
        {
            await ready(cancellationToken).ConfigureAwait(false);
        }
        else if (_migrateOnFirstUse)
        {
            await KernelSchema.MigrateAsync(_db, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // Migration off (#643): never create or upgrade; throw while the schema is not current, and try again next poll.
            await KernelSchema.EnsureCurrentAsync(_db, cancellationToken).ConfigureAwait(false);
        }

        _migrated = true;
    }

    private async Task<SubscriberCursor> PositionAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = Sql.Statement(connection, null, "SELECT tx_id::text, position FROM subscriber_position WHERE name = $1", Name);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new SubscriberCursor(reader.GetString(0), reader.GetInt64(1))
            : SubscriberCursor.Start;
    }

    private Task SaveAsync(NpgsqlConnection connection, SubscriberCursor cursor, CancellationToken cancellationToken) => Sql.ExecuteAsync(
        connection,
        null,
        """
        INSERT INTO subscriber_position (name, tx_id, position, updated_at) VALUES ($1, $2::xid8, $3, clock_timestamp())
        ON CONFLICT (name) DO UPDATE SET tx_id = excluded.tx_id, position = excluded.position, updated_at = excluded.updated_at
        WHERE (subscriber_position.tx_id, subscriber_position.position) < (excluded.tx_id, excluded.position)
        """,
        cancellationToken,
        Name,
        cursor.TransactionId,
        cursor.Position);
}

/// <summary>Delivers committed events to the async reactors the modules registered.</summary>
public static class AsyncReactorDispatch
{
    /// <summary>A subscriber handler that runs every <see cref="IAsyncReactor{TEvent}"/> registered for the event's type, in registration order.</summary>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="kernel">The kernel reactors issue follow-up commands to.</param>
    public static Func<RecordedEvent, CancellationToken, Task> Handler(ModuleCatalog catalog, IKernel kernel)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(kernel);
        return async (recorded, cancellationToken) =>
        {
            ArgumentNullException.ThrowIfNull(recorded);
            var type = recorded.Event.GetType();
            var reactors = catalog.AsyncReactors(type);
            if (reactors.Count == 0)
            {
                return;
            }

            var react = typeof(IAsyncReactor<>).MakeGenericType(type).GetMethod(nameof(IAsyncReactor<Event>.ReactAsync))!;
            foreach (var reactor in reactors)
            {
                var task = (Task)react.Invoke(reactor, BindingFlags.DoNotWrapExceptions, null, [recorded.Event, recorded, kernel, cancellationToken], null)!;
                await task.ConfigureAwait(false);
            }
        };
    }
}
