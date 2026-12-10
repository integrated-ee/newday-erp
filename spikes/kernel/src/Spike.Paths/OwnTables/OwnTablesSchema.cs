using Npgsql;
using Spike.Model;

namespace Spike.Paths.OwnTables;

/// <summary>
/// <see cref="SharedSchema"/> plus what the own-tables path adds: row versions for the read-set
/// check, the event store, the outbox, the subscriber position, and the <see cref="LedgerGuards"/>
/// (Q5), which also make the event table append-only.
/// </summary>
public static class OwnTablesSchema
{
    /// <summary>Name of the deferred constraint trigger, reported as the constraint of the refusal.</summary>
    public const string BalancedConstraint = LedgerGuards.BalancedConstraint;

    /// <summary>Reported when a line is added to an entry an earlier transaction posted.</summary>
    public const string ClosedConstraint = LedgerGuards.ClosedConstraint;

    public const string Ddl = """
        -- Row versions: phase 2 compares them with what phase 1 read. Party already has one.
        -- The version of an item, stock or party row is also the version of its event stream.
        ALTER TABLE item ADD COLUMN version bigint NOT NULL DEFAULT 1;
        ALTER TABLE stock ADD COLUMN version bigint NOT NULL DEFAULT 1;

        -- Event store. tx_id orders delivery: a subscriber reads only below the oldest transaction
        -- still in flight (the high-water mark), so it never skips an event that commits late.
        CREATE TABLE event (
            seq bigserial PRIMARY KEY,
            tx_id xid8 NOT NULL DEFAULT pg_current_xact_id(),
            stream_id text NOT NULL,
            stream_version bigint NOT NULL,
            type text NOT NULL,
            data jsonb NOT NULL,
            command_id uuid NOT NULL REFERENCES command_log,
            appended_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            UNIQUE (stream_id, stream_version));
        CREATE INDEX event_delivery ON event (tx_id, seq);
        CREATE INDEX event_command ON event (command_id);

        CREATE TABLE outbox (
            id bigserial PRIMARY KEY,
            command_id uuid NOT NULL REFERENCES command_log,
            topic text NOT NULL,
            payload jsonb NOT NULL,
            created_at timestamptz NOT NULL DEFAULT clock_timestamp());

        CREATE TABLE subscriber_position (
            name text PRIMARY KEY, tx_id xid8 NOT NULL, seq bigint NOT NULL, updated_at timestamptz NOT NULL);

        """ + LedgerGuards.Ddl + "CREATE TRIGGER event_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON event FOR EACH STATEMENT EXECUTE FUNCTION ledger_append_only();";

    public static async Task CreateAsync(NpgsqlConnection conn, SeedData seed, CancellationToken ct)
    {
        await SharedSchema.CreateAsync(conn, seed, ct).ConfigureAwait(false);
        await SharedSchema.Exec(conn, Ddl, ct).ConfigureAwait(false);
    }
}
