using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace NewDay.Kernel.Postgres;

/// <summary>
/// The production kernel on PostgreSQL 17: one database per tenant. It runs the same
/// <see cref="PlanRunner"/> as the in-memory kernel and commits its outcome with two-phase execution:
/// <list type="number">
/// <item><b>Phase 1</b> decides the plan on a REPEATABLE READ snapshot, outside any write transaction,
/// recording the read set.</item>
/// <item><b>Phase 2</b> opens a short READ COMMITTED transaction, takes advisory locks (shared for
/// streams read, exclusive for streams written and number series drawn) in key order before its
/// first write, checks the read set, claims the plan and command ids, appends events, updates
/// projections, posts journal entries, advances number series and commits. If a read changed, the
/// plan is decided again under the locks; when it then needs locks it cannot get at once, the next
/// attempt takes them all first and decides inside the transaction.</item>
/// </list>
/// A plan that touches a hot stream (one that had a read-set conflict within
/// <see cref="PostgresKernelOptions.HotStreamWindow"/>) runs lock-first: its phase-1 decision only names
/// the locks, and phase 2 decides on the locked view (<see cref="PostgresKernelOptions.HotStreams"/>).
/// A simulation runs phase 1 only and writes nothing. Every committed step gets its audit record
/// (<see cref="AuditTrail"/>) in the same transaction. Schema: <see cref="KernelSchema"/>. As
/// <see cref="IKernelHistory"/> it serves explain and record history; a database holds one tenant.
/// </summary>
public sealed partial class PostgresKernel : IKernel, IPlanLimits, IKernelHistory, IStateStore, ICommittedReads, IPersonalDataExport, IPersonalDataMaintenance, IAsyncDisposable
{
    /// <summary>How often phase 2 may decide a plan again under its locks before starting over.</summary>
    private const int MaxDecisionsUnderLocks = 5;

    /// <summary>Serialises the first-use builds of one database (an advisory lock key no stream or series hashes to in practice).</summary>
    private const long BuildLock = 0x4E44_4B42_5549_4C44; // "NDKBUILD"

    /// <summary>Serialises the appliers of pending erasures of one database (spec personal-data PD50, PD51).</summary>
    private const long ErasureLock = 0x4E44_4552_4153_4521; // "NDERASE!"

    private readonly NpgsqlDataSource _db;
    private readonly bool _ownsDataSource;
    private readonly PlanRunner _runner;
    private readonly PostgresKernelOptions _options;
    private readonly EventStore _events;
    private readonly SemaphoreSlim _migration = new(1, 1);
    private volatile bool _migrated;
    private readonly HotStreamTracker _hot;
    private readonly PersonalDataProtector _personal;
    private ReadModelProjector? _readModels;
    private long _reruns;
    private long _lockFirstPlans;
    private volatile bool _headRecorded;

    /// <summary>
    /// Creates a kernel over a tenant database. The first call migrates the schema unless
    /// <see cref="PostgresKernelOptions.MigrateOnFirstUse"/> is off; then run <see cref="KernelSchema.MigrateAsync(Npgsql.NpgsqlDataSource, CancellationToken)"/> first.
    /// </summary>
    /// <param name="dataSource">The tenant database; not disposed by the kernel.</param>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="options">Settings; defaults when null.</param>
    public PostgresKernel(NpgsqlDataSource dataSource, ModuleCatalog catalog, PostgresKernelOptions? options = null)
        : this(dataSource, catalog, options, ownsDataSource: false, defaultKeys: null)
    {
    }

    private PostgresKernel(NpgsqlDataSource dataSource, ModuleCatalog catalog, PostgresKernelOptions? options, bool ownsDataSource, IPersonalDataKeyStore? defaultKeys)
    {
        _db = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _options = options ?? new PostgresKernelOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxAttempts, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxPlanFootprint, 1);
        _runner = new PlanRunner(catalog, _options.MaxSteps, _options.Time, hasErasureLog: _options.ErasureLog is not null, maxPlanFootprint: _options.MaxPlanFootprint);
        _personal = new PersonalDataProtector(dataSource, _options.PersonalDataKeys ?? defaultKeys ?? PersonalDataProtector.DefaultKeys(dataSource, _options.MigrateOnFirstUse));
        _events = new EventStore(catalog, _personal);
        _hot = new HotStreamTracker(_options.HotStreamWindow, _options.Time);
        _ownsDataSource = ownsDataSource;
    }

    /// <summary>The most steps one plan may take (<see cref="PostgresKernelOptions.MaxSteps"/>).</summary>
    public int MaxSteps => _options.MaxSteps;

    /// <summary>The most distinct names one plan may touch (<see cref="PostgresKernelOptions.MaxPlanFootprint"/>, period-close decision 17).</summary>
    public int MaxPlanFootprint => _options.MaxPlanFootprint;

    /// <summary>The installed modules.</summary>
    public ModuleCatalog Catalog { get; }

    /// <summary>This kernel's memory of each company's collation (docs/specs/list-usability-2.md section 7).</summary>
    private CompanyCollationCache CollationCache => _collationCache ??= new CompanyCollationCache(Catalog);

    private CompanyCollationCache? _collationCache;

    /// <summary>
    /// The subjects' key store this kernel seals and opens personal data with (spec personal-data decision 4): give it to
    /// an <see cref="EventSubscriber"/> or <see cref="ReadModelProjector"/> of the same database.
    /// </summary>
    public IPersonalDataKeyStore PersonalDataKeys => _personal.Keys;

    /// <summary>How many times a plan was decided again because a read changed before it could commit (all calls so far).</summary>
    public long Reruns => Interlocked.Read(ref _reruns);

    /// <summary>How many plans ran lock-first because they touched a hot stream (all calls so far).</summary>
    public long LockFirstPlans => Interlocked.Read(ref _lockFirstPlans);

    /// <summary>
    /// The asynchronous read models of this database (<see cref="IModuleBuilder.ReadModel{TRow}"/>): queries,
    /// and the projector that folds committed events into them. Run <see cref="ReadModelProjector.RunAsync"/>
    /// in the host, or <see cref="ReadModelProjector.CatchUpAsync(CancellationToken)"/> where a caller needs them current.
    /// </summary>
    public ReadModelProjector ReadModels =>
        LazyInitializer.EnsureInitialized(ref _readModels, () => new ReadModelProjector(_db, Catalog, _options.MigrateOnFirstUse, personalDataKeys: _personal.Keys) { Ready = EnsureMigratedAsync });

    /// <summary>
    /// An event subscriber of this database, catalog and personal-data keys that follows the kernel's migration setting
    /// (docs/specs/migration-off.md, #643): before its first delivery it waits on the kernel's start check, which migrates
    /// when <see cref="PostgresKernelOptions.MigrateOnFirstUse"/> is on and otherwise throws, creating nothing, until the
    /// schema is current. Host workers use this, never the constructor.
    /// </summary>
    /// <param name="name">The consumer's stable name.</param>
    public EventSubscriber Subscriber(string name) =>
        new(_db, Catalog, name, _personal.Keys, _options.MigrateOnFirstUse) { Ready = EnsureMigratedAsync };

    /// <summary>
    /// Creates a kernel for a connection string with these modules installed, migrating the schema (with
    /// <see cref="PostgresKernelOptions.MigrateOnFirstUse"/> off it only checks that the schema is current, and its default
    /// key store creates nothing). The kernel owns and disposes its data source.
    /// </summary>
    /// <param name="connectionString">The tenant database.</param>
    /// <param name="modules">The modules, in hook order.</param>
    /// <param name="options">Settings; defaults when null.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<PostgresKernel> CreateAsync(string connectionString, IEnumerable<IModule> modules, PostgresKernelOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var catalog = ModuleCatalog.Build(modules);
        var dataSource = NpgsqlDataSource.Create(connectionString);
        var kernel = new PostgresKernel(
            dataSource,
            catalog,
            options,
            ownsDataSource: true,
            PostgresPersonalDataKeyStore.Open(PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString), options?.MigrateOnFirstUse ?? true));
        try
        {
            // With MigrateOnFirstUse off nothing is created: the schema must be current (docs/specs/migration-off.md, #666).
            if (kernel._options.MigrateOnFirstUse)
            {
                await KernelSchema.MigrateAsync(dataSource, kernel._options.MaxTransactionCatchUp, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await KernelSchema.EnsureCurrentAsync(dataSource, cancellationToken).ConfigureAwait(false);
            }

            await kernel.BuildOnFirstUseAsync(cancellationToken).ConfigureAwait(false);

            // Spec personal-data PD56: nothing public runs before the erasure log is checked and pending erasures applied.
            await kernel.StartPersonalDataAsync(cancellationToken).ConfigureAwait(false);
            kernel._migrated = true;
            return kernel;
        }
        catch
        {
            await kernel.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plan);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        var keys = new Keys(context, plan, _personal.Keyring(context.Tenant));
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await StoredAsync(connection, context, plan, keys, ExecutionMode.Simulate, cancellationToken).ConfigureAwait(false) is { } stored)
            {
                return stored;
            }

            var outcome = await DecideOnSnapshotAsync(connection, context, plan, _personal.Keyring(context.Tenant), ExecutionMode.Simulate, cancellationToken).ConfigureAwait(false);
            if (outcome.Commits && await CommittedFollowUpAsync(connection, plan, outcome, cancellationToken).ConfigureAwait(false) is { } reused)
            {
                return KernelIdempotency.ReusedFollowUp(plan, ExecutionMode.Simulate, outcome, reused);
            }

            return outcome.ToResult(plan.PlanId, ExecutionMode.Simulate, committed: false);
        }
        catch (PostgresException e) when (IsLocksExhausted(e, null))
        {
            // A simulation takes no advisory locks, but its snapshot reads can still find the lock table full (decision 18).
            LogLocksExhausted(_options.Logger, plan.PlanId, null, e);
            return LocksExhausted(plan, null, ExecutionMode.Simulate);
        }
    }

    /// <summary>
    /// The first step an approval runs, in step order, whose id an earlier plan committed (a follow-up of the same trigger
    /// approved twice, spec reactor-follow-up-policy decision 5); null when there is none.
    /// </summary>
    private static async Task<Guid?> CommittedFollowUpAsync(NpgsqlConnection connection, CommandPlan plan, PlanOutcome outcome, CancellationToken cancellationToken)
    {
        var ids = outcome.ApprovalRunIds.Where(id => !plan.Commands.Any(c => c.CommandId == id)).ToArray();
        if (ids.Length == 0)
        {
            return null;
        }

        var found = (await Sql.QueryAsync(connection, null, [Sql.Command("SELECT command_id FROM command_log WHERE command_id = ANY($1)", ids)], cancellationToken).ConfigureAwait(false))[0]
            .Select(r => (Guid)r[0]!)
            .ToHashSet();
        return ids.Cast<Guid?>().FirstOrDefault(id => found.Contains(id!.Value));
    }

    /// <inheritdoc />
    /// <exception cref="KernelConflictException">The plan conflicted with concurrent commits too many times.</exception>
    public async Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plan);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteCoreAsync(context, plan, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Executes a plan without waiting for the start checks: the start itself runs the kernel's own commands
    /// (<c>person-data.reapply-erasure</c>) through it before any public entry point may run (spec personal-data PD56).
    /// </summary>
    private async Task<ExecutionResult> ExecuteCoreAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken)
    {
        var keys = new Keys(context, plan, _personal.Keyring(context.Tenant));
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        // One for the call: a 53200 before this attempt's lock batch reports the locks an earlier attempt needed.
        var locking = new LockProgress();
        try
        {
            if (await StoredAsync(connection, context, plan, keys, ExecutionMode.Execute, cancellationToken).ConfigureAwait(false) is { } stored)
            {
                return stored;
            }

            LockSet? lockFirst = null;
            for (var attempt = 0; attempt < _options.MaxAttempts; attempt++)
            {
                if (attempt > 0)
                {
                    Interlocked.Increment(ref _reruns);
                }

                locking.Taking = false;
                try
                {
                    var attempted = await TryCommitAsync(connection, context, plan, keys, attempt, lockFirst, locking, cancellationToken).ConfigureAwait(false);
                    if (attempted.Result is { } result)
                    {
                        return result;
                    }

                    lockFirst = attempted.RetryWithLocks;
                }
                catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected)
                {
                    lockFirst = null;
                }
            }
        }
        catch (PostgresException e) when (IsLocksExhausted(e, locking))
        {
            // The shared lock table is full (period-close decision 18, #318): the transaction was rolled back when it was
            // disposed; the plan is refused, not stored, so a retry with the same ids runs it again.
            LogLocksExhausted(_options.Logger, plan.PlanId, locking.Locks, e);
            return LocksExhausted(plan, locking.Locks, ExecutionMode.Execute);
        }

        throw new KernelConflictException(
            $"Plan {plan.PlanId} conflicted with concurrent commits {_options.MaxAttempts} times; nothing was committed. Retry it later with the same ids.");
    }

    /// <inheritdoc />
    public async Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(read);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var snapshot = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        // Sealed personal data opens with the tenant's keys, each looked up as the read meets it (spec personal-data decision 3).
        var result = read(new RecordingReadContext(context, new PgStateView(connection, snapshot, Catalog, context.Company, _personal.Keyring(context.Tenant)), Catalog));
        await snapshot.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <inheritdoc />
    public async Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
    {
        // PostgreSQL text cannot hold U+0000, so no stream has such a key. The database would refuse the question, which reads as if
        // it had failed (#1062).
        if (ProvenanceText.HasNul(stream.Key))
        {
            return null;
        }

        // A database holds one tenant, so the tenant does not filter.
        var snapshot = await LoadAsync(stream, cancellationToken).ConfigureAwait(false);
        return snapshot.State is { } state ? new StateRow(stream, snapshot.Version, state) : null;
    }

    /// <inheritdoc />
    /// <remarks>A database holds one tenant, so <paramref name="tenant"/> does not filter; the counter is the kernel's own table.</remarks>
    public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(series);
        return CounterAsync(company, series, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default)
    {
        // A database holds one tenant, so the tenant does not filter.
        ArgumentNullException.ThrowIfNull(read);
        ArgumentOutOfRangeException.ThrowIfLessThan(read.Limit, 1, nameof(read));
        var category = Catalog.ListIndexes.GetValueOrDefault(read.Index) ?? throw new InvalidOperationException($"No list index is named '{read.Index}'.");
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        var (sql, arguments) = ListIndexStatement(read);
        var page = new List<(string SortKey, StreamId Stream, long Version, string? Json)>();
        await using (var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        await using (var command = Sql.Statement(connection, null, sql, arguments))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                page.Add((reader.GetString(0), new StreamId(category, reader.GetString(1)), reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
            }
        }

        // The page's keys in one round trip (spec personal-data PD63), then its states opened.
        var keyring = _personal.Keyring();
        await keyring.FetchForAsync(page.Select(p => (p.Json, Catalog.StateType(category))), cancellationToken).ConfigureAwait(false);
        var rows = new List<ListIndexRow>(page.Count);
        foreach (var (sortKey, stream, version, json) in page)
        {
            if (PgStateView.State(keyring, Catalog, stream, json) is { } state)
            {
                rows.Add(new ListIndexRow(sortKey, new StateRow(stream, version, state)));
            }
        }

        return rows;
    }

    /// <summary>
    /// The statement of a list index page and its parameters: one range of the primary key (index_name, partition,
    /// sort_key, key), bounded by the cursor and the prefix, so a page reads its own rows whatever the size of the
    /// partition (L4, L10); each entry probes stream's primary key (category, key), both keys "C" since schema 19 (#426).
    /// The page is cut before the join: with the limit outside, PostgreSQL underestimated how many entries share a prefix and
    /// read, joined and sorted all of them for every page (docs/specs/global-search.md GS81: 38,000 entries for 250 rows).
    /// The LATERAL subquery with its limit makes the join one probe per entry whatever the statistics say, never a hash of
    /// <c>stream</c>; (category, key) is unique, so the limit drops nothing.
    /// </summary>
    /// <param name="read">The page to read.</param>
    internal static (string Sql, object?[] Arguments) ListIndexStatement(ListIndexRead read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var arguments = new List<object?> { read.Index, read.Partition };
        var where = new List<string> { "e.index_name = $1", "e.partition = $2" };
        var direction = read.Descending ? "DESC" : "ASC";
        if (read.After is { } after)
        {
            arguments.Add(after.SortKey);
            arguments.Add(after.StreamKey);
            where.Add(string.Create(CultureInfo.InvariantCulture, $"(e.sort_key, e.key) {(read.Descending ? "<" : ">")} (${arguments.Count - 1}::text COLLATE \"C\", ${arguments.Count}::text COLLATE \"C\")"));
        }

        if (!string.IsNullOrEmpty(read.Prefix))
        {
            // In code point order [prefix, prefix + U+10FFFF) holds exactly the keys that start with the prefix, so there is no
            // starts_with beside it: it would only spoil the estimate the page's plan depends on.
            arguments.Add(read.Prefix);
            arguments.Add(read.Prefix + char.ConvertFromUtf32(0x10FFFF));
            where.Add(string.Create(CultureInfo.InvariantCulture, $"e.sort_key >= ${arguments.Count - 1}::text COLLATE \"C\" AND e.sort_key < ${arguments.Count}::text COLLATE \"C\""));
        }

        arguments.Add(read.Limit);
        var sql = string.Create(
            CultureInfo.InvariantCulture,
            $"""
            SELECT p.sort_key, p.key, s.version, s.state::text
            FROM (
                SELECT e.sort_key, e.key, e.category
                FROM list_index_entry e
                WHERE {string.Join(" AND ", where)}
                ORDER BY e.sort_key {direction}, e.key {direction}
                LIMIT ${arguments.Count}) p
            CROSS JOIN LATERAL (SELECT version, state FROM stream WHERE category = p.category AND key = p.key LIMIT 1) s
            ORDER BY p.sort_key {direction}, p.key {direction}
            """);
        return (sql, [.. arguments]);
    }

    /// <summary>
    /// The statement of a page of a category (<see cref="ListStatesAsync"/>): $1 category, $2 key prefix, $3 the key
    /// after which the page starts ("" for the first), $4 limit. stream.key is "C" (schema 19, #426), so the page is one
    /// range of the primary key (category, key); the prefix bounds it too. The explicit COLLATE "C" names the order the
    /// cursor relies on; it equals the column's.
    /// </summary>
    internal const string ListStatesStatement = """
        SELECT key, version, state::text FROM stream
        WHERE category = $1 AND starts_with(key, $2) AND key COLLATE "C" > $3 AND state IS NOT NULL AND state <> 'null'::jsonb
        ORDER BY key COLLATE "C"
        LIMIT $4
        """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(category);
        ArgumentNullException.ThrowIfNull(keyPrefix);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Sql.Statement(
            connection,
            null,
            ListStatesStatement,
            category,
            keyPrefix,
            after ?? "",
            limit);
        var page = new List<(StreamId Stream, long Version, string Json)>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                page.Add((new StreamId(category, reader.GetString(0)), reader.GetInt64(1), reader.GetString(2)));
            }
        }

        var keyring = _personal.Keyring();
        await keyring.FetchForAsync(page.Select(p => ((string?)p.Json, Catalog.StateType(category))), cancellationToken).ConfigureAwait(false);
        var rows = new List<StateRow>(page.Count);
        foreach (var (stream, version, json) in page)
        {
            if (PgStateView.State(keyring, Catalog, stream, json) is { } state)
            {
                rows.Add(new StateRow(stream, version, state));
            }
        }

        return rows;
    }

    /// <summary>A stream's committed state and version, from the projection table.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<StreamSnapshot> LoadAsync(StreamId stream, CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Sql.Statement(connection, null, "SELECT version, state::text FROM stream WHERE category = $1 AND key = $2", stream.Category, stream.Key);
        long version;
        string? json;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return StreamSnapshot.Empty;
            }

            (version, json) = (reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1));
        }

        var keyring = _personal.Keyring();
        await keyring.FetchForAsync([(json, Catalog.StateType(stream.Category))], cancellationToken).ConfigureAwait(false);
        return new StreamSnapshot(PgStateView.State(keyring, Catalog, stream, json), version);
    }

    /// <summary>A stream's committed state, or null when it has no events.</summary>
    /// <typeparam name="TState">The state type registered for the stream's category.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<TState?> StateAsync<TState>(StreamId stream, CancellationToken cancellationToken = default)
        where TState : class => (TState?)(await LoadAsync(stream, cancellationToken).ConfigureAwait(false)).State;

    /// <summary>Every stream's state and version, from the projection table, in stream order (<see cref="KernelRebuild.InStreamOrder"/>).</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<IReadOnlyDictionary<StreamId, StreamSnapshot>> StreamsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Sql.Statement(connection, null, "SELECT category, key, version, state::text FROM stream");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var streams = new Dictionary<StreamId, StreamSnapshot>();
        var keyring = _personal.Keyring();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var stream = new StreamId(reader.GetString(0), reader.GetString(1));
            streams[stream] = new StreamSnapshot(PgStateView.State(keyring, Catalog, stream, reader.IsDBNull(3) ? null : reader.GetString(3)), reader.GetInt64(2));
        }

        return KernelRebuild.InStreamOrder(streams);
    }

    /// <summary>
    /// Every stream's state and version rebuilt from scratch, as <see cref="KernelRebuild.Streams"/> does:
    /// event streams and synchronous projection rows folded from the event log in position order, and
    /// each record's latest version from its change log. Writes nothing.
    /// </summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<IReadOnlyDictionary<StreamId, StreamSnapshot>> ReplayAsync(CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var snapshot = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        var log = await _events.ReadAllAsync(connection, cancellationToken).ConfigureAwait(false);
        var versions = await ReadVersionsAsync(connection, null, cancellationToken).ConfigureAwait(false);
        await snapshot.CommitAsync(cancellationToken).ConfigureAwait(false);
        return KernelRebuild.Streams(Catalog, log, versions);
    }

    /// <summary>
    /// Rebuilds every projection row (the <c>stream</c> table: event streams, synchronous projection rows
    /// and current record versions) from the event log and the records' change log, e.g. after a
    /// projection's fold changed. It locks the projection table against readers and writers and the
    /// event and change-log tables against writers while it runs, so commits and phase-1 reads wait;
    /// run it as a deployment step. A rebuild of unchanged folds gives
    /// identical rows (scenario K10).
    /// </summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The number of rows written.</returns>
    /// <exception cref="UnknownProjectionsException">
    /// The database records a projection category or list index that the catalog does not have and
    /// <see cref="PostgresKernelOptions.ForgettableProjections"/> does not let the kernel forget; nothing is changed.
    /// </exception>
    public async Task<int> RebuildProjectionsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
        // ACCESS EXCLUSIVE on stream first: it waits for every transaction that has read projection rows
        // (each holds ACCESS SHARE until it ends), so no commit can later write rows folded before the
        // rebuild. Then writers of the logs wait too.
        var started = _options.Time.GetTimestamp();
        await ExecuteUntimedAsync(connection, transaction, "LOCK TABLE stream IN ACCESS EXCLUSIVE MODE", cancellationToken).ConfigureAwait(false);
        await ExecuteUntimedAsync(connection, transaction, "LOCK TABLE event, record_version IN EXCLUSIVE MODE", cancellationToken).ConfigureAwait(false);
        if (_options.ForgettableProjections is not null)
        {
            // Asked again under the locks: a kernel with more modules may have built since this one's first use.
            EnsureMayForget(await PendingBuildAsync(connection, transaction, cancellationToken).ConfigureAwait(false));
        }

        // No command timeout on the log reads and the writes: they grow with the database (#627).
        var log = await _events.ReadAllAsync(connection, cancellationToken, timeout: 0).ConfigureAwait(false);
        var versions = await ReadVersionsAsync(connection, null, cancellationToken, timeout: 0).ConfigureAwait(false);
        var streams = KernelRebuild.Streams(Catalog, log, versions).Select(s => (s.Key, s.Value.Version, s.Value.State)).ToList();
        await EnsureNotBelowKeptVersionsAsync(connection, transaction, Catalog.SyncProjections.Keys, streams, cancellationToken).ConfigureAwait(false);
        await using (var insert = new NpgsqlBatch(connection, transaction) { Timeout = 0 })
        {
            // Every synchronous projection is folded and every list index built, as the catalog has them now.
            insert.BatchCommands.Add(Sql.Command("DELETE FROM stream"));
            insert.BatchCommands.Add(Sql.Command("DELETE FROM list_index_entry"));
            insert.BatchCommands.Add(Sql.Command("DELETE FROM list_index"));
            insert.BatchCommands.Add(Sql.Command("DELETE FROM sync_projection"));
            insert.BatchCommands.Add(UpsertStreams(streams, _personal.Keyring()));
            // Every state is folded here, so the company collation is read from them (docs/specs/list-usability-2.md section 7).
            insert.BatchCommands.Add(InsertListIndexEntries(streams, new RowsStateView(streams, null)));
            insert.BatchCommands.Add(RecordListIndexes(Catalog.ListIndexes.Keys));
            insert.BatchCommands.Add(RecordSyncProjections(Catalog.SyncProjections.Keys));
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        LogProjectionsRebuilt(_options.Logger, streams.Count, log.Count, _options.Time.GetElapsedTime(started).TotalMilliseconds, null);
        return streams.Count;
    }

    /// <summary>Every committed event, in position order.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<IReadOnlyList<RecordedEvent>> ReadLogAsync(CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await _events.ReadAllAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Every committed journal entry, in entry id order.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<IReadOnlyList<PostedJournalEntry>> ReadJournalAsync(CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await JournalStore.ReadAsync(connection, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The last sequence committed in a company's number series; 0 when none (or no such series).</summary>
    /// <param name="company">The company.</param>
    /// <param name="series">The series code.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<long> LastSequenceAsync(CompanyId company, string series, CancellationToken cancellationToken = default) =>
        await CounterAsync(company, series, cancellationToken).ConfigureAwait(false) ?? 0;

    /// <summary>The counter of a company's series in the kernel's own table; null when the company has no such series.</summary>
    private async Task<long?> CounterAsync(CompanyId company, string series, CancellationToken cancellationToken)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return (long?)await Sql.ScalarAsync(connection, null, "SELECT last_sequence FROM number_series WHERE company = $1 AND code = $2", cancellationToken, company.Value, series).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>A database holds one tenant, so <paramref name="tenant"/> does not filter entries.</remarks>
    public async Task<EntryTotals> SummarizeEntriesAsync(TenantId tenant, CompanyId company, EntryQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = (await Sql.QueryAsync(
            connection,
            null,
            [Sql.Command(
                """
                SELECT count(DISTINCT e.id)::int, coalesce(sum(m.amount), 0), (array_agg(e.currency ORDER BY e.id))[1]
                FROM journal_entry e JOIN journal_line m ON m.entry_id = e.id
                WHERE
                """ + " " + EntryConditions + " AND " + LineConditions,
                EntryArguments(company, query, null, 0)[..15])],
            cancellationToken).ConfigureAwait(false))[0].Single();
        var count = (int)row[0]!;
        return count == 0 ? EntryTotals.None : new EntryTotals(count, (decimal)row[1]!, (string?)row[2]);
    }

    /// <inheritdoc />
    /// <remarks>One O(1) lookup of <c>account_cost_object_balance</c>. A database holds one tenant, so <paramref name="tenant"/> does not filter.</remarks>
    public async Task<IReadOnlyDictionary<string, AccountCostObjectBalance>> SummarizeCostObjectBalancesAsync(
        TenantId tenant, CompanyId company, IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var distinct = accounts.Distinct(StringComparer.Ordinal).ToArray();
        if (distinct.Length == 0)
        {
            return new Dictionary<string, AccountCostObjectBalance>(StringComparer.Ordinal);
        }

        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = (await Sql.QueryAsync(
            connection,
            null,
            [Sql.Command(
                "SELECT account, referenced, unreferenced FROM account_cost_object_balance WHERE company = $1 AND account = ANY($2::text[])",
                company.Value,
                distinct)],
            cancellationToken).ConfigureAwait(false))[0];
        var found = new Dictionary<string, AccountCostObjectBalance>(rows.Count, StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var account = (string)row[0]!;
            found[account] = new AccountCostObjectBalance(account, (decimal)row[1]!, (decimal)row[2]!);
        }

        return found;
    }

    /// <inheritdoc />
    /// <remarks>One grouped query for every party. A database holds one tenant, so <paramref name="tenant"/> does not filter.</remarks>
    public async Task<IReadOnlyDictionary<PartyRef, decimal>> SummarizePartyBalancesAsync(
        TenantId tenant, CompanyId company, IReadOnlyCollection<PartyRef> parties, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parties);
        var distinct = parties.Distinct().ToArray();
        if (distinct.Length == 0)
        {
            return new Dictionary<PartyRef, decimal>();
        }

        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = (await Sql.QueryAsync(
            connection,
            null,
            [Sql.Command(
                """
                SELECT m.party_kind, m.party_id, sum(m.amount)
                FROM journal_entry e JOIN journal_line m ON m.entry_id = e.id
                WHERE e.company = $1 AND m.ledger IS NULL
                  AND (m.party_kind, m.party_id) IN (SELECT k, i FROM unnest($2::text[], $3::text[]) AS p(k, i))
                GROUP BY m.party_kind, m.party_id
                """,
                company.Value,
                distinct.Select(p => p.Kind).ToArray(),
                distinct.Select(p => p.Id).ToArray())],
            cancellationToken).ConfigureAwait(false))[0];
        return rows.ToDictionary(r => new PartyRef((string)r[0]!, (string)r[1]!), r => (decimal)r[2]!);
    }

    /// <inheritdoc />
    /// <remarks>One grouped query. A database holds one tenant, so <paramref name="tenant"/> does not filter.</remarks>
    public async Task<StockBalances> SummarizeStockBalancesAsync(TenantId tenant, CompanyId company, string account, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(account);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = (await Sql.QueryAsync(
            connection,
            null,
            [Sql.Command(
                """
                SELECT m.stock_item, m.stock_location, sum(m.amount)
                FROM journal_line_by_account x
                JOIN journal_line m ON m.entry_id = x.entry_id AND m.line_no = x.line_no
                WHERE x.company = $1 AND x.account = $2 AND m.ledger IS NULL
                GROUP BY m.stock_item, m.stock_location
                """,
                company.Value,
                account)],
            cancellationToken).ConfigureAwait(false))[0];
        return StockBalances.Of(account, rows.Select(r => ((string?)r[0], (string?)r[1], (decimal)r[2]!)));
    }

    /// <inheritdoc />
    /// <remarks>
    /// One grouped query for every account: whole months from the balance projection, journal lines only of
    /// <paramref name="asOf"/>'s own month (#303). A database holds one tenant, so <paramref name="tenant"/> does not filter.
    /// </remarks>
    public async Task<IReadOnlyDictionary<string, decimal>> SummarizeAccountBalancesAsync(
        TenantId tenant, CompanyId company, IReadOnlyCollection<string> accounts, DateOnly? asOf, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var distinct = accounts.Distinct(StringComparer.Ordinal).ToArray();
        if (distinct.Length == 0)
        {
            return new Dictionary<string, decimal>(StringComparer.Ordinal);
        }

        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var totals = await SummarizeJournalAsync(connection, null, company, new JournalLineQuery(distinct, To: asOf), cancellationToken).ConfigureAwait(false);
        return totals.ToDictionary(t => t.Account, t => t.Net, StringComparer.Ordinal);
    }

    /// <inheritdoc />
    /// <remarks>One grouped query. A database holds one tenant, so <paramref name="tenant"/> does not filter.</remarks>
    public async Task<IReadOnlyList<JournalAccountTotals>> SummarizeJournalAsync(TenantId tenant, CompanyId company, JournalLineQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await SummarizeJournalAsync(connection, null, company, query, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>One bounded keyset read. A database holds one tenant, so <paramref name="tenant"/> does not filter.</remarks>
    public async Task<IReadOnlyList<JournalLineRow>> FindJournalLinesAsync(
        TenantId tenant, CompanyId company, JournalLineQuery query, JournalLineOrder order, int limit, JournalLineCursor? after = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await FindJournalLinesAsync(connection, null, company, new JournalLinePage(query, order, limit, after), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>A database holds one tenant, so <paramref name="tenant"/> does not filter.</remarks>
    public async Task<long> JournalPositionAsync(TenantId tenant, CompanyId company, DateTimeOffset? knownAt, CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await JournalPositionAsync(connection, null, company, knownAt, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Every read of the batch in one REPEATABLE READ, READ ONLY transaction: one snapshot, so a commit in flight is in
    /// all of the batch's reads or in none. A database holds one tenant, so <paramref name="tenant"/> does not filter.
    /// </remarks>
    public async Task<JournalReadResult> ReadJournalBatchAsync(TenantId tenant, CompanyId company, JournalReadBatch batch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var snapshot = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        await Sql.ExecuteAsync(connection, snapshot, "SET TRANSACTION READ ONLY", cancellationToken).ConfigureAwait(false);
        var totals = new List<IReadOnlyList<JournalAccountTotals>>();
        foreach (var query in batch.Totals)
        {
            totals.Add(await SummarizeJournalAsync(connection, snapshot, company, query, cancellationToken).ConfigureAwait(false));
        }

        var lines = batch.Lines is { } page
            ? await FindJournalLinesAsync(connection, snapshot, company, page, cancellationToken).ConfigureAwait(false)
            : [];
        var position = batch.Position
            ? await JournalPositionAsync(connection, snapshot, company, batch.PositionAt, cancellationToken).ConfigureAwait(false)
            : 0L;
        await snapshot.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new JournalReadResult(totals, lines, position);
    }

    private static async Task<IReadOnlyList<JournalLineRow>> FindJournalLinesAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, CompanyId company, JournalLinePage page, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page.Limit, 1);
        if (page.Order == JournalLineOrder.AccountDate)
        {
            // Along the G/L detail's keyset index (#303).
            return await FindAccountDateLinesAsync(connection, transaction, company, page, cancellationToken).ConfigureAwait(false);
        }

        if (ReportLineArguments(company, page.Query) is not { } args)
        {
            return [];
        }

        // Every parameter is used, so PostgreSQL can type each one; the line number is the index + 1.
        var after = page.After;
        await using var command = Sql.Statement(
            connection,
            transaction,
            $"""
            SELECT {LineColumns}
            FROM journal_entry e JOIN journal_line m ON m.entry_id = e.id
            WHERE {ReportLineConditions} AND ($12::bigint IS NULL OR (e.id, m.line_no) > ($12::bigint, $13::int))
            ORDER BY e.id, m.line_no LIMIT $14
            """,
            [.. args, after?.Sequence, after is null ? null : after.Index + 1, page.Limit]);
        return await ReadLineRowsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>One bounded keyset read by entry id descending. A database holds one tenant, so <paramref name="tenant"/> does not filter.</remarks>
    public async Task<IReadOnlyList<PostedEntry>> FindEntriesNewestFirstAsync(
        TenantId tenant, CompanyId company, EntryQuery query, int limit, long? before = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var page = "e.id IN (SELECT e.id FROM journal_entry e WHERE " + EntryConditions
            + " AND EXISTS (SELECT 1 FROM journal_line m WHERE m.entry_id = e.id AND " + LineConditions + ")"
            + " AND ($16::bigint IS NULL OR e.id < $16) ORDER BY e.id DESC LIMIT $17)";
        var entries = await JournalStore.ReadAsync(connection, page, EntryArguments(company, query, before, limit), cancellationToken).ConfigureAwait(false);
        return entries.Select(e => new PostedEntry(e.EntryId, e.CommandId, e.Entry)).OrderByDescending(e => e.Sequence).ToArray();
    }

    /// <inheritdoc />
    /// <remarks>
    /// <see cref="PostedEntry.Sequence"/> is the journal entry's id: unique and increasing in insert
    /// order, not gapless. An entry of a concurrent commit can land behind a page already read. A
    /// database holds one tenant, so <paramref name="tenant"/> does not filter.
    /// </remarks>
    public async Task<IReadOnlyList<PostedEntry>> FindEntriesAsync(
        TenantId tenant,
        CompanyId company,
        EntryQuery query,
        int limit,
        long? after = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var page = "e.id IN (SELECT e.id FROM journal_entry e WHERE " + EntryConditions
            + " AND EXISTS (SELECT 1 FROM journal_line m WHERE m.entry_id = e.id AND " + LineConditions + ")"
            + " AND ($16::bigint IS NULL OR e.id > $16) ORDER BY e.id LIMIT $17)";
        var entries = await JournalStore.ReadAsync(connection, page, EntryArguments(company, query, after, limit), cancellationToken).ConfigureAwait(false);
        return entries.Select(e => new PostedEntry(e.EntryId, e.CommandId, e.Entry)).ToArray();
    }

    /// <inheritdoc />
    /// <remarks>
    /// A database holds one tenant, so <paramref name="tenant"/> does not filter, as for entries and events. The rows are
    /// read first; then the keys of their commands' personal data and of the candidates of every sealed provenance text
    /// are fetched in one call (spec provenance-shared-key decision 13), and each text is opened once with its candidates.
    /// </remarks>
    public async Task<IReadOnlyList<AuditRecord>> FindAuditAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commandIds);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Sql.Statement(
            connection,
            null,
            """
            SELECT plan_id, step, command_id, command_name, command::text, tenant, company, actor::text, on_behalf_of::text, correlation_id,
                   committed_at, provenance::text, policy_decisions::text, reads::text, numbers::text, authentication_methods::text, warnings::text
            FROM audit_record WHERE command_id = ANY($1) ORDER BY id
            """,
            commandIds.ToArray());
        var rows = new List<StoredAudit>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var name = reader.GetString(3);
                var reads = Json<StoredRead[]>(reader.GetString(13)).Select(r => r.ToRead()).ToArray();
                rows.Add(new StoredAudit(
                    reader.GetGuid(0),
                    reader.GetInt32(1),
                    reader.GetGuid(2),
                    name,
                    CommandTypeOf(name),
                    reader.GetString(4),
                    new TenantId(reader.GetGuid(5)),
                    new CompanyId(reader.GetGuid(6)),
                    Json<Actor>(reader.GetString(7)),
                    reader.IsDBNull(8) ? null : Json<Actor>(reader.GetString(8)),
                    reader.IsDBNull(9) ? null : reader.GetGuid(9),
                    reader.GetFieldValue<DateTimeOffset>(10),
                    Json<Provenance>(reader.GetString(11)),
                    Json<PolicyDecisionRecord[]>(reader.GetString(12)),
                    reads,
                    Json<DrawnNumber[]>(reader.GetString(14)),
                    reader.IsDBNull(15) ? null : Json<string[]>(reader.GetString(15)),
                    reader.IsDBNull(16) ? null : reader.GetString(16)));
            }
        }

        var keyring = _personal.Keyring();
        var candidates = rows.Select(r => ProvenanceSealing.Subjects(r.Reads)).ToArray();
        await keyring.FetchAsync(
            PersonalDataKeyring.SubjectsSealedIn(rows.Select(r => ((string?)r.CommandJson, (Type?)r.CommandType)))
                .Concat(rows.SelectMany((r, i) => HasSealedText(r.Provenance) ? candidates[i] : [])),
            cancellationToken).ConfigureAwait(false);
        return [.. rows.Select((r, i) => new AuditRecord(
            r.PlanId,
            r.Step,
            r.CommandId,
            r.Name,
            (Command)keyring.Deserialize(r.CommandJson, r.CommandType)!,
            r.Tenant,
            r.Company,
            r.Actor,
            r.OnBehalfOf,
            r.CorrelationId,
            r.CommittedAt,
            ProvenanceSealing.Open(r.Provenance, candidates[i], keyring.OpenShared),
            r.PolicyDecisions,
            r.Reads,
            r.Numbers,
            r.AuthenticationMethods)
        {
            Warnings = Warnings(r.Warnings),
        })];
    }

    /// <summary>
    /// The tenant of a committed command, or null when no command has the id. For the host's workers only: they follow the event log
    /// of every tenant, and an event does not say whose it is. No tenant is asked for, so the answer may be another tenant's id;
    /// whoever works for a caller takes the tenant from the caller's context.
    /// </summary>
    /// <remarks>
    /// Only that column is read. A command that this version cannot restore has its tenant all the same, so it holds up no worker
    /// (#998). <see cref="FindAuditAsync"/> restores the command and throws for such a one.
    /// </remarks>
    /// <param name="commandId">The command's id; an event has it as <see cref="RecordedEvent.CommandId"/>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<TenantId?> FindTenantAsync(Guid commandId, CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await Sql.ScalarAsync(connection, null, "SELECT tenant FROM audit_record WHERE command_id = $1", cancellationToken, commandId).ConfigureAwait(false) is Guid tenant
            ? new TenantId(tenant)
            : null;
    }

    /// <summary>True when the provenance's reason or a label has a sealed form.</summary>
    private static bool HasSealedText(Provenance provenance) =>
        ProvenanceSealing.HasSealedForm(provenance.Reason) || provenance.Sources.Any(s => ProvenanceSealing.HasSealedForm(s.Label));

    /// <summary>An audit row as read, before its personal data is opened.</summary>
    private sealed record StoredAudit(
        Guid PlanId,
        int Step,
        Guid CommandId,
        string Name,
        Type CommandType,
        string CommandJson,
        TenantId Tenant,
        CompanyId Company,
        Actor Actor,
        Actor? OnBehalfOf,
        Guid? CorrelationId,
        DateTimeOffset CommittedAt,
        Provenance Provenance,
        PolicyDecisionRecord[] PolicyDecisions,
        AuditRead[] Reads,
        DrawnNumber[] Numbers,
        string[]? AuthenticationMethods,
        string? Warnings);

    /// <inheritdoc />
    /// <remarks>
    /// One keyset read by audit record id descending through the index of the query's first indexed filter (company, record,
    /// actor, on-behalf-of, command or commit time); the other filters are checked on each record read, at most
    /// <see cref="ActivityQuery.ScanBudget"/> per page (<see cref="ActivityLog.Page{T}"/>). Then the page's records, the
    /// streams their commands changed and the documents of their first entries.
    /// </remarks>
    public async Task<ActivityPage> FindActivityAsync(
        TenantId tenant,
        CompanyId company,
        ActivityQuery query,
        int limit,
        string? after = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ActivityLog.CheckLimit(limit);
        var position = ActivityLog.After(after, company, query);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        var (index, residual) = ActivityLog.Split(query);
        var indexed = index switch
        {
            ActivityLog.IndexKind.Record => "a.command_id IN (SELECT e.command_id FROM event e WHERE e.category = $5 AND e.key = $6 UNION SELECT v.command_id FROM record_version v WHERE v.category = $5 AND v.key = $6)",
            ActivityLog.IndexKind.Actor => "a.actor->>'id' = $14",
            ActivityLog.IndexKind.OnBehalfOf => "a.on_behalf_of->>'id' = $15",
            ActivityLog.IndexKind.Command => "a.command_name = $16",
            ActivityLog.IndexKind.Range => "($17::timestamptz IS NULL OR a.committed_at >= $17) AND ($18::timestamptz IS NULL OR a.committed_at < $18)",
            _ => "true",
        };
        var budgeted = !ActivityLog.IsEmpty(residual);

        // The residual filters as one column, the same rules as ActivityLog.Matches (the record filter is always the index).
        const string Hit = """
            ($12::text IS NULL OR a.actor->>'kind' = $12)
            AND ($7::text IS NULL OR a.actor->>'id' = $7)
            AND ($8::text IS NULL OR a.on_behalf_of->>'id' = $8)
            AND ($9::text IS NULL OR a.command_name = $9)
            AND ($10::timestamptz IS NULL OR a.committed_at >= $10)
            AND ($11::timestamptz IS NULL OR a.committed_at < $11)
            AND ($13::boolean IS NULL OR (a.provenance->>'reason' IS NOT NULL) = $13)
            AND ($19::boolean IS NULL OR (coalesce(jsonb_array_length(a.warnings), 0) > 0) = $19)
            """;
        // The cursor's record must be one of this tenant's and company's. A commit-time range walks its index
        // (company, committed_at, id) newest first, so it reads O(page) however old the range is; every other read walks
        // the company's records by id.
        var (resume, order) = index == ActivityLog.IndexKind.Range
            ? ("(a.committed_at, a.id) < (SELECT c.committed_at, c.id FROM audit_record c WHERE c.command_id = $3 AND c.tenant = $1 AND c.company = $2)",
               "a.committed_at DESC, a.id DESC")
            : ("a.id < (SELECT c.id FROM audit_record c WHERE c.command_id = $3 AND c.tenant = $1 AND c.company = $2)",
               "a.id DESC");
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var candidates = new List<(Guid CommandId, bool Hit)>();
        await using (var command = Sql.Statement(
            connection,
            null,
            $"""
            SELECT a.command_id, {Hit} AS hit
            FROM audit_record a
            WHERE a.tenant = $1 AND a.company = $2
              AND ($3::uuid IS NULL OR {resume})
              -- Every parameter is used, so PostgreSQL can type each one.
              AND ($5::text IS NULL OR $6::text IS NULL OR true)
              AND ($14::text IS NULL OR true) AND ($15::text IS NULL OR true) AND ($16::text IS NULL OR true)
              AND ($17::timestamptz IS NULL OR true) AND ($18::timestamptz IS NULL OR true)
              AND {indexed}
            ORDER BY {order}
            LIMIT $4
            """,
            tenant.Value,
            company.Value,
            position,
            (budgeted ? ActivityQuery.ScanBudget : limit) + 1,
            query.Record?.Category,
            query.Record?.Key,
            residual.ActorId,
            residual.OnBehalfOfId,
            residual.CommandName,
            residual.From?.ToUniversalTime(),
            residual.To?.ToUniversalTime(),
            residual.ActorKind is { } kind ? KernelJson.Serialize(kind).Trim('"') : null,
            residual.HasReason,
            query.ActorId,
            query.OnBehalfOfId,
            query.CommandName,
            query.From?.ToUniversalTime(),
            query.To?.ToUniversalTime(),
            residual.HasWarnings))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                candidates.Add((reader.GetGuid(0), reader.GetBoolean(1)));
            }
        }

        var (rows, next) = ActivityLog.Page(candidates, residual, c => c.Hit, c => c.CommandId, company, query, limit);
        if (rows.Count == 0)
        {
            return new ActivityPage([], next);
        }

        var ids = rows.Select(r => r.CommandId).ToArray();
        var audits = (await FindAuditAsync(tenant, ids, cancellationToken).ConfigureAwait(false)).ToDictionary(a => a.CommandId);
        var found = await Sql.QueryAsync(
            connection,
            null,
            [
                Sql.Command(
                    """
                    SELECT command_id, category, key FROM (
                        SELECT command_id, category, key, min(part) AS part, min(ord) AS ord FROM (
                            SELECT command_id, category, key, 0 AS part, position AS ord FROM event WHERE command_id = ANY($1)
                            UNION ALL
                            SELECT command_id, category, key, 1 AS part, id AS ord FROM record_version WHERE command_id = ANY($1)) s
                        GROUP BY command_id, category, key) d
                    ORDER BY part, ord
                    """,
                    ids),
                Sql.Command(
                    "SELECT DISTINCT ON (command_id) command_id, document_no FROM journal_entry WHERE command_id = ANY($1) ORDER BY command_id, id",
                    ids),
            ],
            cancellationToken).ConfigureAwait(false);
        var streams = new Dictionary<Guid, List<StreamId>>();
        foreach (var row in found[0])
        {
            var id = (Guid)row[0]!;
            var stream = StreamId.For((string)row[1]!, (string)row[2]!);
            if (!streams.TryGetValue(id, out var list))
            {
                streams[id] = list = [];
            }

            if (!list.Contains(stream))
            {
                list.Add(stream);
            }
        }

        var documents = found[1].ToDictionary(r => (Guid)r[0]!, r => r[1] as string);
        return new ActivityPage(
            [.. rows.Select(r => new ActivityEntry(
                audits[r.CommandId],
                streams.TryGetValue(r.CommandId, out var list) ? list : [],
                documents.GetValueOrDefault(r.CommandId)))],
            next);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Filters by the plan's tenant (<c>plan_log.tenant</c>). In a shared Development database, explain under another
    /// tenant than the plan's therefore finds no plan and falls back to the cut-off of the posting alone (its commit
    /// time when it appended no events).
    /// </remarks>
    public async Task<IReadOnlyDictionary<Guid, PlanLogPositions>> FindPlanLogPositionsAsync(
        TenantId tenant, IReadOnlyCollection<Guid> planIds, IReadOnlyCollection<StreamId>? streams = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(planIds);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        StreamId[] wanted = streams is null ? [] : [.. streams.Distinct()];
        return (await PlanLogPositionsAsync(connection, tenant, [.. planIds.Distinct()], (_, _) => wanted, cancellationToken).ConfigureAwait(false))
            .ToDictionary(p => p.Key, p => p.Value.Positions);
    }

    /// <inheritdoc />
    /// <remarks>A database holds one tenant, so <paramref name="tenant"/> does not filter.</remarks>
    public async Task<IReadOnlyList<RecordedEvent>> FindEventsAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commandIds);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await _events.ReadByCommandsAsync(connection, [.. commandIds], cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Two lateral reads per query, streams only (no payload is read or decrypted): the preferred key among the categories
    /// (through the <c>(category, key, version)</c> index), else the command's first event in them (an index-only scan of
    /// <c>event_command_position</c> in position order that stops at the first match, <c>LIMIT 1</c>, no sort; #378).
    /// A database holds one tenant, so <paramref name="tenant"/> does not filter.
    /// </remarks>
    public async Task<IReadOnlyDictionary<RecordStreamQuery, StreamId>> FindRecordStreamsAsync(
        TenantId tenant, IReadOnlyCollection<RecordStreamQuery> queries, IReadOnlyCollection<string> categories, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(queries);
        ArgumentNullException.ThrowIfNull(categories);
        var distinct = queries.Where(q => q.CommandId != Guid.Empty).Distinct().ToArray();
        var found = new Dictionary<RecordStreamQuery, StreamId>();
        if (distinct.Length == 0 || categories.Count == 0)
        {
            return found;
        }

        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Sql.Statement(
            connection,
            null,
            """
            SELECT w.ord, coalesce(p.category, f.category), coalesce(p.key, f.key)
            FROM unnest($1::uuid[], $2::text[]) WITH ORDINALITY AS w(command_id, preferred, ord)
            LEFT JOIN LATERAL (
                SELECT e.category, e.key FROM event e
                WHERE w.preferred IS NOT NULL AND e.category = ANY($3) AND e.key = w.preferred AND e.command_id = w.command_id
                ORDER BY e.position LIMIT 1) p ON true
            LEFT JOIN LATERAL (
                SELECT e.category, e.key FROM event e
                WHERE e.command_id = w.command_id AND e.category = ANY($3)
                ORDER BY e.position LIMIT 1) f ON true
            WHERE f.key IS NOT NULL
            """,
            distinct.Select(q => q.CommandId).ToArray(),
            distinct.Select(q => q.PreferredKey).ToArray(),
            categories.Distinct(StringComparer.Ordinal).ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            found[distinct[reader.GetInt64(0) - 1]] = new StreamId(reader.GetString(1), reader.GetString(2));
        }

        return found;
    }

    /// <inheritdoc />
    /// <remarks>A database holds one tenant, so <paramref name="tenant"/> does not filter.</remarks>
    public async Task<IReadOnlyList<RecordedEvent>> ReadStreamsAsync(TenantId tenant, IReadOnlyCollection<StreamId> streams, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(streams);
        var distinct = streams.Distinct().ToArray();
        if (distinct.Length == 0)
        {
            return [];
        }

        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await _events.ReadStreamsAsync(connection, distinct, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>A database holds one tenant, so <paramref name="tenant"/> does not filter.</remarks>
    public async Task<IReadOnlyList<RecordedEvent>> ReadStreamAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await _events.ReadStreamAsync(connection, stream, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>A database holds one tenant, so <paramref name="tenant"/> does not filter.</remarks>
    public async Task<IReadOnlyList<StoredRecordVersion>> ReadRecordVersionsAsync(TenantId tenant, StreamId record, CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await ReadVersionsAsync(connection, record, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>A database holds one tenant, so <paramref name="tenant"/> does not filter.</remarks>
    public async Task<long> ReadLatestRecordVersionAsync(TenantId tenant, StreamId record, CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Sql.Statement(
            connection,
            null,
            "SELECT COALESCE(MAX(version), 0::bigint) FROM record_version WHERE category = $1 AND key = $2",
            record.Category,
            record.Key);
        return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _migration.Dispose();
        if (_ownsDataSource)
        {
            await _db.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task EnsureMigratedAsync(CancellationToken cancellationToken)
    {
        if (_migrated)
        {
            return;
        }

        await _migration.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_migrated)
            {
                if (_options.MigrateOnFirstUse)
                {
                    await KernelSchema.MigrateAsync(_db, _options.MaxTransactionCatchUp, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // An old schema would otherwise fail every call with "relation does not exist" from the build.
                    await KernelSchema.EnsureCurrentAsync(_db, cancellationToken).ConfigureAwait(false);
                }

                // Not cancellable: the build is shared by every caller of this kernel, and an aborted request must
                // not roll it back for the next one to start again.
                await BuildOnFirstUseAsync(CancellationToken.None).ConfigureAwait(false);

                // The erasure log is checked and pending erasures are applied before the first command or read (spec
                // personal-data decision 7, PD56): every caller waits here, and after a failed start every call tries
                // the start again and fails as it did, so nothing reads or writes past it.
                await StartPersonalDataAsync(CancellationToken.None).ConfigureAwait(false);
                _migrated = true;
            }
        }
        finally
        {
            _migration.Release();
        }
    }

    /// <summary>
    /// Brings what the commits keep up to date to the catalog, once per database and catalog change (ADR 0015 item 4):
    /// folds the synchronous projection categories the database has not folded (a database from before schema 4, or a
    /// module that adds one) from the event log, then builds the list indexes it has not built at their current
    /// category and version (and those over a category just folded) from the stored states, and forgets the indexes
    /// and categories the catalog no longer has, so registering them again builds them again. Commits keep all of it
    /// current afterwards.
    /// </summary>
    private async Task BuildOnFirstUseAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        if ((await PendingBuildAsync(connection, null, cancellationToken).ConfigureAwait(false)).IsEmpty)
        {
            return;
        }

        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);

        // One builder at a time: two kernels starting together would otherwise both build (SHARE does not conflict
        // with itself) and the second's inserts would collide with the first's entries.
        // No command timeout anywhere on the build path: another kernel's refold may hold the lock for long (#627).
        await ExecuteUntimedAsync(connection, transaction, "SELECT pg_advisory_xact_lock($1)", cancellationToken, BuildLock).ConfigureAwait(false);
        var pending = await PendingBuildAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        if (pending.IsEmpty)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        EnsureMayForget(pending);
        var started = _options.Time.GetTimestamp();
        var folded = new List<(StreamId Stream, long Version, object? State)>();
        // No command timeout on the log reads and the writes: a refold of every category (schema 16, #627) grows with the database.
        await using var batch = new NpgsqlBatch(connection, transaction) { Timeout = 0 };
        if (pending.SyncProjections.Count > 0)
        {
            // As RebuildProjectionsAsync: ACCESS EXCLUSIVE on stream waits for every transaction that has read
            // projection rows, so no commit can later write a row folded before this fold; the log is then complete.
            await ExecuteUntimedAsync(connection, transaction, "LOCK TABLE stream IN ACCESS EXCLUSIVE MODE", cancellationToken).ConfigureAwait(false);
            await ExecuteUntimedAsync(connection, transaction, "LOCK TABLE event, record_version IN EXCLUSIVE MODE", cancellationToken).ConfigureAwait(false);
            var log = await _events.ReadAllAsync(connection, cancellationToken, timeout: 0).ConfigureAwait(false);
            var versions = await ReadVersionsAsync(connection, null, cancellationToken, timeout: 0).ConfigureAwait(false);
            folded.AddRange(KernelRebuild.SyncProjectionRows(Catalog, log, pending.SyncProjections, versions).Select(r => (r.Key, r.Value.Version, r.Value.State)));
            var directories = pending.SyncProjections.Where(Catalog.RecordDirectories.ContainsKey).ToArray();
            if (directories.Length > 0)
            {
                // A record directory lists the records already saved (ADR 0022); ACCESS EXCLUSIVE keeps new ones out.
                var listed = directories.Select(d => Catalog.RecordDirectories[d]).Distinct(StringComparer.Ordinal).ToArray();
                var records = await ReadStatesAsync(connection, transaction, listed, cancellationToken).ConfigureAwait(false);
                folded.AddRange(KernelRebuild.RecordDirectoryRows(Catalog, records.Select(r => r.Stream), directories).Select(r => (r.Key, r.Value.Version, r.Value.State)));
            }

            await EnsureNotBelowKeptVersionsAsync(connection, transaction, pending.SyncProjections, folded, cancellationToken).ConfigureAwait(false);
            batch.BatchCommands.Add(Sql.Command("DELETE FROM stream WHERE category = ANY($1)", (object)pending.SyncProjections.ToArray()));
            batch.BatchCommands.Add(UpsertStreams(folded, _personal.Keyring()));
            batch.BatchCommands.Add(RecordSyncProjections(pending.SyncProjections));
        }
        else
        {
            // SHARE: readers go on, writers of states wait, so no commit lands between reading the states and
            // recording the index.
            await ExecuteUntimedAsync(connection, transaction, "LOCK TABLE stream IN SHARE MODE", cancellationToken).ConfigureAwait(false);
        }

        // The indexes to build: the missing ones and those over a category just folded (their entries follow its rows).
        var build = Catalog.ListIndexes
            .Where(i => pending.ListIndexes.Contains(i.Key) || pending.SyncProjections.Contains(i.Value))
            .Select(i => i.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (build.Length > 0)
        {
            var stored = build.Select(name => Catalog.ListIndexes[name]).Where(c => !pending.SyncProjections.Contains(c)).Distinct(StringComparer.Ordinal).ToArray();
            batch.BatchCommands.Add(Sql.Command("DELETE FROM list_index_entry WHERE index_name = ANY($1)", (object)build));
            await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            batch.BatchCommands.Clear();

            // The entries go in a page of states at a time, in this one transaction: a category's states and their entries
            // grow with the database, and a small server must not hold them all in memory (docs/specs/global-search.md GS81).
            var only = build.ToHashSet(StringComparer.Ordinal);
            var collationView = new RowsStateView(folded, new PgStateView(connection, transaction, Catalog, default, _personal.Keyring()));
            foreach (var page in folded.Where(f => Catalog.HasListIndexes(f.Stream.Category)).Chunk(BuildPage))
            {
                await InsertPageAsync(page).ConfigureAwait(false);
            }

            foreach (var category in stored)
            {
                string? after = null;
                while (true)
                {
                    var page = await ReadStatePageAsync(connection, transaction, category, after, cancellationToken).ConfigureAwait(false);
                    if (page.Count > 0)
                    {
                        await InsertPageAsync(page).ConfigureAwait(false);
                        after = page[^1].Stream.Key;
                    }

                    if (page.Count < BuildPage)
                    {
                        break;
                    }
                }
            }

            batch.BatchCommands.Add(RecordListIndexes(build));

            async Task InsertPageAsync(IReadOnlyList<(StreamId Stream, long Version, object? State)> page)
            {
                await using var insert = new NpgsqlBatch(connection, transaction) { Timeout = 0 };
                insert.BatchCommands.Add(InsertListIndexEntries(page, collationView, only));
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        if (pending.RemovedListIndexes.Count > 0)
        {
            // An index no module registers any more: its entries go, and registering it again builds it again.
            batch.BatchCommands.Add(Sql.Command("DELETE FROM list_index_entry WHERE index_name = ANY($1)", (object)pending.RemovedListIndexes.ToArray()));
            batch.BatchCommands.Add(Sql.Command("DELETE FROM list_index WHERE name = ANY($1)", (object)pending.RemovedListIndexes.ToArray()));
        }

        if (pending.RemovedSyncProjections.Count > 0)
        {
            // No commit folds a category no module registers; registering it again folds it from the log again. Its stored
            // rows go too, so the stored state equals the state replayed from the log (#286), unless the category is now
            // registered as something else (an event stream or a record), whose rows are kept.
            batch.BatchCommands.Add(Sql.Command("DELETE FROM sync_projection WHERE category = ANY($1)", (object)pending.RemovedSyncProjections.ToArray()));
            var retired = pending.RemovedSyncProjections.Where(c => Catalog.StateType(c) is null).ToArray();
            if (retired.Length > 0)
            {
                batch.BatchCommands.Add(Sql.Command("DELETE FROM stream WHERE category = ANY($1)", (object)retired));
            }
        }

        if (batch.BatchCommands.Count > 0)
        {
            await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        LogFirstUseBuild(
            _options.Logger,
            pending.SyncProjections.Count,
            folded.Count,
            build.Length,
            pending.RemovedSyncProjections.Count + pending.RemovedListIndexes.Count,
            _options.Time.GetElapsedTime(started).TotalMilliseconds,
            null);
    }

    private static readonly Action<ILogger, int, int, int, int, double, Exception?> LogFirstUseBuild = LoggerMessage.Define<int, int, int, int, double>(
        LogLevel.Information,
        new EventId(1, "ProjectionsBuiltOnFirstUse"),
        "Built on first use: {Categories} synchronous projection categories folded from the event log into {Rows} rows, {Indexes} list indexes built, {Removed} retired categories and indexes removed, in {ElapsedMs:F0} ms");

    private static readonly Action<ILogger, string, StreamId, Exception?> LogLeftOutOfSearch = LoggerMessage.Define<string, StreamId>(
        LogLevel.Error,
        new EventId(4, "LeftOutOfSearchIndex"),
        "Rebuilding {Index}: {Stream} is left out, because its search card breaks the personal-data rule of search indexes (a personal term the source does not declare, or a key that holds more than three characters of one). Search does not find the record until its search source is fixed");

    private static readonly Action<ILogger, int, int, double, Exception?> LogProjectionsRebuilt = LoggerMessage.Define<int, int, double>(
        LogLevel.Information,
        new EventId(2, "ProjectionsRebuilt"),
        "Rebuilt {Rows} projection rows from {Events} events in {ElapsedMs:F0} ms");

    /// <summary>
    /// Refuses a rebuild of synchronous projection rows that would number a row that keeps its versions (ADR 0036) below
    /// the highest version <c>projection_row_version</c> keeps for it: the next commit's version would collide with a kept
    /// one. A database whose kept versions include a null version of a row that did not exist, written before #627, is
    /// such a case (docs/specs/kernel-ids-audit.md section 3a); the error names the row instead of failing on a key later.
    /// </summary>
    /// <param name="connection">The rebuild's connection.</param>
    /// <param name="transaction">The rebuild's transaction.</param>
    /// <param name="categories">The categories being rebuilt.</param>
    /// <param name="rebuilt">The rows as rebuilt (rows of other categories are ignored).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="InvalidOperationException">A rebuilt row's version is below its highest kept version.</exception>
    private async Task EnsureNotBelowKeptVersionsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        IEnumerable<string> categories,
        IEnumerable<(StreamId Stream, long Version, object? State)> rebuilt,
        CancellationToken cancellationToken)
    {
        var keeping = categories.Where(Catalog.KeepsVersions).Distinct(StringComparer.Ordinal).ToArray();
        if (keeping.Length == 0)
        {
            return;
        }

        var wanted = keeping.ToHashSet(StringComparer.Ordinal);
        var versions = rebuilt.Where(r => wanted.Contains(r.Stream.Category)).ToDictionary(r => r.Stream, r => r.Version);
        await using var command = Sql.Statement(
            connection,
            transaction,
            "SELECT category, key, max(version) FROM projection_row_version WHERE category = ANY($1) GROUP BY category, key ORDER BY category, key",
            (object)keeping);
        command.CommandTimeout = 0; // a build path: the kept versions grow with the database (inventory.lot)
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new StreamId(reader.GetString(0), reader.GetString(1));
            var kept = reader.GetInt64(2);
            var version = versions.GetValueOrDefault(row);
            if (version < kept)
            {
                throw new InvalidOperationException(
                    $"The synchronous projection row of category '{row.Category}', key '{row.Key}' would be rebuilt at version {version}, " +
                    $"below its highest kept version {kept} in projection_row_version (ADR 0036): its kept versions do not match the event " +
                    "log, for example written by an earlier kernel that versioned a row that did not exist (#627), by a hand edit of " +
                    "the row or under a fold that has since changed. Nothing was written. To recover, the database owner " +
                    "disables the append-only trigger projection_row_version_append_only on projection_row_version, corrects the kept " +
                    "versions of this row (removes those an empty fold wrote, so the highest kept version is the rebuilt one), enables " +
                    "the trigger again and restarts or reruns the rebuild (docs/system/components/Kernel.md, 'Kept versions below a " +
                    "rebuild').");
            }
        }
    }

    /// <summary>Runs a statement of a build path with no command timeout (#627).</summary>
    private static async Task ExecuteUntimedAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken, params object?[] args)
    {
        await using var command = Untimed(Sql.Statement(connection, transaction, sql, args));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The command with no command timeout (a build path, #627).</summary>
    private static NpgsqlCommand Untimed(NpgsqlCommand command)
    {
        command.CommandTimeout = 0;
        return command;
    }

    /// <summary>The states a list index build holds in memory at a time.</summary>
    private const int BuildPage = 1000;

    /// <summary>
    /// The next <see cref="BuildPage"/> stored states of a category after a key, in key order, as a list index build reads
    /// them. The keys their personal data is sealed with are fetched together, one round trip a page.
    /// </summary>
    private async Task<List<(StreamId Stream, long Version, object? State)>> ReadStatePageAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string category, string? after, CancellationToken cancellationToken)
    {
        var rows = new List<(StreamId Stream, long Version, string? Json)>(BuildPage);
        await using (var command = Untimed(after is null
            ? Sql.Statement(connection, transaction, "SELECT key, version, state::text FROM stream WHERE category = $1 ORDER BY key LIMIT $2", category, BuildPage)
            : Sql.Statement(connection, transaction, "SELECT key, version, state::text FROM stream WHERE category = $1 AND key > $3 ORDER BY key LIMIT $2", category, BuildPage, after)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((new StreamId(category, reader.GetString(0)), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
        }

        var keyring = _personal.Keyring();
        await keyring.FetchForAsync(rows.Select(r => (r.Json, Catalog.StateType(category))), cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => (r.Stream, r.Version, PgStateView.State(keyring, Catalog, r.Stream, r.Json)))];
    }

    /// <summary>The stored states of the categories, as a record directory's fold reads them.</summary>
    private async Task<List<(StreamId Stream, long Version, object? State)>> ReadStatesAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string[] categories, CancellationToken cancellationToken)
    {
        var states = new List<(StreamId Stream, long Version, object? State)>();
        var keyring = _personal.Keyring();
        await using var command = Sql.Statement(connection, transaction, "SELECT category, key, version, state::text FROM stream WHERE category = ANY($1)", (object)categories);
        command.CommandTimeout = 0; // a build path: a category's states grow with the database
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var stream = new StreamId(reader.GetString(0), reader.GetString(1));
            states.Add((stream, reader.GetInt64(2), PgStateView.State(keyring, Catalog, stream, reader.IsDBNull(3) ? null : reader.GetString(3))));
        }

        return states;
    }

    /// <summary>
    /// What the database lacks against the catalog: synchronous projection categories never folded from the log (or marked
    /// for a refold), list
    /// indexes never built at their current category and version, and recorded ones the catalog no longer has.
    /// </summary>
    private async Task<PendingBuild> PendingBuildAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken cancellationToken)
    {
        var indexes = Catalog.ListIndexes;
        var versions = Catalog.ListIndexVersions;
        var builtIndexes = new HashSet<string>(StringComparer.Ordinal);
        var removedIndexes = new List<string>();
        await using (var command = Untimed(Sql.Statement(connection, transaction, "SELECT name, category, version FROM list_index")))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var name = reader.GetString(0);
                if (!indexes.ContainsKey(name))
                {
                    removedIndexes.Add(name);
                }
                else if (BuiltFrom(name) == reader.GetString(1) && versions[name] == reader.GetInt32(2))
                {
                    // An index moved to another category, at another definition version, or (keyed by the company
                    // collation) built with other collation providers or versions (list-usability-2 section 7), is built again.
                    builtIndexes.Add(name);
                }
            }
        }

        var categories = Catalog.SyncProjections.Keys.ToHashSet(StringComparer.Ordinal);
        var folded = new HashSet<string>(StringComparer.Ordinal);
        var removedCategories = new List<string>();
        // A category marked for a refold (built_at -infinity, schema 16, #627) counts as not folded while it is registered;
        // one no module registers any more is forgotten and its rows removed either way.
        await using (var command = Untimed(Sql.Statement(connection, transaction, "SELECT category, built_at = '-infinity'::timestamptz FROM sync_projection")))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var category = reader.GetString(0);
                if (!categories.Contains(category))
                {
                    removedCategories.Add(category);
                }
                else if (!reader.GetBoolean(1))
                {
                    folded.Add(category);
                }
            }
        }

        return new PendingBuild(
            [.. categories.Where(c => !folded.Contains(c)).Order(StringComparer.Ordinal)],
            removedCategories,
            [.. indexes.Keys.Where(name => !builtIndexes.Contains(name)).Order(StringComparer.Ordinal)],
            removedIndexes);
    }

    /// <summary>What <see cref="BuildOnFirstUseAsync"/> has to do.</summary>
    private sealed record PendingBuild(
        IReadOnlyList<string> SyncProjections, IReadOnlyList<string> RemovedSyncProjections, IReadOnlyList<string> ListIndexes, IReadOnlyList<string> RemovedListIndexes)
    {
        public bool IsEmpty => SyncProjections.Count == 0 && RemovedSyncProjections.Count == 0 && ListIndexes.Count == 0 && RemovedListIndexes.Count == 0;
    }

    /// <summary>
    /// What <c>list_index.category</c> records an index as built from: its category, and for an index keyed by the company
    /// collation (docs/specs/list-usability-2.md section 7, #327) also <c>|collation:</c> and the
    /// <see cref="ModuleCatalog.CollationFingerprint"/> when there is one. A change of either rebuilds the index on first
    /// use (<see cref="PendingBuildAsync"/>), so a collation provider installed, removed or at a new version re-keys the
    /// index without a definition version of the index's own module. Every index ends with <c>|keys:</c> and
    /// <see cref="ListKeys.FormatVersion"/> (docs/specs/slice-4/personal-data.md decision 13, review M2): a change of the key
    /// helpers' format rebuilds every index once, with no module's index version raised. An index built before the key
    /// format was recorded has no <c>|keys:</c> and is built again.
    /// </summary>
    private string BuiltFrom(string index)
    {
        var category = Catalog.ListIndexes[index];
        var fingerprint = Catalog.CollationFingerprint;
        var from = fingerprint.Length > 0 && Catalog.CollatedListIndexes.Contains(index) ? category + "|collation:" + fingerprint : category;
        return from + "|keys:" + ListKeys.FormatVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The statement that records list indexes as built at their current category (<see cref="BuiltFrom"/>) and version
    /// (inserts or updates their rows).
    /// </summary>
    private NpgsqlBatchCommand RecordListIndexes(IEnumerable<string> names)
    {
        var list = names.ToArray();
        return Sql.Command(
            """
            INSERT INTO list_index (name, category, version, built_at)
            SELECT n, c, v, clock_timestamp() FROM unnest($1::text[], $2::text[], $3::int[]) AS x(n, c, v)
            ON CONFLICT (name) DO UPDATE SET category = excluded.category, version = excluded.version, built_at = excluded.built_at
            """,
            list,
            list.Select(BuiltFrom).ToArray(),
            list.Select(n => Catalog.ListIndexVersions[n]).ToArray());
    }

    /// <summary>The statement that records synchronous projection categories as folded from the log (clearing a refold mark).</summary>
    private static NpgsqlBatchCommand RecordSyncProjections(IEnumerable<string> categories) => Sql.Command(
        """
        INSERT INTO sync_projection (category, built_at)
        SELECT c, clock_timestamp() FROM unnest($1::text[]) AS x(c)
        ON CONFLICT (category) DO UPDATE SET built_at = excluded.built_at
        """,
        (object)categories.ToArray());

    /// <summary>
    /// The statement that inserts the list index entries of <paramref name="states"/> (of the given indexes only, or of all),
    /// collated indexes in the collation of each state's company as <paramref name="collationView"/> answers it. At a commit,
    /// <paramref name="committedView"/> is the committed state under the commit's own rows: the kernel remembers a company's
    /// collation only from streams committed there (a rollback leaves nothing wrong behind).
    /// </summary>
    private NpgsqlBatchCommand InsertListIndexEntries(
        IEnumerable<(StreamId Stream, long Version, object? State)> states, IStateView collationView, HashSet<string>? only = null, IStateView? committedView = null)
    {
        var collations = CollationCache.For(collationView, committedView);

        // A commit's entries were checked in the plan (CheckListIndexEntries); a rebuild has no plan, so a state that breaks a
        // search index is left out of it and logged, and start goes on (docs/specs/global-search.md decision 3).
        IReadOnlyList<ListIndexPlacement> EntriesOf(StreamId stream, object? state) => committedView is not null
            ? Catalog.ListIndexEntries(stream, state, collations)
            : Catalog.ListIndexEntriesForRebuild(stream, state, collations, only, (index, refused) => LogLeftOutOfSearch(_options.Logger, index, refused, null));
        var entries = states
            .Where(s => Catalog.HasListIndexes(s.Stream.Category))
            .SelectMany(s => EntriesOf(s.Stream, s.State).Select(p => (s.Stream, Placement: p)))
            .ToArray();
        return Sql.Command(
            """
            INSERT INTO list_index_entry (index_name, partition, sort_key, category, key)
            SELECT * FROM unnest($1::text[], $2::text[], $3::text[], $4::text[], $5::text[])
            """,
            entries.Select(e => e.Placement.Index).ToArray(),
            entries.Select(e => e.Placement.Partition).ToArray(),
            entries.Select(e => e.Placement.SortKey).ToArray(),
            entries.Select(e => e.Stream.Category).ToArray(),
            entries.Select(e => e.Stream.Key).ToArray());
    }

    /// <summary>Phase 1: decides the plan on one REPEATABLE READ snapshot, outside any write transaction.</summary>
    private async Task<PlanOutcome> DecideOnSnapshotAsync(NpgsqlConnection connection, CommandContext context, CommandPlan plan, PersonalDataKeyring keyring, ExecutionMode mode, CancellationToken cancellationToken)
    {
        await using var snapshot = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        var view = new PgStateView(connection, snapshot, Catalog, context.Company, keyring);
        var outcome = await DecideAsync(context, plan, view, keyring, mode, cancellationToken).ConfigureAwait(false);
        await snapshot.CommitAsync(cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>
    /// Decides the plan on a view (spec personal-data PD63): the keyring defers the keys it has not fetched, so a decision
    /// that read sealed data of subjects whose keys are not fetched yet is decided again after one round trip fetched them
    /// all. Only the last decision, which read every text it needed opened, counts.
    /// </summary>
    private async Task<PlanOutcome> DecideAsync(CommandContext context, CommandPlan plan, PgStateView view, PersonalDataKeyring keyring, ExecutionMode mode, CancellationToken cancellationToken)
    {
        var defer = true;
        while (true)
        {
            PlanOutcome outcome;
            keyring.Deferring = defer;
            try
            {
                outcome = _runner.Run(context, plan, view, view, mode);
            }
            catch (Exception) when (keyring.HasMissed)
            {
                // A handler may fail on the placeholder of a text whose key was deferred; it runs again with the keys.
                outcome = null!;
            }
            finally
            {
                keyring.Deferring = false;
            }

            if (!keyring.HasMissed)
            {
                return outcome;
            }

            // A fetch that brought no key at all ends the deferring: the last pass reads without it, so a key missing from
            // the store fails the plan at once (PersonalDataKeyMissingException) instead of deciding again forever (PD64).
            defer = await keyring.FetchMissedAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// One attempt: phase 1 (unless <paramref name="lockFirst"/> is given), then phase 2. Returns the
    /// result, or no result and the locks to take first on the next attempt (null: start from phase 1).
    /// </summary>
    private async Task<Attempt> TryCommitAsync(
        NpgsqlConnection connection, CommandContext context, CommandPlan plan, Keys keys, int attempt, LockSet? lockFirst, LockProgress locking, CancellationToken cancellationToken)
    {
        PlanOutcome? decided = null;
        var hot = false;

        // One keyring for the attempt: the keys phase 1 fetched serve phase 2 and the commit (spec personal-data PD63).
        var keyring = _personal.Keyring(context.Tenant);
        if (lockFirst is null)
        {
            decided = await DecideOnSnapshotAsync(connection, context, plan, keyring, ExecutionMode.Execute, cancellationToken).ConfigureAwait(false);

            // A plan over the footprint limit is answered from phase 1 and takes no lock, also when it touches a hot stream
            // (period-close decision 17): the refusal does not depend on other transactions.
            if (TooLarge(decided))
            {
                return new Attempt(await RefusedAsync(connection, context, plan, keys, decided, cancellationToken).ConfigureAwait(false), null);
            }

            // Lock-first for hot streams: a plan that touches a stream which conflicted recently decides
            // on the locked view, its acceptance or its refusal (a refusal on a stale snapshot is likely
            // there); its phase-1 decision only names the locks and the rows to read.
            hot = _options.HotStreams == HotStreamMode.LockFirst && _hot.AnyHot(LockSet.For(decided, context));
            if (hot)
            {
                Interlocked.Increment(ref _lockFirstPlans);
            }
            else if (!decided.Succeeded)
            {
                return new Attempt(await RefusedAsync(connection, context, plan, keys, decided, cancellationToken).ConfigureAwait(false), null);
            }
            else if (decided.Waiting)
            {
                // A retry of a plan waiting for approval: nothing to commit (spec policy-engine decision 10).
                return new Attempt(decided.ToResult(plan.PlanId, ExecutionMode.Execute, committed: false), null);
            }

            if (_options.Hooks?.BetweenPhases is { } between)
            {
                await between(plan, attempt, cancellationToken).ConfigureAwait(false);
            }
        }

        var held = lockFirst ?? LockSet.For(decided!, context);

        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
        locking.Start(held.Count);
        var view = await LockAndReadAsync(connection, transaction, context, held, decided, keyring, cancellationToken).ConfigureAwait(false);
        locking.Taking = false;

        // Phase 2 proper: the decision stands if nothing it read has changed. Otherwise decide again on
        // the locked view; that decision (an acceptance or a refusal) is valid as it stands if the
        // locks held cover everything it read and writes. If it needs more locks, try them without
        // waiting (taking them out of key order must not deadlock), then validate again; if they are
        // busy, start over taking the union first.
        ProjectedRows? projected = null;
        for (var decision = 0; ; decision++)
        {
            // A synchronous projection row is folded here from its committed state, which a concurrent commit may have
            // changed since phase 1 without changing anything the plan read: its list index entries are checked again
            // as the commit would write them, and a decision whose entries are now invalid is taken again on the locked
            // view, where the plan runner refuses it kernel.invalid-index-key (docs/specs/paged-read-models.md L8). The rows
            // checked are the rows the commit writes.
            if (decided is not null && !hot && !Changed(decided, view, context) && InvalidListIndexEntryAtCommit(projected = Project(decided, view), view) is null)
            {
                break;
            }

            projected = null;

            if (decision >= MaxDecisionsUnderLocks)
            {
                return new Attempt(null, held);
            }

            if (decided is not null)
            {
                var changed = ReadSet.FindChanged(decided.Steps.SelectMany(s => s.Reads), view, view);
                if (!hot)
                {
                    Interlocked.Increment(ref _reruns);
                    _hot.Mark(changed.Select(r => r is NumberRead n ? LockSet.SeriesKey(context.Company, n.Series) : LockSet.StreamKey(r.Stream)));
                }

                if (changed.Any(r => r.Stream.Category == PersonalDataStreams.SubjectCategory))
                {
                    // A subject the plan named was erased meanwhile: this attempt's keyring still holds the keys phase 1
                    // fetched before the erasure, so the plan is decided again from phase 1 with a fresh keyring, where
                    // the erased texts open as the placeholder (spec invoice-line-person-names IL22d, decision 11). Also
                    // on the lock-first path, which decides on the locked view with the same keyring.
                    await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return new Attempt(null, null);
                }
            }

            hot = false;

            var previous = decided;
            decided = await DecideAsync(context, plan, view, keyring, ExecutionMode.Execute, cancellationToken).ConfigureAwait(false);
            if (TooLarge(decided))
            {
                // Re-decided over the limit (decision 17): refused and rolled back without taking more locks.
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new Attempt(await RefusedAsync(connection, context, plan, keys, decided, cancellationToken).ConfigureAwait(false), null);
            }

            if (previous is not null && !SamePolicy(previous, decided))
            {
                // The policy now decides the plan differently (a rule changed, an approval was stored): what the plan
                // commits, and as which plan, changed with it, so it is decided again from phase 1 (spec PE55).
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new Attempt(null, null);
            }

            var missing = held.Missing(LockSet.For(decided, context));
            if (missing.Count == 0)
            {
                break;
            }

            locking.Start(held.Union(missing).Count);
            var gotLocks = await TryLockAsync(connection, transaction, missing, cancellationToken).ConfigureAwait(false);
            locking.Taking = false;
            if (!gotLocks)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new Attempt(null, held.Union(missing));
            }

            held = held.Union(missing);
            view = await ReadAsync(connection, transaction, context, decided, keyring, cancellationToken).ConfigureAwait(false);
        }

        if (!decided!.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new Attempt(await RefusedAsync(connection, context, plan, keys, decided, cancellationToken).ConfigureAwait(false), null);
        }

        if (decided.Waiting)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new Attempt(decided.ToResult(plan.PlanId, ExecutionMode.Execute, committed: false), null);
        }

        // PostgreSQL keeps microseconds; truncate so every stored copy of the time is the same.
        var utc = _options.Time.GetUtcNow().ToUniversalTime();
        var now = new DateTimeOffset(utc.Ticks - (utc.Ticks % 10), TimeSpan.Zero);

        // A plan stored for approval commits as the kernel's approval request, under that request's own ids.
        var committing = decided.CommitsAs ?? plan;

        // Spec personal-data decisions 3, 4 and 7: the keys this commit seals with exist before it writes (never in a
        // simulation), the tenant's erasure log has its header, and the ids are compared on the sealed commands.
        var rows = projected ?? Project(decided, view);
        var sealing = keyring;
        await sealing.CreateAsync(SealingKeys(context, decided, rows), cancellationToken).ConfigureAwait(false);
        var sealedKeys = new Keys(context, committing, sealing);
        var head = await LogHeaderAsync(connection, transaction, context.Tenant, cancellationToken).ConfigureAwait(false);
        var personal = await ErasureWritesAsync(connection, transaction, context, decided, rows, head, now, cancellationToken).ConfigureAwait(false);
        if (!await WriteAsync(connection, transaction, context, committing, sealedKeys, decided, rows, view, now, sealing, personal, cancellationToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            if (decided.CommitsAs is not null)
            {
                // A retry of the same plan stored its approval first: decide again, which finds it waiting.
                return new Attempt(null, null);
            }

            // Another call committed one of the ids first: report that call's result. When it was a follow-up's id only (the
            // same trigger approved twice), the plan is refused on that follow-up (spec reactor-follow-up-policy decision 5).
            var stored = await StoredAsync(connection, context, plan, new Keys(context, plan, _personal.Keyring(context.Tenant)), ExecutionMode.Execute, cancellationToken).ConfigureAwait(false);
            if (stored is null && await CommittedFollowUpAsync(connection, plan, decided, cancellationToken).ConfigureAwait(false) is { } reused)
            {
                stored = KernelIdempotency.ReusedFollowUp(plan, ExecutionMode.Execute, decided, reused);
            }

            return new Attempt(
                stored ?? throw new InvalidOperationException($"A follow-up command of plan {plan.PlanId} reuses the id of a command committed earlier; reactors must derive ids that are unique."),
                null);
        }

        await ProjectRecordsAsync(connection, transaction, context, decided, now, cancellationToken).ConfigureAwait(false);
        if (_options.Hooks?.BeforeCommit is { } beforeCommit)
        {
            await beforeCommit(plan, attempt, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        if (head is not null)
        {
            _headRecorded = true;
        }

        if (personal.Erases)
        {
            // Keys are shredded and the erasure log appended after the commit; a crash in between is finished at the next
            // start from the entries the commit recorded as pending (PD39).
            if (_options.Hooks?.AfterErasureCommit is { } afterErasure)
            {
                await afterErasure(plan, cancellationToken).ConfigureAwait(false);
            }

            await ApplyErasuresAsync(context.Tenant, personal.Reapplied, advanceHead: personal.Reapplied.Count == 0, cancellationToken).ConfigureAwait(false);
        }

        if (_options.Hooks?.AfterCommit is { } afterCommit)
        {
            await afterCommit(plan, cancellationToken).ConfigureAwait(false);
        }

        return new Attempt(decided.ToResult(plan.PlanId, ExecutionMode.Execute, committed: true), null);
    }

    /// <summary>
    /// True when two decisions of a plan were made under the same policy, with the same outcome kind and the same follow-up
    /// naming it (spec reactor-follow-up-policy decision 6).
    /// </summary>
    private static bool SamePolicy(PlanOutcome a, PlanOutcome b) =>
        (a.Policy?.Level, a.Policy?.Rule, a.Policy?.PolicyVersion, a.Policy?.ApprovalId, a.Policy?.FollowUp, a.CommitsAs?.PlanId, a.Waiting)
        == (b.Policy?.Level, b.Policy?.Rule, b.Policy?.PolicyVersion, b.Policy?.ApprovalId, b.Policy?.FollowUp, b.CommitsAs?.PlanId, b.Waiting);

    /// <summary>Lets every record sink project the records of its categories, inside the commit transaction.</summary>
    private async Task ProjectRecordsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CommandContext context, PlanOutcome decided, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (decided.Records.Count == 0)
        {
            return;
        }

        foreach (var sink in _options.RecordSinks)
        {
            var records = decided.Records
                .Where(r => sink.Categories.Contains(r.Record.Category))
                .Select(r => new CommittedRecord(r.Record, r.Version, r.State, r.CommandId))
                .ToArray();
            if (records.Length > 0)
            {
                await sink.WriteAsync(new RecordCommit(connection, transaction, context, now, records), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// A refusal, unless the plan committed meanwhile (a concurrent retry of the same ids decided on a
    /// snapshot that already contains the plan's own effects): then the stored result.
    /// </summary>
    private async Task<ExecutionResult> RefusedAsync(
        NpgsqlConnection connection, CommandContext context, CommandPlan plan, Keys keys, PlanOutcome outcome, CancellationToken cancellationToken) =>
        await StoredAsync(connection, context, plan, keys, ExecutionMode.Execute, cancellationToken).ConfigureAwait(false)
            ?? outcome.ToResult(plan.PlanId, ExecutionMode.Execute, committed: false);

    /// <summary>
    /// Takes <paramref name="locks"/> in key order, checks the transaction has no id yet (so its first
    /// write comes after every lock), and reads what <paramref name="decided"/> depends on, in one round trip.
    /// </summary>
    private async Task<PgStateView> LockAndReadAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CommandContext context, LockSet locks, PlanOutcome? decided, PersonalDataKeyring keyring, CancellationToken cancellationToken)
    {
        var batch = locks.Locks
            .Select(l => Sql.Command(l.Value ? "SELECT 1 FROM pg_advisory_xact_lock($1)" : "SELECT 1 FROM pg_advisory_xact_lock_shared($1)", l.Key))
            .ToList();
        var noId = batch.Count;
        batch.Add(Sql.Command("SELECT pg_current_xact_id_if_assigned() IS NULL"));
        var (streams, series) = Dependencies(decided, context);
        batch.Add(PgStateView.StreamsQuery(streams));
        batch.Add(PgStateView.SeriesQuery(context.Company, series));
        var results = await Sql.QueryAsync(connection, transaction, batch, cancellationToken).ConfigureAwait(false);
        if (results[noId].Single()[0] is not true)
        {
            throw new InvalidOperationException("The commit transaction had an id before it held its locks; subscribers would not see commits in order.");
        }

        await keyring.FetchForAsync(PgStateView.Stored(Catalog, results[noId + 1]), cancellationToken).ConfigureAwait(false);
        var view = new PgStateView(connection, transaction, Catalog, context.Company, keyring);
        view.PrimeStreams(streams, results[noId + 1]);
        view.PrimeSeries(series, results[noId + 2]);
        return view;
    }

    /// <summary>A fresh view of what <paramref name="decided"/> depends on, read in one round trip.</summary>
    private async Task<PgStateView> ReadAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CommandContext context, PlanOutcome decided, PersonalDataKeyring keyring, CancellationToken cancellationToken)
    {
        var (streams, series) = Dependencies(decided, context);
        var results = await Sql.QueryAsync(
            connection, transaction, [PgStateView.StreamsQuery(streams), PgStateView.SeriesQuery(context.Company, series)], cancellationToken).ConfigureAwait(false);
        await keyring.FetchForAsync(PgStateView.Stored(Catalog, results[0]), cancellationToken).ConfigureAwait(false);
        var view = new PgStateView(connection, transaction, Catalog, context.Company, keyring);
        view.PrimeStreams(streams, results[0]);
        view.PrimeSeries(series, results[1]);
        return view;
    }

    /// <summary>Tries to take more locks without waiting; false when any is held by another transaction.</summary>
    private static async Task<bool> TryLockAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, LockSet locks, CancellationToken cancellationToken)
    {
        var batch = locks.Locks.Select(l => Sql.Command(l.Value ? "SELECT pg_try_advisory_xact_lock($1)" : "SELECT pg_try_advisory_xact_lock_shared($1)", l.Key)).ToList();
        batch.Add(Sql.Command("SELECT pg_current_xact_id_if_assigned() IS NULL"));
        var results = await Sql.QueryAsync(connection, transaction, batch, cancellationToken).ConfigureAwait(false);
        if (results[^1].Single()[0] is not true)
        {
            throw new InvalidOperationException("The commit transaction had an id before it held its locks; subscribers would not see commits in order.");
        }

        return results.Take(results.Count - 1).All(r => r.Single()[0] is true);
    }

    /// <summary>
    /// The streams and series phase 2 reads for a decision, in one round trip: its reads, the period calendar when it posts,
    /// and the synchronous projection and directory rows it folds, which <see cref="Project"/> folds from their committed
    /// state (#786; each was a round trip of its own while the locks were held).
    /// </summary>
    private static (IReadOnlyCollection<StreamId> Streams, IReadOnlyCollection<string> Series) Dependencies(PlanOutcome? decided, CommandContext context)
    {
        if (decided is null)
        {
            return ([], []);
        }

        var reads = decided.Steps.SelectMany(s => s.Reads).ToArray();
        var streams = reads.Where(r => r is not NumberRead).Select(r => r.Stream).ToHashSet();
        streams.UnionWith(decided.Projections.Select(p => p.Row));
        if (decided.Steps.Any(s => s.JournalEntries.Count > 0))
        {
            streams.Add(Periods.Calendar(context.Company));
        }

        return (streams, reads.OfType<NumberRead>().Select(n => n.Series).Distinct(StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// The refusal of the first state the commit would write (<see cref="Project"/> on the locked view) whose list index
    /// entries cannot be stored, as the plan runner checks them on its overlay; null when all can.
    /// </summary>
    private TypedError? InvalidListIndexEntryAtCommit(IReadOnlyCollection<(StreamId Stream, long Version, object? State)> projected, PgStateView view)
    {
        Func<StreamId, TextCollation>? collations = null;
        foreach (var (stream, _, state) in projected)
        {
            if (!Catalog.HasListIndexes(stream.Category))
            {
                continue;
            }

            collations ??= CollationCache.For(new RowsStateView(projected, view), view);
            if (Catalog.CheckListIndexEntries(stream, state, collations) is { } error)
            {
                return error;
            }
        }

        return null;
    }

    /// <summary>
    /// True when a read of the decision no longer holds, or a posting would now break the period rule.
    /// The plan runner records no read of an empty period calendar (a company without periods posts
    /// freely), so the period rule is checked again here for every posting against the calendar as
    /// locked, unless the plan itself writes the calendar (then it holds the calendar exclusively and
    /// its version read covers it).
    /// </summary>
    private bool Changed(PlanOutcome decided, PgStateView view, CommandContext context)
    {
        var reads = decided.Steps.SelectMany(s => s.Reads).ToArray();
        if (ReadSet.FindChanged(reads, view, view).Count > 0)
        {
            return true;
        }

        // Without a posting there is nothing to check, so the calendar is not loaded (one round trip, #786).
        var calendar = Periods.Calendar(context.Company);
        if (decided.Steps.All(s => s.JournalEntries.Count == 0) || decided.Events.Any(e => e.Stream == calendar))
        {
            return false;
        }

        var current = view.Load(calendar).State as PeriodCalendar;
        return decided.Steps
            .Where(s => s.JournalEntries.Count > 0)
            .Any(s => s.JournalEntries.Any(e => !PeriodCalendar.Check(current, e.PostingDate, Catalog.CommandNameOf(s.Command)!).Allowed));
    }

    /// <summary>
    /// Writes the decision in one round trip: the claims (the transaction's first write), events,
    /// projections, journal entries and number series. False when a claim found its id taken.
    /// </summary>
    private async Task<bool> WriteAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CommandContext context, CommandPlan plan, Keys keys,
        PlanOutcome decided, IReadOnlyCollection<(StreamId Stream, long Version, object? State)> projected, PgStateView view, DateTimeOffset now,
        PersonalDataKeyring sealing, PersonalWrites personal, CancellationToken cancellationToken)
    {
        await using var batch = new NpgsqlBatch(connection, transaction);
        batch.BatchCommands.Add(Sql.Command(
            """
            INSERT INTO plan_log (plan_id, fingerprint, tenant, company, actor_id, actor_kind, correlation_id, committed_at, masked_fingerprint)
            VALUES ($1, $2, $3, $4, $5, $6, $7::uuid, $8, $9) ON CONFLICT DO NOTHING
            """,
            plan.PlanId, keys.Plan, context.Tenant.Value, context.Company.Value, context.Actor.Id, KernelJson.Serialize(context.Actor.Kind).Trim('"'), context.CorrelationId, now, keys.MaskedPlan));

        var steps = decided.Steps;
        var audit = AuditTrail.Build(context, plan.PlanId, steps, now, Catalog, decided.Origins);

        // A command an approval ran is keyed as it was stored, so the requester's retry finds it.
        Command AsSubmitted(StepResult step) => decided.Origins.GetValueOrDefault(step.Command.CommandId)?.Submitted ?? step.Command;

        batch.BatchCommands.Add(Sql.Command(
            """
            INSERT INTO command_log (command_id, plan_id, step_no, contract_name, command, fingerprint, numbers, committed_at, follow_up, masked_fingerprint)
            SELECT i, $2, n, c, d, f, x, $8, u, m
            FROM unnest($1::uuid[], $3::int[], $4::text[], $5::jsonb[], $6::text[], $7::jsonb[], $9::boolean[], $10::text[]) AS s(i, n, c, d, f, x, u, m)
            ON CONFLICT DO NOTHING
            """,
            steps.Select(s => s.Command.CommandId).ToArray(),
            plan.PlanId,
            Enumerable.Range(1, steps.Count).ToArray(),
            steps.Select(s => Catalog.CommandNameOf(s.Command)!).ToArray(),
            steps.Select(s => sealing.Serialize(s.Command)).ToArray(),
            steps.Select(s => keys.Command(AsSubmitted(s))).ToArray(),
            steps.Select(s => JsonSerializer.Serialize(s.Numbers, KernelJson.Options)).ToArray(),
            now,
            steps.Select(s => !plan.Commands.Any(c => c.CommandId == s.Command.CommandId)).ToArray(),
            steps.Select(s => keys.MaskedCommand(AsSubmitted(s))).ToArray()));

        batch.BatchCommands.Add(Sql.Command(
            """
            INSERT INTO audit_record (command_id, plan_id, step, command_name, command, tenant, company, actor, on_behalf_of,
                                      correlation_id, committed_at, provenance, policy_decisions, reads, numbers, authentication_methods, warnings)
            SELECT i, $2, n, c, d, $6, $7, ac, ob, co, $11, pv, p, r, x, am, w
            FROM unnest($1::uuid[], $3::int[], $4::text[], $5::jsonb[], $8::jsonb[], $9::jsonb[], $10::uuid[], $12::jsonb[], $13::jsonb[], $14::jsonb[], $15::jsonb[], $16::jsonb[], $17::jsonb[])
                AS a(i, n, c, d, ac, ob, co, pv, p, r, x, am, w)
            ON CONFLICT (command_id) DO NOTHING
            """,
            audit.Select(a => a.CommandId).ToArray(),
            plan.PlanId,
            audit.Select(a => a.Step).ToArray(),
            audit.Select(a => a.CommandName).ToArray(),
            audit.Select(a => sealing.Serialize(a.Command)).ToArray(),
            context.Tenant.Value,
            context.Company.Value,
            audit.Select(a => KernelJson.Serialize(a.Actor)).ToArray(),
            audit.Select(a => a.OnBehalfOf is null ? null : KernelJson.Serialize(a.OnBehalfOf)).ToArray(),
            audit.Select(a => a.CorrelationId).ToArray(),
            now,
            // The reason and the source labels are sealed with the document keys of the subjects the step named (spec
            // provenance-and-activity-log section 6); a step that names nobody keeps them as written.
            audit.Select((a, i) => KernelJson.Serialize(ProvenanceSealing.Seal(a.Provenance, ProvenanceSealing.SealsOf(steps[i]), sealing.SealShared))).ToArray(),
            audit.Select(a => JsonSerializer.Serialize(a.PolicyDecisions, KernelJson.Options)).ToArray(),
            audit.Select(a => JsonSerializer.Serialize(a.Reads.Select(StoredRead.From).ToArray(), KernelJson.Options)).ToArray(),
            audit.Select(a => JsonSerializer.Serialize(a.Numbers, KernelJson.Options)).ToArray(),
            audit.Select(a => a.AuthenticationMethods is { Count: > 0 } methods ? JsonSerializer.Serialize(methods, KernelJson.Options) : null).ToArray(),
            // The warnings the step was accepted with, [] when none (spec command-warnings section 4).
            audit.Select(a => JsonSerializer.Serialize(a.Warnings, KernelJson.Options)).ToArray()));

        if (decided.Events.Count > 0)
        {
            batch.BatchCommands.Add(EventStore.Append(decided.Events, context, now, sealing));
        }

        if (decided.Records.Count > 0)
        {
            batch.BatchCommands.Add(Sql.Command(
                """
                INSERT INTO record_version (category, key, version, state, command_id, company, committed_at)
                SELECT c, k, v, d, i, $6, $7
                FROM unnest($1::text[], $2::text[], $3::bigint[], $4::jsonb[], $5::uuid[]) WITH ORDINALITY AS x(c, k, v, d, i, o)
                ORDER BY o
                """,
                decided.Records.Select(r => r.Record.Category).ToArray(),
                decided.Records.Select(r => r.Record.Key).ToArray(),
                decided.Records.Select(r => r.Version).ToArray(),
                decided.Records.Select(r => sealing.Serialize(r.State)).ToArray(),
                decided.Records.Select(r => r.CommandId).ToArray(),
                context.Company.Value,
                now));
        }

        if (projected is ProjectedRows { Versions.Count: > 0 } kept)
        {
            // Rows of synchronous projections that keep their versions (ADR 0036): each version folded, as the change log
            // keeps a record's, so LoadVersion answers for them.
            batch.BatchCommands.Add(Sql.Command(
                """
                INSERT INTO projection_row_version (category, key, version, state)
                SELECT * FROM unnest($1::text[], $2::text[], $3::bigint[], $4::jsonb[])
                """,
                kept.Versions.Select(v => v.Stream.Category).ToArray(),
                kept.Versions.Select(v => v.Stream.Key).ToArray(),
                kept.Versions.Select(v => v.Version).ToArray(),
                kept.Versions.Select(v => v.State is null ? null : sealing.Serialize(v.State)).ToArray()));
        }

        if (decided.Events.Count > 0 || decided.Records.Count > 0)
        {
            batch.BatchCommands.Add(UpsertStreams(projected, sealing));

            // The list index entries move with their states, in this transaction (docs/specs/paged-read-models.md L2, L3).
            var indexed = projected.Where(p => Catalog.HasListIndexes(p.Stream.Category)).ToArray();
            if (indexed.Length > 0)
            {
                batch.BatchCommands.Add(Sql.Command(
                    """
                    DELETE FROM list_index_entry e USING unnest($1::text[], $2::text[]) AS s(c, k)
                    WHERE e.category = s.c AND e.key = s.k
                    """,
                    indexed.Select(p => p.Stream.Category).ToArray(),
                    indexed.Select(p => p.Stream.Key).ToArray()));
                // Collated indexes in the company's collation, read from the commit's rows over the locked view (section 7).
                batch.BatchCommands.Add(InsertListIndexEntries(indexed, new RowsStateView(projected, view), committedView: view));
            }
        }

        foreach (var step in steps)
        {
            for (var i = 0; i < step.JournalEntries.Count; i++)
            {
                batch.BatchCommands.Add(JournalStore.Post(step.Command.CommandId, context.Company, i + 1, step.JournalEntries[i], now));
            }
        }

        // Spec personal-data: which commands named which subject, the erasure log header and pending entries, and the list
        // index entries of states naming a subject this commit erases.
        foreach (var command in personal.Commands)
        {
            batch.BatchCommands.Add(command);
        }

        foreach (var defined in decided.Events.Where(e => e.Event is NumberSeriesDefined))
        {
            var d = (NumberSeriesDefined)defined.Event;
            batch.BatchCommands.Add(Sql.Command(
                "INSERT INTO number_series (company, code, prefix, width, last_sequence) VALUES ($1, $2, $3, $4, $5)",
                NumberSeries.ParseDefinition(defined.Stream).Company.Value, d.Code, d.Prefix, d.Width, d.LastSequence));
        }

        var advances = decided.NumberSeries.ToArray();
        var firstAdvance = batch.BatchCommands.Count;
        foreach (var (series, advance) in advances)
        {
            batch.BatchCommands.Add(Sql.Command(
                "UPDATE number_series SET last_sequence = $4 WHERE company = $1 AND code = $2 AND last_sequence = $3",
                context.Company.Value, series, advance.Expected, advance.New));
        }

        // Cost-object balances (#538) and the period balance projection (#303) move with the journal in this transaction;
        // account_period_balance stays the batch's last statement (ADR 0029).
        var postedEntries = steps.SelectMany(s => s.JournalEntries).ToArray();
        if (JournalStore.AddToCostObjectBalances(context.Company, postedEntries) is { } costObjectBalances)
        {
            batch.BatchCommands.Add(costObjectBalances);
        }

        if (JournalStore.AddToBalances(context.Company, postedEntries) is { } balances)
        {
            batch.BatchCommands.Add(balances);
        }

        if (_options.Hooks?.CommitBatch is { } seeBatch)
        {
            seeBatch([.. Enumerable.Select<NpgsqlBatchCommand, string>(batch.BatchCommands, c => c.CommandText)]);
        }
        await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (batch.BatchCommands[0].RecordsAffected != 1 || batch.BatchCommands[1].RecordsAffected != steps.Count)
        {
            return false;
        }

        if (batch.BatchCommands[2].RecordsAffected != steps.Count)
        {
            throw new InvalidOperationException($"Plan {plan.PlanId} claimed its command ids but an audit record already exists for one of them.");
        }

        for (var i = 0; i < advances.Length; i++)
        {
            if (batch.BatchCommands[firstAdvance + i].RecordsAffected != 1)
            {
                throw new InvalidOperationException($"Number series {advances[i].Key} moved while its lock was held.");
            }
        }

        return true;
    }

    /// <summary>
    /// The final state and version of every row the decision changes, folded from its committed state:
    /// the streams the events append to, the synchronous projection rows they change, and the records saved.
    /// </summary>
    private ProjectedRows Project(PlanOutcome decided, PgStateView view)
    {
        var finals = new Dictionary<StreamId, (long Version, object? State)>();
        var versions = new List<(StreamId Stream, long Version, object? State)>();
        (long Version, object? State) Current(StreamId stream) =>
            finals.TryGetValue(stream, out var f) ? f : (view.Load(stream).Version, view.Load(stream).State);

        foreach (var pending in decided.Events)
        {
            var (version, state) = Current(pending.Stream);
            if (pending.Version != version + 1)
            {
                throw new InvalidOperationException($"Stream {pending.Stream} is at {version}, cannot append version {pending.Version}.");
            }

            var after = Catalog.Apply(pending.Stream, state, pending.Event);
            finals[pending.Stream] = (pending.Version, after);
            foreach (var (row, apply) in Catalog.SyncProjectionsOf(pending.Stream, pending.Event, state, after))
            {
                var (rowVersion, rowState) = Current(row);
                if (ModuleCatalog.FoldRow(new StreamSnapshot(rowState, rowVersion), apply) is not { } folded)
                {
                    // Nothing to null: no row is written, not even at version 0 (docs/specs/kernel-ids-audit.md section 3a, #627).
                    continue;
                }

                finals[row] = (folded.Version, folded.State);
                if (Catalog.KeepsVersions(row.Category))
                {
                    versions.Add((row, finals[row].Version, finals[row].State));
                }
            }
        }

        foreach (var saved in decided.Records)
        {
            var (version, before) = Current(saved.Record);
            if (saved.Version != version + 1)
            {
                throw new InvalidOperationException($"Record {saved.Record} is at version {version}, cannot save version {saved.Version}.");
            }

            finals[saved.Record] = (saved.Version, saved.State);
            if (saved.Version == 1)
            {
                // A new record: the directories that list its category list its key (ADR 0022).
                foreach (var row in Catalog.RecordDirectoryRowsOf(saved.Record))
                {
                    var (rowVersion, rowState) = Current(row);
                    finals[row] = (rowVersion + 1, RecordKeys.Add(rowState as RecordKeys, saved.Record.Key));
                }
            }

            foreach (var (row, apply) in Catalog.RecordProjectionsOf(saved.Record, before, saved.State))
            {
                var (rowVersion, rowState) = Current(row);
                finals[row] = (rowVersion + 1, apply(rowState));
            }
        }

        var rows = new ProjectedRows(versions);
        rows.AddRange(finals.Select(f => (f.Key, f.Value.Version, f.Value.State)));
        return rows;
    }

    /// <summary>
    /// The rows a decision changes (<see cref="Project"/>), and every version of the rows of synchronous projections that
    /// keep their versions (ADR 0036), in fold order: the commit appends them to <c>projection_row_version</c>.
    /// </summary>
    private sealed class ProjectedRows(IReadOnlyList<(StreamId Stream, long Version, object? State)> versions) : List<(StreamId Stream, long Version, object? State)>
    {
        public IReadOnlyList<(StreamId Stream, long Version, object? State)> Versions { get; } = versions;
    }

    /// <summary>The statement that writes projection rows (inserts or replaces them).</summary>
    private static NpgsqlBatchCommand UpsertStreams(IReadOnlyCollection<(StreamId Stream, long Version, object? State)> rows, PersonalDataKeyring sealing) => Sql.Command(
        """
        INSERT INTO stream (category, key, version, state)
        SELECT * FROM unnest($1::text[], $2::text[], $3::bigint[], $4::jsonb[])
        ON CONFLICT (category, key) DO UPDATE SET version = excluded.version, state = excluded.state
        """,
        rows.Select(f => f.Stream.Category).ToArray(),
        rows.Select(f => f.Stream.Key).ToArray(),
        rows.Select(f => f.Version).ToArray(),
        rows.Select(f => f.State is null ? null : sealing.Serialize(f.State)).ToArray());

    /// <summary>Record versions from the change log: one record's in version order, or (record null) every one in insert order.</summary>
    private async Task<IReadOnlyList<StoredRecordVersion>> ReadVersionsAsync(NpgsqlConnection connection, StreamId? record, CancellationToken cancellationToken, int? timeout = null)
    {
        const string Select = "SELECT category, key, version, state::text, command_id, committed_at FROM record_version";
        await using var command = record is { } r
            ? Sql.Statement(connection, null, Select + " WHERE category = $1 AND key = $2 ORDER BY version", r.Category, r.Key)
            : Sql.Statement(connection, null, Select + " ORDER BY id");
        if (timeout is { } seconds)
        {
            command.CommandTimeout = seconds;
        }

        var versions = new List<StoredRecordVersion>();
        var keyring = _personal.Keyring();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var stream = new StreamId(reader.GetString(0), reader.GetString(1));
            versions.Add(new StoredRecordVersion(
                stream,
                reader.GetInt64(2),
                PgStateView.State(keyring, Catalog, stream, reader.GetString(3))!,
                reader.GetGuid(4),
                reader.GetFieldValue<DateTimeOffset>(5)));
        }

        return versions;
    }

    /// <summary>The stored result when the plan, or every command in it, already committed; a refusal when an id was used for another payload; else null.</summary>
    private async Task<ExecutionResult?> StoredAsync(
        NpgsqlConnection connection, CommandContext context, CommandPlan plan, Keys keys, ExecutionMode mode, CancellationToken cancellationToken)
    {
        var ids = plan.Commands.Select(c => c.CommandId).ToArray();
        NpgsqlBatchCommand[] queries =
        [
            Sql.Command("SELECT fingerprint, masked_fingerprint FROM plan_log WHERE plan_id = $1", plan.PlanId),
            Sql.Command("SELECT command_id, fingerprint, masked_fingerprint FROM command_log WHERE command_id = ANY($1)", ids),
        ];
        if (plan.LegacyId is { } legacy)
        {
            // A legacy id names a plan of this tenant and company only (spec kernel-ids-audit K9).
            queries = [.. queries, Sql.Command("SELECT plan_id FROM plan_log WHERE plan_id = $1 AND tenant = $2 AND company = $3", legacy, context.Tenant.Value, context.Company.Value)];
        }

        var found = await Sql.QueryAsync(connection, null, queries, cancellationToken).ConfigureAwait(false);

        if (found[0].Count > 0)
        {
            // Spec personal-data decision 11: a retry naming an erased subject is compared on its other members only.
            return (string)found[0][0][0]! == keys.Plan || (keys.NamesErased && found[0][0][1] is string masked && masked == keys.MaskedPlan)
                ? Duplicate(plan, mode, await LoadStepsAsync(connection, "plan_id = $1", plan.PlanId, cancellationToken).ConfigureAwait(false))
                    with { Policy = await StoredPolicyAsync(connection, plan.PlanId, cancellationToken).ConfigureAwait(false) }
                : KernelIdempotency.Reused(plan, mode, plan.PlanId);
        }

        if (plan.LegacyId is { } legacyId && found[2].Count > 0)
        {
            // Spec kernel-ids-audit K9: the plan committed before its ids named the tenant. Its command ids differ by
            // construction, so the fingerprint is not compared.
            var legacySteps = await LoadStepsAsync(connection, "plan_id = $1", legacyId, cancellationToken).ConfigureAwait(false);
            return new ExecutionResult(legacyId, mode, Committed: mode == ExecutionMode.Execute, Duplicate: true, legacySteps);
        }

        var committed = found[1].ToDictionary(r => (Guid)r[0]!, r => (Fingerprint: (string)r[1]!, Masked: r[2] as string));
        if (committed.Count == 0)
        {
            return null;
        }

        if (plan.Commands.Any(c => !committed.TryGetValue(c.CommandId, out var fingerprint)
            || (fingerprint.Fingerprint != keys.Command(c) && !(keys.NamesErased && fingerprint.Masked == keys.MaskedCommand(c)))))
        {
            return KernelIdempotency.Reused(plan, mode, plan.Commands.First(c => committed.ContainsKey(c.CommandId)).CommandId);
        }

        // Each command with the follow-up steps its sync reactors added after it (the steps of its plan up to the next
        // submitted one), so a retry in a new plan returns what the first execution returned (spec services J51).
        var placed = (await Sql.QueryAsync(
                connection,
                null,
                [Sql.Command(
                    """
                    SELECT o.command_id, o.step_no, o.follow_up, o.plan_id
                    FROM command_log o
                    WHERE o.plan_id IN (SELECT plan_id FROM command_log WHERE command_id = ANY($1))
                    ORDER BY o.plan_id, o.step_no
                    """,
                    ids)],
                cancellationToken).ConfigureAwait(false))[0]
            .Select(r => (CommandId: (Guid)r[0]!, StepNo: (int)r[1]!, FollowUp: (bool)r[2]!, PlanId: (Guid)r[3]!))
            .ToArray();
        var order = new List<Guid>();
        foreach (var command in plan.Commands)
        {
            var at = Array.FindIndex(placed, p => p.CommandId == command.CommandId);
            order.Add(command.CommandId);
            for (var next = at + 1; !placed[at].FollowUp && next < placed.Length && placed[next].PlanId == placed[at].PlanId && placed[next].FollowUp; next++)
            {
                order.Add(placed[next].CommandId);
            }
        }

        var steps = (await LoadStepsAsync(connection, "command_id = ANY($1)", order.ToArray(), cancellationToken).ConfigureAwait(false))
            .ToDictionary(s => s.Command.CommandId);
        return Duplicate(plan, mode, order.Select(id => steps[id]).ToArray());
    }

    /// <summary>
    /// The policy decision a committed plan ran under, as its first execution returned it: the one the kernel recorded with
    /// the plan's notice (spec policy-engine decisions 10, 12); null when the plan raised none.
    /// </summary>
    private async Task<PolicyDecision?> StoredPolicyAsync(NpgsqlConnection connection, Guid planId, CancellationToken cancellationToken)
    {
        var ids = (await Sql.QueryAsync(connection, null, [Sql.Command("SELECT command_id FROM command_log WHERE plan_id = $1", planId)], cancellationToken).ConfigureAwait(false))[0]
            .Select(r => (Guid)r[0]!)
            .ToArray();
        return ids.Length == 0
            ? null
            : (await _events.ReadByCommandsAsync(connection, ids, cancellationToken).ConfigureAwait(false))
                .Select(e => e.Event)
                .OfType<QueueItemOpened>()
                .Select(o => o.Decision)
                .FirstOrDefault(d => d is not null);
    }

    /// <summary>Stored warnings (<c>audit_record.warnings</c>); NULL (committed before migration 13) reads as none.</summary>
    private static TypedError[] Warnings(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<TypedError[]>(json, KernelJson.Options) ?? [];

    private static ExecutionResult Duplicate(CommandPlan plan, ExecutionMode mode, IReadOnlyList<StepResult> steps) =>
        new(plan.PlanId, mode, Committed: mode == ExecutionMode.Execute, Duplicate: true, steps);

    /// <summary>
    /// Rebuilds stored steps (commands as decided, their events, entries, numbers, account names and the warnings stored on
    /// their audit records; no read sets) in step order.
    /// </summary>
    private async Task<IReadOnlyList<StepResult>> LoadStepsAsync(NpgsqlConnection connection, string where, object key, CancellationToken cancellationToken)
    {
        var rows = (await Sql.QueryAsync(
            connection,
            null,
            [Sql.Command($"SELECT command_id, contract_name, command::text, numbers::text, plan_id, step_no FROM command_log WHERE {where} ORDER BY plan_id, step_no", key)],
            cancellationToken).ConfigureAwait(false))[0];
        var ids = rows.Select(r => (Guid)r[0]!).ToArray();
        var keyring = _personal.Keyring();
        var events = (await _events.ReadByCommandsAsync(connection, ids, cancellationToken).ConfigureAwait(false)).ToLookup(e => e.CommandId);
        var records = (await Sql.QueryAsync(
                connection,
                null,
                [Sql.Command("SELECT command_id, category, key, version, state::text FROM record_version WHERE command_id = ANY($1) ORDER BY id", ids)],
                cancellationToken).ConfigureAwait(false))[0]
            .Select(r =>
            {
                var record = new StreamId((string)r[1]!, (string)r[2]!);
                return (CommandId: (Guid)r[0]!, Saved: new SavedRecord(record, (long)r[3]!, PgStateView.State(keyring, Catalog, record, (string)r[4]!)!));
            })
            .ToLookup(r => r.CommandId, r => r.Saved);
        var entries = (await JournalStore.ReadAsync(connection, ids, cancellationToken).ConfigureAwait(false)).ToLookup(e => e.CommandId);

        // The warnings each step was accepted with, from its audit record (spec command-warnings decision 3). Every
        // committed step has one; a step without it is corruption, not "no warnings" (CW19).
        var warnings = (await Sql.QueryAsync(
                connection,
                null,
                [Sql.Command("SELECT command_id, warnings::text FROM audit_record WHERE command_id = ANY($1)", ids)],
                cancellationToken).ConfigureAwait(false))[0]
            .ToDictionary(r => (Guid)r[0]!, r => Warnings(r[1] as string));
        if (ids.FirstOrDefault(id => !warnings.ContainsKey(id)) is var missing && missing != Guid.Empty)
        {
            throw new InvalidOperationException($"Committed command {missing} has no audit record: the database is damaged.");
        }

        var names = await AccountNamesAsync(
                connection,
                rows.Select(r => ((Guid)r[0]!, (Guid)r[4]!, (int)r[5]!)).ToArray(),
                id => entries[id].SelectMany(e => e.Entry.Lines).Select(l => l.Account).ToArray(),
                cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(r =>
        {
            var id = (Guid)r[0]!;
            var contractName = (string)r[1]!;
            var type = Catalog.CommandTypeOrPartner(contractName)
                ?? throw new InvalidOperationException($"Stored command type '{contractName}' is not registered by any installed module.");
            var command = (Command)keyring.Deserialize((string)r[2]!, type)!;
            var numbers = JsonSerializer.Deserialize<DrawnNumber[]>((string)r[3]!, KernelJson.Options) ?? [];
            return new StepResult(
                command,
                // The kernel's queue bookkeeping is committed with the step but never shown in it (spec policy-engine).
                events[id].Where(e => e.Event is not QueueItemOpened).Select(e => new EmittedEvent(e.Stream, e.Event)).ToArray(),
                entries[id].Select(e => e.Entry).ToArray(),
                numbers,
                [],
                [])
            {
                Records = [.. records[id]],
                AccountNames = names.GetValueOrDefault(id) ?? new Dictionary<string, string>(StringComparer.Ordinal),
                Warnings = warnings[id],
            };
        }).ToArray();
    }

    /// <summary>
    /// The account names of stored postings as each posting saw them (spec kernel-ids-audit §3, #259): folded from the
    /// accounts' events up to the step's cut-off (<see cref="AccountNameCutoff.ForStep"/>) with the fold explain uses,
    /// never from current state, so a retry returns what the first execution returned. Empty when no module names
    /// accounts or nothing posted.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="steps">The loaded steps: command id, plan id and step number (from 1).</param>
    /// <param name="accountsOf">The accounts of a step's journal lines; empty when it posted nothing.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    private async Task<Dictionary<Guid, IReadOnlyDictionary<string, string>>> AccountNamesAsync(
        NpgsqlConnection connection,
        IReadOnlyList<(Guid CommandId, Guid PlanId, int StepNo)> steps,
        Func<Guid, string[]> accountsOf,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, IReadOnlyDictionary<string, string>>();
        var posting = steps.Where(s => accountsOf(s.CommandId).Length > 0).ToArray();
        if (Catalog.AccountNames is not { } source || posting.Length == 0)
        {
            return result;
        }

        // A plan without events cuts its names off at each account stream's version before it, so each plan is asked for
        // the account streams of its own posting steps.
        var plans = await PlanLogPositionsAsync(
                connection,
                null,
                [.. posting.Select(s => s.PlanId).Distinct()],
                (planId, company) => [.. AccountNameFold.Streams(source, company, posting.Where(s => s.PlanId == planId).SelectMany(s => accountsOf(s.CommandId))).Keys],
                cancellationToken)
            .ConfigureAwait(false);
        foreach (var company in posting.GroupBy(s => plans[s.PlanId].Company))
        {
            var streams = AccountNameFold.Streams(source, company.Key, company.SelectMany(s => accountsOf(s.CommandId)));
            var events = streams.Count == 0 ? [] : await _events.ReadStreamsAsync(connection, streams.Keys, cancellationToken).ConfigureAwait(false);
            var fold = new AccountNameFold(Catalog, source, AccountNameFold.Histories(streams, events));
            foreach (var step in company)
            {
                var plan = plans[step.PlanId].Positions;
                result[step.CommandId] = fold.Name(accountsOf(step.CommandId), AccountNameCutoff.ForStep(plan, plan.StepOf(step.CommandId)));
            }
        }

        return result;
    }

    /// <summary>
    /// Where committed plans sit in the event log (spec kernel-ids-audit §3, #270), with each plan's company: the first
    /// and last position of each step's events (positions only, no payloads) and, for a plan that appended none, what
    /// was committed before it. The plan's transaction places such a plan, in the order subscribers read the log
    /// (<c>tx_id</c>, then position), from the transaction of one of its journal entries: <see cref="PlanLogPositions.Before"/>
    /// is the last event of an earlier transaction (through the <c>event_delivery</c> index), and
    /// <see cref="PlanLogPositions.StreamsBefore"/> each wanted stream's last version an earlier transaction appended (a
    /// backward scan of the stream's <c>(category, key, version)</c> index). Exact when commits do not overlap; known
    /// limit (ADR 0013 item 4, #767): a rename of an account the posting did not read, by a transaction with a lower
    /// <c>tx_id</c> that committed after the posting decided (or was still in flight at its commit), counts as before
    /// it. A plan without
    /// events that posted nothing has no transaction to place it by and gets neither
    /// (<see cref="AccountNameCutoff.ForStep"/> then falls back to its commit time).
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="tenant">Only the plans of this tenant (<c>plan_log.tenant</c>); null for any (a stored result's own plans).</param>
    /// <param name="planIds">The plans.</param>
    /// <param name="streamsOf">The streams whose versions before a plan without events are wanted, by plan id and company.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    private static async Task<Dictionary<Guid, (CompanyId Company, PlanLogPositions Positions)>> PlanLogPositionsAsync(
        NpgsqlConnection connection, TenantId? tenant, Guid[] planIds, Func<Guid, CompanyId, StreamId[]> streamsOf, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, (CompanyId, PlanLogPositions)>();
        if (planIds.Length == 0)
        {
            return result;
        }

        var found = await Sql.QueryAsync(
            connection,
            null,
            [
                Sql.Command("SELECT command_id, plan_id, step_no FROM command_log WHERE plan_id = ANY($1) ORDER BY plan_id, step_no", planIds),
                Sql.Command("SELECT plan_id, company, committed_at FROM plan_log WHERE plan_id = ANY($1) AND ($2::uuid IS NULL OR tenant = $2)", planIds, tenant?.Value),
                Sql.Command(
                    "SELECT e.command_id, min(e.position), max(e.position) FROM command_log c JOIN event e ON e.command_id = c.command_id WHERE c.plan_id = ANY($1) GROUP BY e.command_id",
                    planIds),
            ],
            cancellationToken).ConfigureAwait(false);
        var positions = found[2].ToDictionary(r => (Guid)r[0]!, r => (First: (long)r[1]!, Last: (long)r[2]!));
        var steps = found[0]
            .GroupBy(r => (Guid)r[1]!)
            .ToDictionary(
                g => g.Key,
                g => g.Select(r => positions.TryGetValue((Guid)r[0]!, out var own)
                        ? new PlanStepPositions((Guid)r[0]!, own.First, own.Last)
                        : new PlanStepPositions((Guid)r[0]!, null, null))
                    .ToArray());
        var companies = found[1].ToDictionary(r => (Guid)r[0]!, r => new CompanyId((Guid)r[1]!));
        var quiet = steps.Where(p => companies.ContainsKey(p.Key) && p.Value.All(s => s.Last is null)).Select(p => p.Key).ToArray();
        var before = new Dictionary<Guid, long>();
        var streamsBefore = new Dictionary<Guid, Dictionary<StreamId, long>>();
        if (quiet.Length > 0)
        {
            // The transaction of one of the plan's journal entries places it; a plan with neither events nor entries is not placed.
            const string Transaction =
                "CROSS JOIN LATERAL (SELECT n.tx_id FROM command_log c JOIN journal_entry n ON n.command_id = c.command_id WHERE c.plan_id = p.plan_id LIMIT 1) j";
            var statements = new List<NpgsqlBatchCommand>
            {
                Sql.Command(
                    $"""
                    SELECT p.plan_id,
                           (SELECT e.position FROM event e WHERE e.tx_id < j.tx_id ORDER BY e.tx_id DESC, e.position DESC LIMIT 1)
                    FROM unnest($1::uuid[]) AS p(plan_id)
                    {Transaction}
                    """,
                    quiet),
            };
            // Every (plan, stream) pair in one statement, however many plans a page holds.
            var asked = quiet.SelectMany(id => streamsOf(id, companies[id]).Distinct().Select(stream => (PlanId: id, Stream: stream))).ToArray();
            if (asked.Length > 0)
            {
                statements.Add(Sql.Command(
                    $"""
                    SELECT p.plan_id, w.c, w.k,
                           (SELECT e.version FROM event e WHERE e.category = w.c AND e.key = w.k AND e.tx_id < j.tx_id ORDER BY e.version DESC LIMIT 1)
                    FROM unnest($1::uuid[], $2::text[], $3::text[]) AS w(plan_id, c, k)
                    CROSS JOIN LATERAL (SELECT w.plan_id) AS p
                    {Transaction}
                    """,
                    asked.Select(a => a.PlanId).ToArray(),
                    asked.Select(a => a.Stream.Category).ToArray(),
                    asked.Select(a => a.Stream.Key).ToArray()));
            }

            var rows = await Sql.QueryAsync(connection, null, statements, cancellationToken).ConfigureAwait(false);
            foreach (var row in rows[0])
            {
                before[(Guid)row[0]!] = row[1] is long position ? position : 0;
            }

            if (asked.Length > 0)
            {
                foreach (var plan in rows[1].GroupBy(r => (Guid)r[0]!))
                {
                    streamsBefore[plan.Key] = plan.ToDictionary(r => new StreamId((string)r[1]!, (string)r[2]!), r => r[3] is long version ? version : 0);
                }
            }
        }

        foreach (var row in found[1])
        {
            var planId = (Guid)row[0]!;
            var committedAt = new DateTimeOffset(DateTime.SpecifyKind((DateTime)row[2]!, DateTimeKind.Utc));
            result[planId] = (
                companies[planId],
                new PlanLogPositions(
                    steps.GetValueOrDefault(planId) ?? [],
                    before.TryGetValue(planId, out var last) ? last : null,
                    committedAt,
                    streamsBefore.GetValueOrDefault(planId)));
        }

        return result;
    }

    /// <summary>Conditions of <see cref="EntryQuery"/> on <c>journal_entry e</c>; parameters from <see cref="EntryArguments"/>.</summary>
    private const string EntryConditions =
        "e.company = $1 AND ($2::bigint IS NULL OR e.id = $2) AND ($3::text IS NULL OR e.document_no = $3)"
        + " AND ($4::date IS NULL OR e.posting_date >= $4) AND ($5::date IS NULL OR e.posting_date <= $5)"
        + " AND ($13::uuid IS NULL OR e.command_id = $13)"
        + " AND ($14::int = 0 OR ($14::int = 1 AND NOT e.closing) OR ($14::int = 2 AND e.closing))";

    /// <summary>Conditions of <see cref="EntryQuery.MatchesLine"/> on <c>journal_line m</c>: primary ledger, account, party, stock reference and cost object.</summary>
    private const string LineConditions =
        "m.ledger IS NULL AND ($6::text IS NULL OR m.account = $6) AND ($7::text IS NULL OR (m.party_kind = $7 AND m.party_id = $8))"
        + " AND ($9::text IS NULL OR (m.stock_item = $9 AND m.stock_location = $10::text))"
        + " AND ($11::text IS NULL OR (m.cost_object_kind = $11 AND m.cost_object_id = $12::text))"
        + " AND (NOT $15::boolean OR m.cost_object_kind IS NULL)";

    private static object?[] EntryArguments(CompanyId company, EntryQuery query, long? after, int limit) =>
    [
        company.Value,
        query.Sequence,
        query.DocumentNo,
        query.From,
        query.To,
        query.Account,
        query.Party?.Kind,
        query.Party?.Id,
        query.Stock?.Item,
        query.Stock?.Location,
        query.CostObject?.Kind,
        query.CostObject?.Id,
        query.CommandId,
        (int)query.ClosingEntries,
        query.WithoutCostObject,
        after,
        limit,
    ];

    /// <summary>Conditions of <see cref="JournalLineQuery"/> on <c>journal_entry e</c> and <c>journal_line m</c> ($1–$11 of <see cref="ReportLineArguments"/>).</summary>
    private const string ReportLineConditions =
        "e.company = $1 AND m.ledger IS NULL AND ($2::text[] IS NULL OR m.account = ANY($2::text[]))"
        + " AND ($3::date IS NULL OR e.posting_date >= $3::date) AND ($4::date IS NULL OR e.posting_date <= $4::date)"
        + " AND ($5::timestamptz IS NULL OR e.committed_at <= $5::timestamptz)"
        + " AND ($6::text IS NULL OR m.global_dim_1 = $6::text) AND ($7::text IS NULL OR m.global_dim_2 = $7::text)"
        + " AND ($8::text IS NULL OR m.global_dim_3 = $8::text) AND ($9::text IS NULL OR m.global_dim_4 = $9::text)"
        + " AND ($10::int IS NULL OR ($10::int = 1 AND m.amount > 0) OR ($10::int = -1 AND m.amount < 0))"
        + " AND ($11::int = 0 OR ($11::int = 1 AND NOT e.closing) OR ($11::int = 2 AND e.closing))";

    /// <summary>The arguments of <see cref="ReportLineConditions"/>, or null when the dimension filters contradict each other (nothing matches).</summary>
    private static object?[]? ReportLineArguments(CompanyId company, JournalLineQuery query) =>
        query.SlotValues() is not { } slots
            ? null
            :
            [
                company.Value,
                query.Accounts?.ToArray(),
                query.From,
                query.To,
                query.KnownAt?.ToUniversalTime(),
                slots[0],
                slots[1],
                slots[2],
                slots[3],
                query.Side switch { JournalSide.Debit => 1, JournalSide.Credit => -1, _ => (int?)null },
                (int)query.ClosingEntries,
            ];

    private static string? TextOrNull(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static T Json<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, KernelJson.Options) ?? throw new InvalidOperationException($"Stored {typeof(T).Name} is null.");

    /// <summary>The command type of a stored contract name, the kernel's built-ins included.</summary>
    private Type CommandTypeOf(string contractName) =>
        Catalog.CommandTypeOrPartner(contractName)
        ?? throw new InvalidOperationException($"Stored command type '{contractName}' is not registered by any installed module.");

    /// <summary>
    /// The idempotency fingerprints of a plan and its commands, hashed for storage: of the commands with their personal
    /// texts sealed (spec personal-data decision 3; never a hash of a person's plaintext), and with them masked, to compare
    /// a retry that names an erased subject (decision 11).
    /// </summary>
    private sealed class Keys
    {
        private readonly CommandContext _context;
        private readonly CommandPlan _plan;
        private readonly PersonalDataKeyring _keyring;
        private readonly Dictionary<Guid, Command> _submitted;
        private string? _planKey;
        private bool? _namesErased;

        public Keys(CommandContext context, CommandPlan plan, PersonalDataKeyring keyring)
        {
            _context = context;
            _plan = plan;
            _keyring = keyring;
            _submitted = plan.Commands.ToDictionary(c => c.CommandId);
        }

        public string Plan => _planKey ??= Hash(KernelIdempotency.PlanFingerprint(_context, new CommandPlan(_plan.PlanId, [.. _plan.Commands.Select(Sealed)])));

        public string MaskedPlan => Hash(PersonalDataViews.MaskedPlanFingerprint(_context, _plan));

        /// <summary>True when a command of the plan names a subject whose master key is shredded.</summary>
        public bool NamesErased => _namesErased ??= PersonalDataViews.Subjects(_plan.Commands).Any(_keyring.IsErased);

        /// <summary>A step's key: the command as submitted, or as decided for a reactor's follow-up.</summary>
        public string Command(Command command) =>
            Hash(KernelIdempotency.CommandFingerprint(_context, Sealed(_submitted.GetValueOrDefault(command.CommandId) ?? command)));

        public string MaskedCommand(Command command) =>
            Hash(PersonalDataViews.MaskedCommandFingerprint(_context, _submitted.GetValueOrDefault(command.CommandId) ?? command));

        /// <summary>
        /// The command with its personal texts sealed as stored; a provenance text it carries (the kernel's
        /// <c>approval.request</c>) masked, so the fingerprints of plan_log and command_log hold no randomness and no hash
        /// of a person's text (spec provenance-shared-key decision 7).
        /// </summary>
        private Command Sealed(Command command) => PersonalDataInventory.Transform(command, _keyring.SealIfKnown, _ => PersonalDataViews.Mask);

        private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private sealed record Attempt(ExecutionResult? Result, LockSet? RetryWithLocks);

    /// <summary>
    /// Whether an attempt is taking its advisory locks now, and how many the plan needs (period-close decision 18): the
    /// count of the last lock set an attempt of the call went to take; null before the first.
    /// </summary>
    private sealed class LockProgress
    {
        public bool Taking { get; set; }

        public int? Locks { get; private set; }

        public void Start(int locks)
        {
            Locks = locks;
            Taking = true;
        }
    }

    /// <summary>True when the plan was refused for its footprint (period-close decision 17).</summary>
    private static bool TooLarge(PlanOutcome decided) =>
        !decided.Succeeded && decided.Steps.Count > 0 && decided.Steps[^1].Errors.Any(e => e.Code == KernelErrorCodes.PlanTooLarge);

    /// <summary>
    /// True for a 53200 the kernel answers with <c>kernel.locks-exhausted</c> (period-close decision 18): raised while a
    /// lock batch of the plan is being taken, or anywhere in the plan's work when its hint names
    /// <c>max_locks_per_transaction</c>. Any other out-of-memory error surfaces.
    /// </summary>
    private static bool IsLocksExhausted(PostgresException e, LockProgress? locking) =>
        e.SqlState == PostgresErrorCodes.OutOfMemory
        && (locking?.Taking == true || (e.Hint?.Contains("max_locks_per_transaction", StringComparison.Ordinal) ?? false));

    /// <summary>
    /// The refusal of a plan whose locks did not fit the shared lock table (period-close decision 18): field null, rule
    /// <c>lock-table-full</c>, no suggestion, args <c>command</c> (the first step's) and <c>locks</c>, the plan's lock count.
    /// When the table filled before any lock set of the plan was known (a simulation, or the first attempt's snapshot
    /// reads) there is no count to give, and <c>locks</c> is left out. Not stored.
    /// </summary>
    private ExecutionResult LocksExhausted(CommandPlan plan, int? locks, ExecutionMode mode)
    {
        var first = plan.Commands[0];
        var name = Catalog.CommandNameOf(first) ?? first.GetType().Name;
        var error = new TypedError(
            KernelErrorCodes.LocksExhausted,
            $"The database could not lock everything {name} needs at this moment. Nothing was saved.",
            rule: "lock-table-full",
            args: ErrorArgs.Of(("command", name), ("locks", locks?.ToString(CultureInfo.InvariantCulture))));
        return new PlanOutcome([new StepResult(first, [], [], [], [error], [])], [], new Dictionary<string, NumberSeriesAdvance>())
            .ToResult(plan.PlanId, mode, committed: false);
    }

    private static void LogLocksExhausted(ILogger logger, Guid planId, int? locks, Exception exception)
    {
        if (locks is { } count)
        {
            LogLocksExhaustedCounted(logger, planId, count, exception);
        }
        else
        {
            LogLocksExhaustedUncounted(logger, planId, exception);
        }
    }

    private static readonly Action<ILogger, Guid, int, Exception?> LogLocksExhaustedCounted = LoggerMessage.Define<Guid, int>(
        LogLevel.Warning,
        new EventId(3, "LocksExhausted"),
        "Plan {PlanId} was refused kernel.locks-exhausted: the shared lock table could not hold its {Locks} advisory locks");

    private static readonly Action<ILogger, Guid, Exception?> LogLocksExhaustedUncounted = LoggerMessage.Define<Guid>(
        LogLevel.Warning,
        new EventId(3, "LocksExhausted"),
        "Plan {PlanId} was refused kernel.locks-exhausted: the shared lock table was full before its advisory locks were known");

    /// <summary>An audit read as stored: the stream in its text form (a <see cref="StreamId"/> does not read back from JSON).</summary>
    /// <remarks>Records stored before #252 have no <c>planStep</c> and read back with null.</remarks>
    private sealed record StoredRead(AuditReadKind Kind, string Stream, long? Version, string? Value, int? PlanStep = null)
    {
        public static StoredRead From(AuditRead read) => new(read.Kind, read.Stream.ToString(), read.Version, read.Value, read.PlanStep);

        public AuditRead ToRead() => new(Kind, StreamId.Parse(Stream), Version, Value, PlanStep);
    }
}
