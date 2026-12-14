using System.Data;
using System.Text.Json;
using Npgsql;

namespace NewDay.Kernel.Postgres;

/// <summary>
/// Maintains the asynchronous read models of one tenant database (<see cref="IModuleBuilder.ReadModel{TRow}"/>)
/// and answers queries over them (<see cref="IReadModelStore"/>).
/// <para>
/// It reads committed events as a subscriber does (<see cref="EventSubscriber"/>): below the
/// high-water mark, in (transaction id, position) order, which is commit order for any two commands
/// that touch a common stream. Each batch folds events into a model's rows and stores the rows and
/// the model's cursor in one transaction, so every event takes effect exactly once, even across a crash.
/// A transaction-scoped advisory lock per model serialises projectors, so running more than one is safe.
/// </para>
/// <para>
/// When a model's registered version is higher than the version its rows were built with, the next
/// catch-up deletes its rows and folds the whole log again. A rebuild reads the log in the same order
/// as live delivery, so a rebuild of an unchanged model gives identical rows (scenario K10). Until it
/// has caught up, the model's rows lag the log. A projector whose version is lower than the stored
/// one (an older build still running during a deployment) leaves the model alone.
/// </para>
/// <para>
/// A fold that throws rolls its batch back and records the error (<see cref="ReadModelStatus.Error"/>);
/// that model stays at the event before and is tried again on each catch-up, while other models go on.
/// </para>
/// </summary>
public sealed class ReadModelProjector : IReadModelStore
{
    /// <summary>How long a catch-up waits before reading again while the high-water mark is held back.</summary>
    private static readonly TimeSpan HeldBackWait = TimeSpan.FromMilliseconds(10);

    private readonly NpgsqlDataSource _db;
    private readonly ModuleCatalog _catalog;
    private readonly EventStore _events;
    private readonly PersonalDataProtector _personal;
    private readonly bool _migrateOnFirstUse;
    private readonly int _batchSize;
    private volatile bool _migrated;

    /// <summary>Creates a projector.</summary>
    /// <param name="dataSource">The tenant database; not disposed by the projector.</param>
    /// <param name="catalog">The installed modules and their read models.</param>
    /// <param name="migrateOnFirstUse">Whether to create or upgrade the kernel's tables on first use (as <see cref="PostgresKernelOptions.MigrateOnFirstUse"/>).</param>
    /// <param name="batchSize">The most events folded per transaction.</param>
    /// <param name="personalDataKeys">
    /// The subjects' key store that seals and opens personal data in events and rows (spec personal-data decision 4); the
    /// database <c>{tenant database}_keys</c> when null.
    /// </param>
    public ReadModelProjector(NpgsqlDataSource dataSource, ModuleCatalog catalog, bool migrateOnFirstUse = true, int batchSize = 500, IPersonalDataKeyStore? personalDataKeys = null)
    {
        _db = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        _personal = new PersonalDataProtector(dataSource, personalDataKeys ?? PersonalDataProtector.DefaultKeys(dataSource, migrateOnFirstUse));
        _events = new EventStore(catalog, _personal);
        _migrateOnFirstUse = migrateOnFirstUse;
        _batchSize = batchSize;
    }

    /// <summary>
    /// Folds every committed event not yet applied into every read model. Returns when each has applied
    /// every event committed before the call, is stopped by a failing fold, or (built by a newer
    /// definition) is skipped. While a transaction elsewhere on the server holds the high-water mark
    /// back, it waits for it; cancel it to give up.
    /// </summary>
    /// <param name="cancellationToken">Cancels the call; a batch already stored stays stored.</param>
    /// <returns>The number of events applied, summed over the models.</returns>
    public async Task<int> CatchUpAsync(CancellationToken cancellationToken = default)
    {
        var applied = 0;
        var target = await TargetAsync(cancellationToken).ConfigureAwait(false);
        foreach (var model in _catalog.ReadModels.Keys.Order(StringComparer.Ordinal))
        {
            // A model built by a newer definition (-1) is skipped and applies nothing.
            applied += Math.Max(0, await CatchUpCoreAsync(Info(model), target, cancellationToken).ConfigureAwait(false));
        }

        return applied;
    }

    /// <summary>
    /// Folds every committed event not yet applied into one read model, rebuilding it first if its
    /// version is higher than the stored one. A fold that throws stops it (see <see cref="ReadModelStatus.Error"/>).
    /// Returns when it has applied every event committed before the call, waiting while a transaction
    /// elsewhere on the server holds the high-water mark back.
    /// </summary>
    /// <param name="model">The read model's name.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The number of events applied.</returns>
    /// <exception cref="InvalidOperationException">The model's rows were built by a newer version of its definition.</exception>
    public async Task<int> CatchUpAsync(string model, CancellationToken cancellationToken = default)
    {
        var info = Info(model);
        var applied = await CatchUpCoreAsync(info, await TargetAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        return applied >= 0
            ? applied
            : throw new InvalidOperationException($"Read model '{model}' was built by a newer version of its definition than {info.Version}; this build leaves it alone.");
    }

    /// <summary>The last position committed when a catch-up starts: what it must reach.</summary>
    private async Task<long> TargetAsync(CancellationToken cancellationToken)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await EventStore.LastPositionAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The events applied, or -1 when the stored rows come from a newer definition. Returns once the
    /// model's cursor has passed every event up to <paramref name="target"/>, or a fold failed. An empty
    /// batch with events still pending means the high-water mark is held back: wait and read again.
    /// </summary>
    private async Task<int> CatchUpCoreAsync(ReadModelInfo info, long target, CancellationToken cancellationToken)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var applied = 0;
        while (true)
        {
            var batch = await ApplyBatchAsync(connection, info, cancellationToken).ConfigureAwait(false);
            if (batch < 0)
            {
                return applied == 0 ? -1 : applied;
            }

            applied += batch;
            if (batch > 0)
            {
                continue;
            }

            var state = (await Sql.QueryAsync(
                connection, null, [Sql.Command("SELECT tx_id::text, position, error FROM read_model WHERE name = $1", info.Name)], cancellationToken).ConfigureAwait(false))[0];
            if (state.Count == 0 || state[0][2] is not null
                || !await EventStore.PendingAsync(connection, new SubscriberCursor((string)state[0][0]!, (long)state[0][1]!), target, cancellationToken).ConfigureAwait(false))
            {
                return applied;
            }

            await Task.Delay(HeldBackWait, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Deletes a read model's rows and folds the whole event log into it again.</summary>
    /// <param name="model">The read model's name.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The number of events applied.</returns>
    /// <exception cref="InvalidOperationException">The model's rows were built by a newer version of its definition.</exception>
    public async Task<int> RebuildAsync(string model, CancellationToken cancellationToken = default)
    {
        var info = Info(model);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using (var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
            await Sql.ExecuteAsync(connection, transaction, "SELECT pg_advisory_xact_lock($1)", cancellationToken, LockSet.ReadModelKey(model)).ConfigureAwait(false);
            if ((int?)await Sql.ScalarAsync(connection, transaction, "SELECT version FROM read_model WHERE name = $1", cancellationToken, model).ConfigureAwait(false) > info.Version)
            {
                throw new InvalidOperationException($"Read model '{model}' was built by a newer version of its definition than {info.Version}; this build does not rebuild it.");
            }

            await ResetAsync(connection, transaction, info, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return await CatchUpAsync(model, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Catches up until cancelled, waiting <paramref name="pollInterval"/> when nothing was applied. Returns when cancelled.</summary>
    /// <param name="pollInterval">The wait between empty polls.</param>
    /// <param name="cancellationToken">Stops the loop.</param>
    public async Task RunAsync(TimeSpan pollInterval, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (await CatchUpAsync(cancellationToken).ConfigureAwait(false) == 0)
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

    /// <inheritdoc />
    public async Task<TRow?> GetAsync<TRow>(string model, string key, CancellationToken cancellationToken = default)
        where TRow : class
    {
        var info = Info<TRow>(model);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var json = (string?)await Sql.ScalarAsync(connection, null, "SELECT data::text FROM read_model_row WHERE model = $1 AND key = $2", cancellationToken, model, key).ConfigureAwait(false);
        return json is null ? null : (TRow?)_personal.Keyring().Deserialize(json, info.RowType);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ReadModelRow<TRow>>> ListAsync<TRow>(string model, string? after = null, int limit = 100, CancellationToken cancellationToken = default)
        where TRow : class
    {
        var info = Info<TRow>(model);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = (await Sql.QueryAsync(
            connection,
            null,
            [Sql.Command("SELECT key, data::text FROM read_model_row WHERE model = $1 AND ($2::text IS NULL OR key > $2) ORDER BY key LIMIT $3", model, after, limit)],
            cancellationToken).ConfigureAwait(false))[0];
        var keyring = _personal.Keyring();
        return rows.Select(r => new ReadModelRow<TRow>((string)r[0]!, (TRow)keyring.Deserialize((string)r[1]!, info.RowType)!)).ToArray();
    }

    /// <inheritdoc />
    public async Task<ReadModelStatus> StatusAsync(string model, CancellationToken cancellationToken = default)
    {
        _ = Info(model);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = (await Sql.QueryAsync(connection, null, [Sql.Command("SELECT version, position, error FROM read_model WHERE name = $1", model)], cancellationToken).ConfigureAwait(false))[0];
        return row.Count == 0 ? new ReadModelStatus(model, 0, 0) : new ReadModelStatus(model, (int)row[0][0]!, (long)row[0][1]!, (string?)row[0][2]);
    }

    /// <summary>
    /// One transaction: lock the model, rebuild it if its version is higher than the stored one, read
    /// the next committed events after its cursor, fold them, and store the rows and the cursor.
    /// Returns the events applied (when a fold throws, those before it; the error is stored), or -1
    /// when the stored rows come from a newer definition.
    /// </summary>
    private async Task<int> ApplyBatchAsync(NpgsqlConnection connection, ReadModelInfo info, CancellationToken cancellationToken)
    {
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
        await Sql.ExecuteAsync(connection, transaction, "SELECT pg_advisory_xact_lock($1)", cancellationToken, LockSet.ReadModelKey(info.Name)).ConfigureAwait(false);
        var state = (await Sql.QueryAsync(
            connection, transaction, [Sql.Command("SELECT version, tx_id::text, position FROM read_model WHERE name = $1", info.Name)], cancellationToken).ConfigureAwait(false))[0];
        if (state.Count > 0 && (int)state[0][0]! > info.Version)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return -1;
        }

        if (state.Count == 0 || (int)state[0][0]! != info.Version)
        {
            // A new model or a new definition: start from an empty table and the beginning of the log.
            // Commit the reset on its own, so the read below runs in a transaction without an id of its
            // own, which would hold the high-water mark back.
            await ResetAsync(connection, transaction, info, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return await ApplyBatchAsync(connection, info, cancellationToken).ConfigureAwait(false);
        }

        var cursor = new SubscriberCursor((string)state[0][1]!, (long)state[0][2]!);
        var batch = await _events.ReadCommittedAsync(connection, cursor, _batchSize, cancellationToken).ConfigureAwait(false);
        if (batch.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }

        // Fold event by event: an event's changes join the batch only when its fold (and the rows'
        // serialization) succeeded, so a failing event leaves the batch as of the event before it.
        var loaded = new Dictionary<string, object?>(StringComparer.Ordinal);
        var keyring = _personal.Keyring();
        object? Load(string key)
        {
            if (!loaded.TryGetValue(key, out var row))
            {
                using var command = Sql.Statement(connection, transaction, "SELECT data::text FROM read_model_row WHERE model = $1 AND key = $2", info.Name, key);
                var json = command.ExecuteScalar() as string;
                loaded[key] = row = json is null ? null : keyring.Deserialize(json, info.RowType);
            }

            return row;
        }

        var changed = new Dictionary<string, (object? Row, string? Json)>(StringComparer.Ordinal);
        var order = new List<string>();
        var applied = 0;
        string? error = null;
        foreach (var (_, recorded) in batch)
        {
            var rows = new ReadModelBatch(key => changed.TryGetValue(key, out var c) ? c.Row : Load(key));
            List<(string Key, object? Row, string? Json)> folded;
            try
            {
                _catalog.ApplyReadModel(info.Name, recorded, rows);
                // Each row goes through JSON both ways, as it will be read back, so a row type that
                // does not survive the trip fails here, at its event, as in the in-memory kernel.
                folded = rows.Changes.Select(c =>
                {
                    if (c.Value is null)
                    {
                        return (c.Key, (object?)null, (string?)null);
                    }

                    var json = JsonSerializer.Serialize(c.Value, info.RowType, KernelJson.Options);
                    return (c.Key, JsonSerializer.Deserialize(json, info.RowType, KernelJson.Options), keyring.Serialize(c.Value));
                }).ToList();
            }
            catch (Exception e) when (e is not OperationCanceledException and not NpgsqlException)
            {
                // The fold is a module's code: store what came before, record why, let other models go on.
                error = $"Event at position {recorded.Position} ({recorded.ContractName}): {e.GetType().Name}: {e.Message}";
                break;
            }

            foreach (var (key, row, json) in folded)
            {
                if (!changed.ContainsKey(key))
                {
                    order.Add(key);
                }

                changed[key] = (row, json);
            }

            applied++;
        }

        await using var write = new NpgsqlBatch(connection, transaction);
        var puts = order.Where(k => changed[k].Json is not null).ToArray();
        var deletes = order.Where(k => changed[k].Json is null).ToArray();
        if (deletes.Length > 0)
        {
            write.BatchCommands.Add(Sql.Command("DELETE FROM read_model_row WHERE model = $1 AND key = ANY($2)", info.Name, deletes));
        }

        if (puts.Length > 0)
        {
            write.BatchCommands.Add(Sql.Command(
                """
                INSERT INTO read_model_row (model, key, data)
                SELECT $1, k, d FROM unnest($2::text[], $3::jsonb[]) AS x(k, d)
                ON CONFLICT (model, key) DO UPDATE SET data = excluded.data
                """,
                info.Name,
                puts,
                puts.Select(k => changed[k].Json).ToArray()));
        }

        // The cursor moves to the last event applied; the error (or none) is stored under the same lock.
        var last = applied > 0 ? batch[applied - 1].Cursor : cursor;
        write.BatchCommands.Add(Sql.Command(
            "UPDATE read_model SET tx_id = $2::xid8, position = $3, error = $4, updated_at = clock_timestamp() WHERE name = $1",
            info.Name,
            last.TransactionId,
            last.Position,
            error));
        await write.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return applied;
    }

    private static async Task ResetAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ReadModelInfo info, CancellationToken cancellationToken)
    {
        await Sql.ExecuteAsync(connection, transaction, "DELETE FROM read_model_row WHERE model = $1", cancellationToken, info.Name).ConfigureAwait(false);
        await Sql.ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO read_model (name, version, tx_id, position, error, updated_at) VALUES ($1, $2, '0'::xid8, 0, NULL, clock_timestamp())
            ON CONFLICT (name) DO UPDATE SET version = excluded.version, tx_id = excluded.tx_id, position = excluded.position, error = NULL, updated_at = excluded.updated_at
            """,
            cancellationToken,
            info.Name,
            info.Version).ConfigureAwait(false);
    }

    private ReadModelInfo Info(string model) =>
        _catalog.ReadModels.GetValueOrDefault(model) ?? throw new InvalidOperationException($"No read model is named '{model}'.");

    private ReadModelInfo Info<TRow>(string model)
    {
        var info = Info(model);
        return typeof(TRow).IsAssignableFrom(info.RowType)
            ? info
            : throw new InvalidOperationException($"Read model '{model}' holds {info.RowType.Name}, not {typeof(TRow).Name}.");
    }

    /// <summary>
    /// What a read or fold waits for first: the kernel's start checks when the kernel made this projector (spec
    /// personal-data PD56: nothing reads before pending erasures are applied); null for a projector of its own.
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
            // The kernel's start check migrates (with its own limits) or checks the schema, as the kernel's setting says.
            await ready(cancellationToken).ConfigureAwait(false);
        }
        else if (_migrateOnFirstUse)
        {
            await KernelSchema.MigrateAsync(_db, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return;
        }

        _migrated = true;
    }
}
