using Npgsql;

namespace NewDay.Host.EInvoicing;

/// <summary>
/// The host's own table of e-invoicing poll leases (spec e-invoicing N93, open question 37): schema
/// <see cref="Schema"/> with <see cref="Table"/>, one row per tenant, company and lease kind (#307, open question 46:
/// <see cref="InboundKind"/> for polling received e-invoices, <see cref="DeliveryStatusKind"/> for refreshing delivery
/// statuses), created like the identity tables by <see cref="NewDayDatabase.MigrateAsync(Npgsql.NpgsqlDataSource, DatabaseAppRole?, System.Threading.CancellationToken)"/> (and by the server on startup while
/// <c>Database:MigrateOnStartup</c> is on), never by a kernel migration. The e-invoicing module's lease store reads and writes it.
/// </summary>
public static class EInvoicePollLeaseSchema
{
    /// <summary>The schema.</summary>
    public const string Schema = "e_invoicing";

    /// <summary>The table, qualified.</summary>
    public const string Table = Schema + "." + TableName;

    /// <summary>The <c>kind</c> of an inbound poll's lease; every row from before #307 is one.</summary>
    public const string InboundKind = "inbound";

    /// <summary>The <c>kind</c> of a delivery-status refresh's lease (#307).</summary>
    public const string DeliveryStatusKind = "delivery-status";

    /// <summary>The table's name within <see cref="Schema"/>.</summary>
    private const string TableName = "poll_lease";

    /// <summary>Serialises concurrent creations of the schema ("nd-poll" in ASCII).</summary>
    private const long SchemaLock = 0x6E642D706F6C6C;

    /// <summary>
    /// Creates the schema and the table when they are missing, and adds the <c>kind</c> key column to a table created
    /// before #307 (its rows become <see cref="InboundKind"/>); safe to run repeatedly and concurrently. Run as the role
    /// that owns (or will own) the tables.
    /// </summary>
    /// <param name="owner">The database as the owner role.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task MigrateAsync(NpgsqlDataSource owner, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        await using var connection = await owner.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock($1)", connection, transaction))
        {
            lockCommand.Parameters.Add(new NpgsqlParameter { Value = SchemaLock });
            await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // kind: what the lease is for (inbound poll or delivery-status refresh), each with its own lease and throttle;
        // started: when the company's last poll of that kind began (the throttle counts from here, on any instance);
        // token and expires: the lease while a poll runs, null once it ended.
        // A table from before #307 has no kind: it gains the column (existing rows are inbound leases) and the column
        // joins the key. The check runs first so a current table is never altered (no exclusive lock on every start).
        const string Ddl = $"""
            CREATE SCHEMA IF NOT EXISTS {Schema};
            CREATE TABLE IF NOT EXISTS {Table} (
                tenant uuid NOT NULL,
                company uuid NOT NULL,
                kind text NOT NULL,
                holder text NOT NULL,
                token uuid NULL,
                started timestamptz NOT NULL,
                expires timestamptz NULL,
                PRIMARY KEY (tenant, company, kind)
            );
            DO $migrate$
            DECLARE
                key_name text;
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = '{Schema}' AND table_name = '{TableName}' AND column_name = 'kind')
                THEN
                    ALTER TABLE {Table} ADD COLUMN kind text NOT NULL DEFAULT '{InboundKind}';
                    ALTER TABLE {Table} ALTER COLUMN kind DROP DEFAULT;
                    SELECT conname INTO key_name FROM pg_constraint
                    WHERE conrelid = '{Table}'::regclass AND contype = 'p';
                    IF key_name IS NOT NULL THEN
                        EXECUTE format('ALTER TABLE {Table} DROP CONSTRAINT %I', key_name);
                    END IF;
                    ALTER TABLE {Table} ADD PRIMARY KEY (tenant, company, kind);
                END IF;
            END
            $migrate$;
            """;
        await using (var create = new NpgsqlCommand(Ddl, connection, transaction))
        {
            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
