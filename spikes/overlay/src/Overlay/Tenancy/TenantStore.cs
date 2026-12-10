using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;
using Overlay.Contracts;
using Overlay.Fields;

namespace Overlay.Tenancy;

/// <summary>
/// Outcome of a schema command. <see cref="IndexPending"/> is true when the field is filterable
/// but its index could not be built after commit (the change itself did commit); a reconcile
/// pass builds it later (<see cref="IndexManager.EnsureIndexesAsync"/> is idempotent).
/// </summary>
public sealed record SchemaCommandResult(SchemaDecision Decision, long SchemaVersion, string? IndexCreated, bool IndexPending = false);

/// <summary>
/// Outcome of a data command: committed (no errors) or refused; the schema version it was
/// validated against; how often it had to revalidate; and, of those, how many were caught by the
/// commit-time version check on the insert (as opposed to confirming a refusal).
/// </summary>
public sealed record CommandResult(IReadOnlyList<CommandError> Errors, long SchemaVersion, int Revalidations, int InsertMismatches = 0)
{
    public bool Committed => Errors.Count == 0;
}

/// <summary>
/// One tenant's database (the design keeps one PostgreSQL database per tenant). Holds the field
/// definitions (append-only versions), the tenant schema version, and the spike's one entity
/// table. This is the kernel side: the only code here that writes rows.
/// </summary>
public sealed class TenantStore(string tenant, NpgsqlDataSource db)
{
    /// <summary>Optimistic attempts before a command takes a share lock on the schema version.</summary>
    public const int OptimisticAttempts = 2;

    public string Tenant { get; } = tenant;
    public NpgsqlDataSource Db { get; } = db;

    /// <summary>Mutation-test hook: commit without the schema check, to prove the audit catches it.</summary>
    internal bool DisableVersionCheck { get; set; }

    /// <summary>
    /// <c>schema_version.change_id</c> is new for every schema change. The commit-time check
    /// compares it, not the counter: after a restore or point-in-time recovery the counter can go
    /// back and the same number can mean a different set of fields.
    /// <c>customer.version_at_insert</c> is evidence for the tests only: a trigger records the
    /// schema version the insert statement saw, independently of the command path.
    /// </summary>
    public const string Ddl = """
        create table if not exists schema_version (
            id int primary key default 1 check (id = 1),
            version bigint not null,
            change_id uuid not null);
        insert into schema_version (id, version, change_id) values (1, 0, gen_random_uuid()) on conflict do nothing;

        create table if not exists custom_field (
            entity text not null,
            name text not null,
            version int not null,
            schema_version bigint not null,
            hidden boolean not null,
            definition jsonb not null,
            primary key (entity, name, version));

        create or replace function custom_field_append_only() returns trigger language plpgsql as
        $$ begin raise exception 'custom_field is append-only'; end $$;
        create or replace trigger custom_field_append_only before update or delete on custom_field
            for each row execute function custom_field_append_only();

        create table if not exists customer (
            customer_no text primary key,
            name text not null,
            vat_no text,
            currency text not null,
            custom jsonb not null default '{}',
            schema_version bigint not null,
            version_at_insert bigint);

        -- STABLE: runs on the inserting statement's snapshot, the one its version check used.
        create or replace function customer_audit_version() returns trigger language plpgsql stable as
        $$ begin new.version_at_insert := (select version from schema_version); return new; end $$;
        create or replace trigger customer_audit_version before insert on customer
            for each row execute function customer_audit_version();
        """;

    // One statement, so the version, change id and definitions come from the same snapshot.
    private const string LoadSql = """
        select s.version, s.change_id, d.definition::text
        from schema_version s
        left join lateral (
            select distinct on (entity, name) definition
            from custom_field
            order by entity, name, version desc) d on true
        """;

    public async Task MigrateAsync(CancellationToken ct = default)
    {
        await using var cmd = Db.CreateCommand(Ddl);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Loads and compiles the tenant's overlay (latest version of every field, hidden ones included).</summary>
    public async Task<TenantOverlay> LoadOverlayAsync(CancellationToken ct = default)
    {
        await using var conn = await Db.OpenConnectionAsync(ct).ConfigureAwait(false);
        return await LoadOverlayAsync(conn, null, ct).ConfigureAwait(false);
    }

    public async Task<TenantOverlay> LoadOverlayAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var (version, changeId, defs) = await ReadDefinitionsAsync(conn, tx, LoadSql, ct).ConfigureAwait(false);
        return new TenantOverlay(Tenant, version, defs, changeId);
    }

    /// <summary>Every version of every field, oldest first.</summary>
    public async Task<IReadOnlyList<FieldDefinition>> HistoryAsync(CancellationToken ct = default)
    {
        await using var conn = await Db.OpenConnectionAsync(ct).ConfigureAwait(false);
        var (_, _, defs) = await ReadDefinitionsAsync(conn, null,
            "select 0::bigint, gen_random_uuid(), definition::text from custom_field order by entity, name, version", ct).ConfigureAwait(false);
        return defs;
    }

    private static async Task<(long Version, Guid ChangeId, List<FieldDefinition> Defs)> ReadDefinitionsAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        long version = 0;
        var changeId = Guid.Empty;
        var defs = new List<FieldDefinition>();
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            version = r.GetInt64(0);
            changeId = r.GetGuid(1);
            if (!r.IsDBNull(2))
                defs.Add(JsonSerializer.Deserialize<FieldDefinition>(r.GetString(2), StaticSchemas.Json)
                         ?? throw new InvalidOperationException("null field definition"));
        }
        return (version, changeId, defs);
    }

    /// <summary>
    /// Runs schema.add-field / change-field / remove-field / restore-field. Changes to one tenant's
    /// schema are serialized by a row lock on its schema version. They read only field definitions,
    /// never entity rows: that is what makes the unlocked check on data commands sound (see the
    /// results doc). After commit the local cache is invalidated and, for a filterable field, its
    /// index is ensured.
    /// </summary>
    public async Task<SchemaCommandResult> ExecuteSchemaCommandAsync(object command, OverlayCache cache, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cache);
        SchemaDecision decision;
        long next;
        await using (var conn = await Db.OpenConnectionAsync(ct).ConfigureAwait(false))
        await using (var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            long current;
            await using (var lockCmd = new NpgsqlCommand("select version from schema_version for update", conn, tx))
                current = (long)(await lockCmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
            next = current + 1;

            var (_, _, latest) = await ReadDefinitionsAsync(conn, tx, LoadSql, ct).ConfigureAwait(false);
            decision = SchemaDecider.Decide(command, latest, next);
            if (!decision.Accepted)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return new SchemaCommandResult(decision, current, null);
            }
            var def = decision.Definition!;

            await using (var ins = new NpgsqlCommand("""
                insert into custom_field (entity, name, version, schema_version, hidden, definition)
                values (@entity, @name, @version, @sv, @hidden, @definition);
                update schema_version set version = @sv, change_id = gen_random_uuid();
                select pg_notify('tenant_schema', @sv::text);
                """, conn, tx))
            {
                ins.Parameters.AddWithValue("entity", def.Entity);
                ins.Parameters.AddWithValue("name", def.Name);
                ins.Parameters.AddWithValue("version", def.Version);
                ins.Parameters.AddWithValue("sv", next);
                ins.Parameters.AddWithValue("hidden", def.Hidden);
                ins.Parameters.Add(new NpgsqlParameter("definition", NpgsqlDbType.Jsonb)
                {
                    Value = JsonSerializer.Serialize(def, StaticSchemas.Json),
                });
                await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        cache.Invalidate(Tenant, next);

        // The change has committed: an index failure must not turn it into an error.
        var d = decision.Definition!;
        if (!d.Filterable || d.Hidden || Entities.TableOf(d.Entity) is null) return new SchemaCommandResult(decision, next, null);
        try
        {
            return new SchemaCommandResult(decision, next, await IndexManager.EnsureIndexesAsync(Db, d, ct).ConfigureAwait(false));
        }
        catch (Exception e) when (e is NpgsqlException or OperationCanceledException or TimeoutException)
        {
            return new SchemaCommandResult(decision, next, null, IndexPending: true);
        }
    }

    /// <summary>
    /// The command path for customer.create: validate against the cached overlay (pure), then
    /// insert only if the tenant schema is still the validated one (same change id). The check
    /// rides on the insert, so it costs no extra round trip. On a mismatch the overlay is reloaded
    /// inside the same transaction and the command revalidated; after <see cref="OptimisticAttempts"/>
    /// it locks the version row (shared) for its last attempt.
    /// </summary>
    public async Task<CommandResult> CreateCustomerAsync(CreateCustomer command, OverlayCache cache, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(cache);
        var overlay = await cache.GetAsync(Tenant, (_, c) => LoadOverlayAsync(c), ct).ConfigureAwait(false);
        var validation = CommandValidator.Validate(command, overlay);
        await using var conn = await Db.OpenConnectionAsync(ct).ConfigureAwait(false);
        var revalidations = 0;
        var mismatches = 0;

        void Adopt(TenantOverlay fresh)
        {
            cache.Adopt(fresh, staleChangeId: overlay.ChangeId);
            overlay = fresh;
            validation = CommandValidator.Validate(command, overlay);
            revalidations++;
        }

        if (!validation.IsValid)
        {
            // A stale cache must not refuse a value for a field another process just added:
            // confirm a refusal against the current schema (refusals are rare, so this is cheap).
            await using var check = new NpgsqlCommand("select change_id from schema_version", conn);
            var current = (Guid)(await check.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
            if (current == overlay.ChangeId) return new CommandResult(validation.Errors, overlay.Version, 0);
            Adopt(await LoadOverlayAsync(conn, null, ct).ConfigureAwait(false));
            if (!validation.IsValid) return new CommandResult(validation.Errors, overlay.Version, revalidations);
        }

        for (var attempt = 0; ; attempt++)
        {
            await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            var pessimistic = attempt >= OptimisticAttempts;
            if (pessimistic)
            {
                // The schema keeps moving under us (an add-field storm): hold it still with a
                // share lock on the version row, so this attempt cannot lose the race again.
                await using var lockCmd = new NpgsqlCommand("select change_id from schema_version for share", conn, tx);
                var locked = (Guid)(await lockCmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
                if (locked != overlay.ChangeId)
                {
                    Adopt(await LoadOverlayAsync(conn, tx, ct).ConfigureAwait(false));
                    if (!validation.IsValid)
                    {
                        await tx.RollbackAsync(ct).ConfigureAwait(false);
                        return new CommandResult(validation.Errors, overlay.Version, revalidations, mismatches);
                    }
                }
            }

            await using var ins = new NpgsqlCommand(DisableVersionCheck
                ? """
                  insert into customer (customer_no, name, vat_no, currency, custom, schema_version)
                  select @no, @name, @vat, @currency, @custom, @sv
                  """
                : """
                  insert into customer (customer_no, name, vat_no, currency, custom, schema_version)
                  select @no, @name, @vat, @currency, @custom, @sv
                  where (select change_id from schema_version) = @change
                  """, conn, tx);
            ins.Parameters.AddWithValue("no", command.CustomerNo);
            ins.Parameters.AddWithValue("name", command.Name);
            ins.Parameters.AddWithValue("vat", (object?)command.VatNo ?? DBNull.Value);
            ins.Parameters.AddWithValue("currency", command.Currency);
            ins.Parameters.Add(new NpgsqlParameter("custom", NpgsqlDbType.Jsonb)
            {
                Value = (validation.Custom["custom"] ?? new JsonObject()).ToJsonString(),
            });
            ins.Parameters.AddWithValue("sv", overlay.Version);
            ins.Parameters.AddWithValue("change", overlay.ChangeId);
            int rows;
            try
            {
                rows = await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return new CommandResult([new CommandError("customer.exists", "customerNo", "customer numbers are unique")],
                    overlay.Version, revalidations, mismatches);
            }
            if (rows == 1)
            {
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return new CommandResult([], overlay.Version, revalidations, mismatches);
            }
            if (pessimistic) throw new InvalidOperationException("Schema changed under a share lock");

            // The schema moved on since this overlay was built (another process, a concurrent
            // add-field, or a restored database). Reload in this transaction and validate again.
            mismatches++;
            var fresh = await LoadOverlayAsync(conn, tx, ct).ConfigureAwait(false);
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            Adopt(fresh);
            if (!validation.IsValid) return new CommandResult(validation.Errors, overlay.Version, revalidations, mismatches);
        }
    }

    /// <summary>Stored customers: the schema version each was validated against, and the one its insert statement saw.</summary>
    public async Task<IReadOnlyList<StoredCustomer>> CustomersAsync(CancellationToken ct = default)
    {
        await using var cmd = Db.CreateCommand("select customer_no, custom::text, schema_version, version_at_insert from customer order by customer_no");
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<StoredCustomer>();
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new StoredCustomer(r.GetString(0), JsonNode.Parse(r.GetString(1))!.AsObject(), r.GetInt64(2), r.IsDBNull(3) ? -1 : r.GetInt64(3)));
        return list;
    }
}

public sealed record StoredCustomer(string CustomerNo, JsonObject Custom, long SchemaVersion, long VersionAtInsert);
