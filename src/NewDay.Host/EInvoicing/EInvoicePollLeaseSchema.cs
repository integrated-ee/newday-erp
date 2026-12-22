using Npgsql;

namespace NewDay.Host.EInvoicing;

/// <summary>
/// The host's own e-invoicing tables in the schema <see cref="Schema"/>, created like the identity tables by
/// <see cref="NewDayDatabase.MigrateAsync(Npgsql.NpgsqlDataSource, DatabaseAppRole?, System.Threading.CancellationToken)"/> (and by the server on startup while
/// <c>Database:MigrateOnStartup</c> is on), never by a kernel migration. The e-invoicing module's stores read and write them.
/// They hold no business data (spec e-invoice-channel-seams, decision 5), and a backup covers them.
/// <list type="bullet">
/// <item><see cref="Table"/>: the poll leases (spec e-invoicing N93, open question 37), one row per tenant, company and lease
/// kind (#307, open question 46: <see cref="InboundKind"/> for polling received e-invoices, <see cref="DeliveryStatusKind"/>
/// for refreshing delivery statuses).</item>
/// <item><see cref="ReceiverTable"/> and <see cref="ReceiverSyncTable"/>: the copy of each channel's receiver list and where it
/// stands, per channel and environment. The list is the operator's, so it is kept once, without a tenant.</item>
/// <item><see cref="SendWaitTable"/>: the sends that wait for their next try, per tenant and event.</item>
/// </list>
/// </summary>
public static class EInvoicePollLeaseSchema
{
    /// <summary>The schema.</summary>
    public const string Schema = "e_invoicing";

    /// <summary>The table of poll leases, qualified.</summary>
    public const string Table = Schema + "." + TableName;

    /// <summary>The table of the registration numbers a channel's receiver list holds, qualified.</summary>
    public const string ReceiverTable = Schema + ".receiver";

    /// <summary>The table that says where each copy of a receiver list stands, qualified.</summary>
    public const string ReceiverSyncTable = Schema + ".receiver_sync";

    /// <summary>The table of the sends that wait for their next try, qualified.</summary>
    public const string SendWaitTable = Schema + ".send_wait";

    /// <summary>The <c>kind</c> of an inbound poll's lease; every row from before #307 is one.</summary>
    public const string InboundKind = "inbound";

    /// <summary>The <c>kind</c> of a delivery-status refresh's lease (#307).</summary>
    public const string DeliveryStatusKind = "delivery-status";

    /// <summary>The table's name within <see cref="Schema"/>.</summary>
    private const string TableName = "poll_lease";

    /// <summary>Serialises concurrent creations of the schema ("nd-poll" in ASCII).</summary>
    private const long SchemaLock = 0x6E642D706F6C6C;

    /// <summary>
    /// Creates the schema and the tables when they are missing, and adds the <c>kind</c> key column to a table of poll leases
    /// created before #307 (its rows become <see cref="InboundKind"/>); what is in the tables stays. Safe to run repeatedly
    /// and concurrently. Run as the role that owns (or will own) the tables.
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
        // send_wait: stream and version name the event in the log; the 24 hours count from first_failure_at; environment is
        // the one its channel had when the row was made, and a row is never sent to another one; answered: the operator has
        // answered and that could not be recorded, so the row is never given up.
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
            CREATE TABLE IF NOT EXISTS {ReceiverTable} (
                channel text NOT NULL,
                environment text NOT NULL,
                registration_number text NOT NULL,
                PRIMARY KEY (channel, environment, registration_number)
            );
            CREATE TABLE IF NOT EXISTS {ReceiverSyncTable} (
                channel text NOT NULL,
                environment text NOT NULL,
                last_success_at timestamptz NULL,
                last_attempt_at timestamptz NOT NULL,
                receiver_count integer NOT NULL,
                error_code text NULL,
                error_message text NULL,
                PRIMARY KEY (channel, environment)
            );
            CREATE TABLE IF NOT EXISTS {SendWaitTable} (
                tenant uuid NOT NULL,
                stream text NOT NULL,
                version bigint NOT NULL,
                first_failure_at timestamptz NOT NULL,
                next_at timestamptz NOT NULL,
                failures integer NOT NULL,
                last_error text NOT NULL,
                environment text NOT NULL,
                answered boolean NOT NULL,
                PRIMARY KEY (tenant, stream, version)
            );
            """;
        await using (var create = new NpgsqlCommand(Ddl, connection, transaction))
        {
            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
